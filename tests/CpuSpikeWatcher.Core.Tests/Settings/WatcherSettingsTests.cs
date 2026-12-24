using CpuSpikeWatcher.Core.Detection;
using CpuSpikeWatcher.Core.Settings;

namespace CpuSpikeWatcher.Core.Tests.Settings;

[TestClass]
public sealed class WatcherSettingsTests
{
    [TestMethod]
    [DataRow(0.0, 1.0)]
    [DataRow(-10.0, 1.0)]
    [DataRow(250.0, 100.0)]
    [DataRow(40.0, 40.0)]
    [DataRow(double.NaN, 25.0)]
    [DataRow(double.PositiveInfinity, 25.0)]
    public void ThresholdOutOfRange_Normalized_ClampedOrDefaulted(double value, double expected)
    {
        var settings = new WatcherSettings { ThresholdPercent = value }.Normalize();

        Assert.AreEqual(expected, settings.ThresholdPercent);
    }

    [TestMethod]
    [DataRow(0.0, 1.0)]
    [DataRow(99_999.0, 3600.0)]
    [DataRow(double.NaN, 5.0)]
    public void MinimumSecondsOutOfRange_Normalized_ClampedOrDefaulted(double value, double expected)
    {
        var settings = new WatcherSettings { MinimumSeconds = value }.Normalize();

        Assert.AreEqual(expected, settings.MinimumSeconds);
    }

    [TestMethod]
    [DataRow(-1.0, 0.0)]
    [DataRow(120.0, 60.0)]
    [DataRow(double.NegativeInfinity, 1.0)]
    public void GraceSecondsOutOfRange_Normalized_ClampedOrDefaulted(double value, double expected)
    {
        var settings = new WatcherSettings { GraceSeconds = value }.Normalize();

        Assert.AreEqual(expected, settings.GraceSeconds);
    }

    [TestMethod]
    public void WholeNumberSettingsTooSmall_Normalized_RaisedToMinimums()
    {
        var settings = new WatcherSettings
        {
            SampleIntervalMilliseconds = 1,
            PerformanceLogSeconds = 0,
            KeepLogsDays = -5,
            InterruptTraceSeconds = 1,
        }.Normalize();

        Assert.AreEqual((250, 1, 1, 3), (settings.SampleIntervalMilliseconds, settings.PerformanceLogSeconds, settings.KeepLogsDays, settings.InterruptTraceSeconds));
    }

    [TestMethod]
    public void WholeNumberSettingsTooBig_Normalized_LoweredToMaximums()
    {
        var settings = new WatcherSettings
        {
            SampleIntervalMilliseconds = 100_000,
            PerformanceLogSeconds = 100_000,
            KeepLogsDays = 100_000,
            InterruptTraceSeconds = 600,
        }.Normalize();

        Assert.AreEqual((10_000, 3600, 3650, 60), (settings.SampleIntervalMilliseconds, settings.PerformanceLogSeconds, settings.KeepLogsDays, settings.InterruptTraceSeconds));
    }

    [TestMethod]
    public void DefaultSettings_Normalized_Unchanged()
    {
        var defaults = new WatcherSettings();

        var settings = defaults.Normalize();

        Assert.AreEqual((25.0, 5.0, 1.0, 1000, 10, 30, 10), (settings.ThresholdPercent, settings.MinimumSeconds, settings.GraceSeconds, settings.SampleIntervalMilliseconds, settings.PerformanceLogSeconds, settings.KeepLogsDays, settings.InterruptTraceSeconds));
    }

    [TestMethod]
    public void MessyIgnoredList_Normalized_StrippedTrimmedAndDeduplicated()
    {
        var settings = new WatcherSettings { IgnoredProcesses = [" Game.exe ", "game", "GAME.EXE", "", "   ", ".exe", "steam", null!] }.Normalize();

        CollectionAssert.AreEqual(new[] { "Game", "steam" }, settings.IgnoredProcesses.ToArray());
    }

    [TestMethod]
    public void MissingIgnoredList_Normalized_BecomesEmpty()
    {
        var settings = new WatcherSettings { IgnoredProcesses = null! }.Normalize();

        Assert.IsEmpty(settings.IgnoredProcesses);
    }

    [TestMethod]
    [DataRow("game.exe")]
    [DataRow("GAME")]
    [DataRow(" Game.EXE ")]
    public void NameOnIgnoredList_Checked_IsIgnored(string name)
    {
        var settings = new WatcherSettings { IgnoredProcesses = ["Game"] }.Normalize();

        Assert.IsTrue(settings.IsIgnored(name));
    }

    [TestMethod]
    public void NameNotOnIgnoredList_Checked_IsNotIgnored()
    {
        var settings = new WatcherSettings { IgnoredProcesses = ["Game"] }.Normalize();

        Assert.IsFalse(settings.IsIgnored("Gamebar.exe"));
    }

    [TestMethod]
    public void Settings_ConvertedToRules_CarriesThresholdAndDurations()
    {
        var settings = new WatcherSettings { ThresholdPercent = 30, MinimumSeconds = 8, GraceSeconds = 2.5 };

        var rules = settings.ToRules();

        Assert.AreEqual(new SpikeRules(30, TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(2.5)), rules);
    }
}
