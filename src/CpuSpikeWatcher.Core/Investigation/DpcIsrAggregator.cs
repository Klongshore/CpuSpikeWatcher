using CpuSpikeWatcher.Core.Knowledge;

namespace CpuSpikeWatcher.Core.Investigation;

public enum InterruptEventKind
{
    Dpc,
    Isr,
}

/// <summary>
/// Adds up interrupt (ISR) and deferred procedure call (DPC) events by the code address they ran, then groups
/// them by driver. Safe to feed from the tracing thread while another thread builds the result.
/// </summary>
public sealed class DpcIsrAggregator
{
    public const string UnknownModule = "(unknown driver)";

    private readonly object _gate = new();
    private Dictionary<ulong, Bucket> _byRoutine = new();

    public long EventCount { get; private set; }

    public void Add(InterruptEventKind kind, ulong routine, double elapsedMicroseconds)
    {
        if (!double.IsFinite(elapsedMicroseconds) || elapsedMicroseconds < 0)
        {
            elapsedMicroseconds = 0;
        }

        lock (_gate)
        {
            if (!_byRoutine.TryGetValue(routine, out var bucket))
            {
                bucket = new Bucket();
                _byRoutine.Add(routine, bucket);
            }

            if (kind == InterruptEventKind.Dpc)
            {
                bucket.DpcCount++;
                bucket.DpcMicros += elapsedMicroseconds;
            }
            else
            {
                bucket.IsrCount++;
                bucket.IsrMicros += elapsedMicroseconds;
            }

            bucket.Longest = Math.Max(bucket.Longest, elapsedMicroseconds);
            EventCount++;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _byRoutine = new Dictionary<ulong, Bucket>();
            EventCount = 0;
        }
    }

    /// <summary>Groups everything by driver, busiest first, as shares of the whole PC's CPU over the traced time.</summary>
    public InterruptBreakdown Build(ModuleMap modules, TimeSpan traced, int processorCount, IDriverDescriber? describer, int top = 8)
    {
        Dictionary<ulong, Bucket> copy;
        lock (_gate)
        {
            copy = _byRoutine.ToDictionary(p => p.Key, p => p.Value.Clone());
        }

        var capacityMicros = traced.TotalMicroseconds * Math.Max(1, processorCount);
        if (capacityMicros <= 0)
        {
            return InterruptBreakdown.Failed("Nothing was traced.");
        }

        var byModule = new Dictionary<string, (KernelModule? Module, Bucket Sum)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (routine, bucket) in copy)
        {
            var module = modules.Find(routine);
            var name = module?.Name ?? UnknownModule;
            if (!byModule.TryGetValue(name, out var entry))
            {
                entry = (module, new Bucket());
            }

            entry.Sum.Merge(bucket);
            byModule[name] = entry;
        }

        var drivers = byModule
            .Select(p => (p.Key, p.Value.Module, p.Value.Sum))
            .OrderByDescending(x => x.Sum.DpcMicros + x.Sum.IsrMicros)
            .Take(top)
            .Select(x => new DriverUsage
            {
                Module = x.Key,
                Percent = (x.Sum.DpcMicros + x.Sum.IsrMicros) * 100.0 / capacityMicros,
                DpcPercent = x.Sum.DpcMicros * 100.0 / capacityMicros,
                IsrPercent = x.Sum.IsrMicros * 100.0 / capacityMicros,
                DpcCount = x.Sum.DpcCount,
                IsrCount = x.Sum.IsrCount,
                LongestMicroseconds = x.Sum.Longest,
                Details = x.Module is not null ? SafeDescribe(describer, x.Module) : null,
                Note = KnownCulprits.ForDriver(x.Key),
            })
            .ToList();

        var all = copy.Values.Sum(b => b.DpcMicros + b.IsrMicros);
        return new InterruptBreakdown
        {
            Traced = traced,
            TracedPercent = all * 100.0 / capacityMicros,
            Drivers = drivers,
        };
    }

    private static DriverDetails? SafeDescribe(IDriverDescriber? describer, KernelModule module)
    {
        try
        {
            return describer?.Describe(module);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private sealed class Bucket
    {
        public long DpcCount;
        public long IsrCount;
        public double DpcMicros;
        public double IsrMicros;
        public double Longest;

        public Bucket Clone() => (Bucket)MemberwiseClone();

        public void Merge(Bucket other)
        {
            DpcCount += other.DpcCount;
            IsrCount += other.IsrCount;
            DpcMicros += other.DpcMicros;
            IsrMicros += other.IsrMicros;
            Longest = Math.Max(Longest, other.Longest);
        }
    }
}
