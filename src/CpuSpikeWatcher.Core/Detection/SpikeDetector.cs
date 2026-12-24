using CpuSpikeWatcher.Core.Sampling;

namespace CpuSpikeWatcher.Core.Detection;

/// <param name="ThresholdPercent">A process counts as busy above this share of the whole PC's CPU.</param>
/// <param name="MinimumDuration">How long it has to stay busy before it counts as a spike.</param>
/// <param name="Grace">A dip below the threshold this short doesn't end or reset a spike.</param>
public sealed record SpikeRules(double ThresholdPercent, TimeSpan MinimumDuration, TimeSpan Grace);

public enum SpikePhase
{
    /// <summary>Just went over the threshold. Used to start interrupt tracing early.</summary>
    Candidate,

    /// <summary>Has stayed over the threshold for longer than the minimum: a spike.</summary>
    Confirmed,

    /// <summary>A confirmed spike is over.</summary>
    Ended,

    /// <summary>Went back down before it lasted long enough to count.</summary>
    Dropped,
}

public sealed record SpikeEvent(SpikePhase Phase, SpikeTrack Track);

/// <summary>One process's stretch over the threshold.</summary>
public sealed class SpikeTrack
{
    private double _weightedSum;
    private double _weight;

    internal SpikeTrack(ProcessKey key, string name, DateTimeOffset start)
    {
        Key = key;
        Name = name;
        Start = start;
        LastAbove = start;
    }

    public ProcessKey Key { get; }
    public string Name { get; }
    public DateTimeOffset Start { get; }
    public DateTimeOffset LastAbove { get; private set; }
    public DateTimeOffset? ConfirmedAt { get; private set; }
    public bool IsConfirmed => ConfirmedAt is not null;
    public double PeakPercent { get; private set; }
    public double LatestPercent { get; private set; }
    public TimeSpan Duration => LastAbove - Start;

    /// <summary>Time-weighted average over the samples above the threshold.</summary>
    public double AveragePercent => _weight > 0 ? _weightedSum / _weight : PeakPercent;

    internal TimeSpan BelowFor { get; set; }

    internal void Observe(DateTimeOffset timestamp, TimeSpan interval, double percent)
    {
        LastAbove = timestamp;
        LatestPercent = percent;
        PeakPercent = Math.Max(PeakPercent, percent);
        var weight = Math.Max(interval.TotalSeconds, 0.001);
        _weightedSum += percent * weight;
        _weight += weight;
        BelowFor = TimeSpan.Zero;
    }

    internal void Confirm(DateTimeOffset at) => ConfirmedAt = at;
}

/// <summary>
/// Watches each sample for processes over the threshold and reports when one stays there longer than the
/// minimum. Not thread-safe; feed it from one thread.
/// </summary>
public sealed class SpikeDetector
{
    /// <summary>Samples never arrive exactly on time, so a dip is allowed this much slack on top of the grace.</summary>
    internal static readonly TimeSpan Jitter = TimeSpan.FromMilliseconds(250);

    private readonly Dictionary<ProcessKey, SpikeTrack> _tracks = new();

    public SpikeDetector(SpikeRules rules)
    {
        Rules = rules;
    }

    public SpikeRules Rules { get; set; }

    public IReadOnlyCollection<SpikeTrack> Active => _tracks.Values;

    public IReadOnlyList<SpikeEvent> Process(UsageSample sample)
    {
        var events = new List<SpikeEvent>();
        var busy = new HashSet<ProcessKey>();
        foreach (var p in sample.Processes)
        {
            if (p.Percent <= Rules.ThresholdPercent)
            {
                continue;
            }

            busy.Add(p.Key);
            if (!_tracks.TryGetValue(p.Key, out var track))
            {
                track = new SpikeTrack(p.Key, p.Name, sample.Timestamp - sample.Interval);
                _tracks.Add(p.Key, track);
                events.Add(new SpikeEvent(SpikePhase.Candidate, track));
            }

            track.Observe(sample.Timestamp, sample.Interval, p.Percent);
            if (!track.IsConfirmed && track.Duration > Rules.MinimumDuration)
            {
                track.Confirm(sample.Timestamp);
                events.Add(new SpikeEvent(SpikePhase.Confirmed, track));
            }
        }

        foreach (var track in _tracks.Values.Where(t => !busy.Contains(t.Key)).ToList())
        {
            track.BelowFor += sample.Interval;
            if (track.BelowFor > Rules.Grace + Jitter)
            {
                _tracks.Remove(track.Key);
                events.Add(new SpikeEvent(track.IsConfirmed ? SpikePhase.Ended : SpikePhase.Dropped, track));
            }
        }

        return events;
    }

    /// <summary>Ends everything at once, e.g. when the PC slept or the watcher stops.</summary>
    public IReadOnlyList<SpikeEvent> EndAll()
    {
        var events = _tracks.Values
            .Select(t => new SpikeEvent(t.IsConfirmed ? SpikePhase.Ended : SpikePhase.Dropped, t))
            .ToList();
        _tracks.Clear();
        return events;
    }
}
