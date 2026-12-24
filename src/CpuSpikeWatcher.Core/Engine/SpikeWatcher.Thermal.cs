using CpuSpikeWatcher.Core.Investigation;
using CpuSpikeWatcher.Core.Logging;
using CpuSpikeWatcher.Core.Reporting;
using CpuSpikeWatcher.Core.Sampling;
using CpuSpikeWatcher.Core.Thermal;

namespace CpuSpikeWatcher.Core.Engine;

/// <summary>The heat and fan side of the watcher: readings come in from a timer of their own via <see cref="RecordThermal"/>.</summary>
public sealed partial class SpikeWatcher
{
    public const int RecentThermalLimit = 500;

    /// <summary>Heat or fans that change within this long of a CPU spike are put down to the spike and not logged again.</summary>
    public static readonly TimeSpan CpuSpikeCoversThermal = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan CpuHistoryKeep = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan TopProcessesLeadIn = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AfterGiveUp = TimeSpan.FromMinutes(3);

    private readonly ThermalHistory _thermal = new(TimeSpan.FromMinutes(20));
    private readonly ThermalEventDetector _thermalDetector;
    private readonly ThermalLog _thermalLog;
    private readonly List<ThermalEvent> _recentThermal;
    private readonly Dictionary<ThermalEventKind, ThermalEvent> _openThermal = new();
    private readonly List<(Guid Id, DateTimeOffset EndedAt)> _awaitingAfter = [];
    private readonly Queue<UsageSample> _cpuHistory = new();
    private DateTimeOffset _lastCpuBusy = DateTimeOffset.MinValue;

    /// <summary>The latest temperatures and fans, worked out from the latest readings.</summary>
    public ThermalSummary? LatestThermal { get; private set; }

    /// <summary>Every sensor from the latest reading, for the window's sensor list.</summary>
    public IReadOnlyList<SensorReading> LatestReadings { get; private set; } = [];

    /// <summary>Raised on the thermal timer's thread after every reading.</summary>
    public event Action<ThermalSummary>? ThermalSampled;

    /// <summary>Raised when the fans speed up or the PC runs hot with no CPU spike to explain it.</summary>
    public event Action<ThermalEvent>? ThermalEventDetected;

    public event Action<ThermalEvent>? ThermalEventEnded;

    /// <summary>Raised when a logged spike gains more detail later (how the heat and fans settled after it).</summary>
    public event Action<SpikeRecord>? SpikeUpdated;

    public IReadOnlyList<ThermalEvent> RecentThermal
    {
        get
        {
            lock (_gate)
            {
                return _recentThermal.ToList();
            }
        }
    }

    /// <summary>The thermal summaries of the last few minutes, oldest first, for the chart.</summary>
    public IReadOnlyList<ThermalSummary> ThermalHistory
    {
        get
        {
            lock (_gate)
            {
                return _thermal.Items.ToList();
            }
        }
    }

    /// <summary>Takes one set of sensor readings. Safe to call from its own timer, alongside <see cref="Tick"/>.</summary>
    public void RecordThermal(DateTimeOffset now, IReadOnlyList<SensorReading> readings)
    {
        if (_disposed)
        {
            return;
        }

        var summary = ThermalSummarizer.Summarize(now, readings);
        var detected = new List<ThermalEvent>();
        var ended = new List<ThermalEvent>();
        var updated = new List<SpikeRecord>();
        lock (_gate)
        {
            if (!Settings.ThermalEnabled)
            {
                return;
            }

            LatestReadings = readings;
            LatestThermal = summary;
            var maxGap = TimeSpan.FromSeconds(Math.Max(Settings.ThermalSampleSeconds * 5, 15));
            if (_thermal.Latest is { } last && (summary.Timestamp - last.Timestamp > maxGap || summary.Timestamp < last.Timestamp))
            {
                // The PC slept or readings stopped for a while: start afresh.
                ended.AddRange(EndThermalEvents(stillGoing: false, write: false));
                _thermal.Clear();
            }

            foreach (var e in _thermalDetector.Process(summary, _thermal))
            {
                switch (e.Phase)
                {
                    case ThermalPhase.Confirmed:
                        if (summary.Timestamp - _lastCpuBusy < CpuSpikeCoversThermal
                            || (e.Track.Kind == ThermalEventKind.TemperatureRise
                                && (_openThermal.ContainsKey(ThermalEventKind.FanRampUp) || _openThermal.ContainsKey(ThermalEventKind.HighTemperature))))
                        {
                            e.Track.Suppressed = true;
                        }
                        else
                        {
                            var opened = OpenThermal(e.Track, summary);
                            _openThermal[e.Track.Kind] = opened;
                            RememberThermal(opened);
                            detected.Add(opened);
                        }

                        break;
                    case ThermalPhase.Ended when _openThermal.Remove(e.Track.Kind, out var open):
                        var final = CloseThermal(open, e.Track, stillGoing: false);
                        RememberThermal(final);
                        ended.Add(final);
                        break;
                }
            }

            _thermal.Add(summary);
            _performanceLog.AddThermal(summary);
            updated.AddRange(FillAfter(summary.Timestamp));
        }

        foreach (var e in detected)
        {
            Write(() => _thermalLog.WriteDetected(e));
            Raise(ThermalEventDetected, e);
        }

        foreach (var e in ended)
        {
            Write(() => _thermalLog.WriteEnded(e));
            Raise(ThermalEventEnded, e);
        }

        foreach (var r in updated)
        {
            Write(() => _spikeLog.WriteAfter(r));
            Raise(SpikeUpdated, r);
        }

        Raise(ThermalSampled, summary);
    }

    private SpikeThermal? ThermalAtStart(DateTimeOffset start)
    {
        if (_thermal.Count == 0)
        {
            return null;
        }

        return new SpikeThermal
        {
            Before = _thermal.Window(start - ThermalText.BeforeWindow, start - TimeSpan.FromTicks(1)),
            AtDetection = _thermal.Latest,
        };
    }

    private ThermalEvent OpenThermal(ThermalTrack track, ThermalSummary now)
    {
        TimeSpan? idle = null;
        bool? battery = null;
        try
        {
            idle = _context.UserIdleFor();
            battery = _context.OnBattery();
        }
        catch (Exception)
        {
        }

        var latest = Latest;
        var e = new ThermalEvent
        {
            Kind = track.Kind,
            StartedAt = track.Start,
            DetectedAt = now.Timestamp,
            Duration = now.Timestamp - track.Start,
            PeakC = track.PeakC,
            PeakFanRpm = track.PeakFanRpm,
            BaselineFanRpm = track.BaselineFanRpm,
            BaselineC = track.BaselineC,
            AtDetection = now,
            Before = _thermal.Window(track.Start - TimeSpan.FromSeconds(60), track.Start - TimeSpan.FromTicks(1)),
            TotalPercent = latest?.TotalPercent ?? 0,
            InterruptPercent = latest?.InterruptPercent ?? 0,
            TopProcesses = AverageTop(track.Start - TopProcessesLeadIn, now.Timestamp),
            UserIdleFor = idle,
            OnBattery = battery,
        };
        return e with { Summary = ThermalText.EventSummary(e, Settings.ThresholdPercent) };
    }

    private static ThermalEvent CloseThermal(ThermalEvent open, ThermalTrack track, bool stillGoing) => open with
    {
        EndedAt = track.LastAbove,
        Duration = track.Duration,
        PeakC = track.PeakC,
        PeakFanRpm = track.PeakFanRpm,
        Ongoing = stillGoing,
    };

    /// <summary>Ends open heat and fan events (on exit or after a sleep). Returns them; writes them when <paramref name="write"/>.</summary>
    private List<ThermalEvent> EndThermalEvents(bool stillGoing, bool write = true)
    {
        var ended = new List<ThermalEvent>();
        foreach (var e in _thermalDetector.EndAll())
        {
            if (e.Phase == ThermalPhase.Ended && _openThermal.Remove(e.Track.Kind, out var open))
            {
                var final = CloseThermal(open, e.Track, stillGoing);
                RememberThermal(final);
                ended.Add(final);
            }
        }

        _openThermal.Clear();
        if (write)
        {
            foreach (var e in ended)
            {
                Write(() => _thermalLog.WriteEnded(e));
            }
        }

        return ended;
    }

    /// <summary>Adds "after" temperatures to spikes that ended at least half a minute ago.</summary>
    private List<SpikeRecord> FillAfter(DateTimeOffset now)
    {
        var done = new List<SpikeRecord>();
        for (var i = _awaitingAfter.Count - 1; i >= 0; i--)
        {
            var (id, endedAt) = _awaitingAfter[i];
            if (now < endedAt + ThermalText.AfterWindow)
            {
                continue;
            }

            _awaitingAfter.RemoveAt(i);
            var record = _recent.FirstOrDefault(r => r.Id == id);
            var after = _thermal.Window(endedAt, endedAt + ThermalText.AfterWindow);
            if (record is null || after is null || now - endedAt > AfterGiveUp)
            {
                continue;
            }

            var withAfter = record with { Thermal = (record.Thermal ?? new SpikeThermal()) with { After = after } };
            Remember(withAfter);
            done.Add(withAfter);
        }

        return done;
    }

    private void RememberCpu(UsageSample sample)
    {
        _cpuHistory.Enqueue(sample);
        while (_cpuHistory.Count > 0 && sample.Timestamp - _cpuHistory.Peek().Timestamp > CpuHistoryKeep)
        {
            _cpuHistory.Dequeue();
        }
    }

    /// <summary>The busiest programs over a stretch of time, by name, averaged (so several Chrome processes count as one).</summary>
    private IReadOnlyList<ProcessShare> AverageTop(DateTimeOffset from, DateTimeOffset to)
    {
        var samples = _cpuHistory.Where(s => s.Timestamp >= from && s.Timestamp <= to).ToList();
        if (samples.Count == 0 && Latest is { } latest)
        {
            samples.Add(latest);
        }

        var weight = samples.Sum(s => Math.Max(s.Interval.TotalSeconds, 0.001));
        if (weight <= 0)
        {
            return [];
        }

        return samples
            .SelectMany(s => s.Processes.Select(p => (p, w: Math.Max(s.Interval.TotalSeconds, 0.001))))
            .GroupBy(x => x.p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var pids = g.Select(x => x.p.ProcessId).Distinct().ToList();
                return new ProcessShare(g.First().p.Name, pids.Count == 1 ? pids[0] : -1, g.Sum(x => x.p.Percent * x.w) / weight);
            })
            .Where(p => p.Percent >= 0.5)
            .OrderByDescending(p => p.Percent)
            .Take(8)
            .ToList();
    }

    private void RememberThermal(ThermalEvent e)
    {
        var index = _recentThermal.FindIndex(x => x.Id == e.Id);
        if (index >= 0)
        {
            _recentThermal[index] = e;
            return;
        }

        _recentThermal.Insert(0, e);
        if (_recentThermal.Count > RecentThermalLimit)
        {
            _recentThermal.RemoveAt(_recentThermal.Count - 1);
        }
    }

    private static IReadOnlyList<ThermalEvent> SafeReadThermal(ThermalLog log)
    {
        try
        {
            return log.ReadRecent(RecentThermalLimit);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
