using CpuSpikeWatcher.Core.Logging;
using CpuSpikeWatcher.Core.Settings;
using CpuSpikeWatcher.Core.Thermal;
using static CpuSpikeWatcher.Core.Tests.Engine.WatcherHarness;
using static CpuSpikeWatcher.Core.Tests.Thermal.Sensors;

namespace CpuSpikeWatcher.Core.Tests.Engine;

[TestClass]
public sealed class SpikeWatcherThermalTests
{
    private const int SecondChromePid = 1235;

    /// <summary>Every <paramref name="step"/> seconds from <paramref name="from"/> to <paramref name="to"/>, both included.</summary>
    private static IEnumerable<double> Every(double from, double to, double step = 2)
    {
        for (var t = from; t <= to + 1e-9; t += step)
        {
            yield return t;
        }
    }

    private static void Record(WatcherHarness harness, IEnumerable<double> times, double celsius, double? fanRpm = null)
    {
        foreach (var t in times)
        {
            harness.Record(t, Cpu(celsius, fanRpm));
        }
    }

    /// <summary>90 °C from 0 to 10 s: a high-temperature event confirmed at 10 s.</summary>
    private static void RunHot(WatcherHarness harness) => Record(harness, Every(0, 10), 90);

    // Heat and fan events with no CPU spike.

    [TestMethod]
    public void HotForTenSecondsWithNoCpuSpike_Recorded_RaisesHighTemperatureEvent()
    {
        using var harness = new WatcherHarness();

        RunHot(harness);

        var e = harness.ThermalDetected.Single();
        Assert.AreEqual(
            (ThermalEventKind.HighTemperature, TestTime.At(0), TestTime.At(10), TimeSpan.FromSeconds(10), (double?)90, true),
            (e.Kind, e.StartedAt, e.DetectedAt, e.Duration, e.PeakC, e.Ongoing));
    }

    [TestMethod]
    public void HotForTenSecondsWithNoCpuSpike_Recorded_EventCarriesContextAndSummary()
    {
        using var harness = new WatcherHarness();

        RunHot(harness);

        var e = harness.ThermalDetected.Single();
        Assert.AreEqual(
            ((TimeSpan?)TimeSpan.FromMinutes(10), (bool?)false, 90.0, "Reached 90 °C with no program over 25%; whole PC 0%, nothing stood out"),
            (e.UserIdleFor, e.OnBattery, e.AtDetection!.CpuC, e.Summary));
    }

    [TestMethod]
    public void HotForTenSecondsWithNoCpuSpike_Recorded_LoggedAndListedInRecent()
    {
        using var harness = new WatcherHarness();

        RunHot(harness);

        var id = harness.ThermalDetected.Single().Id;
        Assert.AreEqual((id, id), (harness.ReadThermalLog().Single().Id, harness.Watcher.RecentThermal.Single().Id));
        StringAssert.StartsWith(harness.ReadThermalText(), "2026-12-16 09:00:00  Running hot, for 10 s so far");
    }

    [TestMethod]
    public void HotForEightSecondsOnly_Recorded_NothingLogged()
    {
        using var harness = new WatcherHarness();

        Record(harness, Every(0, 8), 90);
        Record(harness, Every(10, 30), 60);

        Assert.AreEqual((0, 0, 0), (harness.ThermalDetected.Count, harness.ReadThermalLog().Count, harness.Watcher.RecentThermal.Count));
    }

    [TestMethod]
    public void FansRampWithNoCpuSpike_Recorded_RaisesFanRampUpWithBaseline()
    {
        using var harness = new WatcherHarness();
        Record(harness, Every(0, 10), 50, 1_000);

        Record(harness, Every(12, 18), 50, 2_500);

        var e = harness.ThermalDetected.Single();
        Assert.AreEqual(
            (ThermalEventKind.FanRampUp, (double?)1_000, (double?)2_500, TestTime.At(12), TestTime.At(18)),
            (e.Kind, e.BaselineFanRpm, e.PeakFanRpm, e.StartedAt, e.DetectedAt));
    }

    [TestMethod]
    public void HotAndFansRampTogether_Recorded_RaisesOneEventOfEachKind()
    {
        using var harness = new WatcherHarness();
        Record(harness, Every(-10, -2), 60, 1_000);

        Record(harness, Every(0, 10), 90, 2_500);

        CollectionAssert.AreEquivalent(
            new[] { ThermalEventKind.HighTemperature, ThermalEventKind.FanRampUp },
            harness.ThermalDetected.Select(e => e.Kind).ToArray());
    }

    [TestMethod]
    public async Task ProgramsBusyBelowThresholdAsItGetsHot_Recorded_TopProcessesAveragedByNameFromFiveSecondsBefore()
    {
        using var harness = new WatcherHarness();
        var script = new SnapshotScript()
            .WithProcess(ExplorerPid, "explorer.exe", parent: 650, createTime: 500)
            .WithProcess(ChromePid, "chrome.exe", parent: ExplorerPid, createTime: 1_000)
            .WithProcess(SecondChromePid, "chrome.exe", parent: ChromePid, createTime: 1_100)
            .Baseline()
            .Busy(4, (ChromePid, 20))
            .Busy(16, (ChromePid, 7), (SecondChromePid, 5));

        await harness.RunTogetherAsync(script, s => s % 2 != 0 ? null : Cpu(s >= 10 ? 90 : 50));

        var top = harness.ThermalDetected.Single(e => e.Kind == ThermalEventKind.HighTemperature).TopProcesses.Single();
        Assert.AreEqual(("chrome.exe", -1, 12.0), (top.Name, top.ProcessId, Math.Round(top.Percent, 6)));
    }

    [TestMethod]
    public async Task ProgramsBusyBelowThresholdAsItGetsHot_Recorded_SummaryNamesWholePcAndBusiest()
    {
        using var harness = new WatcherHarness();
        var script = ChromeScript().Busy(20, (ChromePid, 12));

        await harness.RunTogetherAsync(script, s => s % 2 != 0 ? null : Cpu(s >= 10 ? 90 : 50));

        Assert.AreEqual(
            "Reached 90 °C with no program over 25%; whole PC 12%, busiest: chrome.exe 12%",
            harness.ThermalDetected.Single(e => e.Kind == ThermalEventKind.HighTemperature).Summary);
    }

    // Heat during a CPU spike.

    [TestMethod]
    public async Task HotDuringCpuSpike_Recorded_NotLogged()
    {
        using var harness = new WatcherHarness();

        await harness.RunTogetherAsync(ChromeScript().Busy(10, (ChromePid, 50)), s => s % 2 != 0 ? null : Cpu(90));

        Assert.AreEqual((0, 0, 0), (harness.ThermalDetected.Count, harness.ReadThermalLog().Count, harness.Watcher.RecentThermal.Count));
    }

    [TestMethod]
    public async Task HotDuringCpuSpikeThenCools_Recorded_NoEndRaisedOrLogged()
    {
        using var harness = new WatcherHarness();
        await harness.RunTogetherAsync(ChromeScript().Busy(10, (ChromePid, 50)), s => s % 2 != 0 ? null : Cpu(90));

        Record(harness, Every(12, 40), 50);

        Assert.AreEqual((0, 0), (harness.ThermalEnded.Count, harness.ReadThermalLog().Count));
    }

    [TestMethod]
    [DataRow(54.0, false)]
    [DataRow(56.0, true)]
    public async Task HeatConfirmedNearAMinuteAfterCpuSpike_Recorded_LoggedOnlyOnceAMinuteHasPassed(double heatStarts, bool logged)
    {
        using var harness = new WatcherHarness();
        await harness.RunAsync(ChromeScript().Busy(6, (ChromePid, 50)));

        Record(harness, Every(heatStarts, heatStarts + 10), 90);

        Assert.AreEqual(logged ? 1 : 0, harness.ThermalDetected.Count);
    }

    // Ending.

    [TestMethod]
    public void LoggedHeatCoolsForTenSeconds_Recorded_RaisesEndedWithEndAtLastHotReading()
    {
        using var harness = new WatcherHarness();
        RunHot(harness);

        Record(harness, Every(12, 22), 60);

        var ended = harness.ThermalEnded.Single();
        Assert.AreEqual(
            (harness.ThermalDetected.Single().Id, false, (DateTimeOffset?)TestTime.At(10), TimeSpan.FromSeconds(10)),
            (ended.Id, ended.Ongoing, ended.EndedAt, ended.Duration));
    }

    [TestMethod]
    public void LoggedHeatEnded_Recorded_LogAndRecentHoldTheEndedVersion()
    {
        using var harness = new WatcherHarness();
        RunHot(harness);

        Record(harness, Every(12, 22), 60);

        Assert.AreEqual((false, false), (harness.ReadThermalLog().Single().Ongoing, harness.Watcher.RecentThermal.Single().Ongoing));
        StringAssert.Contains(harness.ReadThermalText(), "2026-12-16 09:00:10  ended: running hot lasted 10 s, highest 90 °C");
    }

    [TestMethod]
    public void ReadingsStopForSixteenSeconds_Recorded_EndsLoggedHeatAndClearsHistory()
    {
        using var harness = new WatcherHarness();
        RunHot(harness);

        harness.Record(26, Cpu(90));

        var ended = harness.ThermalEnded.Single();
        Assert.AreEqual(
            (false, (DateTimeOffset?)TestTime.At(10), false, 1),
            (ended.Ongoing, ended.EndedAt, harness.ReadThermalLog().Single().Ongoing, harness.Watcher.ThermalHistory.Count));
    }

    [TestMethod]
    public void ReadingsPauseForFifteenSeconds_Recorded_HeatGoesOn()
    {
        using var harness = new WatcherHarness();
        RunHot(harness);

        harness.Record(25, Cpu(90));

        Assert.AreEqual((0, 7), (harness.ThermalEnded.Count, harness.Watcher.ThermalHistory.Count));
    }

    [TestMethod]
    public void SlowSensorTimerAndFortySecondPause_Recorded_HistoryKept()
    {
        using var harness = new WatcherHarness { Settings = new WatcherSettings { ThermalSampleSeconds = 10 } };
        harness.Record(0, Cpu(50));

        harness.Record(40, Cpu(50));

        Assert.AreEqual(2, harness.Watcher.ThermalHistory.Count);
    }

    [TestMethod]
    public void ClockGoesBackwards_Recorded_EndsLoggedHeatAndStartsHistoryAgain()
    {
        using var harness = new WatcherHarness();
        RunHot(harness);

        harness.Record(5, Cpu(60));

        Assert.AreEqual((1, 1), (harness.ThermalEnded.Count, harness.Watcher.ThermalHistory.Count));
    }

    [TestMethod]
    public void LoggedHeatStillGoing_Disposed_LoggedAsStillGoing()
    {
        using var harness = new WatcherHarness();
        RunHot(harness);

        harness.Watcher.Dispose();

        var logged = harness.ReadThermalLog().Single();
        Assert.AreEqual((true, (DateTimeOffset?)TestTime.At(10)), (logged.Ongoing, logged.EndedAt));
        StringAssert.Contains(harness.ReadThermalText(), "(still going when the watcher stopped)");
    }

    // Readings themselves.

    [TestMethod]
    public void Reading_Recorded_PublishesLatestAndHistory()
    {
        using var harness = new WatcherHarness();
        ThermalSummary? published = null;
        harness.Watcher.ThermalSampled += s => published = s;
        var readings = Cpu(55, 1_100);

        harness.Record(0, readings);

        Assert.AreSame(harness.Watcher.LatestThermal, published);
        Assert.AreEqual((55.0, 1_100.0, 1), (published!.CpuC, published.FanMaxRpm, harness.Watcher.ThermalHistory.Count));
        Assert.AreSame(readings, harness.Watcher.LatestReadings);
    }

    [TestMethod]
    public void ThermalTurnedOff_HotReadingsRecorded_Ignored()
    {
        using var harness = new WatcherHarness { Settings = new WatcherSettings { ThermalEnabled = false } };
        var sampled = 0;
        harness.Watcher.ThermalSampled += _ => sampled++;

        RunHot(harness);

        Assert.AreEqual((null, 0, 0, 0), (harness.Watcher.LatestThermal, harness.Watcher.ThermalHistory.Count, harness.ThermalDetected.Count, sampled));
    }

    [TestMethod]
    public void TemperatureLimitRaised_HotReadingsRecorded_NothingLogged()
    {
        using var harness = new WatcherHarness();
        harness.Watcher.ApplySettings(new WatcherSettings { HighTemperatureC = 95 });

        RunHot(harness);

        Assert.IsEmpty(harness.ThermalDetected);
    }

    [TestMethod]
    public void DisposedWatcher_Recorded_Ignored()
    {
        using var harness = new WatcherHarness();
        harness.Watcher.Dispose();

        harness.Record(0, Cpu(50));

        Assert.IsNull(harness.Watcher.LatestThermal);
    }

    [TestMethod]
    public async Task ReadingsAlongsideCpu_TenSecondsTicked_PerformanceRowHasHeatColumns()
    {
        using var harness = new WatcherHarness();

        await harness.RunTogetherAsync(ChromeScript().Busy(10, (ChromePid, 50)), s => Cpu(60, 1_500));

        var lines = File.ReadAllLines(harness.TempPath(Path.Combine("perf", PerformanceLog.FileNameFor(TestTime.Start))));
        StringAssert.EndsWith(lines[1], ",60.0,,60.0,1500,chrome.exe 50.0%");
    }

    // Heat around CPU spikes.

    [TestMethod]
    public async Task ReadingsBeforeAndDuringSpike_SpikeDetected_CarriesBeforeAndAtDetection()
    {
        using var harness = new WatcherHarness();
        Record(harness, Every(-10, -1, 1), 50, 1_000);

        await harness.RunTogetherAsync(ChromeScript().Busy(6, (ChromePid, 50)), s => s == 0 ? Cpu(50, 1_000) : Cpu(70, 2_000));

        var thermal = harness.Detected.Single().Thermal!;
        Assert.AreEqual(
            (10, (double?)50, (double?)1_000, TestTime.At(6), (double?)70),
            (thermal.Before!.Samples, thermal.Before.CpuAvgC, thermal.Before.FanMaxRpm, thermal.AtDetection!.Timestamp, thermal.AtDetection.CpuC));
    }

    [TestMethod]
    public async Task NoReadings_SpikeEnds_ThermalIsNull()
    {
        using var harness = new WatcherHarness();

        await harness.RunAsync(ChromeScript().Busy(6, (ChromePid, 50)).Quiet(2));

        Assert.AreEqual((null, null), (harness.Detected.Single().Thermal, harness.Ended.Single().Thermal));
    }

    [TestMethod]
    public async Task ReadingsThroughSpike_SpikeEnds_CarriesHighestDuringIt()
    {
        using var harness = new WatcherHarness();

        await RunSpikeWithReadings(harness);

        var during = harness.Ended.Single().Thermal!.During!;
        Assert.AreEqual((7, (double?)80, (double?)2_000), (during.Samples, during.CpuMaxC, during.FanMaxRpm));
        StringAssert.Contains(harness.ReadText(), "; during it: CPU 80 °C, fans 2,000 RPM");
    }

    [TestMethod]
    public async Task SpikeEnded_ReadingsUntilTwentyNineSecondsLater_NoUpdateYet()
    {
        using var harness = new WatcherHarness();
        await RunSpikeWithReadings(harness);

        Record(harness, Every(9, 35, 1), 60, 1_200);

        Assert.IsEmpty(harness.Updated);
    }

    [TestMethod]
    public async Task SpikeEnded_ReadingThirtySecondsLater_RaisesUpdateWithAfter()
    {
        using var harness = new WatcherHarness();
        await RunSpikeWithReadings(harness);

        Record(harness, Every(9, 36, 1), 60, 1_200);

        var updated = harness.Updated.Single();
        Assert.AreEqual(
            (harness.Ended.Single().Id, 31, (double?)82, true),
            (updated.Id, updated.Thermal!.After!.Samples, updated.Thermal.After.CpuMaxC, updated.Thermal.During is not null));
    }

    [TestMethod]
    public async Task SpikeEnded_ReadingThirtySecondsLater_LogsAfterVersion()
    {
        using var harness = new WatcherHarness();
        await RunSpikeWithReadings(harness);

        Record(harness, Every(9, 36, 1), 60, 1_200);

        Assert.IsNotNull(harness.ReadLog().Single().Thermal?.After);
        StringAssert.Contains(harness.ReadText(), "2026-12-16 09:00:36  after: chrome.exe (PID 1234), 30 s after it ended: CPU ");
    }

    [TestMethod]
    public async Task AfterAlreadyAdded_MoreReadings_NoSecondUpdate()
    {
        using var harness = new WatcherHarness();
        await RunSpikeWithReadings(harness);

        Record(harness, Every(9, 60, 1), 60, 1_200);

        Assert.AreEqual(1, harness.Updated.Count);
    }

    [TestMethod]
    public async Task SlowSensorTimerAndNextReadingOverThreeMinutesAfterEnd_Recorded_NoAfterAdded()
    {
        using var harness = new WatcherHarness { Settings = new WatcherSettings { ThermalSampleSeconds = 60 } };
        await RunSpikeWithReadings(harness);

        harness.Record(200, Cpu(60, 1_200));

        Assert.AreEqual((0, (ThermalWindow?)null), (harness.Updated.Count, harness.Watcher.Recent.Single().Thermal!.After));
    }

    /// <summary>
    /// chrome.exe at 50% from 0 to 6 s (ended once quiet), with a reading every second: 50 °C at the start, 70 °C
    /// while busy (80 °C at 3 s), then 82 °C at 7 and 8 s.
    /// </summary>
    private static async Task RunSpikeWithReadings(WatcherHarness harness)
    {
        await harness.RunTogetherAsync(
            ChromeScript().Busy(6, (ChromePid, 50)).Quiet(2),
            s => s switch
            {
                0 => Cpu(50, 1_000),
                3 => Cpu(80, 2_000),
                <= 6 => Cpu(70, 2_000),
                _ => Cpu(82, 1_500),
            });
        await harness.Watcher.WhenIdle();
    }
}
