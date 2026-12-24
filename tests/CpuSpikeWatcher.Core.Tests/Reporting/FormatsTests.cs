using CpuSpikeWatcher.Core.Reporting;

namespace CpuSpikeWatcher.Core.Tests.Reporting;

[TestClass]
public sealed class FormatsTests
{
    [TestMethod]
    [DataRow(0.0, "0 s")]
    [DataRow(5.4, "5 s")]
    [DataRow(5.5, "6 s")]
    [DataRow(59.0, "59 s")]
    [DataRow(-3.0, "0 s")]
    public void SpanUnderAMinute_FormattedAsDuration_ShowsWholeSeconds(double seconds, string expected)
    {
        Assert.AreEqual(expected, Formats.Duration(TimeSpan.FromSeconds(seconds)));
    }

    [TestMethod]
    [DataRow(60.0, "1 min 00 s")]
    [DataRow(125.0, "2 min 05 s")]
    [DataRow(3599.0, "59 min 59 s")]
    public void SpanUnderAnHour_FormattedAsDuration_ShowsMinutesAndSeconds(double seconds, string expected)
    {
        Assert.AreEqual(expected, Formats.Duration(TimeSpan.FromSeconds(seconds)));
    }

    [TestMethod]
    [DataRow(3600.0, "1 h 00 min")]
    [DataRow(7384.0, "2 h 03 min")]
    [DataRow(90_000.0, "25 h 00 min")]
    public void SpanOfAnHourOrMore_FormattedAsDuration_ShowsHoursAndMinutes(double seconds, string expected)
    {
        Assert.AreEqual(expected, Formats.Duration(TimeSpan.FromSeconds(seconds)));
    }

    [TestMethod]
    [DataRow(0.0, "0%")]
    [DataRow(5.0, "5.0%")]
    [DataRow(9.94, "9.9%")]
    [DataRow(10.0, "10%")]
    [DataRow(25.4, "25%")]
    [DataRow(99.6, "100%")]
    public void Value_FormattedAsPercent_ShowsOneDecimalBelowTen(double value, string expected)
    {
        Assert.AreEqual(expected, Formats.Percent(value));
    }

    [TestMethod]
    public void TimeWithOffset_Formatted_UsesSortableLocalTime()
    {
        var time = new DateTimeOffset(2026, 12, 16, 14, 5, 9, TimeSpan.FromHours(-5));

        Assert.AreEqual("2026-12-16 14:05:09", Formats.Time(time));
    }

    [TestMethod]
    public void LargeCount_Formatted_UsesThousandsSeparators()
    {
        Assert.AreEqual("12,345", Formats.Count(12_345));
    }

    [TestMethod]
    public void Microseconds_Formatted_RoundedWithUnit()
    {
        Assert.AreEqual("1,501 µs", Formats.Micros(1_500.6));
    }

    [TestMethod]
    [DataRow(62.4, "62 °C")]
    [DataRow(-5.2, "-5 °C")]
    [DataRow(null, "?")]
    public void Temperature_FormattedAsCelsius_WholeDegreesOrQuestionMark(double? value, string expected)
    {
        Assert.AreEqual(expected, Formats.Celsius(value));
    }

    [TestMethod]
    [DataRow(2_400.4, "2,400 RPM")]
    [DataRow(0.0, "0 RPM")]
    [DataRow(null, "?")]
    public void FanSpeed_FormattedAsRpm_ThousandsSeparatorsOrQuestionMark(double? value, string expected)
    {
        Assert.AreEqual(expected, Formats.Rpm(value));
    }
}
