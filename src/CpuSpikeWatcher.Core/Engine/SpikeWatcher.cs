using CpuSpikeWatcher.Core.Detection;
using CpuSpikeWatcher.Core.Investigation;
using CpuSpikeWatcher.Core.Logging;
using CpuSpikeWatcher.Core.Reporting;
using CpuSpikeWatcher.Core.Sampling;
using CpuSpikeWatcher.Core.Settings;

namespace CpuSpikeWatcher.Core.Engine;

/// <summary>
/// The watcher itself: samples CPU use, finds spikes, works out what each one was and logs it. Call
/// <see cref="Tick"/> on a timer; the digging runs in the background so sampling never waits for it.
/// </summary>
public sealed partial class SpikeWatcher : IDisposable
{
    public const int RecentLimit = 1000;
    private const int HotThreadCount = 5;
    private const double HotThreadMinimumPercent = 0.5;
    private static readonly TimeSpan MaintenanceEvery = TimeSpan.FromHours(6);

    private readonly object _gate = new();
    private readonly ISnapshotSource _source;
    private readonly IProcessInspector _inspector;
    private readonly IInterruptTracer _tracer;
    private readonly IKernelThreadResolver _kernel;
    private readonly ISystemContext _context;
    private readonly SpikeLog _spikeLog;
    private readonly PerformanceLog _performanceLog;
    private readonly SpikeDetector _detector;
    private readonly Dictionary<ProcessKey, Task<SpikeRecord>> _open = new();
    private readonly List<Task> _pending = new();
    private readonly List<SpikeRecord> _recent;
    private readonly CancellationTokenSource _stopping = new();

    private RawSnapshot? _previous;
    private Task<InterruptBreakdown>? _trace;
    private DateTimeOffset _traceStarted;
    private DateTimeOffset _lastMaintenance;
    private int _ticking;
    private bool _disposed;

    public SpikeWatcher(
        ISnapshotSource source,
        IProcessInspector inspector,
        IInterruptTracer tracer,
        IKernelThreadResolver kernel,
        ISystemContext context,
        SpikeLog spikeLog,
        PerformanceLog performanceLog,
        WatcherSettings settings)
    {
        _source = source;
        _inspector = inspector;
        _tracer = tracer;
        _kernel = kernel;
        _context = context;
        _spikeLog = spikeLog;
        _performanceLog = performanceLog;
        Settings = settings.Normalize();
        _detector = new SpikeDetector(Settings.ToRules());
        _performanceLog.Interval = TimeSpan.FromSeconds(Settings.PerformanceLogSeconds);
        _recent = SafeRead(spikeLog).ToList();
        _thermalDetector = new Thermal.ThermalEventDetector(Settings.ToThermalRules());
        _thermalLog = new ThermalLog(spikeLog.Folder);
        _recentThermal = SafeReadThermal(_thermalLog).ToList();
    }

    public WatcherSettings Settings { get; private set; }

    /// <summary>The latest sample, for the live view.</summary>
    public UsageSample? Latest { get; private set; }

    public string? LastError { get; private set; }

    /// <summary>The last failure to write a log file; kept until the app restarts so it can be shown.</summary>
    public string? LastLogError { get; private set; }

    /// <summary>Raised on the sampling thread after every sample.</summary>
    public event Action<UsageSample>? Sampled;

    /// <summary>Raised on a background thread once a spike has been found and looked into.</summary>
    public event Action<SpikeRecord>? SpikeDetected;

    /// <summary>Raised on a background thread when a logged spike ends.</summary>
    public event Action<SpikeRecord>? SpikeEnded;

    public IReadOnlyList<SpikeRecord> Recent
    {
        get
        {
            lock (_gate)
            {
                return _recent.ToList();
            }
        }
    }

    public void ApplySettings(WatcherSettings settings)
    {
        lock (_gate)
        {
            Settings = settings.Normalize();
            _detector.Rules = Settings.ToRules();
            _performanceLog.Interval = TimeSpan.FromSeconds(Settings.PerformanceLogSeconds);
            _thermalDetector.Rules = Settings.ToThermalRules();
        }
    }

    /// <summary>Takes one sample. Safe to call from a timer: an overlapping call is skipped.</summary>
    public void Tick()
    {
        if (_disposed || Interlocked.Exchange(ref _ticking, 1) == 1)
        {
            return;
        }

        try
        {
            // Cleared first so that an error TickCore reports itself (e.g. the performance log) isn't wiped out.
            LastError = null;
            TickCore();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
        finally
        {
            Volatile.Write(ref _ticking, 0);
        }
    }

    /// <summary>Waits for any digging still going on (used by tests and on shutdown).</summary>
    public Task WhenIdle()
    {
        lock (_gate)
        {
            return Task.WhenAll(_pending.ToList());
        }
    }

    /// <summary>Ends open spikes (marked as still running), waits briefly for their reports, then stops.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        lock (_gate)
        {
            foreach (var e in _detector.EndAll())
            {
                if (e.Phase == SpikePhase.Ended)
                {
                    Close(e.Track, stillRunning: true);
                }
            }

            EndThermalEvents(stillGoing: true);
        }

        _disposed = true;
        try
        {
            WhenIdle().Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
        }

        _stopping.Cancel();
    }

    private void TickCore()
    {
        var current = _source.Take();
        var previous = _previous;
        _previous = current;
        if (previous is null)
        {
            Maintain(current.Timestamp);
            return;
        }

        var sample = CpuUsageCalculator.Compute(previous, current);
        lock (_gate)
        {
            var expected = TimeSpan.FromMilliseconds(Settings.SampleIntervalMilliseconds);
            var maxGap = TimeSpan.FromTicks(Math.Max(expected.Ticks * 5, TimeSpan.FromSeconds(5).Ticks));
            if (sample.Interval <= TimeSpan.Zero || sample.Interval > maxGap)
            {
                // The PC slept or the app was frozen: whatever was going on before has ended.
                _performanceLog.Discard();
                _cpuHistory.Clear();
                foreach (var e in _detector.EndAll())
                {
                    if (e.Phase == SpikePhase.Ended)
                    {
                        Close(e.Track, stillRunning: false);
                    }
                }

                return;
            }

            Latest = sample;
            RememberCpu(sample);
            try
            {
                _performanceLog.Add(sample);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LastLogError = "Couldn't write the performance log: " + ex.Message;
            }

            var watched = sample with { Processes = sample.Processes.Where(p => !Settings.IsIgnored(p.Name)).ToList() };
            foreach (var e in _detector.Process(watched))
            {
                switch (e.Phase)
                {
                    case SpikePhase.Candidate when e.Track.Key == SpecialProcesses.Interrupts:
                        StartTraceIfIdle(sample.Timestamp);
                        break;
                    case SpikePhase.Confirmed:
                        Open(e.Track, previous, current, sample);
                        break;
                    case SpikePhase.Ended:
                        Close(e.Track, stillRunning: false);
                        break;
                }
            }
        }

        lock (_gate)
        {
            if (_detector.Active.Count > 0)
            {
                _lastCpuBusy = sample.Timestamp;
            }
        }

        Maintain(current.Timestamp);
        Raise(Sampled, sample);
    }

    private void StartTraceIfIdle(DateTimeOffset now)
    {
        if (!Settings.TraceInterrupts || !_tracer.IsAvailable || (_trace is not null && !_trace.IsCompleted))
        {
            return;
        }

        // Start tracing as soon as interrupts climb, so there's data by the time it counts as a spike.
        _trace = SafeTrace(TimeSpan.FromSeconds(Settings.InterruptTraceSeconds));
        _traceStarted = now;
    }

    private Task<InterruptBreakdown> SafeTrace(TimeSpan duration)
    {
        try
        {
            return _tracer.TraceAsync(duration, _stopping.Token);
        }
        catch (Exception ex)
        {
            return Task.FromResult(InterruptBreakdown.Failed("Tracing failed: " + ex.Message));
        }
    }

    private void Open(SpikeTrack track, RawSnapshot previous, RawSnapshot current, UsageSample sample)
    {
        var record = new SpikeRecord
        {
            ProcessName = track.Name,
            ProcessId = track.Key.ProcessId,
            Kind = SpikeRecord.KindOf(track.Key),
            StartedAt = track.Start,
            DetectedAt = track.ConfirmedAt ?? sample.Timestamp,
            Duration = track.Duration,
            PeakPercent = track.PeakPercent,
            AveragePercent = track.AveragePercent,
            Context = BuildContext(track.Key, sample),
            Thermal = ThermalAtStart(track.Start),
        };

        Task<InterruptBreakdown>? trace = null;
        if (record.Kind == SpikeKind.Interrupts && Settings.TraceInterrupts && _tracer.IsAvailable)
        {
            // Use the trace started when interrupts first climbed; start one now if that's gone.
            if (_trace is null || (_trace.IsCompleted && _traceStarted < track.Start - TimeSpan.FromSeconds(2)))
            {
                _trace = SafeTrace(TimeSpan.FromSeconds(Settings.InterruptTraceSeconds));
                _traceStarted = sample.Timestamp;
            }

            trace = _trace;
        }

        var oldProcess = previous.Find(track.Key);
        var newProcess = current.Find(track.Key);
        var parent = newProcess is null
            ? null
            : current.Processes.FirstOrDefault(p => p.ProcessId == newProcess.ParentProcessId && p.ProcessId != newProcess.ProcessId && p.CreateTime <= newProcess.CreateTime);
        var capacity = sample.CapacityTicks;
        var settings = Settings;

        var task = Task.Run(async () =>
        {
            var found = await InvestigateAsync(record, oldProcess, newProcess, parent, capacity, trace, settings).ConfigureAwait(false);
            found = SpikeSummarizer.Summarize(found);
            lock (_gate)
            {
                Remember(found);
            }

            Write(() => _spikeLog.WriteDetected(found));
            Raise(SpikeDetected, found);
            return found;
        });

        _open[track.Key] = task;
        Track(task);
    }

    private void Close(SpikeTrack track, bool stillRunning)
    {
        if (!_open.Remove(track.Key, out var opened))
        {
            return;
        }

        var endedAt = track.LastAbove;
        var duration = track.Duration;
        var peak = track.PeakPercent;
        var average = track.AveragePercent;
        var during = _thermal.Window(track.Start, track.LastAbove);
        var wantAfter = !stillRunning && _thermal.Count > 0;
        var task = opened.ContinueWith(
            t =>
            {
                if (!t.IsCompletedSuccessfully)
                {
                    return;
                }

                var final = t.Result with
                {
                    EndedAt = endedAt,
                    Duration = duration,
                    PeakPercent = peak,
                    AveragePercent = average,
                    Ongoing = stillRunning,
                    Thermal = during is null ? t.Result.Thermal : (t.Result.Thermal ?? new Thermal.SpikeThermal()) with { During = during },
                };
                lock (_gate)
                {
                    Remember(final);
                    if (wantAfter)
                    {
                        _awaitingAfter.Add((final.Id, endedAt));
                    }
                }

                Write(() => _spikeLog.WriteEnded(final));
                Raise(SpikeEnded, final);
            },
            TaskScheduler.Default);
        Track(task);
    }

    private async Task<SpikeRecord> InvestigateAsync(
        SpikeRecord record,
        RawProcess? oldProcess,
        RawProcess? newProcess,
        RawProcess? parent,
        long capacity,
        Task<InterruptBreakdown>? trace,
        WatcherSettings settings)
    {
        switch (record.Kind)
        {
            case SpikeKind.Interrupts:
                InterruptBreakdown breakdown;
                if (trace is null)
                {
                    breakdown = InterruptBreakdown.Failed(!settings.TraceInterrupts
                        ? "Driver tracing is turned off in Settings."
                        : _tracer.Problem ?? "Driver tracing isn't available.");
                }
                else
                {
                    try
                    {
                        var limit = TimeSpan.FromSeconds(settings.InterruptTraceSeconds + 15);
                        breakdown = await trace.WaitAsync(limit).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        breakdown = InterruptBreakdown.Failed("Driver tracing didn't finish in time.");
                    }
                    catch (Exception ex)
                    {
                        breakdown = InterruptBreakdown.Failed("Driver tracing failed: " + ex.Message);
                    }
                }

                return record with { Interrupts = breakdown };

            case SpikeKind.SystemProcess:
                if (newProcess is null)
                {
                    return record with { KernelThreadsProblem = "The System process couldn't be read." };
                }

                if (!_kernel.IsAvailable)
                {
                    return record with { KernelThreadsProblem = _kernel.Problem ?? "Naming kernel threads' drivers isn't available." };
                }

                try
                {
                    var hot = HotThreads(oldProcess, newProcess, capacity);
                    return record with { KernelThreads = _kernel.Resolve(hot) };
                }
                catch (Exception ex)
                {
                    return record with { KernelThreadsProblem = "Couldn't name the drivers: " + ex.Message };
                }

            default:
                if (newProcess is null)
                {
                    return record with { Process = new ProcessDetails { Problems = ["The process ended before it could be looked at."] } };
                }

                try
                {
                    return record with { Process = _inspector.Inspect(newProcess, parent, HotThreads(oldProcess, newProcess, capacity)) };
                }
                catch (Exception ex)
                {
                    return record with { Process = new ProcessDetails { Problems = ["Looking at the process failed: " + ex.Message] } };
                }
        }
    }

    private static IReadOnlyList<ThreadUsage> HotThreads(RawProcess? oldProcess, RawProcess newProcess, long capacity)
    {
        var all = CpuUsageCalculator.ComputeThreads(oldProcess, newProcess, capacity);
        return all.Where(t => t.Percent >= HotThreadMinimumPercent).Take(HotThreadCount).ToList();
    }

    private SpikeContext BuildContext(ProcessKey key, UsageSample sample)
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

        return new SpikeContext
        {
            UserIdleFor = idle,
            OnBattery = battery,
            TotalPercent = sample.TotalPercent,
            InterruptPercent = sample.InterruptPercent,
            OtherBusy = sample.Processes
                .Where(p => p.Key != key && p.Percent >= 1)
                .Take(5)
                .Select(p => new ProcessShare(p.Name, p.ProcessId, p.Percent))
                .ToList(),
        };
    }

    private static void Raise<T>(Action<T>? handler, T value)
    {
        try
        {
            handler?.Invoke(value);
        }
        catch (Exception)
        {
            // A broken listener (the window) must never stop spikes being logged.
        }
    }

    private void Remember(SpikeRecord record)
    {
        var index = _recent.FindIndex(r => r.Id == record.Id);
        if (index >= 0)
        {
            _recent[index] = record;
            return;
        }

        _recent.Insert(0, record);
        if (_recent.Count > RecentLimit)
        {
            _recent.RemoveAt(_recent.Count - 1);
        }
    }

    private void Track(Task task)
    {
        lock (_gate)
        {
            _pending.RemoveAll(t => t.IsCompleted);
            _pending.Add(task);
        }
    }

    private void Maintain(DateTimeOffset now)
    {
        if (now - _lastMaintenance < MaintenanceEvery)
        {
            return;
        }

        _lastMaintenance = now;
        var cutoff = now.AddDays(-Settings.KeepLogsDays);
        Write(() => _spikeLog.Prune(cutoff));
        Write(() => _thermalLog.Prune(cutoff));
        Write(() => _performanceLog.Prune(cutoff));
    }

    private void Write(Action write)
    {
        try
        {
            write();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastLogError = "Couldn't write the log: " + ex.Message;
        }
    }

    private static IReadOnlyList<SpikeRecord> SafeRead(SpikeLog log)
    {
        try
        {
            return log.ReadRecent(RecentLimit);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
