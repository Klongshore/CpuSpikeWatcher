using CpuSpikeWatcher.Core.Detection;

namespace CpuSpikeWatcher.Core.Settings;

public sealed record WatcherSettings
{
    /// <summary>A process counts as busy above this share of the whole PC's CPU (all cores = 100%, like Task Manager).</summary>
    public double ThresholdPercent { get; init; } = 25;

    /// <summary>It has to stay busy for more than this many seconds to be logged.</summary>
    public double MinimumSeconds { get; init; } = 5;

    /// <summary>A dip below the threshold this short doesn't end or reset a spike.</summary>
    public double GraceSeconds { get; init; } = 1;

    public int SampleIntervalMilliseconds { get; init; } = 1000;

    /// <summary>How often a row goes into the performance log.</summary>
    public int PerformanceLogSeconds { get; init; } = 10;

    public int KeepLogsDays { get; init; } = 30;

    /// <summary>Trace drivers' interrupt time when "System interrupts" gets busy (needs administrator).</summary>
    public bool TraceInterrupts { get; init; } = true;

    public int InterruptTraceSeconds { get; init; } = 10;

    public bool Notify { get; init; } = true;

    /// <summary>Read temperature and fan sensors and log them with the CPU.</summary>
    public bool ThermalEnabled { get; init; } = true;

    public int ThermalSampleSeconds { get; init; } = 2;

    /// <summary>Log the PC running at or above this (CPU or GPU, else the Windows thermal zone) with no CPU spike.</summary>
    public double HighTemperatureC { get; init; } = 85;

    public double HighTemperatureSeconds { get; init; } = 10;

    /// <summary>Log the fans speeding up by at least this much over their resting speed in the last minute.</summary>
    public double FanRiseRpm { get; init; } = 1000;

    public double FanRiseSeconds { get; init; } = 5;

    /// <summary>Log the temperature climbing at least this much above its lowest in the last minute.</summary>
    public double TemperatureRiseC { get; init; } = 15;

    /// <summary>Show a notification for fan and heat events (at most one every 10 minutes).</summary>
    public bool NotifyThermal { get; init; } = true;
    public bool StartWithWindows { get; init; }
    public bool StartMinimized { get; init; } = true;

    /// <summary>Process names (without .exe) never logged as spikes, e.g. a game you expect to be busy.</summary>
    public IReadOnlyList<string> IgnoredProcesses { get; init; } = [];

    public SpikeRules ToRules() => new(
        ThresholdPercent,
        TimeSpan.FromSeconds(MinimumSeconds),
        TimeSpan.FromSeconds(GraceSeconds));

    public Thermal.ThermalRules ToThermalRules() => new(
        HighTemperatureC,
        TimeSpan.FromSeconds(HighTemperatureSeconds),
        FanRiseRpm,
        TimeSpan.FromSeconds(FanRiseSeconds),
        TemperatureRiseC);

    /// <summary>Puts every value back into a sensible range (settings files can be edited by hand).</summary>
    public WatcherSettings Normalize() => this with
    {
        ThresholdPercent = Math.Clamp(Finite(ThresholdPercent, 25), 1, 100),
        MinimumSeconds = Math.Clamp(Finite(MinimumSeconds, 5), 1, 3600),
        GraceSeconds = Math.Clamp(Finite(GraceSeconds, 1), 0, 60),
        SampleIntervalMilliseconds = Math.Clamp(SampleIntervalMilliseconds, 250, 10_000),
        PerformanceLogSeconds = Math.Clamp(PerformanceLogSeconds, 1, 3600),
        KeepLogsDays = Math.Clamp(KeepLogsDays, 1, 3650),
        InterruptTraceSeconds = Math.Clamp(InterruptTraceSeconds, 3, 60),
        ThermalSampleSeconds = Math.Clamp(ThermalSampleSeconds, 1, 60),
        HighTemperatureC = Math.Clamp(Finite(HighTemperatureC, 85), 40, 120),
        HighTemperatureSeconds = Math.Clamp(Finite(HighTemperatureSeconds, 10), 1, 3600),
        FanRiseRpm = Math.Clamp(Finite(FanRiseRpm, 1000), 100, 10_000),
        FanRiseSeconds = Math.Clamp(Finite(FanRiseSeconds, 5), 1, 3600),
        TemperatureRiseC = Math.Clamp(Finite(TemperatureRiseC, 15), 3, 60),
        IgnoredProcesses = (IgnoredProcesses ?? [])
            .Select(StripExe)
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList(),
    };

    public bool IsIgnored(string processName) =>
        IgnoredProcesses.Contains(StripExe(processName), StringComparer.OrdinalIgnoreCase);

    private static string StripExe(string? name)
    {
        var n = (name ?? "").Trim();
        return n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n;
    }

    private static double Finite(double value, double fallback) => double.IsFinite(value) ? value : fallback;
}
