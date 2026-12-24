using System.Globalization;
using System.Text;
using CpuSpikeWatcher.Core.Reporting;
using CpuSpikeWatcher.Core.Sampling;

namespace CpuSpikeWatcher.Core.Logging;

/// <summary>
/// The always-on performance log: one CSV row every few seconds with the whole PC's CPU, System interrupts and
/// the busiest programs, plus the highest temperatures and fan speed when they can be read, in a file per day (perf-yyyy-MM-dd.csv).
/// </summary>
public sealed class PerformanceLog
{
    public const string Header = "time,cpu_avg_percent,cpu_max_percent,interrupts_avg_percent,interrupts_max_percent,dpc_avg_percent,cpu_temp_max_c,gpu_temp_max_c,hottest_c,fan_max_rpm,busiest";
    private const int TopCount = 5;

    private readonly Dictionary<string, (double Sum, string Name)> _byName = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? _windowStart;
    private double _weight;
    private double _cpuSum;
    private double _cpuMax;
    private double _interruptSum;
    private double _interruptMax;
    private double _dpcSum;
    private double? _cpuTempMax;
    private double? _gpuTempMax;
    private double? _hottestMax;
    private double? _fanMax;

    public PerformanceLog(string folder, TimeSpan interval)
    {
        Folder = folder;
        Interval = interval;
    }

    public string Folder { get; }
    public TimeSpan Interval { get; set; }

    public static string FileNameFor(DateTimeOffset time) =>
        "perf-" + time.ToString(Formats.Date, CultureInfo.InvariantCulture) + ".csv";

    /// <summary>Adds a sample. Returns the row written, if this sample completed an interval.</summary>
    public string? Add(UsageSample sample)
    {
        var weight = Math.Max(sample.Interval.TotalSeconds, 0.001);
        _windowStart ??= sample.Timestamp - sample.Interval;
        _weight += weight;
        _cpuSum += sample.TotalPercent * weight;
        _cpuMax = Math.Max(_cpuMax, sample.TotalPercent);
        _interruptSum += sample.InterruptPercent * weight;
        _interruptMax = Math.Max(_interruptMax, sample.InterruptPercent);
        _dpcSum += sample.DpcPercent * weight;

        // Group by name: ten Chrome processes at 2% each are one busy Chrome.
        foreach (var p in sample.Processes)
        {
            if (p.IsInterrupts || p.Percent <= 0)
            {
                continue;
            }

            _byName.TryGetValue(p.Name, out var entry);
            _byName[p.Name] = (entry.Sum + (p.Percent * weight), p.Name);
        }

        if (sample.Timestamp - _windowStart.Value < Interval)
        {
            return null;
        }

        var row = BuildRow(sample.Timestamp);
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, FileNameFor(sample.Timestamp));
        MoveAsideIfOldFormat(path);
        var isNew = !File.Exists(path);
        File.AppendAllText(path, (isNew ? Header + Environment.NewLine : "") + row + Environment.NewLine);
        Reset();
        return row;
    }

    /// <summary>Adds a temperature and fan reading to the row being built.</summary>
    public void AddThermal(Thermal.ThermalSummary summary)
    {
        _cpuTempMax = Max(_cpuTempMax, summary.CpuC ?? summary.ZoneC);
        _gpuTempMax = Max(_gpuTempMax, summary.GpuC);
        _hottestMax = Max(_hottestMax, summary.HottestC);
        _fanMax = Max(_fanMax, summary.FanMaxRpm);
    }

    /// <summary>Throws away the part-filled row, e.g. after the PC slept.</summary>
    public void Discard() => Reset();

    /// <summary>Deletes daily files from before the cut-off day.</summary>
    public int Prune(DateTimeOffset olderThan)
    {
        if (!Directory.Exists(Folder))
        {
            return 0;
        }

        var cutoff = olderThan.ToString(Formats.Date, CultureInfo.InvariantCulture);
        var deleted = 0;
        foreach (var file in Directory.EnumerateFiles(Folder, "perf-*.csv"))
        {
            var name = Path.GetFileNameWithoutExtension(file)["perf-".Length..];
            var day = name.Length >= 10 ? name[..10] : name;
            if (day.Length == 10 && string.CompareOrdinal(day, cutoff) < 0)
            {
                File.Delete(file);
                deleted++;
            }
        }

        return deleted;
    }

    internal static string Csv(string value) =>
        value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;

    private string BuildRow(DateTimeOffset time)
    {
        var busiest = _byName.Values
            .Select(v => (v.Name, Percent: v.Sum / _weight))
            .Where(v => v.Percent >= 0.5)
            .OrderByDescending(v => v.Percent)
            .Take(TopCount)
            .Select(v => $"{v.Name} {v.Percent.ToString("0.0", CultureInfo.InvariantCulture)}%");
        var sb = new StringBuilder();
        sb.Append(Formats.Time(time)).Append(',');
        sb.Append(F(_cpuSum / _weight)).Append(',').Append(F(_cpuMax)).Append(',');
        sb.Append(F(_interruptSum / _weight)).Append(',').Append(F(_interruptMax)).Append(',');
        sb.Append(F(_dpcSum / _weight)).Append(',');
        sb.Append(Opt(_cpuTempMax)).Append(',').Append(Opt(_gpuTempMax)).Append(',').Append(Opt(_hottestMax)).Append(',');
        sb.Append(_fanMax is { } fan ? fan.ToString("0", CultureInfo.InvariantCulture) : "").Append(',');
        sb.Append(Csv(string.Join("; ", busiest)));
        return sb.ToString();
    }

    private void Reset()
    {
        _byName.Clear();
        _windowStart = null;
        _cpuTempMax = _gpuTempMax = _hottestMax = _fanMax = null;
        _weight = _cpuSum = _cpuMax = _interruptSum = _interruptMax = _dpcSum = 0;
    }

    /// <summary>A file started by an older version has fewer columns: keep it under another name and start afresh.</summary>
    private static void MoveAsideIfOldFormat(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        string? first;
        using (var reader = new StreamReader(path))
        {
            first = reader.ReadLine();
        }

        if (first == Header)
        {
            return;
        }

        if (first is null)
        {
            // An empty file: remove it so the header gets written.
            File.Delete(path);
            return;
        }

        var stem = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + "-earlier");
        var target = stem + ".csv";
        for (var i = 2; File.Exists(target); i++)
        {
            target = $"{stem}{i}.csv";
        }

        File.Move(path, target);
    }

    private static double? Max(double? a, double? b) => a is null ? b : b is null ? a : Math.Max(a.Value, b.Value);

    private static string Opt(double? v) => v is { } x ? F(x) : "";

    private static string F(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
}
