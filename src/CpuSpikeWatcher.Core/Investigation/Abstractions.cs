using CpuSpikeWatcher.Core.Sampling;

namespace CpuSpikeWatcher.Core.Investigation;

/// <summary>Looks up an ordinary process: its file, command line, owner, signature, services and hot threads.</summary>
public interface IProcessInspector
{
    ProcessDetails Inspect(RawProcess process, RawProcess? parent, IReadOnlyList<ThreadUsage> hotThreads);
}

/// <summary>Traces drivers' interrupt and DPC time for a while (Windows kernel events; needs administrator).</summary>
public interface IInterruptTracer : IDisposable
{
    bool IsAvailable { get; }
    string? Problem { get; }
    Task<InterruptBreakdown> TraceAsync(TimeSpan duration, CancellationToken cancellationToken);
}

/// <summary>Names the driver behind each busy thread of the System process (needs administrator).</summary>
public interface IKernelThreadResolver
{
    bool IsAvailable { get; }
    string? Problem { get; }
    IReadOnlyList<KernelThreadUsage> Resolve(IReadOnlyList<ThreadUsage> threads);
}

public interface ISystemContext
{
    TimeSpan? UserIdleFor();
    bool? OnBattery();
}

/// <summary>Turns a driver file into its description, maker, service and devices.</summary>
public interface IDriverDescriber
{
    DriverDetails? Describe(KernelModule module);
}
