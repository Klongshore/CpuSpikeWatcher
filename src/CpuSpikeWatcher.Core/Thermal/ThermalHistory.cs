namespace CpuSpikeWatcher.Core.Thermal;

/// <summary>The last few minutes of thermal summaries, oldest first. Not thread-safe; the watcher locks around it.</summary>
public sealed class ThermalHistory
{
    private readonly List<ThermalSummary> _items = [];

    public ThermalHistory(TimeSpan keep)
    {
        Keep = keep;
    }

    public TimeSpan Keep { get; }
    public ThermalSummary? Latest => _items.Count > 0 ? _items[^1] : null;
    public int Count => _items.Count;
    public IReadOnlyList<ThermalSummary> Items => _items;

    public void Add(ThermalSummary summary)
    {
        if (_items.Count > 0 && summary.Timestamp < _items[^1].Timestamp)
        {
            // The clock went backwards (e.g. a time sync): start again rather than mix up the order.
            _items.Clear();
        }

        _items.Add(summary);
        var cutoff = summary.Timestamp - Keep;
        var old = _items.FindIndex(s => s.Timestamp >= cutoff);
        if (old > 0)
        {
            _items.RemoveRange(0, old);
        }
    }

    public void Clear() => _items.Clear();

    public ThermalWindow? Window(DateTimeOffset from, DateTimeOffset to) => ThermalSummarizer.Window(_items, from, to);

    /// <summary>The lowest watched temperature from <paramref name="from"/> up to (not including) <paramref name="before"/>.</summary>
    public double? MinWatchC(DateTimeOffset from, DateTimeOffset before)
    {
        var values = _items.Where(s => s.Timestamp >= from && s.Timestamp < before && s.WatchC is not null).Select(s => s.WatchC!.Value).ToList();
        return values.Count > 0 ? values.Min() : null;
    }

    /// <summary>The lowest top fan speed from <paramref name="from"/> up to (not including) <paramref name="before"/>.</summary>
    public double? MinFanRpm(DateTimeOffset from, DateTimeOffset before)
    {
        var values = _items.Where(s => s.Timestamp >= from && s.Timestamp < before && s.FanMaxRpm is not null).Select(s => s.FanMaxRpm!.Value).ToList();
        return values.Count > 0 ? values.Min() : null;
    }
}
