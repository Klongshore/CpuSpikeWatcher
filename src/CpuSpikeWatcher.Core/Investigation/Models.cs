using CpuSpikeWatcher.Core.Sampling;

namespace CpuSpikeWatcher.Core.Investigation;

public enum SpikeKind
{
    /// <summary>An ordinary program or service.</summary>
    Process,

    /// <summary>"System interrupts": drivers' interrupt (ISR) and deferred (DPC) code.</summary>
    Interrupts,

    /// <summary>The "System" process (PID 4): Windows' own kernel threads and drivers' worker threads.</summary>
    SystemProcess,
}

public sealed record ServiceInfo(string Name, string DisplayName);

public sealed record ThreadInfo(int ThreadId, double Percent, string? StartModule, string? StartSymbol, string? Description);

/// <summary>What could be found out about an ordinary process. Anything Windows wouldn't say stays null.</summary>
public sealed record ProcessDetails
{
    public string? Path { get; init; }
    public string? CommandLine { get; init; }
    public string? UserName { get; init; }
    public string? Description { get; init; }
    public string? Company { get; init; }
    public string? Product { get; init; }
    public string? Version { get; init; }
    public string? Signer { get; init; }
    public string? Signature { get; init; }
    public int? ParentProcessId { get; init; }
    public string? ParentName { get; init; }
    public string? ParentPath { get; init; }
    public string? PackageName { get; init; }
    public string? WindowTitle { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public IReadOnlyList<ServiceInfo> Services { get; init; } = [];
    public IReadOnlyList<ThreadInfo> HotThreads { get; init; } = [];
    public IReadOnlyList<string> Problems { get; init; } = [];
}

/// <summary>A driver file and the hardware that uses it.</summary>
public sealed record DriverDetails
{
    public required string FileName { get; init; }
    public string? Path { get; init; }
    public string? Description { get; init; }
    public string? Company { get; init; }
    public string? Version { get; init; }
    public string? ServiceName { get; init; }
    public IReadOnlyList<string> Devices { get; init; } = [];
}

/// <summary>One driver's share of interrupt and DPC time while tracing.</summary>
public sealed record DriverUsage
{
    public required string Module { get; init; }

    /// <summary>Share of the whole PC's CPU (all cores = 100%), like Task Manager.</summary>
    public double Percent { get; init; }
    public double DpcPercent { get; init; }
    public double IsrPercent { get; init; }
    public long DpcCount { get; init; }
    public long IsrCount { get; init; }
    public double LongestMicroseconds { get; init; }
    public DriverDetails? Details { get; init; }
    public string? Note { get; init; }
}

public sealed record InterruptBreakdown
{
    public TimeSpan Traced { get; init; }

    /// <summary>All interrupt and DPC time seen while tracing, as a share of the whole PC's CPU.</summary>
    public double TracedPercent { get; init; }
    public IReadOnlyList<DriverUsage> Drivers { get; init; } = [];
    public long EventsLost { get; init; }
    public string? Problem { get; init; }

    public static InterruptBreakdown Failed(string problem) => new() { Problem = problem };
}

public sealed record KernelThreadUsage(int ThreadId, double Percent, string? Module, DriverDetails? Details, string? Note);

public sealed record ProcessShare(string Name, int ProcessId, double Percent);

/// <summary>What else was going on, which often explains "why now".</summary>
public sealed record SpikeContext
{
    public TimeSpan? UserIdleFor { get; init; }
    public bool? OnBattery { get; init; }
    public double TotalPercent { get; init; }
    public double InterruptPercent { get; init; }
    public IReadOnlyList<ProcessShare> OtherBusy { get; init; } = [];
}

/// <summary>One logged spike and everything found out about it.</summary>
public sealed record SpikeRecord
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string ProcessName { get; init; }
    public int ProcessId { get; init; }
    public SpikeKind Kind { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset DetectedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public TimeSpan Duration { get; init; }
    public double PeakPercent { get; init; }
    public double AveragePercent { get; init; }

    /// <summary>True while the spike is still going on (or the watcher stopped before it ended).</summary>
    public bool Ongoing { get; init; } = true;

    /// <summary>One line naming what it was.</summary>
    public string Summary { get; init; } = "";

    /// <summary>Plain-English note about a well-known process or driver, if there is one.</summary>
    public string? Explanation { get; init; }

    public ProcessDetails? Process { get; init; }
    public InterruptBreakdown? Interrupts { get; init; }
    public IReadOnlyList<KernelThreadUsage> KernelThreads { get; init; } = [];
    public string? KernelThreadsProblem { get; init; }
    public SpikeContext? Context { get; init; }

    /// <summary>Temperatures and fan speeds before, during and after the spike, when they can be read.</summary>
    public Thermal.SpikeThermal? Thermal { get; init; }

    public static SpikeKind KindOf(ProcessKey key) => key.ProcessId switch
    {
        SpecialProcesses.InterruptsProcessId => SpikeKind.Interrupts,
        SpecialProcesses.SystemProcessId => SpikeKind.SystemProcess,
        _ => SpikeKind.Process,
    };
}
