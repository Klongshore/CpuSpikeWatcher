namespace CpuSpikeWatcher.Core.Sampling;

/// <summary>Names and IDs for rows that aren't ordinary processes.</summary>
public static class SpecialProcesses
{
    public const int IdleProcessId = 0;
    public const int SystemProcessId = 4;

    /// <summary>"System interrupts" isn't a process; it's time the CPU spends running drivers' interrupt and DPC code.</summary>
    public const int InterruptsProcessId = -1;
    public const string InterruptsName = "System interrupts";
    public static readonly ProcessKey Interrupts = new(InterruptsProcessId, 0);
}

/// <summary>One process's share of the whole PC's CPU over a sample, as Task Manager shows it (all cores = 100%).</summary>
public sealed record ProcessUsage(ProcessKey Key, string Name, double Percent, double KernelPercent)
{
    public int ProcessId => Key.ProcessId;
    public bool IsInterrupts => Key == SpecialProcesses.Interrupts;
}

public sealed record ThreadUsage(int ThreadId, double Percent, ulong StartAddress);

/// <summary>One sample's worth of CPU use. Processes are sorted busiest first and include "System interrupts".</summary>
public sealed record UsageSample(
    DateTimeOffset Timestamp,
    TimeSpan Interval,
    long CapacityTicks,
    double TotalPercent,
    double InterruptPercent,
    double DpcPercent,
    IReadOnlyList<ProcessUsage> Processes)
{
    public static UsageSample Empty(DateTimeOffset timestamp, TimeSpan interval) =>
        new(timestamp, interval, 0, 0, 0, 0, []);
}

public static class CpuUsageCalculator
{
    public static UsageSample Compute(RawSnapshot previous, RawSnapshot current)
    {
        var interval = TimeSpan.FromTicks(Math.Max(0, current.MonotonicTicks - previous.MonotonicTicks));
        var now = current.Cpu;
        var before = previous.Cpu;

        // Kernel time includes idle time, so kernel + user is every processor's whole time over the interval.
        var capacity = (now.Kernel - before.Kernel) + (now.User - before.User);
        if (capacity <= 0)
        {
            capacity = interval.Ticks * Math.Max(1, now.ProcessorCount);
        }

        if (capacity <= 0)
        {
            return UsageSample.Empty(current.Timestamp, interval);
        }

        var total = Clamp(100.0 - ((now.Idle - before.Idle) * 100.0 / capacity));
        var dpc = Clamp((now.Dpc - before.Dpc) * 100.0 / capacity);
        var interrupt = Clamp((now.Interrupt - before.Interrupt) * 100.0 / capacity);

        var earlier = new Dictionary<ProcessKey, RawProcess>();
        foreach (var p in previous.Processes)
        {
            earlier.TryAdd(p.Key, p);
        }

        var rows = new List<ProcessUsage>(current.Processes.Count + 1);
        foreach (var p in current.Processes)
        {
            if (p.ProcessId == SpecialProcesses.IdleProcessId)
            {
                continue;
            }

            // A process that wasn't there last time started during the interval, so all its time is new.
            earlier.TryGetValue(p.Key, out var old);
            var kernel = Math.Max(0, p.KernelTime - (old?.KernelTime ?? 0));
            var user = Math.Max(0, p.UserTime - (old?.UserTime ?? 0));
            rows.Add(new ProcessUsage(p.Key, p.Name, Clamp((kernel + user) * 100.0 / capacity), Clamp(kernel * 100.0 / capacity)));
        }

        rows.Add(new ProcessUsage(SpecialProcesses.Interrupts, SpecialProcesses.InterruptsName, Clamp(dpc + interrupt), Clamp(dpc + interrupt)));
        rows.Sort((a, b) => b.Percent.CompareTo(a.Percent));
        return new UsageSample(current.Timestamp, interval, capacity, total, interrupt + dpc, dpc, rows);
    }

    /// <summary>Each thread's share of the whole PC's CPU between two readings of the same process, busiest first.</summary>
    public static IReadOnlyList<ThreadUsage> ComputeThreads(RawProcess? previous, RawProcess current, long capacityTicks)
    {
        if (capacityTicks <= 0)
        {
            return [];
        }

        var earlier = new Dictionary<int, RawThread>();
        foreach (var t in previous?.Threads ?? [])
        {
            earlier.TryAdd(t.ThreadId, t);
        }

        var list = new List<ThreadUsage>(current.Threads.Count);
        foreach (var t in current.Threads)
        {
            earlier.TryGetValue(t.ThreadId, out var old);
            var used = Math.Max(0, t.KernelTime - (old?.KernelTime ?? 0)) + Math.Max(0, t.UserTime - (old?.UserTime ?? 0));
            list.Add(new ThreadUsage(t.ThreadId, Clamp(used * 100.0 / capacityTicks), t.StartAddress));
        }

        list.Sort((a, b) => b.Percent.CompareTo(a.Percent));
        return list;
    }

    private static double Clamp(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 100) : 0;
}
