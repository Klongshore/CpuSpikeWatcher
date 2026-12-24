using CpuSpikeWatcher.Core.Investigation;
using CpuSpikeWatcher.Core.Knowledge;

namespace CpuSpikeWatcher.Core.Reporting;

/// <summary>Writes the one-line "what it was" and the plain-English note for a spike.</summary>
public static class SpikeSummarizer
{
    public static SpikeRecord Summarize(SpikeRecord record) => record with
    {
        Summary = SummaryFor(record),
        Explanation = ExplanationFor(record),
    };

    public static string SummaryFor(SpikeRecord r) => r.Kind switch
    {
        SpikeKind.Interrupts => InterruptsSummary(r.Interrupts),
        SpikeKind.SystemProcess => SystemSummary(r),
        _ => ProcessSummary(r.ProcessName, r.Process),
    };

    public static string? ExplanationFor(SpikeRecord r)
    {
        var notes = new List<string>();
        switch (r.Kind)
        {
            case SpikeKind.Interrupts:
                AddIfAny(notes, r.Interrupts?.Drivers.FirstOrDefault()?.Note);
                break;
            case SpikeKind.SystemProcess:
                AddIfAny(notes, r.KernelThreads.FirstOrDefault()?.Note);
                AddIfAny(notes, KnownCulprits.ForProcess("System"));
                break;
            default:
                AddIfAny(notes, KnownCulprits.ForProcess(r.ProcessName));
                foreach (var s in r.Process?.Services ?? [])
                {
                    var note = KnownCulprits.ForService(s.Name);
                    if (note is not null)
                    {
                        notes.Add($"{s.Name}: {note}");
                    }
                }

                break;
        }

        return notes.Count == 0 ? null : string.Join(" ", notes);
    }

    public static string DriverLabel(string module, DriverDetails? d)
    {
        var parts = new List<string>();
        var device = d?.Devices.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(device))
        {
            parts.Add(d!.Devices.Count > 1 ? $"{device} (+{d.Devices.Count - 1} more)" : device);
        }
        else if (!string.IsNullOrWhiteSpace(d?.Description))
        {
            parts.Add(d!.Description!);
        }

        if (!string.IsNullOrWhiteSpace(d?.Company))
        {
            parts.Add(d!.Company!);
        }

        return parts.Count == 0 ? module : $"{module} ({string.Join(", ", parts)})";
    }

    private static string InterruptsSummary(InterruptBreakdown? b)
    {
        if (b is null)
        {
            return "System interrupts (drivers weren't traced)";
        }

        if (b.Problem is not null && b.Drivers.Count == 0)
        {
            return "System interrupts (driver unknown: " + b.Problem.TrimEnd('.') + ")";
        }

        var top = b.Drivers.FirstOrDefault();
        if (top is null)
        {
            return "System interrupts (no driver stood out while tracing)";
        }

        var text = "System interrupts from " + DriverLabel(top.Module, top.Details);
        if (b.Drivers.Count > 1 && b.Drivers[1].Percent >= top.Percent * 0.5)
        {
            text += " and " + b.Drivers[1].Module;
        }

        return text;
    }

    private static string SystemSummary(SpikeRecord r)
    {
        var top = r.KernelThreads.FirstOrDefault(t => t.Module is not null);
        return top is null
            ? "System process (Windows kernel and drivers; busiest driver unknown)"
            : "System process, busiest driver " + DriverLabel(top.Module!, top.Details);
    }

    private static string ProcessSummary(string name, ProcessDetails? d)
    {
        var exe = name;
        if (d is null)
        {
            return exe;
        }

        var services = d.Services;
        if (services.Count > 0)
        {
            var listed = string.Join(", ", services.Take(3).Select(s => $"{s.DisplayName} ({s.Name})"));
            if (services.Count > 3)
            {
                listed += $" and {services.Count - 3} more";
            }

            return $"{exe} running {(services.Count == 1 ? "service" : "services")} {listed}";
        }

        var label = exe;
        var extra = new List<string>();
        if (!string.IsNullOrWhiteSpace(d.Description) && !string.Equals(Path.GetFileNameWithoutExtension(exe), d.Description, StringComparison.OrdinalIgnoreCase))
        {
            extra.Add(d.Description!);
        }

        if (!string.IsNullOrWhiteSpace(d.Company))
        {
            extra.Add(d.Company!);
        }

        if (extra.Count > 0)
        {
            label += $" ({string.Join(", ", extra)})";
        }

        var hot = d.HotThreads.FirstOrDefault();
        var total = d.HotThreads.Sum(t => t.Percent);
        if (hot?.StartModule is not null
            && total > 0
            && hot.Percent >= total * 0.5
            && !string.Equals(hot.StartModule, Path.GetFileName(d.Path ?? exe), StringComparison.OrdinalIgnoreCase))
        {
            label += $", busiest code in {hot.StartModule}";
        }

        return label;
    }

    private static void AddIfAny(List<string> notes, string? note)
    {
        if (!string.IsNullOrWhiteSpace(note))
        {
            notes.Add(note);
        }
    }
}
