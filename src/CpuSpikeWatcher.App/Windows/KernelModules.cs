using System.Text;
using CpuSpikeWatcher.Core.Investigation;

namespace CpuSpikeWatcher.App.Windows;

/// <summary>
/// The drivers loaded into the Windows kernel and where each sits in memory. Windows only gives the addresses to
/// administrators (with the debug privilege on newer Windows 11), so without them the map is empty.
/// </summary>
internal sealed class KernelModules
{
    private static readonly TimeSpan RefreshAfter = TimeSpan.FromMinutes(2);
    private readonly Dictionary<string, uint?> _sizes = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private ModuleMap _map = ModuleMap.Empty;
    private DateTime _readAt = DateTime.MinValue;

    public string? Problem { get; private set; }

    public ModuleMap Current()
    {
        lock (_gate)
        {
            if (DateTime.UtcNow - _readAt > RefreshAfter || _map.Count == 0)
            {
                _map = Read();
                _readAt = DateTime.UtcNow;
            }

            return _map;
        }
    }

    private ModuleMap Read()
    {
        var bases = new IntPtr[2048];
        if (!Native.K32EnumDeviceDrivers(bases, bases.Length * IntPtr.Size, out var needed))
        {
            Problem = "Windows didn't list the loaded drivers.";
            return ModuleMap.Empty;
        }

        var count = Math.Min(needed / IntPtr.Size, bases.Length);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var modules = new List<KernelModule>(count);
        var name = new StringBuilder(1024);
        for (var i = 0; i < count; i++)
        {
            if (bases[i] == IntPtr.Zero)
            {
                continue;
            }

            name.Clear();
            if (Native.K32GetDeviceDriverFileNameW(bases[i], name, name.Capacity) == 0)
            {
                continue;
            }

            var path = PeImage.NormalizeDriverPath(name.ToString(), windows);
            modules.Add(new KernelModule(PeImage.FileName(path), path, (ulong)bases[i], SizeOf(path) ?? 0));
        }

        if (modules.Count == 0)
        {
            Problem = "Windows hid the drivers' addresses. Run the watcher as administrator to name drivers.";
            return ModuleMap.Empty;
        }

        Problem = null;
        return new ModuleMap(ModuleMap.FillSizes(modules));
    }

    private uint? SizeOf(string path)
    {
        if (_sizes.TryGetValue(path, out var known))
        {
            return known;
        }

        uint? size = null;
        try
        {
            using var stream = File.OpenRead(path);
            size = PeImage.ReadSizeOfImage(stream);
        }
        catch (Exception)
        {
        }

        _sizes[path] = size;
        return size;
    }
}
