using CpuSpikeWatcher.Core.Logging;
using static CpuSpikeWatcher.Core.Tests.Thermal.Sensors;

namespace CpuSpikeWatcher.Core.Tests.Logging;

[TestClass]
public sealed class PerformanceLogThermalTests
{
    private const string OldHeader = "time,cpu_avg_percent,cpu_max_percent,interrupts_avg_percent,interrupts_max_percent,dpc_avg_percent,busiest";

    private static string? Second(PerformanceLog log, int second) => log.Add(Raw.Sample(second, total: 10));

    [TestMethod]
    public void TwoThermalReadings_RowCompleted_HasHighestOfEachBeforeBusiest()
    {
        using var folder = new TempFolder();
        var log = new PerformanceLog(folder.Path, TimeSpan.FromSeconds(1));
        log.AddThermal(Summary(0, cpu: 60, gpu: 50, fans: 1_200) with { HottestC = 65 });
        log.AddThermal(Summary(0.5, cpu: 72.26, gpu: 45, fans: [2_400, 900]) with { HottestC = 80 });

        var row = Second(log, 1);

        Assert.AreEqual("2026-12-16 09:00:01,10.0,10.0,0.0,0.0,0.0,72.3,50.0,80.0,2400,", row);
    }

    [TestMethod]
    public void NoCpuSensorButThermalZone_RowCompleted_CpuColumnUsesZone()
    {
        using var folder = new TempFolder();
        var log = new PerformanceLog(folder.Path, TimeSpan.FromSeconds(1));
        log.AddThermal(Summary(0, zone: 48));

        var row = Second(log, 1);

        StringAssert.EndsWith(row, ",48.0,,,,");
    }

    [TestMethod]
    public void RowAlreadyWritten_NextRowWithoutReadings_ThermalColumnsEmpty()
    {
        using var folder = new TempFolder();
        var log = new PerformanceLog(folder.Path, TimeSpan.FromSeconds(1));
        log.AddThermal(Summary(0, cpu: 60, fans: 1_000));
        Second(log, 1);

        var row = Second(log, 2);

        StringAssert.EndsWith(row, ",0.0,,,,,");
    }

    [TestMethod]
    public void ThermalReadingThenDiscard_RowCompleted_ThermalColumnsEmpty()
    {
        using var folder = new TempFolder();
        var log = new PerformanceLog(folder.Path, TimeSpan.FromSeconds(1));
        log.AddThermal(Summary(0, cpu: 60, fans: 1_000));
        log.Discard();

        var row = Second(log, 1);

        StringAssert.EndsWith(row, ",0.0,,,,,");
    }

    [TestMethod]
    public void TodaysFileHasOldHeader_RowWritten_OldFileMovedToEarlierAndNewFileStarted()
    {
        using var folder = new TempFolder();
        var path = folder.Combine("perf-2026-12-16.csv");
        File.WriteAllLines(path, [OldHeader, "old row"]);
        var log = new PerformanceLog(folder.Path, TimeSpan.FromSeconds(1));

        var row = Second(log, 1);

        CollectionAssert.AreEqual(new[] { OldHeader, "old row" }, File.ReadAllLines(folder.Combine("perf-2026-12-16-earlier.csv")));
        CollectionAssert.AreEqual(new[] { PerformanceLog.Header, row }, File.ReadAllLines(path));
    }

    [TestMethod]
    public void EarlierFileAlreadyThere_OldHeaderFound_MovedToEarlier2()
    {
        using var folder = new TempFolder();
        File.WriteAllLines(folder.Combine("perf-2026-12-16-earlier.csv"), [OldHeader, "first"]);
        File.WriteAllLines(folder.Combine("perf-2026-12-16.csv"), [OldHeader, "second"]);
        var log = new PerformanceLog(folder.Path, TimeSpan.FromSeconds(1));

        Second(log, 1);

        CollectionAssert.AreEqual(
            new[] { "first", "second" },
            new[] { "perf-2026-12-16-earlier.csv", "perf-2026-12-16-earlier2.csv" }.Select(n => File.ReadAllLines(folder.Combine(n))[1]).ToArray());
    }

    [TestMethod]
    public void TodaysFileHasCurrentHeader_RowWritten_AppendsWithoutMoving()
    {
        using var folder = new TempFolder();
        var log = new PerformanceLog(folder.Path, TimeSpan.FromSeconds(1));
        var first = Second(log, 1);

        var second = Second(log, 2);

        CollectionAssert.AreEqual(new[] { "perf-2026-12-16.csv" }, Directory.GetFiles(folder.Path).Select(Path.GetFileName).ToArray());
        CollectionAssert.AreEqual(new[] { PerformanceLog.Header, first, second }, File.ReadAllLines(folder.Combine("perf-2026-12-16.csv")));
    }

    [TestMethod]
    public void EarlierFilesOfSeveralDays_Pruned_DeletesOnlyOlderDays()
    {
        using var folder = new TempFolder();
        foreach (var name in new[] { "perf-2026-11-30-earlier.csv", "perf-2026-11-30-earlier2.csv", "perf-2026-12-01-earlier.csv", "perf-2026-12-16-earlier.csv" })
        {
            File.WriteAllText(folder.Combine(name), "x");
        }

        var deleted = new PerformanceLog(folder.Path, TimeSpan.FromSeconds(10)).Prune(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.FromHours(-5)));

        Assert.AreEqual(2, deleted);
        CollectionAssert.AreEquivalent(
            new[] { "perf-2026-12-01-earlier.csv", "perf-2026-12-16-earlier.csv" },
            Directory.GetFiles(folder.Path).Select(Path.GetFileName).ToArray());
    }

    [TestMethod]
    public void TodaysFileIsEmpty_RowWritten_FileStartsWithHeader()
    {
        using var folder = new TempFolder();
        var path = folder.Combine("perf-2026-12-16.csv");
        File.WriteAllText(path, "");
        var log = new PerformanceLog(folder.Path, TimeSpan.FromSeconds(1));

        var row = Second(log, 1);

        CollectionAssert.AreEqual(new[] { PerformanceLog.Header, row }, File.ReadAllLines(path));
    }
}
