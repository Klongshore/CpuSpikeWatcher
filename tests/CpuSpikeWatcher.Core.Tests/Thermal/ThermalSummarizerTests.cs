using CpuSpikeWatcher.Core.Thermal;
using static CpuSpikeWatcher.Core.Tests.Thermal.Sensors;

namespace CpuSpikeWatcher.Core.Tests.Thermal;

[TestClass]
public sealed class ThermalSummarizerTests
{
    private static ThermalSummary Summarize(params SensorReading[] readings) => ThermalSummarizer.Summarize(TestTime.Start, readings);

    [TestMethod]
    public void PackageCoolerThanHottestCore_Summarized_CpuIsThePackage()
    {
        var summary = Summarize(Temp("CPU Core #1", 71), Temp("CPU Package", 64), Temp("CPU Core #2", 69));

        Assert.AreEqual(64.0, summary.CpuC);
    }

    [TestMethod]
    public void AmdTctlTdieAmongCcdSensors_Summarized_CpuIsTctlTdie()
    {
        var summary = Summarize(Temp("Core (CCD1)", 58, hardware: "AMD Ryzen 7"), Temp("core (tctl/tdie)", 66, hardware: "AMD Ryzen 7"), Temp("Core (CCD2)", 70, hardware: "AMD Ryzen 7"));

        Assert.AreEqual(66.0, summary.CpuC);
    }

    [TestMethod]
    public void NoMainCpuSensor_Summarized_CpuIsHottestCpuSensor()
    {
        var summary = Summarize(Temp("CPU Core #1", 55), Temp("CPU Core #2", 61), Temp("Motherboard", 80, SensorGroup.Board));

        Assert.AreEqual(61.0, summary.CpuC);
    }

    [TestMethod]
    [DataRow("CPU Core #1 Distance to TjMax")]
    [DataRow("Core Max TjMax")]
    [DataRow("CPU Package Limit")]
    [DataRow("Core Warning")]
    [DataRow("Core Critical")]
    public void LimitStyleSensorHotterThanCores_Summarized_Ignored(string name)
    {
        var summary = Summarize(Temp("CPU Core #1", 50), Temp(name, 100));

        Assert.AreEqual((50.0, 50.0), (summary.CpuC, summary.HottestC));
    }

    [TestMethod]
    [DataRow(151.0)]
    [DataRow(-21.0)]
    [DataRow(double.NaN)]
    [DataRow(double.PositiveInfinity)]
    public void ImplausibleTemperature_Summarized_Ignored(double value)
    {
        var summary = Summarize(Temp("CPU Package", value), Temp("CPU Core #1", 48));

        Assert.AreEqual(48.0, summary.CpuC);
    }

    [TestMethod]
    public void FansIncludingStoppedAndGlitched_Summarized_KeepsZeroAndDropsImplausible()
    {
        var summary = Summarize(Fan("Fan #1", 0), Fan("Fan #2", 1234.6), Fan("Fan #3", 65535), Fan("Fan #4", -1), Fan("Fan #5", double.NaN), Fan("Fan #6", 20_000));

        CollectionAssert.AreEqual(
            new[] { new FanSpeed("Fan #1", 0), new FanSpeed("Fan #2", 1235), new FanSpeed("Fan #6", 20_000) },
            summary.Fans.ToArray());
    }

    [TestMethod]
    public void FanNamedWithoutTheWordFan_Summarized_LabelGetsFanAdded()
    {
        var summary = Summarize(Fan("CPU", 900), Fan("System FAN 2", 700));

        CollectionAssert.AreEqual(new[] { "CPU fan", "System FAN 2" }, summary.Fans.Select(f => f.Name).ToArray());
    }

    [TestMethod]
    public void NoFans_Summarized_FanMaxIsNull()
    {
        var summary = Summarize(Temp("CPU Package", 50));

        Assert.IsNull(summary.FanMaxRpm);
    }

    [TestMethod]
    public void SeveralGpuAndZoneSensors_Summarized_TakesTheHighestOfEach()
    {
        var summary = Summarize(
            Temp("GPU Core", 61, SensorGroup.Gpu, "NVIDIA RTX 4070"),
            Temp("GPU Hot Spot", 74, SensorGroup.Gpu, "NVIDIA RTX 4070"),
            Temp("TZ00", 40, SensorGroup.ThermalZone, "ACPI"),
            Temp("TZ01", 47, SensorGroup.ThermalZone, "ACPI"));

        Assert.AreEqual((74.0, 47.0, (double?)null), (summary.GpuC, summary.ZoneC, summary.CpuC));
    }

    [TestMethod]
    public void HottestSensorNameLacksHardware_Summarized_HottestNameIsPrefixedWithHardware()
    {
        var summary = Summarize(Temp("CPU Package", 60), Temp("Temperature", 72, SensorGroup.Storage, "Samsung SSD 980"));

        Assert.AreEqual((72.0, "Samsung SSD 980 Temperature"), (summary.HottestC, summary.HottestName));
    }

    [TestMethod]
    public void HottestSensorNameContainsHardware_Summarized_HottestNameKeptAsIs()
    {
        var summary = Summarize(Temp("ACPI TZ01", 72, SensorGroup.ThermalZone, "ACPI"));

        Assert.AreEqual("ACPI TZ01", summary.HottestName);
    }

    [TestMethod]
    public void NoReadings_Summarized_EverythingIsEmpty()
    {
        var summary = Summarize();

        Assert.AreEqual(((double?)null, (double?)null, (string?)null, 0), (summary.WatchC, summary.HottestC, summary.HottestName, summary.Fans.Count));
    }

    [TestMethod]
    [DataRow(70.0, 80.0, 50.0, 80.0)]
    [DataRow(85.0, 60.0, 50.0, 85.0)]
    [DataRow(70.0, null, 90.0, 70.0)]
    [DataRow(null, 65.0, 90.0, 65.0)]
    [DataRow(null, null, 52.0, 52.0)]
    public void CpuGpuAndZone_WatchTemperatureRead_HotterOfCpuAndGpuElseZone(double? cpu, double? gpu, double? zone, double expected)
    {
        var summary = Summary(0, cpu, gpu, zone);

        Assert.AreEqual(expected, summary.WatchC);
    }

    [TestMethod]
    public void SummariesAroundAWindow_Windowed_IncludesBothEndsOnly()
    {
        var summaries = new[]
        {
            Summary(-1, cpu: 99, fans: 9_000),
            Summary(0, cpu: 50, gpu: 40, fans: 1_000),
            Summary(5, cpu: 60, zone: 45, fans: 1_500),
            Summary(10, cpu: 70, gpu: 55, fans: 2_000),
            Summary(11, cpu: 99, fans: 9_000),
        };

        var window = ThermalSummarizer.Window(summaries, TestTime.At(0), TestTime.At(10))!;

        Assert.AreEqual(
            (3, 60.0, 70.0, 55.0, 45.0, 1_500.0, 2_000.0),
            (window.Samples, window.CpuAvgC, window.CpuMaxC, window.GpuMaxC, window.ZoneMaxC, window.FanAvgRpm, window.FanMaxRpm));
    }

    [TestMethod]
    public void SummariesWithoutCpuOrFans_Windowed_ThoseFiguresAreNull()
    {
        var window = ThermalSummarizer.Window([Summary(0, zone: 44), Summary(1, gpu: 50)], TestTime.At(0), TestTime.At(1))!;

        Assert.AreEqual(
            (2, (double?)null, (double?)null, (double?)null, 44.0, 50.0),
            (window.Samples, window.CpuAvgC, window.CpuMaxC, window.FanMaxRpm, window.ZoneMaxC, window.GpuMaxC));
    }

    [TestMethod]
    public void NoSummaryInRange_Windowed_ReturnsNull()
    {
        var window = ThermalSummarizer.Window([Summary(0, cpu: 50)], TestTime.At(1), TestTime.At(10));

        Assert.IsNull(window);
    }
}
