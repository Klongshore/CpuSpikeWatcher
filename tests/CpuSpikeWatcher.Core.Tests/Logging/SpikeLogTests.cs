using CpuSpikeWatcher.Core.Investigation;
using CpuSpikeWatcher.Core.Logging;
using CpuSpikeWatcher.Core.Thermal;

namespace CpuSpikeWatcher.Core.Tests.Logging;

[TestClass]
public sealed class SpikeLogTests
{
    [TestMethod]
    public void NoFileYet_ReadRecent_ReturnsNothing()
    {
        using var folder = new TempFolder();

        var records = new SpikeLog(folder.Combine("logs")).ReadRecent();

        Assert.IsEmpty(records);
    }

    [TestMethod]
    public void SpikeWrittenAsDetectedAndEnded_ReadRecent_ReturnsOnlyTheEndedRecord()
    {
        using var folder = new TempFolder();
        var log = new SpikeLog(folder.Combine("logs"));
        var detected = TestRecords.Process();
        log.WriteDetected(detected);

        log.WriteEnded(detected with { Ongoing = false, EndedAt = TestTime.At(9), Duration = TimeSpan.FromSeconds(9) });

        var read = log.ReadRecent().Single();
        Assert.AreEqual((detected.Id, false, TestTime.At(9), TimeSpan.FromSeconds(9)), (read.Id, read.Ongoing, read.EndedAt, read.Duration));
    }

    [TestMethod]
    public void RecordWithInvestigationDetails_WrittenAndRead_KeepsThem()
    {
        using var folder = new TempFolder();
        var log = new SpikeLog(folder.Path);
        var record = TestRecords.Process() with
        {
            Kind = SpikeKind.Interrupts,
            Process = new ProcessDetails { Path = "chrome.exe", Services = [new ServiceInfo("a", "A")], HotThreads = [new ThreadInfo(1, 2, "m.dll", null, null)] },
            Interrupts = new InterruptBreakdown { Traced = TimeSpan.FromSeconds(10), Drivers = [new DriverUsage { Module = "ACPI.sys", Percent = 20, Details = new DriverDetails { FileName = "ACPI.sys", Devices = ["Battery"] } }] },
            KernelThreads = [new KernelThreadUsage(41, 3, "ndis.sys", null, "note")],
            Context = new SpikeContext { UserIdleFor = TimeSpan.FromMinutes(3), OtherBusy = [new ProcessShare("x.exe", 5, 9)] },
        };

        log.WriteDetected(record);

        var read = log.ReadRecent().Single();
        Assert.AreEqual(
            (SpikeKind.Interrupts, "a", "m.dll", "Battery", "ndis.sys", TimeSpan.FromMinutes(3), "x.exe"),
            (read.Kind, read.Process!.Services[0].Name, read.Process.HotThreads[0].StartModule, read.Interrupts!.Drivers[0].Details!.Devices[0], read.KernelThreads[0].Module, read.Context!.UserIdleFor, read.Context.OtherBusy[0].Name));
    }

    [TestMethod]
    public void SpikesWrittenOutOfOrder_ReadRecent_NewestStartFirst()
    {
        using var folder = new TempFolder();
        var log = new SpikeLog(folder.Path);
        log.WriteDetected(TestRecords.Process("b.exe", startSeconds: 100));
        log.WriteDetected(TestRecords.Process("c.exe", startSeconds: 200));
        log.WriteDetected(TestRecords.Process("a.exe", startSeconds: 0));

        var names = log.ReadRecent().Select(r => r.ProcessName).ToArray();

        CollectionAssert.AreEqual(new[] { "c.exe", "b.exe", "a.exe" }, names);
    }

    [TestMethod]
    public void MoreSpikesThanMax_ReadRecent_ReturnsNewestMax()
    {
        using var folder = new TempFolder();
        var log = new SpikeLog(folder.Path);
        log.WriteDetected(TestRecords.Process("a.exe", startSeconds: 0));
        log.WriteDetected(TestRecords.Process("b.exe", startSeconds: 100));
        log.WriteDetected(TestRecords.Process("c.exe", startSeconds: 200));

        var names = log.ReadRecent(max: 2).Select(r => r.ProcessName).ToArray();

        CollectionAssert.AreEqual(new[] { "c.exe", "b.exe" }, names);
    }

    [TestMethod]
    public void DamagedLinesInFile_ReadRecent_SkipsThem()
    {
        using var folder = new TempFolder();
        var log = new SpikeLog(folder.Path);
        log.WriteDetected(TestRecords.Process("a.exe", startSeconds: 0));
        File.AppendAllLines(log.JsonPath, ["{\"ProcessName\": \"half", "", "not json at all", "{}", "[1,2]"]);
        log.WriteDetected(TestRecords.Process("b.exe", startSeconds: 100));

        var names = log.ReadRecent().Select(r => r.ProcessName).ToArray();

        CollectionAssert.AreEqual(new[] { "b.exe", "a.exe" }, names);
    }

    [TestMethod]
    public void SpikeDetectedAndEnded_Written_TextFileHasReportAndEndLine()
    {
        using var folder = new TempFolder();
        var log = new SpikeLog(folder.Path);
        var record = TestRecords.Process() with { Summary = "chrome.exe (Google Chrome)" };
        log.WriteDetected(record);

        log.WriteEnded(record with { Ongoing = false, EndedAt = TestTime.At(6) });

        var text = File.ReadAllText(log.TextPath);
        Assert.IsTrue(text.Contains("What it was: chrome.exe (Google Chrome)") && text.Contains("2026-12-16 09:00:06  ended: chrome.exe (PID 1234)"), text);
    }

    [TestMethod]
    public void OldAndRecentSpikes_Pruned_KeepsOnlyRecentOnes()
    {
        using var folder = new TempFolder();
        var log = new SpikeLog(folder.Path);
        var day = TimeSpan.FromDays(1).TotalSeconds;
        log.WriteDetected(TestRecords.Process("old-ended.exe", startSeconds: 0, ongoing: false));
        log.WriteDetected(TestRecords.Process("old-open.exe", startSeconds: 10));
        log.WriteDetected(TestRecords.Process("long-running.exe", startSeconds: 0) with { EndedAt = TestTime.At(40 * day), Ongoing = false });
        log.WriteDetected(TestRecords.Process("recent.exe", startSeconds: 39 * day));

        log.Prune(TestTime.At(30 * day));

        CollectionAssert.AreEquivalent(new[] { "long-running.exe", "recent.exe" }, log.ReadRecent().Select(r => r.ProcessName).ToArray());
    }

    [TestMethod]
    public void DamagedLines_Pruned_AreDropped()
    {
        using var folder = new TempFolder();
        var log = new SpikeLog(folder.Path);
        log.WriteDetected(TestRecords.Process());
        File.AppendAllLines(log.JsonPath, ["garbage"]);

        log.Prune(TestTime.At(-1));

        Assert.HasCount(1, File.ReadAllLines(log.JsonPath));
    }

    [TestMethod]
    public void TextFileBiggerThanLimit_Pruned_RenamedToOld()
    {
        using var folder = new TempFolder();
        var log = new SpikeLog(folder.Path);
        log.WriteDetected(TestRecords.Process());
        var size = new FileInfo(log.TextPath).Length;

        log.Prune(TestTime.At(-1), maxTextBytes: 10);

        Assert.AreEqual((false, size), (File.Exists(log.TextPath), new FileInfo(folder.Combine("spikes-old.txt")).Length));
    }

    [TestMethod]
    public void TextFileUnderLimit_Pruned_LeftAlone()
    {
        using var folder = new TempFolder();
        var log = new SpikeLog(folder.Path);
        log.WriteDetected(TestRecords.Process());

        log.Prune(TestTime.At(-1));

        Assert.AreEqual((true, false), (File.Exists(log.TextPath), File.Exists(folder.Combine("spikes-old.txt"))));
    }

    [TestMethod]
    public void EndedSpikeGainsAfterReadings_WrittenAfter_ReadRecentReturnsTheAfterVersion()
    {
        using var folder = new TempFolder();
        var log = new SpikeLog(folder.Path);
        var ended = TestRecords.Process(ongoing: false);
        log.WriteDetected(ended with { Ongoing = true });
        log.WriteEnded(ended);

        log.WriteAfter(ended with { Thermal = new SpikeThermal { After = new ThermalWindow { Samples = 15, CpuAvgC = 58 } } });

        var read = log.ReadRecent().Single();
        Assert.AreEqual((ended.Id, (double?)58), (read.Id, read.Thermal?.After?.CpuAvgC));
    }

    [TestMethod]
    public void EndedSpikeGainsAfterReadings_WrittenAfter_TextGetsTheAfterLine()
    {
        using var folder = new TempFolder();
        var log = new SpikeLog(folder.Path);
        var ended = TestRecords.Process(ongoing: false) with { Thermal = new SpikeThermal { After = new ThermalWindow { Samples = 15, CpuAvgC = 58, FanAvgRpm = 1_250 } } };

        log.WriteAfter(ended);

        Assert.AreEqual(
            "2026-12-16 09:00:36  after: chrome.exe (PID 1234), 30 s after it ended: CPU 58 °C, fans 1,250 RPM" + Environment.NewLine + Environment.NewLine,
            File.ReadAllText(log.TextPath));
    }
}
