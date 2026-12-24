using CpuSpikeWatcher.Core.Investigation;

namespace CpuSpikeWatcher.Core.Thermal;

public enum SensorKind
{
    Temperature,
    Fan,
}

/// <summary>Which part of the PC a sensor belongs to.</summary>
public enum SensorGroup
{
    Cpu,
    Gpu,
    Board,
    Storage,
    Battery,

    /// <summary>A Windows (ACPI) thermal zone: a firmware-reported temperature, usually near the CPU.</summary>
    ThermalZone,
    Other,
}

/// <summary>One reading from one sensor. Temperatures in °C, fans in RPM.</summary>
public sealed record SensorReading(string Id, string Name, SensorGroup Group, string Hardware, SensorKind Kind, double Value);

public sealed record FanSpeed(string Name, double Rpm);

/// <summary>Reads the PC's temperature and fan sensors.</summary>
public interface IThermalSource : IDisposable
{
    /// <summary>Where readings come from, e.g. "LibreHardwareMonitor and Windows thermal zones".</summary>
    string Description { get; }

    /// <summary>What can't be read and why (e.g. no fan sensors), once known. Null when everything wanted is there.</summary>
    string? Problem { get; }

    IReadOnlyList<SensorReading> Read();
}

/// <summary>The few numbers that matter, worked out from all the sensors at one moment.</summary>
public sealed record ThermalSummary
{
    public DateTimeOffset Timestamp { get; init; }

    /// <summary>The CPU's temperature (package, or the hottest core).</summary>
    public double? CpuC { get; init; }

    public double? GpuC { get; init; }

    /// <summary>The hottest Windows thermal zone (used when the CPU's own sensor can't be read).</summary>
    public double? ZoneC { get; init; }

    public double? HottestC { get; init; }
    public string? HottestName { get; init; }
    public IReadOnlyList<FanSpeed> Fans { get; init; } = [];

    public double? FanMaxRpm => Fans.Count > 0 ? Fans.Max(f => f.Rpm) : null;

    /// <summary>The temperature to watch for "running hot": the hotter of CPU and GPU, else the thermal zone.</summary>
    public double? WatchC => CpuC is null && GpuC is null ? ZoneC : Math.Max(CpuC ?? double.MinValue, GpuC ?? double.MinValue);
}

/// <summary>Temperatures and fans over a stretch of time (before, during or after a spike).</summary>
public sealed record ThermalWindow
{
    public int Samples { get; init; }
    public double? CpuAvgC { get; init; }
    public double? CpuMaxC { get; init; }
    public double? GpuMaxC { get; init; }
    public double? ZoneMaxC { get; init; }
    public double? FanAvgRpm { get; init; }
    public double? FanMaxRpm { get; init; }
}

/// <summary>Heat and fans around one CPU spike.</summary>
public sealed record SpikeThermal
{
    /// <summary>The 30 seconds before the spike started.</summary>
    public ThermalWindow? Before { get; init; }

    public ThermalSummary? AtDetection { get; init; }

    /// <summary>From the spike's start to its end.</summary>
    public ThermalWindow? During { get; init; }

    /// <summary>The 30 seconds after it ended.</summary>
    public ThermalWindow? After { get; init; }
}

public enum ThermalEventKind
{
    HighTemperature,
    FanRampUp,

    /// <summary>The temperature climbed quickly (what usually makes fans speed up, and the sign to watch when fan speed can't be read).</summary>
    TemperatureRise,
}

/// <summary>The fans sped up, or the PC ran hot, while no program was over the CPU spike threshold.</summary>
public sealed record ThermalEvent
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public ThermalEventKind Kind { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset DetectedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public TimeSpan Duration { get; init; }
    public bool Ongoing { get; init; } = true;

    /// <summary>Hottest watched temperature while it lasted.</summary>
    public double? PeakC { get; init; }

    public double? PeakFanRpm { get; init; }

    /// <summary>The fans' speed in the minute before they ramped up.</summary>
    public double? BaselineFanRpm { get; init; }

    /// <summary>The lowest watched temperature in the minute before it climbed.</summary>
    public double? BaselineC { get; init; }

    public ThermalSummary? AtDetection { get; init; }

    /// <summary>The minute before it started.</summary>
    public ThermalWindow? Before { get; init; }

    public double TotalPercent { get; init; }
    public double InterruptPercent { get; init; }

    /// <summary>The busiest programs when it was noticed, averaged over its first seconds.</summary>
    public IReadOnlyList<ProcessShare> TopProcesses { get; init; } = [];

    public TimeSpan? UserIdleFor { get; init; }
    public bool? OnBattery { get; init; }

    /// <summary>One line saying what happened and what was busiest.</summary>
    public string Summary { get; init; } = "";
}
