using CpuSpikeWatcher.Core.Investigation;
using CpuSpikeWatcher.Core.Reporting;
using CpuSpikeWatcher.Core.Thermal;
using static CpuSpikeWatcher.Core.Tests.Thermal.Sensors;

namespace CpuSpikeWatcher.Core.Tests.Reporting;

[TestClass]
public sealed class ReportFormatterThermalTests
{
    private static readonly ThermalWindow Calm = new() { Samples = 15, CpuAvgC = 50, CpuMaxC = 55, FanAvgRpm = 1_000, FanMaxRpm = 1_100 };
    private static readonly ThermalWindow Hot = new() { Samples = 6, CpuAvgC = 75, CpuMaxC = 80, GpuMaxC = 70, FanAvgRpm = 2_500, FanMaxRpm = 3_000 };
    private static readonly ThermalWindow Settling = new() { Samples = 15, CpuAvgC = 60, CpuMaxC = 70, FanAvgRpm = 1_500, FanMaxRpm = 2_000 };

    private static SpikeRecord Ended(SpikeThermal? thermal) => TestRecords.Process(ongoing: false) with { Thermal = thermal };

    [TestMethod]
    public void SpikeWithHeatBeforeDuringAndAfter_Formatted_EndsWithHeatAndFansSection()
    {
        var thermal = new SpikeThermal { Before = Calm, AtDetection = Summary(6, cpu: 70, fans: 2_000), During = Hot, After = Settling };

        var report = ReportFormatter.Format(Ended(thermal));

        StringAssert.EndsWith(
            report,
            string.Join(
                Environment.NewLine,
                "Heat and fans:",
                "  30 s before (average): CPU 50 °C, fans 1,000 RPM",
                "  When it was logged: CPU 70 °C · fan 2,000 RPM",
                "  During it (highest): CPU 80 °C, GPU 70 °C, fans 3,000 RPM",
                "  30 s after it ended (average): CPU 60 °C, fans 1,500 RPM",
                ""));
    }

    [TestMethod]
    public void SpikeWithoutThermal_Formatted_HasNoHeatSection()
    {
        var report = ReportFormatter.Format(Ended(null));

        Assert.IsFalse(report.Contains("Heat and fans", StringComparison.Ordinal), report);
    }

    [TestMethod]
    public void SpikeWithDuring_FormattedEnd_AddsHighestDuringIt()
    {
        var line = ReportFormatter.FormatEnd(Ended(new SpikeThermal { During = Hot }));

        Assert.AreEqual("2026-12-16 09:00:06  ended: chrome.exe (PID 1234) lasted 6 s, peak 60%, average 45%; during it: CPU 80 °C, GPU 70 °C, fans 3,000 RPM", line);
    }

    [TestMethod]
    public void SpikeWithAfter_FormattedAfter_GivesHalfAMinuteLaterAverages()
    {
        var line = ReportFormatter.FormatAfter(Ended(new SpikeThermal { After = Settling }));

        Assert.AreEqual("2026-12-16 09:00:36  after: chrome.exe (PID 1234), 30 s after it ended: CPU 60 °C, fans 1,500 RPM", line);
    }

    [TestMethod]
    public void SpikeWithoutAfter_FormattedAfter_SaysNoReadings()
    {
        var line = ReportFormatter.FormatAfter(Ended(new SpikeThermal { Before = Calm }));

        StringAssert.EndsWith(line, "30 s after it ended: no temperature readings");
    }
}
