using CpuSpikeWatcher.Core.Settings;
using CpuSpikeWatcher.Core.Thermal;

namespace CpuSpikeWatcher.Core.Tests.Settings;

[TestClass]
public sealed class WatcherSettingsThermalTests
{
    [TestMethod]
    public void DefaultSettings_ConvertedToThermalRules_EightyFiveDegreesForTenSecondsOrThousandRpmForFive()
    {
        var rules = new WatcherSettings().ToThermalRules();

        Assert.AreEqual(new ThermalRules(85, TimeSpan.FromSeconds(10), 1000, TimeSpan.FromSeconds(5)), rules);
    }

    [TestMethod]
    public void CustomThermalSettings_ConvertedToThermalRules_CarriesEachValue()
    {
        var settings = new WatcherSettings { HighTemperatureC = 90, HighTemperatureSeconds = 30, FanRiseRpm = 600, FanRiseSeconds = 2.5 };

        Assert.AreEqual(new ThermalRules(90, TimeSpan.FromSeconds(30), 600, TimeSpan.FromSeconds(2.5)), settings.ToThermalRules());
    }

    [TestMethod]
    [DataRow(10.0, 40.0)]
    [DataRow(200.0, 120.0)]
    [DataRow(95.0, 95.0)]
    [DataRow(double.NaN, 85.0)]
    public void HighTemperatureOutOfRange_Normalized_ClampedOrDefaulted(double value, double expected)
    {
        Assert.AreEqual(expected, new WatcherSettings { HighTemperatureC = value }.Normalize().HighTemperatureC);
    }

    [TestMethod]
    [DataRow(50.0, 100.0)]
    [DataRow(50_000.0, 10_000.0)]
    [DataRow(double.NegativeInfinity, 1_000.0)]
    public void FanRiseOutOfRange_Normalized_ClampedOrDefaulted(double value, double expected)
    {
        Assert.AreEqual(expected, new WatcherSettings { FanRiseRpm = value }.Normalize().FanRiseRpm);
    }

    [TestMethod]
    public void ThermalDurationsOutOfRange_Normalized_ClampedOrDefaulted()
    {
        var settings = new WatcherSettings { HighTemperatureSeconds = 0, FanRiseSeconds = double.NaN, ThermalSampleSeconds = 0 }.Normalize();

        Assert.AreEqual((1.0, 5.0, 1), (settings.HighTemperatureSeconds, settings.FanRiseSeconds, settings.ThermalSampleSeconds));
    }

    [TestMethod]
    public void ThermalDurationsTooLong_Normalized_LoweredToMaximums()
    {
        var settings = new WatcherSettings { HighTemperatureSeconds = 10_000, FanRiseSeconds = 7_200, ThermalSampleSeconds = 600 }.Normalize();

        Assert.AreEqual((3600.0, 3600.0, 60), (settings.HighTemperatureSeconds, settings.FanRiseSeconds, settings.ThermalSampleSeconds));
    }
}
