using CpuSpikeWatcher.Core.Sampling;

namespace CpuSpikeWatcher.Core.Tests.Engine;

/// <summary>
/// Writes a sequence of raw snapshots as Windows would report them: cumulative CPU times in 100 ns units on four
/// processors, a monotonic clock in the same units, and one thread per process doing all its work.
/// </summary>
internal sealed class SnapshotScript
{
    public const int Processors = 4;

    private readonly List<(int Pid, int Parent, string Name, long Create)> _processes = [];
    private readonly Dictionary<int, long> _used = [];
    private readonly List<RawSnapshot> _snapshots = [];
    private long _idle;
    private long _kernel;
    private long _user;
    private long _dpc;
    private long _monotonic = 50_000_000_000;
    private DateTimeOffset _time = TestTime.Start;

    public IReadOnlyList<RawSnapshot> Snapshots => _snapshots;

    public static int ThreadIdOf(int pid) => (pid * 10) + 1;

    public static ulong StartAddressOf(int pid) => 0xFFFF_F800_0100_0000UL + (ulong)pid;

    public SnapshotScript WithProcess(int pid, string name, int parent = 700, long createTime = 1_000)
    {
        _processes.Add((pid, parent, name, createTime));
        _used[pid] = 0;
        return this;
    }

    /// <summary>The first reading, which the watcher only keeps for comparison.</summary>
    public SnapshotScript Baseline()
    {
        _snapshots.Add(Capture());
        return this;
    }

    /// <summary><paramref name="count"/> one-second samples in which each listed process uses the given share of the PC.</summary>
    public SnapshotScript Busy(int count, params (int Pid, double Percent)[] busy) => Repeat(count, 0, busy);

    /// <summary><paramref name="count"/> one-second samples with "System interrupts" at the given share.</summary>
    public SnapshotScript Interrupts(int count, double percent) => Repeat(count, percent);

    public SnapshotScript Quiet(int count) => Repeat(count, 0);

    /// <summary>One sample covering <paramref name="length"/> of time.</summary>
    public SnapshotScript Step(TimeSpan length, double interruptsPercent = 0, params (int Pid, double Percent)[] busy)
    {
        var capacity = length.Ticks * Processors;
        long busySum = 0;
        foreach (var (pid, percent) in busy)
        {
            var used = (long)(capacity * percent / 100);
            _used[pid] += used;
            busySum += used;
        }

        var interrupts = (long)(capacity * interruptsPercent / 100);
        _user += busySum;
        _kernel += capacity - busySum;
        _idle += capacity - busySum - interrupts;
        _dpc += interrupts;
        _monotonic += length.Ticks;
        _time += length;
        _snapshots.Add(Capture());
        return this;
    }

    private SnapshotScript Repeat(int count, double interruptsPercent, params (int Pid, double Percent)[] busy)
    {
        for (var i = 0; i < count; i++)
        {
            Step(TimeSpan.FromSeconds(1), interruptsPercent, busy);
        }

        return this;
    }

    private RawSnapshot Capture() => new(
        _time,
        _monotonic,
        new RawCpuTimes(_idle, _kernel, _user, _dpc, 0, Processors),
        _processes.Select(p => new RawProcess(
            p.Pid,
            p.Parent,
            p.Name,
            p.Create,
            0,
            _used[p.Pid],
            1,
            [new RawThread(ThreadIdOf(p.Pid), 0, _used[p.Pid], StartAddressOf(p.Pid), 5, 0)])).ToList());
}
