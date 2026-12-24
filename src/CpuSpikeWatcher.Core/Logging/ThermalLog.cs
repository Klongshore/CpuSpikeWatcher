using System.Text.Json;
using CpuSpikeWatcher.Core.Reporting;
using CpuSpikeWatcher.Core.Settings;
using CpuSpikeWatcher.Core.Thermal;

namespace CpuSpikeWatcher.Core.Logging;

/// <summary>
/// Heat and fan events with no CPU spike, in heat.jsonl (read back by the app) and heat.txt (readable). Like the
/// spike log, an event is written when found and again when it ends; reading keeps the newest line per event.
/// </summary>
public sealed class ThermalLog
{
    public const string JsonFileName = "heat.jsonl";
    public const string TextFileName = "heat.txt";

    private static readonly JsonSerializerOptions LineOptions = new(JsonStore.Options) { WriteIndented = false };
    private readonly object _gate = new();

    public ThermalLog(string folder)
    {
        Folder = folder;
    }

    public string Folder { get; }
    public string JsonPath => Path.Combine(Folder, JsonFileName);
    public string TextPath => Path.Combine(Folder, TextFileName);

    public void WriteDetected(ThermalEvent e) => Write(e, ThermalText.Format(e));

    public void WriteEnded(ThermalEvent e) => Write(e, ThermalText.FormatEnd(e) + Environment.NewLine);

    public IReadOnlyList<ThermalEvent> ReadRecent(int max = 500)
    {
        lock (_gate)
        {
            if (!File.Exists(JsonPath))
            {
                return [];
            }

            var byId = new Dictionary<Guid, ThermalEvent>();
            foreach (var line in File.ReadLines(JsonPath))
            {
                if (TryParse(line) is { } e)
                {
                    byId[e.Id] = e;
                }
            }

            return byId.Values.OrderByDescending(e => e.StartedAt).Take(max).ToList();
        }
    }

    /// <summary>Drops events older than the cut-off; heat.txt is renamed to heat-old.txt past the size limit.</summary>
    public void Prune(DateTimeOffset olderThan, long maxTextBytes = 20 * 1024 * 1024)
    {
        lock (_gate)
        {
            if (File.Exists(JsonPath))
            {
                var keep = File.ReadLines(JsonPath)
                    .Where(l => TryParse(l) is { } e && (e.EndedAt ?? e.StartedAt) >= olderThan)
                    .ToList();
                var temp = JsonPath + ".tmp";
                File.WriteAllLines(temp, keep);
                File.Move(temp, JsonPath, overwrite: true);
            }

            var text = new FileInfo(TextPath);
            if (text.Exists && text.Length > maxTextBytes)
            {
                File.Move(TextPath, Path.Combine(Folder, "heat-old.txt"), overwrite: true);
            }
        }
    }

    private void Write(ThermalEvent e, string text)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Folder);
            File.AppendAllText(JsonPath, JsonSerializer.Serialize(e, LineOptions) + Environment.NewLine);
            File.AppendAllText(TextPath, text + Environment.NewLine);
        }
    }

    private static ThermalEvent? TryParse(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ThermalEvent>(line, LineOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
