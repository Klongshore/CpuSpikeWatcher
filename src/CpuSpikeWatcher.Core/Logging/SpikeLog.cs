using System.Text.Json;
using CpuSpikeWatcher.Core.Investigation;
using CpuSpikeWatcher.Core.Reporting;
using CpuSpikeWatcher.Core.Settings;

namespace CpuSpikeWatcher.Core.Logging;

/// <summary>
/// Keeps every spike in two files: spikes.jsonl (one JSON record per line, read back by the app) and spikes.txt
/// (the readable report). A spike is written when it's found and again when it ends; reading keeps the newest
/// line for each spike.
/// </summary>
public sealed class SpikeLog
{
    public const string JsonFileName = "spikes.jsonl";
    public const string TextFileName = "spikes.txt";

    private static readonly JsonSerializerOptions LineOptions = new(JsonStore.Options) { WriteIndented = false };
    private readonly object _gate = new();

    public SpikeLog(string folder)
    {
        Folder = folder;
    }

    public string Folder { get; }
    public string JsonPath => Path.Combine(Folder, JsonFileName);
    public string TextPath => Path.Combine(Folder, TextFileName);

    public void WriteDetected(SpikeRecord record)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Folder);
            File.AppendAllText(JsonPath, JsonSerializer.Serialize(record, LineOptions) + Environment.NewLine);
            File.AppendAllText(TextPath, ReportFormatter.Format(record) + Environment.NewLine);
        }
    }

    public void WriteEnded(SpikeRecord record)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Folder);
            File.AppendAllText(JsonPath, JsonSerializer.Serialize(record, LineOptions) + Environment.NewLine);
            File.AppendAllText(TextPath, ReportFormatter.FormatEnd(record) + Environment.NewLine + Environment.NewLine);
        }
    }

    /// <summary>Saves a later addition to a spike (how the heat and fans settled after it), with one line in spikes.txt.</summary>
    public void WriteAfter(SpikeRecord record)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Folder);
            File.AppendAllText(JsonPath, JsonSerializer.Serialize(record, LineOptions) + Environment.NewLine);
            File.AppendAllText(TextPath, ReportFormatter.FormatAfter(record) + Environment.NewLine + Environment.NewLine);
        }
    }

    /// <summary>The newest <paramref name="max"/> spikes, newest first. Damaged lines are skipped.</summary>
    public IReadOnlyList<SpikeRecord> ReadRecent(int max = 1000)
    {
        lock (_gate)
        {
            if (!File.Exists(JsonPath))
            {
                return [];
            }

            var byId = new Dictionary<Guid, SpikeRecord>();
            foreach (var line in File.ReadLines(JsonPath))
            {
                if (TryParse(line) is { } record)
                {
                    byId[record.Id] = record;
                }
            }

            return byId.Values.OrderByDescending(r => r.StartedAt).Take(max).ToList();
        }
    }

    /// <summary>
    /// Drops spikes older than the cut-off from spikes.jsonl. spikes.txt is renamed to spikes-old.txt once it
    /// grows past <paramref name="maxTextBytes"/>, replacing any older one.
    /// </summary>
    public void Prune(DateTimeOffset olderThan, long maxTextBytes = 20 * 1024 * 1024)
    {
        lock (_gate)
        {
            if (File.Exists(JsonPath))
            {
                var keep = File.ReadLines(JsonPath)
                    .Where(l => TryParse(l) is { } r && (r.EndedAt ?? r.StartedAt) >= olderThan)
                    .ToList();
                var temp = JsonPath + ".tmp";
                File.WriteAllLines(temp, keep);
                File.Move(temp, JsonPath, overwrite: true);
            }

            var text = new FileInfo(TextPath);
            if (text.Exists && text.Length > maxTextBytes)
            {
                File.Move(TextPath, Path.Combine(Folder, "spikes-old.txt"), overwrite: true);
            }
        }
    }

    private static SpikeRecord? TryParse(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<SpikeRecord>(line, LineOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
