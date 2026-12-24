using System.Diagnostics;
using System.Text;
using CpuSpikeWatcher.Core.Investigation;
using CpuSpikeWatcher.Core.Sampling;
using Microsoft.Win32;

namespace CpuSpikeWatcher.App.Windows;

/// <summary>Names a driver file: its description and maker, its Windows service and the devices that use it.</summary>
internal sealed class DriverDescriber : IDriverDescriber
{
    private const int MaxDevices = 6;
    private static readonly TimeSpan RefreshAfter = TimeSpan.FromMinutes(10);
    private readonly object _gate = new();
    private Dictionary<string, string> _serviceByFile = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, List<string>> _devicesByService = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _readAt = DateTime.MinValue;

    public DriverDetails? Describe(KernelModule module)
    {
        Refresh();
        FileVersionInfo? version = null;
        if (module.Path is not null && File.Exists(module.Path))
        {
            try
            {
                version = FileVersionInfo.GetVersionInfo(module.Path);
            }
            catch (Exception)
            {
            }
        }

        string? service;
        List<string>? devices = null;
        lock (_gate)
        {
            _serviceByFile.TryGetValue(module.Name, out service);
            if (service is not null)
            {
                _devicesByService.TryGetValue(service, out devices);
            }
        }

        return new DriverDetails
        {
            FileName = module.Name,
            Path = module.Path,
            Description = Blank(version?.FileDescription),
            Company = Blank(version?.CompanyName),
            Version = Blank(version?.FileVersion),
            ServiceName = service,
            Devices = devices?.Take(MaxDevices).ToList() ?? [],
        };
    }

    private void Refresh()
    {
        lock (_gate)
        {
            if (DateTime.UtcNow - _readAt < RefreshAfter)
            {
                return;
            }

            _readAt = DateTime.UtcNow;
            _serviceByFile = ReadServices();
            _devicesByService = ReadDevices();
        }
    }

    private static Dictionary<string, string> ReadServices()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            if (services is null)
            {
                return map;
            }

            foreach (var name in services.GetSubKeyNames())
            {
                try
                {
                    using var key = services.OpenSubKey(name);
                    if (key?.GetValue("Type") is not int type || (type & 0x3) == 0)
                    {
                        continue; // only kernel and file-system drivers
                    }

                    var image = key.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    var file = string.IsNullOrWhiteSpace(image) ? name + ".sys" : CoreFileName(image);
                    map.TryAdd(file, name);
                }
                catch (Exception)
                {
                }
            }
        }
        catch (Exception)
        {
        }

        return map;
    }

    private static string CoreFileName(string imagePath)
    {
        var p = imagePath.Trim().Trim('"');
        return Core.Investigation.PeImage.FileName(p);
    }

    private static Dictionary<string, List<string>> ReadDevices()
    {
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var set = Native.SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, 0x2 /* PRESENT */ | 0x4 /* ALLCLASSES */);
        if (set == new IntPtr(-1))
        {
            return map;
        }

        try
        {
            var data = new Native.SpDevinfoData { Size = System.Runtime.InteropServices.Marshal.SizeOf<Native.SpDevinfoData>() };
            for (var i = 0; Native.SetupDiEnumDeviceInfo(set, i, ref data); i++)
            {
                var service = ReadProperty(set, ref data, 4 /* SPDRP_SERVICE */);
                if (string.IsNullOrWhiteSpace(service))
                {
                    continue;
                }

                var name = ReadProperty(set, ref data, 0xC /* SPDRP_FRIENDLYNAME */) ?? ReadProperty(set, ref data, 0 /* SPDRP_DEVICEDESC */);
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                if (!map.TryGetValue(service, out var list))
                {
                    map[service] = list = [];
                }

                if (!list.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(name);
                }
            }
        }
        finally
        {
            Native.SetupDiDestroyDeviceInfoList(set);
        }

        return map;
    }

    private static string? ReadProperty(IntPtr set, ref Native.SpDevinfoData data, int property)
    {
        Native.SetupDiGetDeviceRegistryPropertyW(set, ref data, property, out _, null, 0, out var required);
        if (required <= 0)
        {
            return null;
        }

        var buffer = new byte[required];
        if (!Native.SetupDiGetDeviceRegistryPropertyW(set, ref data, property, out _, buffer, buffer.Length, out _))
        {
            return null;
        }

        return Encoding.Unicode.GetString(buffer).TrimEnd('\0').Split('\0')[0].Trim();
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>Names the driver behind each busy thread of the System process.</summary>
internal sealed class KernelThreadResolver(KernelModules modules, IDriverDescriber describer) : IKernelThreadResolver
{
    public bool IsAvailable => WindowsSystem.IsAdministrator();

    public string? Problem => IsAvailable ? modules.Problem : "Naming the driver behind each System thread needs administrator rights.";

    public IReadOnlyList<KernelThreadUsage> Resolve(IReadOnlyList<ThreadUsage> threads)
    {
        var map = modules.Current();
        return threads.Select(t =>
        {
            var module = t.StartAddress == 0 ? null : map.Find(t.StartAddress);
            return new KernelThreadUsage(
                t.ThreadId,
                t.Percent,
                module?.Name,
                module is null ? null : describer.Describe(module),
                module is null ? null : Core.Knowledge.KnownCulprits.ForDriver(module.Name));
        }).ToList();
    }
}
