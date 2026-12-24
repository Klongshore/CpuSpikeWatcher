using CpuSpikeWatcher.Core.Investigation;
using CpuSpikeWatcher.Core.Logging;
using CpuSpikeWatcher.Core.Sampling;
using CpuSpikeWatcher.Core.Settings;
using Moq;
using static CpuSpikeWatcher.Core.Tests.Engine.WatcherHarness;

namespace CpuSpikeWatcher.Core.Tests.Engine;

[TestClass]
public sealed class SpikeWatcherTests
{
    private const int SystemPid = SpecialProcesses.SystemProcessId;

    private static readonly InterruptBreakdown AcpiBreakdown = new()
    {
        Traced = TimeSpan.FromSeconds(10),
        TracedPercent = 38,
        Drivers = [new DriverUsage { Module = "ACPI.sys", Percent = 35, DpcPercent = 30, IsrPercent = 5 }],
    };

    private static SnapshotScript ChromeBusy(int seconds) => ChromeScript().Busy(seconds, (ChromePid, 50));

    [TestMethod]
    public async Task BusyProcessForSixSeconds_Ticked_ReportsSpikeWithInspectorDetails()
    {
        using var harness = new WatcherHarness();

        await harness.RunAsync(ChromeBusy(6));

        var record = harness.Detected.Single();
        Assert.AreEqual(
            ("chrome.exe", ChromePid, SpikeKind.Process, true, "chrome.exe (Google Chrome, Google LLC)"),
            (record.ProcessName, record.ProcessId, record.Kind, record.Ongoing, record.Summary));
        Assert.AreSame(ChromeDetails, record.Process);
    }

    [TestMethod]
    public async Task DetectedListenerThrows_SpikeEnds_EndIsStillLogged()
    {
        using var harness = new WatcherHarness();
        harness.Watcher.SpikeDetected += _ => throw new InvalidOperationException("broken window");

        await harness.RunAsync(ChromeBusy(6).Quiet(3));

        var logged = harness.ReadLog().Single();
        Assert.IsFalse(logged.Ongoing);
    }

    [TestMethod]
    public async Task BusyProcessForSixSeconds_Ticked_RecordsTimingAndShare()
    {
        using var harness = new WatcherHarness();

        await harness.RunAsync(ChromeBusy(6));

        var record = harness.Detected.Single();
        Assert.AreEqual(
            (TestTime.At(0), TestTime.At(6), TimeSpan.FromSeconds(6), 50.0, 50.0),
            (record.StartedAt, record.DetectedAt, record.Duration, Math.Round(record.PeakPercent, 6), Math.Round(record.AveragePercent, 6)));
    }

    [TestMethod]
    public async Task BusyProcessForSixSeconds_Ticked_InspectorGetsParentAndHotThread()
    {
        using var harness = new WatcherHarness();

        await harness.RunAsync(ChromeBusy(6));

        harness.Inspector.Verify(
            i => i.Inspect(
                It.Is<RawProcess>(p => p.ProcessId == ChromePid),
                It.Is<RawProcess?>(p => p != null && p.ProcessId == ExplorerPid),
                It.Is<IReadOnlyList<ThreadUsage>>(t => t.Count == 1
                    && t[0].ThreadId == SnapshotScript.ThreadIdOf(ChromePid)
                    && Math.Abs(t[0].Percent - 50) < 1e-6
                    && t[0].StartAddress == SnapshotScript.StartAddressOf(ChromePid))),
            Times.Once);
    }

    [TestMethod]
    public async Task BusyProcessForSixSeconds_Ticked_RecordCarriesContext()
    {
        using var harness = new WatcherHarness();

        await harness.RunAsync(ChromeBusy(6));

        var context = harness.Detected.Single().Context!;
        Assert.AreEqual((TimeSpan.FromMinutes(10), false, 50.0), (context.UserIdleFor, context.OnBattery, Math.Round(context.TotalPercent, 6)));
    }

    [TestMethod]
    public async Task BusyProcessThatQuietensDown_Ticked_ReportsSpikeEnded()
    {
        using var harness = new WatcherHarness();

        await harness.RunAsync(ChromeBusy(6).Quiet(2));

        var ended = harness.Ended.Single();
        Assert.AreEqual(
            (harness.Detected.Single().Id, false, TestTime.At(6), TimeSpan.FromSeconds(6)),
            (ended.Id, ended.Ongoing, ended.EndedAt, ended.Duration));
    }

    [TestMethod]
    public async Task EndedSpike_Ticked_SpikeLogHoldsOneEndedRecord()
    {
        using var harness = new WatcherHarness();

        await harness.RunAsync(ChromeBusy(6).Quiet(2));

        var logged = harness.ReadLog().Single();
        Assert.AreEqual(("chrome.exe", false), (logged.ProcessName, logged.Ongoing));
    }

    [TestMethod]
    public async Task EndedSpike_Ticked_TextLogHoldsReportAndEndLine()
    {
        using var harness = new WatcherHarness();

        await harness.RunAsync(ChromeBusy(6).Quiet(2));

        var text = harness.ReadText();
        Assert.IsTrue(
            text.Contains("What it was: chrome.exe (Google Chrome, Google LLC)")
            && text.Contains("2026-12-16 09:00:06  ended: chrome.exe (PID 1234) lasted 6 s, peak 50%, average 50%"),
            text);
    }

    [TestMethod]
    public async Task DetectedSpike_Ticked_ListedInRecent()
    {
        using var harness = new WatcherHarness();

        await harness.RunAsync(ChromeBusy(6));

        Assert.AreEqual(harness.Detected.Single().Id, harness.Watcher.Recent.Single().Id);
    }

    [TestMethod]
    public async Task TenSecondsOfSamples_Ticked_PerformanceLogGetsARow()
    {
        using var harness = new WatcherHarness();

        await harness.RunAsync(ChromeBusy(10));

        var lines = File.ReadAllLines(harness.TempPath(Path.Combine("perf", PerformanceLog.FileNameFor(TestTime.Start))));
        Assert.AreEqual((2, true), (lines.Length, lines[1].EndsWith(",chrome.exe 50.0%", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task IgnoredProcessBusy_Ticked_ReportsNothing()
    {
        using var harness = new WatcherHarness { Settings = new WatcherSettings { IgnoredProcesses = ["Chrome"] } };

        await harness.RunAsync(ChromeBusy(8).Quiet(2));

        Assert.AreEqual((0, 0, 0), (harness.Detected.Count, harness.Ended.Count, harness.ReadLog().Count));
        harness.Inspector.VerifyNoOtherCalls();
    }

    [TestMethod]
    [DataRow(4)]
    [DataRow(5)]
    public async Task BurstNoLongerThanMinimum_Ticked_ReportsNothing(int seconds)
    {
        using var harness = new WatcherHarness();

        await harness.RunAsync(ChromeBusy(seconds).Quiet(3));

        Assert.AreEqual((0, 0, 0), (harness.Detected.Count, harness.Ended.Count, harness.ReadLog().Count));
    }

    [TestMethod]
    public async Task ThresholdRaisedAboveUsage_Ticked_ReportsNothing()
    {
        using var harness = new WatcherHarness();
        harness.Watcher.ApplySettings(new WatcherSettings { ThresholdPercent = 60 });

        await harness.RunAsync(ChromeBusy(8));

        Assert.IsEmpty(harness.Detected);
    }

    [TestMethod]
    public async Task InspectorThrows_Ticked_RecordCarriesTheProblem()
    {
        using var harness = new WatcherHarness();
        harness.Inspector
            .Setup(i => i.Inspect(It.IsAny<RawProcess>(), It.IsAny<RawProcess?>(), It.IsAny<IReadOnlyList<ThreadUsage>>()))
            .Throws(new InvalidOperationException("access denied"));

        await harness.RunAsync(ChromeBusy(6));

        CollectionAssert.AreEqual(new[] { "Looking at the process failed: access denied" }, harness.Detected.Single().Process!.Problems.ToArray());
    }

    [TestMethod]
    public void InterruptsBusy_FirstBusySampleTicked_StartsTracer()
    {
        using var harness = new WatcherHarness();
        harness.Tracer.Setup(t => t.IsAvailable).Returns(true);
        harness.Tracer.Setup(t => t.TraceAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync(AcpiBreakdown);
        harness.Queue(ChromeScript().Interrupts(6, 40));

        harness.Tick(2);

        harness.Tracer.Verify(t => t.TraceAsync(TimeSpan.FromSeconds(10), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task InterruptsBusyForSixSeconds_Ticked_TracesOnce()
    {
        using var harness = new WatcherHarness();
        harness.Tracer.Setup(t => t.IsAvailable).Returns(true);
        harness.Tracer.Setup(t => t.TraceAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync(AcpiBreakdown);

        await harness.RunAsync(ChromeScript().Interrupts(6, 40).Quiet(2));

        harness.Tracer.Verify(t => t.TraceAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task InterruptsBusyForSixSeconds_Ticked_RecordCarriesDriverBreakdown()
    {
        using var harness = new WatcherHarness();
        harness.Tracer.Setup(t => t.IsAvailable).Returns(true);
        harness.Tracer.Setup(t => t.TraceAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync(AcpiBreakdown);

        await harness.RunAsync(ChromeScript().Interrupts(6, 40));

        var record = harness.Detected.Single();
        Assert.AreEqual(
            (SpikeKind.Interrupts, "System interrupts", -1, "System interrupts from ACPI.sys"),
            (record.Kind, record.ProcessName, record.ProcessId, record.Summary));
        Assert.AreSame(AcpiBreakdown, record.Interrupts);
    }

    [TestMethod]
    public async Task TracerUnavailable_InterruptsBusy_RecordCarriesTracerProblem()
    {
        using var harness = new WatcherHarness();
        harness.Tracer.Setup(t => t.IsAvailable).Returns(false);
        harness.Tracer.Setup(t => t.Problem).Returns("Driver tracing needs administrator rights.");

        await harness.RunAsync(ChromeScript().Interrupts(6, 40));

        Assert.AreEqual("Driver tracing needs administrator rights.", harness.Detected.Single().Interrupts!.Problem);
        harness.Tracer.Verify(t => t.TraceAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task TracingTurnedOff_InterruptsBusy_RecordSaysSo()
    {
        using var harness = new WatcherHarness { Settings = new WatcherSettings { TraceInterrupts = false } };
        harness.Tracer.Setup(t => t.IsAvailable).Returns(true);

        await harness.RunAsync(ChromeScript().Interrupts(6, 40));

        Assert.AreEqual("Driver tracing is turned off in Settings.", harness.Detected.Single().Interrupts!.Problem);
        harness.Tracer.Verify(t => t.TraceAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task TraceThrows_InterruptsBusy_RecordCarriesFailure()
    {
        using var harness = new WatcherHarness();
        harness.Tracer.Setup(t => t.IsAvailable).Returns(true);
        harness.Tracer.Setup(t => t.TraceAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("session in use"));

        await harness.RunAsync(ChromeScript().Interrupts(6, 40));

        Assert.AreEqual("Driver tracing failed: session in use", harness.Detected.Single().Interrupts!.Problem);
    }

    [TestMethod]
    public async Task SystemProcessBusy_Ticked_RecordCarriesResolvedKernelThreads()
    {
        using var harness = new WatcherHarness();
        var resolved = new[] { new KernelThreadUsage(SnapshotScript.ThreadIdOf(SystemPid), 50, "ACPI.sys", null, "ACPI note.") };
        harness.Kernel.Setup(k => k.IsAvailable).Returns(true);
        harness.Kernel.Setup(k => k.Resolve(It.IsAny<IReadOnlyList<ThreadUsage>>())).Returns(resolved);

        await harness.RunAsync(ChromeScript().Busy(6, (SystemPid, 50)));

        var record = harness.Detected.Single();
        Assert.AreEqual((SpikeKind.SystemProcess, "System process, busiest driver ACPI.sys"), (record.Kind, record.Summary));
        CollectionAssert.AreEqual(resolved, record.KernelThreads.ToArray());
    }

    [TestMethod]
    public async Task SystemProcessBusy_Ticked_ResolverGetsHotThreads()
    {
        using var harness = new WatcherHarness();
        harness.Kernel.Setup(k => k.IsAvailable).Returns(true);
        harness.Kernel.Setup(k => k.Resolve(It.IsAny<IReadOnlyList<ThreadUsage>>())).Returns([]);

        await harness.RunAsync(ChromeScript().Busy(6, (SystemPid, 50)));

        harness.Kernel.Verify(
            k => k.Resolve(It.Is<IReadOnlyList<ThreadUsage>>(t => t.Count == 1
                && t[0].ThreadId == SnapshotScript.ThreadIdOf(SystemPid)
                && Math.Abs(t[0].Percent - 50) < 1e-6)),
            Times.Once);
    }

    [TestMethod]
    public async Task KernelResolverUnavailable_SystemProcessBusy_RecordCarriesProblem()
    {
        using var harness = new WatcherHarness();
        harness.Kernel.Setup(k => k.IsAvailable).Returns(false);
        harness.Kernel.Setup(k => k.Problem).Returns("Needs administrator.");

        await harness.RunAsync(ChromeScript().Busy(6, (SystemPid, 50)));

        var record = harness.Detected.Single();
        Assert.AreEqual(("Needs administrator.", 0), (record.KernelThreadsProblem, record.KernelThreads.Count));
        harness.Kernel.Verify(k => k.Resolve(It.IsAny<IReadOnlyList<ThreadUsage>>()), Times.Never);
    }

    [TestMethod]
    public async Task PcSleptDuringSpike_Ticked_EndsSpikeWithoutStartingAnother()
    {
        using var harness = new WatcherHarness();
        var script = ChromeBusy(6).Step(TimeSpan.FromMinutes(30), 0, (ChromePid, 50)).Busy(2, (ChromePid, 50));

        await harness.RunAsync(script);

        var ended = harness.Ended.Single();
        Assert.AreEqual((1, false, TestTime.At(6)), (harness.Detected.Count, ended.Ongoing, ended.EndedAt));
    }

    [TestMethod]
    public void SnapshotSourceThrows_Ticked_SetsLastErrorWithoutThrowing()
    {
        using var harness = new WatcherHarness();
        harness.Source.Setup(s => s.Take()).Throws(new InvalidOperationException("NtQuerySystemInformation failed"));

        harness.Watcher.Tick();

        Assert.AreEqual("NtQuerySystemInformation failed", harness.Watcher.LastError);
    }

    [TestMethod]
    public void SnapshotSourceRecovers_TickedAgain_ClearsLastError()
    {
        using var harness = new WatcherHarness();
        var calls = 0;
        var baseline = ChromeScript().Snapshots[0];
        harness.Source.Setup(s => s.Take()).Returns(() => ++calls == 1 ? throw new InvalidOperationException("boom") : baseline);
        harness.Watcher.Tick();

        harness.Watcher.Tick();

        Assert.IsNull(harness.Watcher.LastError);
    }

    [TestMethod]
    public void PerformanceLogFolderUnwritable_Ticked_ReportsLastLogError()
    {
        using var harness = new WatcherHarness { Settings = new WatcherSettings { PerformanceLogSeconds = 1 } };
        harness.PerformanceFolder = harness.TempPath("not-a-folder");
        File.WriteAllText(harness.PerformanceFolder, "a file where the folder should be");
        harness.Queue(ChromeScript().Quiet(1));

        harness.Tick(2);

        StringAssert.StartsWith(harness.Watcher.LastLogError, "Couldn't write the performance log: ");
    }

    [TestMethod]
    public void TwoSnapshots_Ticked_PublishesLatestSample()
    {
        using var harness = new WatcherHarness();
        UsageSample? published = null;
        harness.Watcher.Sampled += s => published = s;
        harness.Queue(ChromeBusy(1));

        harness.Tick(2);

        Assert.AreSame(harness.Watcher.Latest, published);
        Assert.AreEqual(50, published!.Processes.Single(p => p.ProcessId == ChromePid).Percent, 1e-6);
    }

    [TestMethod]
    public async Task OpenSpike_Disposed_EndedAsStillRunning()
    {
        using var harness = new WatcherHarness();
        await harness.RunAsync(ChromeBusy(7));

        harness.Watcher.Dispose();

        var ended = harness.Ended.Single();
        Assert.AreEqual((true, TestTime.At(7), TimeSpan.FromSeconds(7)), (ended.Ongoing, ended.EndedAt, ended.Duration));
    }

    [TestMethod]
    public async Task OpenSpike_Disposed_LogsItAsStillRunning()
    {
        using var harness = new WatcherHarness();
        await harness.RunAsync(ChromeBusy(7));

        harness.Watcher.Dispose();

        Assert.IsTrue(harness.ReadLog().Single().Ongoing);
        StringAssert.Contains(harness.ReadText(), "(still running when the watcher stopped)");
    }

    [TestMethod]
    public async Task DisposedWatcher_Ticked_TakesNoSample()
    {
        using var harness = new WatcherHarness();
        await harness.RunAsync(ChromeBusy(1));
        harness.Watcher.Dispose();

        harness.Watcher.Tick();

        harness.Source.Verify(s => s.Take(), Times.Exactly(2));
    }
}
