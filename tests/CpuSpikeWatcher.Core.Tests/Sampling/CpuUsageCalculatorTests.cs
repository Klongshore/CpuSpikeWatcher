using CpuSpikeWatcher.Core.Sampling;

namespace CpuSpikeWatcher.Core.Tests.Sampling;

[TestClass]
public sealed class CpuUsageCalculatorTests
{
    // Capacity over the interval is kernel delta (600, idle included) + user delta (400) = 1000 ticks.
    private static readonly RawSnapshot Before = Raw.Snapshot(0, Raw.Cpu(idle: 1_000, kernel: 5_000, user: 2_000, dpc: 10, interrupt: 20, processors: 2),
        Raw.Process(0, "Idle", kernel: 1_000),
        Raw.Process(1234, "chrome.exe", kernel: 100, user: 200),
        Raw.Process(700, "explorer.exe", kernel: 50, user: 50, createTime: 500));

    private static readonly RawSnapshot After = Raw.Snapshot(1, Raw.Cpu(idle: 1_300, kernel: 5_600, user: 2_400, dpc: 40, interrupt: 70, processors: 2),
        Raw.Process(0, "Idle", kernel: 1_300),
        Raw.Process(1234, "chrome.exe", kernel: 200, user: 400),
        Raw.Process(700, "explorer.exe", kernel: 60, user: 90, createTime: 500));

    private static ProcessUsage Row(UsageSample sample, int pid) => sample.Processes.Single(p => p.ProcessId == pid);

    [TestMethod]
    public void ProcessUsingThreeHundredOfThousandTicks_Computed_IsThirtyPercent()
    {
        var sample = CpuUsageCalculator.Compute(Before, After);

        Assert.AreEqual(30, Row(sample, 1234).Percent, 1e-9);
    }

    [TestMethod]
    public void ProcessKernelDelta_Computed_GivesKernelPercent()
    {
        var sample = CpuUsageCalculator.Compute(Before, After);

        Assert.AreEqual(10, Row(sample, 1234).KernelPercent, 1e-9);
    }

    [TestMethod]
    public void CpuTimesWithIdleInsideKernel_Computed_CapacityIsKernelPlusUserDelta()
    {
        var sample = CpuUsageCalculator.Compute(Before, After);

        Assert.AreEqual(1_000, sample.CapacityTicks);
    }

    [TestMethod]
    public void IdleShareOfThirtyPercent_Computed_TotalIsSeventyPercent()
    {
        var sample = CpuUsageCalculator.Compute(Before, After);

        Assert.AreEqual(70, sample.TotalPercent, 1e-9);
    }

    [TestMethod]
    public void IdleProcess_Computed_IsLeftOut()
    {
        var sample = CpuUsageCalculator.Compute(Before, After);

        Assert.IsFalse(sample.Processes.Any(p => p.ProcessId == 0));
    }

    [TestMethod]
    public void DpcAndInterruptDeltas_Computed_AddSystemInterruptsRow()
    {
        var sample = CpuUsageCalculator.Compute(Before, After);

        var row = sample.Processes.Single(p => p.IsInterrupts);
        Assert.AreEqual((SpecialProcesses.InterruptsName, 8.0, 8.0), (row.Name, Math.Round(row.Percent, 9), Math.Round(row.KernelPercent, 9)));
    }

    [TestMethod]
    public void DpcAndInterruptDeltas_Computed_ReportsSampleInterruptAndDpcShares()
    {
        var sample = CpuUsageCalculator.Compute(Before, After);

        Assert.AreEqual((8.0, 3.0), (Math.Round(sample.InterruptPercent, 9), Math.Round(sample.DpcPercent, 9)));
    }

    [TestMethod]
    public void SeveralProcesses_Computed_SortedBusiestFirst()
    {
        var sample = CpuUsageCalculator.Compute(Before, After);

        CollectionAssert.AreEqual(new[] { "chrome.exe", "System interrupts", "explorer.exe" }, sample.Processes.Select(p => p.Name).ToArray());
    }

    [TestMethod]
    public void MonotonicClockAdvancedOneSecond_Computed_IntervalIsOneSecond()
    {
        var sample = CpuUsageCalculator.Compute(Before, After);

        Assert.AreEqual(TimeSpan.FromSeconds(1), sample.Interval);
    }

    [TestMethod]
    public void ProcessNotInPreviousSnapshot_Computed_CountsAllItsTime()
    {
        var after = After with { Processes = [.. After.Processes, Raw.Process(999, "new.exe", kernel: 50, user: 100, createTime: 9_000)] };

        var sample = CpuUsageCalculator.Compute(Before, after);

        Assert.AreEqual(15, Row(sample, 999).Percent, 1e-9);
    }

    [TestMethod]
    public void SamePidWithNewCreateTime_Computed_CountsAsNewProcess()
    {
        var reused = Raw.Process(1234, "other.exe", kernel: 20, user: 30, createTime: 7_777);
        var after = After with { Processes = [Raw.Process(0, "Idle"), reused] };

        var sample = CpuUsageCalculator.Compute(Before, after);

        Assert.AreEqual(5, Row(sample, 1234).Percent, 1e-9);
    }

    [TestMethod]
    public void ProcessUsingMoreThanCapacity_Computed_ClampedToHundred()
    {
        var after = After with { Processes = [Raw.Process(1234, "chrome.exe", kernel: 100, user: 50_000)] };

        var sample = CpuUsageCalculator.Compute(Before, after);

        Assert.AreEqual(100, Row(sample, 1234).Percent);
    }

    [TestMethod]
    public void ProcessTimesGoingBackwards_Computed_ClampedToZero()
    {
        var after = After with { Processes = [Raw.Process(1234, "chrome.exe", kernel: 10, user: 10)] };

        var sample = CpuUsageCalculator.Compute(Before, after);

        Assert.AreEqual(0, Row(sample, 1234).Percent);
    }

    [TestMethod]
    public void IdleDeltaBiggerThanCapacity_Computed_TotalClampedToZero()
    {
        var after = After with { Cpu = After.Cpu with { Idle = 900_000 } };

        var sample = CpuUsageCalculator.Compute(Before, after);

        Assert.AreEqual(0, sample.TotalPercent);
    }

    [TestMethod]
    public void NoCpuTimeDeltaOverTwoProcessors_Computed_FallsBackToIntervalTimesProcessors()
    {
        var before = Raw.Snapshot(0, Raw.Cpu(processors: 2), Raw.Process(1234, "chrome.exe"));
        var after = Raw.Snapshot(1, Raw.Cpu(processors: 2), Raw.Process(1234, "chrome.exe", user: TimeSpan.TicksPerSecond));

        var sample = CpuUsageCalculator.Compute(before, after);

        Assert.AreEqual((2 * TimeSpan.TicksPerSecond, 50.0), (sample.CapacityTicks, Row(sample, 1234).Percent));
    }

    [TestMethod]
    public void NoTimePassedAndNoCpuTime_Computed_ReturnsEmptySample()
    {
        var snapshot = Raw.Snapshot(0, Raw.Cpu(), Raw.Process(1234, "chrome.exe"));

        var sample = CpuUsageCalculator.Compute(snapshot, snapshot);

        Assert.AreEqual((0L, 0), (sample.CapacityTicks, sample.Processes.Count));
    }

    [TestMethod]
    public void ThreadsOfSameProcess_ComputedThreads_GivesDeltasSortedBusiestFirst()
    {
        var before = Raw.Process(1234, "chrome.exe", threads: [Raw.Thread(1, 10, 10, 0xA), Raw.Thread(2, 0, 0, 0xB)]);
        var after = Raw.Process(1234, "chrome.exe", threads: [Raw.Thread(1, 20, 30, 0xA), Raw.Thread(2, 100, 100, 0xB)]);

        var threads = CpuUsageCalculator.ComputeThreads(before, after, 1_000);

        CollectionAssert.AreEqual(new[] { new ThreadUsage(2, 20, 0xB), new ThreadUsage(1, 3, 0xA) }, threads.ToArray());
    }

    [TestMethod]
    public void ThreadNotSeenBefore_ComputedThreads_CountsAllItsTime()
    {
        var before = Raw.Process(1234, "chrome.exe", threads: [Raw.Thread(1, 10, 10)]);
        var after = Raw.Process(1234, "chrome.exe", threads: [Raw.Thread(1, 10, 10), Raw.Thread(3, 40, 60, 0xC)]);

        var threads = CpuUsageCalculator.ComputeThreads(before, after, 1_000);

        Assert.AreEqual(new ThreadUsage(3, 10, 0xC), threads[0]);
    }

    [TestMethod]
    public void NoPreviousReading_ComputedThreads_CountsAllTime()
    {
        var after = Raw.Process(1234, "chrome.exe", threads: [Raw.Thread(1, 250, 250)]);

        var threads = CpuUsageCalculator.ComputeThreads(null, after, 1_000);

        Assert.AreEqual(50, threads.Single().Percent);
    }

    [TestMethod]
    public void ZeroCapacity_ComputedThreads_ReturnsNothing()
    {
        var after = Raw.Process(1234, "chrome.exe", threads: [Raw.Thread(1, 250, 250)]);

        var threads = CpuUsageCalculator.ComputeThreads(null, after, 0);

        Assert.IsEmpty(threads);
    }
}
