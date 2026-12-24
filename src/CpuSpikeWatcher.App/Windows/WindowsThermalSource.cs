using System.Management;
using CpuSpikeWatcher.Core.Thermal;
using LibreHardwareMonitor.Hardware;

namespace CpuSpikeWatcher.App.Windows;

/// <summary>
/// Reads temperatures and fans from LibreHardwareMonitor (CPU, GPU, motherboard and embedded controller) and from
/// Windows' own ACPI thermal zones. LibreHardwareMonitor needs administrator rights, and for the CPU's own sensor
/// and most laptop fans it also needs the separately installed PawnIO driver; this app never installs anything.
/// </summary>
internal sealed class WindowsThermalSource : IThermalSource
{
    private readonly object _gate = new();
    private Computer? _computer;
    private bool _opened;
    private string? _openProblem;
    private ManagementObjectSearcher? _zones;
    private ManagementObjectSearcher? _acpiZones;
    private bool _zonesBroken;
    private bool _acpiBroken;

    public string Description { get; private set; } = "starting…";

    public string? Problem { get; private set; }

    public IReadOnlyList<SensorReading> Read()
    {
        lock (_gate)
        {
            var readings = new List<SensorReading>();
            ReadLibre(readings);
            ReadZones(readings);
            Explain(readings);
            return readings;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            try
            {
                _computer?.Close();
            }
            catch (Exception)
            {
            }

            _computer = null;
            _zones?.Dispose();
            _acpiZones?.Dispose();
        }
    }

    private void ReadLibre(List<SensorReading> readings)
    {
        if (!_opened)
        {
            _opened = true;
            if (WindowsSystem.IsAdministrator())
            {
                try
                {
                    var computer = new Computer
                    {
                        IsCpuEnabled = true,
                        IsGpuEnabled = true,
                        IsMotherboardEnabled = true,
                        IsControllerEnabled = true,
                    };
                    computer.Open();
                    _computer = computer;
                }
                catch (Exception ex)
                {
                    _openProblem = "The sensor library couldn't start: " + ex.Message;
                }
            }
        }

        if (_computer is null)
        {
            return;
        }

        foreach (var hardware in _computer.Hardware)
        {
            Collect(hardware, readings);
        }
    }

    private static void Collect(IHardware hardware, List<SensorReading> readings)
    {
        try
        {
            hardware.Update();
        }
        catch (Exception)
        {
            return;
        }

        foreach (var sensor in hardware.Sensors)
        {
            if (sensor.Value is not { } value)
            {
                continue;
            }

            var kind = sensor.SensorType switch
            {
                SensorType.Temperature => SensorKind.Temperature,
                SensorType.Fan => SensorKind.Fan,
                _ => (SensorKind?)null,
            };
            if (kind is null)
            {
                continue;
            }

            readings.Add(new SensorReading(sensor.Identifier.ToString(), sensor.Name, GroupOf(hardware), hardware.Name, kind.Value, value));
        }

        foreach (var sub in hardware.SubHardware)
        {
            Collect(sub, readings);
        }
    }

    private static SensorGroup GroupOf(IHardware hardware)
    {
        var top = hardware;
        while (top.Parent is { } parent)
        {
            top = parent;
        }

        return top.HardwareType switch
        {
            HardwareType.Cpu => SensorGroup.Cpu,
            HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => SensorGroup.Gpu,
            HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController or HardwareType.Cooler => SensorGroup.Board,
            HardwareType.Storage => SensorGroup.Storage,
            HardwareType.Battery => SensorGroup.Battery,
            _ => SensorGroup.Other,
        };
    }

    /// <summary>Windows' thermal zones: the "Thermal Zone Information" counters (any user), else MSAcpi (administrator).</summary>
    private void ReadZones(List<SensorReading> readings)
    {
        var before = readings.Count;
        if (!_zonesBroken)
        {
            try
            {
                _zones ??= new ManagementObjectSearcher(@"root\CIMV2", "SELECT Name, HighPrecisionTemperature, Temperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
                using var results = _zones.Get();
                foreach (ManagementObject zone in results)
                {
                    using (zone)
                    {
                        var tenths = ToDouble(zone["HighPrecisionTemperature"]);
                        var kelvin = tenths is > 0 ? tenths / 10 : ToDouble(zone["Temperature"]);
                        AddZone(readings, zone["Name"] as string, kelvin);
                    }
                }
            }
            catch (Exception)
            {
                _zonesBroken = true;
            }
        }

        if (readings.Count > before || _acpiBroken || !WindowsSystem.IsAdministrator())
        {
            return;
        }

        try
        {
            _acpiZones ??= new ManagementObjectSearcher(@"root\WMI", "SELECT InstanceName, CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            using var results = _acpiZones.Get();
            foreach (ManagementObject zone in results)
            {
                using (zone)
                {
                    AddZone(readings, zone["InstanceName"] as string, ToDouble(zone["CurrentTemperature"]) / 10);
                }
            }
        }
        catch (Exception)
        {
            _acpiBroken = true;
        }
    }

    private static void AddZone(List<SensorReading> readings, string? name, double? kelvin)
    {
        if (kelvin is not > 200)
        {
            return;
        }

        var label = ZoneLabel(name);
        readings.Add(new SensorReading("zone:" + (name ?? label), label, SensorGroup.ThermalZone, "Windows", SensorKind.Temperature, Math.Round(kelvin.Value - 273.15, 1)));
    }

    private static string ZoneLabel(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "Thermal zone";
        }

        // "\_TZ.TZ00" or "ACPI\ThermalZone\TZ00_0" → "Thermal zone TZ00".
        var last = name.Split(['\\', '.'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? name;
        var underscore = last.IndexOf('_');
        if (underscore > 0)
        {
            last = last[..underscore];
        }

        return "Thermal zone " + last;
    }

    private static double? ToDouble(object? value)
    {
        try
        {
            return value is null ? null : Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Works out, in plain words, what's being read and what isn't.</summary>
    private void Explain(List<SensorReading> readings)
    {
        var admin = WindowsSystem.IsAdministrator();
        var pawn = PawnIoInstalled();
        var hasCpu = readings.Any(r => r.Group == SensorGroup.Cpu && r.Kind == SensorKind.Temperature);
        var hasFans = readings.Any(r => r.Kind == SensorKind.Fan);
        var hasZones = readings.Any(r => r.Group == SensorGroup.ThermalZone);

        var sources = new List<string>();
        if (_computer is not null)
        {
            sources.Add(pawn ? "LibreHardwareMonitor with PawnIO" : "LibreHardwareMonitor (without PawnIO)");
        }

        if (hasZones)
        {
            sources.Add("Windows thermal zones");
        }

        Description = sources.Count > 0 ? string.Join(" and ", sources) : "no sensors";

        var problems = new List<string>();
        if (_openProblem is not null)
        {
            problems.Add(_openProblem);
        }

        if (!admin)
        {
            problems.Add("Run as administrator to read the CPU's temperature, the GPU and the fans. Without it only Windows' thermal zone can be read.");
        }
        else if ((!hasCpu || !hasFans) && !pawn)
        {
            problems.Add("The CPU's own temperature and most laptop fan speeds need the free PawnIO driver, which isn't installed (see the README).");
        }

        if (admin && !hasFans)
        {
            problems.Add("No fan speed can be read on this PC (many laptops keep it inside the embedded controller), so fan ramp-ups are spotted from quick temperature rises instead.");
        }

        if (readings.All(r => r.Kind != SensorKind.Temperature))
        {
            problems.Add("No temperature sensor could be read.");
        }

        Problem = problems.Count > 0 ? string.Join(" ", problems) : null;
    }

    private static bool PawnIoInstalled()
    {
        try
        {
            return LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
