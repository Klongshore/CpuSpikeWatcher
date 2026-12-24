namespace CpuSpikeWatcher.Core.Thermal;

/// <summary>Boils every sensor reading down to CPU, GPU, hottest and fans.</summary>
public static class ThermalSummarizer
{
    /// <summary>Readings outside these ranges are glitches (e.g. 65535 RPM or -128 °C) and are ignored.</summary>
    public const double MaxPlausibleC = 150;
    public const double MinPlausibleC = -20;
    public const double MaxPlausibleRpm = 20_000;

    private static readonly string[] CpuMainNames = ["CPU Package", "Core (Tctl/Tdie)", "Core (Tdie)", "Core (Tctl)", "Package"];

    public static ThermalSummary Summarize(DateTimeOffset timestamp, IReadOnlyList<SensorReading> readings)
    {
        var temps = readings.Where(r => r.Kind == SensorKind.Temperature && IsUsableTemperature(r)).ToList();
        var fans = readings
            .Where(r => r.Kind == SensorKind.Fan && double.IsFinite(r.Value) && r.Value >= 0 && r.Value <= MaxPlausibleRpm)
            .Select(r => new FanSpeed(FanLabel(r), Math.Round(r.Value)))
            .ToList();

        var hottest = temps.OrderByDescending(t => t.Value).FirstOrDefault();
        return new ThermalSummary
        {
            Timestamp = timestamp,
            CpuC = CpuTemperature(temps),
            GpuC = MaxOf(temps, SensorGroup.Gpu),
            ZoneC = MaxOf(temps, SensorGroup.ThermalZone),
            HottestC = hottest?.Value,
            HottestName = hottest is null ? null : Label(hottest),
            Fans = fans,
        };
    }

    /// <summary>Min, max and average of each figure over the summaries from <paramref name="from"/> up to <paramref name="to"/>.</summary>
    public static ThermalWindow? Window(IEnumerable<ThermalSummary> summaries, DateTimeOffset from, DateTimeOffset to)
    {
        var list = summaries.Where(s => s.Timestamp >= from && s.Timestamp <= to).ToList();
        if (list.Count == 0)
        {
            return null;
        }

        var cpu = list.Where(s => s.CpuC is not null).Select(s => s.CpuC!.Value).ToList();
        var fan = list.Where(s => s.FanMaxRpm is not null).Select(s => s.FanMaxRpm!.Value).ToList();
        return new ThermalWindow
        {
            Samples = list.Count,
            CpuAvgC = cpu.Count > 0 ? cpu.Average() : null,
            CpuMaxC = cpu.Count > 0 ? cpu.Max() : null,
            GpuMaxC = Max(list.Select(s => s.GpuC)),
            ZoneMaxC = Max(list.Select(s => s.ZoneC)),
            FanAvgRpm = fan.Count > 0 ? fan.Average() : null,
            FanMaxRpm = fan.Count > 0 ? fan.Max() : null,
        };
    }

    private static bool IsUsableTemperature(SensorReading r) =>
        double.IsFinite(r.Value)
        && r.Value >= MinPlausibleC
        && r.Value <= MaxPlausibleC
        // "Distance to TjMax" is how far below the limit a core is, not a temperature.
        && !r.Name.Contains("Distance", StringComparison.OrdinalIgnoreCase)
        && !r.Name.Contains("TjMax", StringComparison.OrdinalIgnoreCase)
        && !r.Name.Contains("Limit", StringComparison.OrdinalIgnoreCase)
        && !r.Name.Contains("Warning", StringComparison.OrdinalIgnoreCase)
        && !r.Name.Contains("Critical", StringComparison.OrdinalIgnoreCase);

    private static double? CpuTemperature(List<SensorReading> temps)
    {
        var cpu = temps.Where(t => t.Group == SensorGroup.Cpu).ToList();
        foreach (var name in CpuMainNames)
        {
            var main = cpu.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
            if (main is not null)
            {
                return main.Value;
            }
        }

        return cpu.Count > 0 ? cpu.Max(t => t.Value) : null;
    }

    private static double? MaxOf(List<SensorReading> temps, SensorGroup group)
    {
        var values = temps.Where(t => t.Group == group).Select(t => t.Value).ToList();
        return values.Count > 0 ? values.Max() : null;
    }

    private static double? Max(IEnumerable<double?> values)
    {
        var list = values.Where(v => v is not null).Select(v => v!.Value).ToList();
        return list.Count > 0 ? list.Max() : null;
    }

    private static string Label(SensorReading r) =>
        r.Name.Contains(r.Hardware, StringComparison.OrdinalIgnoreCase) || r.Hardware.Length == 0 ? r.Name : $"{r.Hardware} {r.Name}";

    private static string FanLabel(SensorReading r) => r.Name.Contains("fan", StringComparison.OrdinalIgnoreCase) ? r.Name : r.Name + " fan";
}
