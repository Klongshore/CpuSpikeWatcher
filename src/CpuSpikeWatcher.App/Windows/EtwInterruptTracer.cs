using System.Diagnostics;
using CpuSpikeWatcher.Core.Investigation;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace CpuSpikeWatcher.App.Windows;

/// <summary>
/// Turns on Windows' kernel interrupt and DPC events for a few seconds (as xperf and LatencyMon do) and adds up
/// how long each driver's code ran. Needs administrator. Only runs while "System interrupts" is busy.
/// </summary>
internal sealed class EtwInterruptTracer(KernelModules modules, IDriverDescriber describer) : IInterruptTracer
{
    private const string SessionName = "CpuSpikeWatcher-Interrupts";
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly CancellationTokenSource _disposing = new();
    private string? _lastProblem;

    public bool IsAvailable => WindowsSystem.IsAdministrator();

    public string? Problem => IsAvailable
        ? _lastProblem
        : "Naming the driver behind System interrupts needs administrator rights. Use Restart as administrator.";

    public Task<InterruptBreakdown> TraceAsync(TimeSpan duration, CancellationToken cancellationToken) =>
        Task.Run(() => Trace(duration, cancellationToken), CancellationToken.None);

    public void Dispose()
    {
        // Stop a trace that is still running and give it time to stop its kernel session: Windows keeps a session
        // running after the process that started it has gone. The semaphore isn't disposed, so a trace that is
        // still finishing can release it safely.
        _disposing.Cancel();
        if (_oneAtATime.Wait(TimeSpan.FromSeconds(5)))
        {
            _oneAtATime.Release();
        }
    }

    private InterruptBreakdown Trace(TimeSpan duration, CancellationToken cancellationToken)
    {
        if (!_oneAtATime.Wait(duration + TimeSpan.FromSeconds(5), CancellationToken.None))
        {
            return InterruptBreakdown.Failed("Another driver trace was still running.");
        }

        try
        {
            if (_disposing.IsCancellationRequested)
            {
                return InterruptBreakdown.Failed("The app is closing.");
            }

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposing.Token);
            var aggregator = new DpcIsrAggregator();
            var maxMicros = duration.TotalMicroseconds;
            long lost;
            TimeSpan traced;
            bool readerDone;
            using (var session = new TraceEventSession(SessionName) { BufferSizeMB = 64, StopOnDispose = true })
            {
                session.EnableKernelProvider(KernelTraceEventParser.Keywords.DeferedProcedureCalls | KernelTraceEventParser.Keywords.Interrupt);
                var kernel = session.Source.Kernel;

                // Normal and timer DPCs count toward "System interrupts"; threaded DPCs run in System's threads instead.
                kernel.PerfInfoDPC += d => aggregator.Add(InterruptEventKind.Dpc, d.Routine, Micros(d.ElapsedTimeMSec, maxMicros));
                kernel.PerfInfoTimerDPC += d => aggregator.Add(InterruptEventKind.Dpc, d.Routine, Micros(d.ElapsedTimeMSec, maxMicros));
                kernel.PerfInfoISR += d => aggregator.Add(InterruptEventKind.Isr, d.Routine, Micros(d.ElapsedTimeMSec, maxMicros));

                var clock = Stopwatch.StartNew();
                var reader = new Thread(() =>
                {
                    try
                    {
                        session.Source.Process();
                    }
                    catch (Exception)
                    {
                    }
                })
                { IsBackground = true, Name = "Interrupt trace" };
                reader.Start();
                stop.Token.WaitHandle.WaitOne(duration);
                traced = clock.Elapsed;
                lost = session.EventsLost;
                session.Stop();
                readerDone = reader.Join(TimeSpan.FromSeconds(5));
            }

            if (!readerDone)
            {
                // The reader thread would still be adding to the totals while they were read.
                _lastProblem = "Windows didn't end the driver trace in time.";
                return InterruptBreakdown.Failed(_lastProblem);
            }

            var map = modules.Current();
            var breakdown = aggregator.Build(map, traced, Environment.ProcessorCount, describer) with { EventsLost = lost };
            if (map.Count == 0)
            {
                breakdown = breakdown with { Problem = modules.Problem ?? "Driver addresses couldn't be read, so drivers can't be named." };
            }
            else if (aggregator.EventCount == 0)
            {
                breakdown = breakdown with { Problem = "Windows sent no interrupt events while tracing." };
            }

            _lastProblem = null;
            return breakdown;
        }
        catch (Exception ex)
        {
            _lastProblem = "Windows wouldn't start driver tracing: " + ex.Message;
            return InterruptBreakdown.Failed(_lastProblem);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private static double Micros(double milliseconds, double max)
    {
        var micros = milliseconds * 1000;
        return double.IsFinite(micros) && micros >= 0 && micros <= max ? micros : 0;
    }
}
