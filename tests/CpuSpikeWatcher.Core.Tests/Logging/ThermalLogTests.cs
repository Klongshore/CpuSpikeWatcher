using CpuSpikeWatcher.Core.Investigation;
using CpuSpikeWatcher.Core.Logging;
using CpuSpikeWatcher.Core.Thermal;
using static CpuSpikeWatcher.Core.Tests.Thermal.Sensors;

namespace CpuSpikeWatcher.Core.Tests.Logging;

[TestClass]
public sealed class ThermalLogTests
{
    private static ThermalEvent Event(double startSeconds = 0, ThermalEventKind kind = ThermalEventKind.HighTemperature) => new()
    {
        Kind = kind,
        StartedAt = TestTime.At(startSeconds),
        DetectedAt = TestTime.At(startSeconds + 10),
        Duration = TimeSpan.FromSeconds(10),
        PeakC = 90,
        PeakFanRpm = 2_400,
        Summary = "Reached 90 °C",
    };

    [TestMethod]
    public void NoFileYet_ReadRecent_ReturnsNothing()
    {
        using var folder = new TempFolder();

        Assert.IsEmpty(new ThermalLog(folder.Combine("logs")).ReadRecent());
    }

    [TestMethod]
    public void EventWrittenAsDetectedAndEnded_ReadRecent_ReturnsOnlyTheEndedOne()
    {
        using var folder = new TempFolder();
        var log = new ThermalLog(folder.Combine("logs"));
        var detected = Event();
        log.WriteDetected(detected);

        log.WriteEnded(detected with { Ongoing = false, EndedAt = TestTime.At(40), Duration = TimeSpan.FromSeconds(40) });

        var read = log.ReadRecent().Single();
        Assert.AreEqual((detected.Id, false, (DateTimeOffset?)TestTime.At(40)), (read.Id, read.Ongoing, read.EndedAt));
    }

    [TestMethod]
    public void EventWithDetails_WrittenAndRead_KeepsThem()
    {
        using var folder = new TempFolder();
        var log = new ThermalLog(folder.Path);
        var e = Event(kind: ThermalEventKind.FanRampUp) with
        {
            BaselineFanRpm = 1_000,
            AtDetection = Summary(10, cpu: 70, fans: 2_400),
            Before = new ThermalWindow { Samples = 30, CpuAvgC = 55 },
            TopProcesses = [new ProcessShare("chrome.exe", -1, 12)],
            UserIdleFor = TimeSpan.FromMinutes(4),
        };

        log.WriteDetected(e);

        var read = log.ReadRecent().Single();
        Assert.AreEqual(
            (ThermalEventKind.FanRampUp, (double?)1_000, 2_400.0, (double?)55, "chrome.exe", (TimeSpan?)TimeSpan.FromMinutes(4)),
            (read.Kind, read.BaselineFanRpm, read.AtDetection!.Fans.Single().Rpm, read.Before!.CpuAvgC, read.TopProcesses.Single().Name, read.UserIdleFor));
    }

    [TestMethod]
    public void EventsWrittenOutOfOrderWithDamagedLine_ReadRecent_NewestFirstUpToMax()
    {
        using var folder = new TempFolder();
        var log = new ThermalLog(folder.Path);
        log.WriteDetected(Event(100));
        File.AppendAllText(log.JsonPath, "{not json" + Environment.NewLine + Environment.NewLine);
        log.WriteDetected(Event(300));
        log.WriteDetected(Event(200));

        var read = log.ReadRecent(max: 2);

        CollectionAssert.AreEqual(new[] { TestTime.At(300), TestTime.At(200) }, read.Select(e => e.StartedAt).ToArray());
    }

    [TestMethod]
    public void DetectedAndEnded_Written_TextHoldsReportThenEndLine()
    {
        using var folder = new TempFolder();
        var log = new ThermalLog(folder.Path);
        var e = Event();
        log.WriteDetected(e);

        log.WriteEnded(e with { Ongoing = false, EndedAt = TestTime.At(30), Duration = TimeSpan.FromSeconds(30) });

        var text = File.ReadAllText(log.TextPath);
        Assert.IsTrue(
            text.StartsWith("2026-12-16 09:00:00  Running hot, for 10 s so far", StringComparison.Ordinal)
            && text.Contains("2026-12-16 09:00:30  ended: running hot lasted 30 s, highest 90 °C, fans up to 2,400 RPM", StringComparison.Ordinal),
            text);
    }

    [TestMethod]
    public void OldAndRecentEvents_Pruned_KeepsThoseEndingOnOrAfterCutoff()
    {
        using var folder = new TempFolder();
        var log = new ThermalLog(folder.Path);
        var endedLate = Event(-1_000) with { EndedAt = TestTime.At(0), Ongoing = false };
        log.WriteDetected(Event(-500));
        log.WriteDetected(endedLate);
        log.WriteDetected(Event(10));

        log.Prune(TestTime.At(0));

        CollectionAssert.AreEqual(new[] { TestTime.At(10), TestTime.At(-1_000) }, log.ReadRecent().Select(e => e.StartedAt).ToArray());
    }

    [TestMethod]
    public void TextPastSizeLimit_Pruned_RenamedToHeatOld()
    {
        using var folder = new TempFolder();
        var log = new ThermalLog(folder.Path);
        log.WriteDetected(Event());

        log.Prune(TestTime.At(-3_600), maxTextBytes: 10);

        Assert.AreEqual((false, true), (File.Exists(log.TextPath), File.Exists(folder.Combine("heat-old.txt"))));
    }
}
