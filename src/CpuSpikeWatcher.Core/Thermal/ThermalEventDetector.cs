namespace CpuSpikeWatcher.Core.Thermal;

/// <summary>When heat or fan speed counts as worth logging.</summary>
public sealed record ThermalRules(
    double HighTemperatureC,
    TimeSpan HighTemperatureFor,
    double FanRiseRpm,
    TimeSpan FanRiseFor,
    double TemperatureRiseC = 15)
{
    /// <summary>How far back to look for the fans' resting speed.</summary>
    public static readonly TimeSpan BaselineWindow = TimeSpan.FromSeconds(60);

    /// <summary>How long things must be back to normal before an event ends.</summary>
    public static readonly TimeSpan CoolDown = TimeSpan.FromSeconds(10);

    /// <summary>A dip this short doesn't reset the clock while waiting to confirm.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(3);

    /// <summary>A high-temperature event ends once it's this far under the limit.</summary>
    public const double TemperatureHysteresisC = 3;
}

public enum ThermalPhase
{
    Confirmed,
    Ended,
    Dropped,
}

public sealed class ThermalTrack
{
    internal ThermalTrack(ThermalEventKind kind, DateTimeOffset start, double? baselineFanRpm, double? baselineC = null)
    {
        Kind = kind;
        Start = start;
        LastAbove = start;
        BaselineFanRpm = baselineFanRpm;
        BaselineC = baselineC;
    }

    public ThermalEventKind Kind { get; }
    public DateTimeOffset Start { get; }
    public DateTimeOffset LastAbove { get; internal set; }
    public DateTimeOffset? ConfirmedAt { get; internal set; }
    public bool IsConfirmed => ConfirmedAt is not null;
    public double? BaselineFanRpm { get; }
    public double? BaselineC { get; }
    public double? PeakC { get; internal set; }
    public double? PeakFanRpm { get; internal set; }
    public TimeSpan Duration => LastAbove - Start;

    /// <summary>Set by the watcher when the event happened during a CPU spike and so isn't logged.</summary>
    public bool Suppressed { get; set; }

    internal DateTimeOffset? BelowSince { get; set; }
}

public sealed record ThermalTrackEvent(ThermalPhase Phase, ThermalTrack Track);

/// <summary>
/// Finds two things in the stream of thermal summaries: the watched temperature staying at or above a limit,
/// and the fans speeding up well above where they were resting in the last minute.
/// </summary>
public sealed class ThermalEventDetector
{
    private ThermalTrack? _heat;
    private ThermalTrack? _fan;
    private ThermalTrack? _rise;

    public ThermalEventDetector(ThermalRules rules)
    {
        Rules = rules;
    }

    public ThermalRules Rules { get; set; }

    public IEnumerable<ThermalTrack> Active => new[] { _heat, _fan, _rise }.Where(t => t is not null)!;

    /// <summary>
    /// Feeds one summary. <paramref name="history"/> holds the summaries before this one (used for the fans'
    /// resting speed); the caller adds <paramref name="summary"/> to it afterwards.
    /// </summary>
    public IReadOnlyList<ThermalTrackEvent> Process(ThermalSummary summary, ThermalHistory history)
    {
        var events = new List<ThermalTrackEvent>();
        var now = summary.Timestamp;

        // Heat.
        var temp = summary.WatchC;
        if (_heat is null)
        {
            if (temp >= Rules.HighTemperatureC)
            {
                _heat = new ThermalTrack(ThermalEventKind.HighTemperature, now, null) { PeakC = temp, PeakFanRpm = summary.FanMaxRpm };
            }
        }
        else
        {
            Step(ref _heat, now, temp >= Rules.HighTemperatureC, temp is null || temp < Rules.HighTemperatureC - ThermalRules.TemperatureHysteresisC, Rules.HighTemperatureFor, summary, events);
        }

        // Fans.
        var rpm = summary.FanMaxRpm;
        if (_fan is null)
        {
            var baseline = history.MinFanRpm(now - ThermalRules.BaselineWindow, now);
            if (rpm is not null && baseline is not null && rpm >= baseline + Rules.FanRiseRpm)
            {
                _fan = new ThermalTrack(ThermalEventKind.FanRampUp, now, baseline) { PeakC = temp, PeakFanRpm = rpm };
            }
        }
        else
        {
            var baseline = _fan.BaselineFanRpm ?? 0;
            Step(ref _fan, now, rpm >= baseline + Rules.FanRiseRpm, rpm is null || rpm < baseline + (Rules.FanRiseRpm / 2), Rules.FanRiseFor, summary, events);
        }

        // Quick warming (fans usually follow it).
        if (_rise is null)
        {
            var baseline = history.MinWatchC(now - ThermalRules.BaselineWindow, now);
            if (temp is not null && baseline is not null && temp >= baseline + Rules.TemperatureRiseC)
            {
                _rise = new ThermalTrack(ThermalEventKind.TemperatureRise, now, null, baseline) { PeakC = temp, PeakFanRpm = rpm };
            }
        }
        else
        {
            var baseline = _rise.BaselineC ?? 0;
            Step(ref _rise, now, temp >= baseline + Rules.TemperatureRiseC, temp is null || temp < baseline + (Rules.TemperatureRiseC / 2), Rules.FanRiseFor, summary, events);
        }

        return events;
    }

    /// <summary>Ends whatever is open (on exit, or when the PC slept).</summary>
    public IReadOnlyList<ThermalTrackEvent> EndAll()
    {
        var events = Active.Select(t => new ThermalTrackEvent(t.IsConfirmed ? ThermalPhase.Ended : ThermalPhase.Dropped, t)).ToList();
        _heat = null;
        _fan = null;
        _rise = null;
        return events;
    }

    private static void Step(
        ref ThermalTrack? track,
        DateTimeOffset now,
        bool above,
        bool clearlyBelow,
        TimeSpan confirmAfter,
        ThermalSummary summary,
        List<ThermalTrackEvent> events)
    {
        var t = track!;
        if (summary.WatchC is { } c)
        {
            t.PeakC = Math.Max(t.PeakC ?? c, c);
        }

        if (summary.FanMaxRpm is { } r)
        {
            t.PeakFanRpm = Math.Max(t.PeakFanRpm ?? r, r);
        }

        if (above)
        {
            t.LastAbove = now;
            t.BelowSince = null;
            if (!t.IsConfirmed && now - t.Start >= confirmAfter)
            {
                t.ConfirmedAt = now;
                events.Add(new ThermalTrackEvent(ThermalPhase.Confirmed, t));
            }

            return;
        }

        if (!t.IsConfirmed)
        {
            // Waiting to confirm: a short dip is forgiven, a longer one drops it.
            if (now - t.LastAbove > ThermalRules.Grace)
            {
                events.Add(new ThermalTrackEvent(ThermalPhase.Dropped, t));
                track = null;
            }

            return;
        }

        if (!clearlyBelow)
        {
            // Between the trigger and the reset level: still going, but not refreshing LastAbove.
            t.BelowSince = null;
            return;
        }

        t.BelowSince ??= now;
        if (now - t.BelowSince.Value >= ThermalRules.CoolDown)
        {
            events.Add(new ThermalTrackEvent(ThermalPhase.Ended, t));
            track = null;
        }
    }
}
