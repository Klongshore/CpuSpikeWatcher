using System.Globalization;

namespace CpuSpikeWatcher.Core.Reporting;

public static class Formats
{
    public const string DateTime = "yyyy-MM-dd HH:mm:ss";
    public const string Date = "yyyy-MM-dd";

    public static string Time(DateTimeOffset value) => value.ToString(DateTime, CultureInfo.InvariantCulture);

    public static string Percent(double value) =>
        value >= 10 || value == 0
            ? value.ToString("0", CultureInfo.InvariantCulture) + "%"
            : value.ToString("0.0", CultureInfo.InvariantCulture) + "%";

    public static string Duration(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
        {
            span = TimeSpan.Zero;
        }

        if (span.TotalSeconds < 60)
        {
            return $"{Math.Round(span.TotalSeconds, MidpointRounding.AwayFromZero):0} s";
        }

        if (span.TotalMinutes < 60)
        {
            return $"{(int)span.TotalMinutes} min {span.Seconds:00} s";
        }

        return $"{(int)span.TotalHours} h {span.Minutes:00} min";
    }

    public static string Celsius(double? value) =>
        value is { } v ? v.ToString("0", CultureInfo.InvariantCulture) + " °C" : "?";

    public static string Rpm(double? value) =>
        value is { } v ? v.ToString("N0", CultureInfo.InvariantCulture) + " RPM" : "?";

    public static string Count(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    public static string Micros(double value) => value.ToString("N0", CultureInfo.InvariantCulture) + " µs";
}
