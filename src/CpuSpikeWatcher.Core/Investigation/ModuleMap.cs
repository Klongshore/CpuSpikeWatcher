namespace CpuSpikeWatcher.Core.Investigation;

/// <summary>A loaded kernel module (driver): where it sits in memory.</summary>
public sealed record KernelModule(string Name, string? Path, ulong Base, uint Size)
{
    public ulong End => Base + Size;
}

/// <summary>Finds which driver a kernel code address belongs to.</summary>
public sealed class ModuleMap
{
    private readonly KernelModule[] _modules;

    public ModuleMap(IEnumerable<KernelModule> modules)
    {
        _modules = modules.Where(m => m.Base != 0 && m.Size > 0).OrderBy(m => m.Base).ToArray();
    }

    public static ModuleMap Empty { get; } = new([]);

    public int Count => _modules.Length;

    public IReadOnlyList<KernelModule> Modules => _modules;

    public KernelModule? Find(ulong address)
    {
        var lo = 0;
        var hi = _modules.Length - 1;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) / 2);
            var m = _modules[mid];
            if (address < m.Base)
            {
                hi = mid - 1;
            }
            else if (address >= m.End)
            {
                lo = mid + 1;
            }
            else
            {
                return m;
            }
        }

        return null;
    }

    /// <summary>
    /// Builds modules from base addresses alone, for when a module's size can't be read: each one is taken to run
    /// up to the next one, at most <paramref name="maxSize"/> bytes.
    /// </summary>
    public static IReadOnlyList<KernelModule> FillSizes(IEnumerable<KernelModule> modules, uint maxSize = 64 * 1024 * 1024)
    {
        var sorted = modules.Where(m => m.Base != 0).OrderBy(m => m.Base).ToList();
        var result = new List<KernelModule>(sorted.Count);
        for (var i = 0; i < sorted.Count; i++)
        {
            var m = sorted[i];
            if (m.Size > 0)
            {
                result.Add(m);
                continue;
            }

            var gap = i + 1 < sorted.Count ? sorted[i + 1].Base - m.Base : maxSize;
            result.Add(m with { Size = (uint)Math.Min(gap, maxSize) });
        }

        return result;
    }
}
