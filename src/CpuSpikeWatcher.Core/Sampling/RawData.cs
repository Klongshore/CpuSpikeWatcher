namespace CpuSpikeWatcher.Core.Sampling;

/// <summary>Identifies one run of a process: Windows reuses process IDs, so the start time is part of the key.</summary>
public readonly record struct ProcessKey(int ProcessId, long CreateTime);

/// <summary>One thread as Windows reports it. CPU times are in 100-nanosecond units.</summary>
public sealed record RawThread(int ThreadId, long KernelTime, long UserTime, ulong StartAddress, int State, int WaitReason);

/// <summary>One process as Windows reports it. CPU times are in 100-nanosecond units; CreateTime is a FILETIME.</summary>
public sealed record RawProcess(
    int ProcessId,
    int ParentProcessId,
    string Name,
    long CreateTime,
    long KernelTime,
    long UserTime,
    int SessionId,
    IReadOnlyList<RawThread> Threads)
{
    public ProcessKey Key => new(ProcessId, CreateTime);
}

/// <summary>
/// CPU time summed over all logical processors, in 100-nanosecond units. As in Windows, Kernel includes Idle,
/// and Dpc and Interrupt are parts of Kernel.
/// </summary>
public sealed record RawCpuTimes(long Idle, long Kernel, long User, long Dpc, long Interrupt, int ProcessorCount);

/// <summary>Everything one sample reads. MonotonicTicks counts 100-nanosecond units on a clock that never jumps.</summary>
public sealed record RawSnapshot(DateTimeOffset Timestamp, long MonotonicTicks, RawCpuTimes Cpu, IReadOnlyList<RawProcess> Processes)
{
    public RawProcess? Find(ProcessKey key) => Processes.FirstOrDefault(p => p.Key == key);
}

public interface ISnapshotSource
{
    RawSnapshot Take();
}
