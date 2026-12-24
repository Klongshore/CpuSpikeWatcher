using System.Text;
using CpuSpikeWatcher.Core.Knowledge;
using CpuSpikeWatcher.Core.Thermal;

namespace CpuSpikeWatcher.Core.Reporting;

/// <summary>Words for temperatures, fans and heat events.</summary>
public static class ThermalText
{
    public static readonly TimeSpan BeforeWindow = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan AfterWindow = TimeSpan.FromSeconds(30);

    /// <summary>"CPU 62 °C · GPU 48 °C · fans 2,400 RPM" for one moment.</summary>
    public static string Summary(ThermalSummary s)
    {
        var parts = new List<string>();
        if (s.CpuC is not null)
        {
            parts.Add("CPU " + Formats.Celsius(s.CpuC));
        }
        else if (s.ZoneC is not null)
        {
            parts.Add("thermal zone " + Formats.Celsius(s.ZoneC));
        }

        if (s.GpuC is not null)
        {
            parts.Add("GPU " + Formats.Celsius(s.GpuC));
        }

        if (s.Fans.Count > 0)
        {
            parts.Add(s.Fans.Count == 1
                ? "fan " + Formats.Rpm(s.Fans[0].Rpm)
                : "fans " + string.Join(", ", s.Fans.Select(f => $"{f.Name} {Formats.Rpm(f.Rpm)}")));
        }

        if (s.HottestC is not null && s.HottestC > (s.WatchC ?? double.MinValue) + 0.5)
        {
            parts.Add($"hottest {s.HottestName} {Formats.Celsius(s.HottestC)}");
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : "no readings";
    }

    /// <summary>Temperatures and fans over a stretch of time: the highest when <paramref name="peak"/>, else the average.</summary>
    public static string Window(ThermalWindow w, bool peak)
    {
        var parts = new List<string>();
        if ((peak ? w.CpuMaxC : w.CpuAvgC) is { } cpu)
        {
            parts.Add("CPU " + Formats.Celsius(cpu));
        }
        else if (w.ZoneMaxC is not null)
        {
            parts.Add("thermal zone " + Formats.Celsius(w.ZoneMaxC));
        }

        if (w.GpuMaxC is not null)
        {
            parts.Add("GPU " + Formats.Celsius(w.GpuMaxC) + (peak ? "" : " at most"));
        }

        if ((peak ? w.FanMaxRpm : w.FanAvgRpm) is { } fan)
        {
            parts.Add("fans " + Formats.Rpm(fan));
        }

        return parts.Count > 0 ? string.Join(", ", parts) : "no readings";
    }

    public static string KindName(ThermalEventKind kind) => kind switch
    {
        ThermalEventKind.FanRampUp => "Fans sped up",
        ThermalEventKind.TemperatureRise => "Warmed up quickly",
        _ => "Running hot",
    };

    /// <summary>The one line for a heat or fan event: what happened and what was busiest.</summary>
    public static string EventSummary(ThermalEvent e, double thresholdPercent)
    {
        var what = e.Kind switch
        {
            ThermalEventKind.FanRampUp => $"Fans sped up from {Formats.Rpm(e.BaselineFanRpm)} to {Formats.Rpm(e.PeakFanRpm)}",
            ThermalEventKind.TemperatureRise => $"Warmed up from {Formats.Celsius(e.BaselineC)} to {Formats.Celsius(e.PeakC)}",
            _ => $"Reached {Formats.Celsius(e.PeakC)}",
        };
        var busiest = e.TopProcesses.Count > 0
            ? "busiest: " + string.Join(", ", e.TopProcesses.Take(3).Select(p => $"{p.Name} {Formats.Percent(p.Percent)}"))
            : "nothing stood out";
        return $"{what} with no program over {Formats.Percent(thresholdPercent)}; whole PC {Formats.Percent(e.TotalPercent)}, {busiest}";
    }

    /// <summary>The readable report for a heat or fan event, as shown in the window and heat.txt.</summary>
    public static string Format(ThermalEvent e)
    {
        var sb = new StringBuilder();
        var status = e.Ongoing
            ? $"for {Formats.Duration(e.Duration)} so far"
            : $"for {Formats.Duration(e.Duration)}, until {Formats.Time(e.EndedAt ?? e.StartedAt + e.Duration)}";
        sb.AppendLine($"{Formats.Time(e.StartedAt)}  {KindName(e.Kind)}, {status}");
        sb.AppendLine($"What happened: {e.Summary}");
        if (e.Before is { } before)
        {
            sb.AppendLine($"The minute before (average): {Window(before, peak: false)}");
        }

        if (e.AtDetection is { } now)
        {
            sb.AppendLine($"When it was logged: {Summary(now)}");
        }

        if (e.PeakC is not null || e.PeakFanRpm is not null)
        {
            sb.AppendLine($"Highest so far: {Formats.Celsius(e.PeakC)}, fans {Formats.Rpm(e.PeakFanRpm)}");
        }

        var context = new List<string>();
        if (e.UserIdleFor is { } idle)
        {
            context.Add(idle < TimeSpan.FromSeconds(30) ? "you were using the PC" : $"no keyboard or mouse use for {Formats.Duration(idle)}");
        }

        if (e.OnBattery is { } battery)
        {
            context.Add(battery ? "on battery" : "plugged in");
        }

        context.Add($"whole PC {Formats.Percent(e.TotalPercent)}");
        context.Add($"interrupts {Formats.Percent(e.InterruptPercent)}");
        sb.AppendLine("At the time: " + string.Join(" · ", context));
        if (e.TopProcesses.Count > 0)
        {
            sb.AppendLine("Busiest programs as it started (average):");
            foreach (var p in e.TopProcesses)
            {
                var note = KnownCulprits.ForProcess(p.Name);
                var pid = p.ProcessId < 0 ? "" : $" (PID {p.ProcessId})";
                sb.AppendLine($"  {Formats.Percent(p.Percent),6}  {p.Name}{pid}" + (note is null ? "" : "  " + note));
            }
        }

        return sb.ToString();
    }

    public static string FormatEnd(ThermalEvent e) =>
        $"{Formats.Time(e.EndedAt ?? e.StartedAt + e.Duration)}  ended: {KindName(e.Kind).ToLowerInvariant()} lasted {Formats.Duration(e.Duration)}, "
        + $"highest {Formats.Celsius(e.PeakC)}, fans up to {Formats.Rpm(e.PeakFanRpm)}"
        + (e.Ongoing ? " (still going when the watcher stopped)" : "");
}
