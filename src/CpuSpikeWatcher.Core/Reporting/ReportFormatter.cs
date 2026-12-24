using System.Text;
using CpuSpikeWatcher.Core.Investigation;

namespace CpuSpikeWatcher.Core.Reporting;

/// <summary>The human-readable report for one spike, as it appears in the window and in spikes.txt.</summary>
public static class ReportFormatter
{
    public static string Format(SpikeRecord r)
    {
        var sb = new StringBuilder();
        var status = r.Ongoing
            ? $"for {Formats.Duration(r.Duration)} so far"
            : $"for {Formats.Duration(r.Duration)}, until {Formats.Time(r.EndedAt ?? r.StartedAt + r.Duration)}";
        sb.AppendLine($"{Formats.Time(r.StartedAt)}  {r.ProcessName} (PID {Pid(r)})  peak {Formats.Percent(r.PeakPercent)}, average {Formats.Percent(r.AveragePercent)}, {status}");
        sb.AppendLine($"What it was: {r.Summary}");
        if (!string.IsNullOrWhiteSpace(r.Explanation))
        {
            sb.AppendLine($"About it: {r.Explanation}");
        }

        if (r.Interrupts is { } interrupts)
        {
            AppendInterrupts(sb, interrupts);
        }

        if (r.Kind == SpikeKind.SystemProcess)
        {
            AppendKernelThreads(sb, r);
        }

        if (r.Process is { } p)
        {
            AppendProcess(sb, p);
        }

        if (r.Context is { } c)
        {
            AppendContext(sb, c);
        }

        if (r.Thermal is { } t)
        {
            AppendThermal(sb, t);
        }

        return sb.ToString();
    }

    /// <summary>One line for the end of a spike, added to spikes.txt when it finishes.</summary>
    public static string FormatEnd(SpikeRecord r) =>
        $"{Formats.Time(r.EndedAt ?? r.StartedAt + r.Duration)}  ended: {r.ProcessName} (PID {Pid(r)}) lasted {Formats.Duration(r.Duration)}, peak {Formats.Percent(r.PeakPercent)}, average {Formats.Percent(r.AveragePercent)}"
        + (r.Ongoing ? " (still running when the watcher stopped)" : "")
        + (r.Thermal?.During is { } during ? "; during it: " + ThermalText.Window(during, peak: true) : "");

    /// <summary>One line added to spikes.txt half a minute after a spike ends, with how the heat and fans settled.</summary>
    public static string FormatAfter(SpikeRecord r) =>
        $"{Formats.Time((r.EndedAt ?? r.StartedAt + r.Duration) + ThermalText.AfterWindow)}  after: {r.ProcessName} (PID {Pid(r)}), "
        + $"{Formats.Duration(ThermalText.AfterWindow)} after it ended: "
        + (r.Thermal?.After is { } after ? ThermalText.Window(after, peak: false) : "no temperature readings");

    private static string Pid(SpikeRecord r) => r.ProcessId < 0 ? "none" : r.ProcessId.ToString();

    private static void AppendInterrupts(StringBuilder sb, InterruptBreakdown b)
    {
        if (b.Drivers.Count == 0)
        {
            sb.AppendLine($"Drivers: {b.Problem ?? "no driver stood out while tracing."}");
            return;
        }

        sb.AppendLine($"Drivers while tracing ({Formats.Duration(b.Traced)}; interrupts and DPCs used {Formats.Percent(b.TracedPercent)} of the whole PC's CPU):");
        foreach (var d in b.Drivers)
        {
            sb.AppendLine($"  {d.Module,-18} {Formats.Percent(d.Percent),6}  (DPC {Formats.Percent(d.DpcPercent)}, ISR {Formats.Percent(d.IsrPercent)}; {Formats.Count(d.DpcCount)} DPCs, {Formats.Count(d.IsrCount)} ISRs; longest {Formats.Micros(d.LongestMicroseconds)})");
            AppendDriverDetails(sb, d.Details, "      ");
        }

        if (b.EventsLost > 0)
        {
            sb.AppendLine($"  Windows dropped {Formats.Count(b.EventsLost)} events while tracing, so the numbers are a little low.");
        }

        if (b.Problem is not null)
        {
            sb.AppendLine($"  Note: {b.Problem}");
        }
    }

    private static void AppendKernelThreads(StringBuilder sb, SpikeRecord r)
    {
        if (r.KernelThreads.Count == 0)
        {
            sb.AppendLine($"Busiest kernel threads: {r.KernelThreadsProblem ?? "none stood out."}");
            return;
        }

        sb.AppendLine("Busiest kernel threads:");
        foreach (var t in r.KernelThreads)
        {
            sb.AppendLine($"  thread {t.ThreadId,-7} {Formats.Percent(t.Percent),6}  {t.Module ?? "(unknown driver)"}");
            AppendDriverDetails(sb, t.Details, "      ");
        }
    }

    private static void AppendDriverDetails(StringBuilder sb, DriverDetails? d, string indent)
    {
        if (d is null)
        {
            return;
        }

        var line = new List<string>();
        if (!string.IsNullOrWhiteSpace(d.Description))
        {
            line.Add(d.Description!);
        }

        if (!string.IsNullOrWhiteSpace(d.Company))
        {
            line.Add(d.Company!);
        }

        if (!string.IsNullOrWhiteSpace(d.Version))
        {
            line.Add("version " + d.Version);
        }

        if (!string.IsNullOrWhiteSpace(d.ServiceName))
        {
            line.Add("service " + d.ServiceName);
        }

        if (line.Count > 0)
        {
            sb.AppendLine(indent + string.Join(" · ", line));
        }

        if (d.Devices.Count > 0)
        {
            sb.AppendLine(indent + "Devices: " + string.Join("; ", d.Devices));
        }

        if (!string.IsNullOrWhiteSpace(d.Path))
        {
            sb.AppendLine(indent + "File: " + d.Path);
        }
    }

    private static void AppendProcess(StringBuilder sb, ProcessDetails p)
    {
        sb.AppendLine("Process:");
        Line(sb, "File", p.Path);
        Line(sb, "Description", p.Description);
        Line(sb, "Company", p.Company);
        Line(sb, "Product", JoinNonEmpty(" ", p.Product, p.Version is null ? null : "version " + p.Version));
        Line(sb, "Signed by", JoinNonEmpty(" · ", p.Signer, p.Signature));
        Line(sb, "Command line", p.CommandLine);
        Line(sb, "Started", p.StartedAt is { } s ? Formats.Time(s) : null);
        Line(sb, "Runs as", p.UserName);
        if (p.ParentProcessId is { } ppid)
        {
            Line(sb, "Started by", JoinNonEmpty(" ", p.ParentName ?? "(no longer running)", $"(PID {ppid})", p.ParentPath));
        }

        Line(sb, "App package", p.PackageName);
        Line(sb, "Window", p.WindowTitle);
        if (p.Services.Count > 0)
        {
            Line(sb, "Services", string.Join("; ", p.Services.Select(s => $"{s.DisplayName} ({s.Name})")));
        }

        if (p.HotThreads.Count > 0)
        {
            sb.AppendLine("  Busiest threads:");
            foreach (var t in p.HotThreads)
            {
                var where = t.StartSymbol ?? t.StartModule ?? "(start address unknown)";
                var desc = string.IsNullOrWhiteSpace(t.Description) ? "" : $"  \"{t.Description}\"";
                sb.AppendLine($"    thread {t.ThreadId,-7} {Formats.Percent(t.Percent),6}  {where}{desc}");
            }
        }

        foreach (var problem in p.Problems)
        {
            sb.AppendLine("  Couldn't read: " + problem);
        }
    }

    private static void AppendContext(StringBuilder sb, SpikeContext c)
    {
        var parts = new List<string>();
        if (c.UserIdleFor is { } idle)
        {
            parts.Add(idle < TimeSpan.FromSeconds(30) ? "you were using the PC" : $"no keyboard or mouse use for {Formats.Duration(idle)}");
        }

        if (c.OnBattery is { } battery)
        {
            parts.Add(battery ? "on battery" : "plugged in");
        }

        parts.Add($"whole PC {Formats.Percent(c.TotalPercent)}");
        parts.Add($"interrupts {Formats.Percent(c.InterruptPercent)}");
        if (c.OtherBusy.Count > 0)
        {
            parts.Add("also busy: " + string.Join(", ", c.OtherBusy.Select(o => $"{o.Name} {Formats.Percent(o.Percent)}")));
        }

        sb.AppendLine("At the time: " + string.Join(" · ", parts));
    }

    private static void AppendThermal(StringBuilder sb, Thermal.SpikeThermal t)
    {
        sb.AppendLine("Heat and fans:");
        if (t.Before is { } before)
        {
            sb.AppendLine($"  {Formats.Duration(ThermalText.BeforeWindow)} before (average): {ThermalText.Window(before, peak: false)}");
        }

        if (t.AtDetection is { } now)
        {
            sb.AppendLine($"  When it was logged: {ThermalText.Summary(now)}");
        }

        if (t.During is { } during)
        {
            sb.AppendLine($"  During it (highest): {ThermalText.Window(during, peak: true)}");
        }

        if (t.After is { } after)
        {
            sb.AppendLine($"  {Formats.Duration(ThermalText.AfterWindow)} after it ended (average): {ThermalText.Window(after, peak: false)}");
        }
    }

    private static void Line(StringBuilder sb, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            sb.AppendLine($"  {label}: {value}");
        }
    }

    private static string? JoinNonEmpty(string separator, params string?[] parts)
    {
        var list = parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        return list.Count == 0 ? null : string.Join(separator, list);
    }
}
