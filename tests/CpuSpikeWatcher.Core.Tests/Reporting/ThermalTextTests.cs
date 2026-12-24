using CpuSpikeWatcher.Core.Investigation;
using CpuSpikeWatcher.Core.Reporting;
using CpuSpikeWatcher.Core.Thermal;
using static CpuSpikeWatcher.Core.Tests.Thermal.Sensors;

namespace CpuSpikeWatcher.Core.Tests.Reporting;

[TestClass]
public sealed class ThermalTextTests
{
    private static readonly ThermalWindow Busy = new() { Samples = 5, CpuAvgC = 60, CpuMaxC = 80, GpuMaxC = 70, FanAvgRpm = 1_500, FanMaxRpm = 3_000 };

    private static ThermalEvent HeatEvent(bool ongoing = true) => new()
    {
        Kind = ThermalEventKind.HighTemperature,
        StartedAt = TestTime.At(0),
        DetectedAt = TestTime.At(12),
        EndedAt = ongoing ? null : TestTime.At(65),
        Duration = ongoing ? TimeSpan.FromSeconds(12) : TimeSpan.FromSeconds(65),
        Ongoing = ongoing,
        PeakC = 91.4,
        PeakFanRpm = 3_100,
        TotalPercent = 4,
        InterruptPercent = 0.5,
        Summary = "Reached 91 °C with no program over 25%; whole PC 4.0%, nothing stood out",
    };

    private static string[] Lines(string text) => text.Split(Environment.NewLine);

    [TestMethod]
    public void CpuGpuAndOneFan_Summarized_ListsEachWithUnits()
    {
        var text = ThermalText.Summary(Summary(0, cpu: 62, gpu: 48, fans: 2_400) with { HottestC = 62 });

        Assert.AreEqual("CPU 62 °C · GPU 48 °C · fan 2,400 RPM", text);
    }

    [TestMethod]
    public void ZoneOnlyAndSeveralFans_Summarized_NamesZoneAndEachFan()
    {
        var summary = Summary(0, zone: 55) with { Fans = [new FanSpeed("CPU fan", 1_200), new FanSpeed("Case fan", 800)] };

        Assert.AreEqual("thermal zone 55 °C · fans CPU fan 1,200 RPM, Case fan 800 RPM", ThermalText.Summary(summary));
    }

    [TestMethod]
    public void SomethingHotterThanCpuAndGpu_Summarized_NamesTheHottest()
    {
        var summary = Summary(0, cpu: 60) with { HottestC = 75, HottestName = "Samsung SSD 980 Temperature" };

        Assert.AreEqual("CPU 60 °C · hottest Samsung SSD 980 Temperature 75 °C", ThermalText.Summary(summary));
    }

    [TestMethod]
    public void HottestWithinHalfADegreeOfCpu_Summarized_LeavesHottestOut()
    {
        var summary = Summary(0, cpu: 60) with { HottestC = 60.5, HottestName = "CPU Core #3" };

        Assert.AreEqual("CPU 60 °C", ThermalText.Summary(summary));
    }

    [TestMethod]
    public void NothingRead_Summarized_SaysNoReadings()
    {
        Assert.AreEqual("no readings", ThermalText.Summary(Summary(0)));
    }

    [TestMethod]
    [DataRow(true, "CPU 80 °C, GPU 70 °C, fans 3,000 RPM")]
    [DataRow(false, "CPU 60 °C, GPU 70 °C at most, fans 1,500 RPM")]
    public void WindowWithEverything_Described_PeakOrAverage(bool peak, string expected)
    {
        Assert.AreEqual(expected, ThermalText.Window(Busy, peak));
    }

    [TestMethod]
    public void WindowWithoutCpu_Described_FallsBackToThermalZone()
    {
        var window = new ThermalWindow { Samples = 2, ZoneMaxC = 50 };

        Assert.AreEqual("thermal zone 50 °C", ThermalText.Window(window, peak: false));
    }

    [TestMethod]
    public void FanEventWithBusyPrograms_Summarized_GivesSpeedsAndTopThree()
    {
        var e = new ThermalEvent
        {
            Kind = ThermalEventKind.FanRampUp,
            BaselineFanRpm = 1_000,
            PeakFanRpm = 3_200,
            TotalPercent = 12,
            TopProcesses = [new ProcessShare("chrome.exe", -1, 8), new ProcessShare("Teams.exe", 9, 3.2), new ProcessShare("x.exe", 3, 2), new ProcessShare("y.exe", 4, 1)],
        };

        Assert.AreEqual(
            "Fans sped up from 1,000 RPM to 3,200 RPM with no program over 25%; whole PC 12%, busiest: chrome.exe 8.0%, Teams.exe 3.2%, x.exe 2.0%",
            ThermalText.EventSummary(e, 25));
    }

    [TestMethod]
    public void HeatEventWithNothingBusy_Summarized_SaysNothingStoodOut()
    {
        var e = HeatEvent() with { TopProcesses = [] };

        Assert.AreEqual("Reached 91 °C with no program over 25%; whole PC 4.0%, nothing stood out", ThermalText.EventSummary(e, 25));
    }

    [TestMethod]
    public void OngoingHeatEvent_Formatted_HeaderSaysSoFar()
    {
        Assert.AreEqual("2026-12-16 09:00:00  Running hot, for 12 s so far", Lines(ThermalText.Format(HeatEvent()))[0]);
    }

    [TestMethod]
    public void EndedFanEvent_Formatted_HeaderGivesEndTime()
    {
        var e = HeatEvent(ongoing: false) with { Kind = ThermalEventKind.FanRampUp };

        Assert.AreEqual("2026-12-16 09:00:00  Fans sped up, for 1 min 05 s, until 2026-12-16 09:01:05", Lines(ThermalText.Format(e))[0]);
    }

    [TestMethod]
    public void EventWithEveryDetail_Formatted_ListsBeforeNowPeakContextAndPrograms()
    {
        var e = HeatEvent() with
        {
            Before = Busy,
            AtDetection = Summary(12, cpu: 91, fans: 3_100),
            UserIdleFor = TimeSpan.FromSeconds(5),
            OnBattery = true,
            TopProcesses = [new ProcessShare("chrome.exe", -1, 8), new ProcessShare("MsMpEng.exe", 4_100, 3)],
        };

        CollectionAssert.AreEqual(
            new[]
            {
                "2026-12-16 09:00:00  Running hot, for 12 s so far",
                "What happened: Reached 91 °C with no program over 25%; whole PC 4.0%, nothing stood out",
                "The minute before (average): CPU 60 °C, GPU 70 °C at most, fans 1,500 RPM",
                "When it was logged: CPU 91 °C · fan 3,100 RPM",
                "Highest so far: 91 °C, fans 3,100 RPM",
                "At the time: you were using the PC · on battery · whole PC 4.0% · interrupts 0.5%",
                "Busiest programs as it started (average):",
                "    8.0%  chrome.exe",
                "    3.0%  MsMpEng.exe (PID 4100)  Microsoft Defender Antivirus scanning. Often a scheduled or post-update scan, or scanning files another program is writing.",
                "",
            },
            Lines(ThermalText.Format(e)));
    }

    [TestMethod]
    public void EndedEvent_FormattedEnd_OneLineWithPeaks()
    {
        Assert.AreEqual(
            "2026-12-16 09:01:05  ended: running hot lasted 1 min 05 s, highest 91 °C, fans up to 3,100 RPM",
            ThermalText.FormatEnd(HeatEvent(ongoing: false)));
    }

    [TestMethod]
    public void EventStillGoingAtStop_FormattedEnd_SaysSo()
    {
        var e = HeatEvent() with { EndedAt = TestTime.At(12) };

        StringAssert.EndsWith(ThermalText.FormatEnd(e), "fans up to 3,100 RPM (still going when the watcher stopped)");
    }
}
