using CpuSpikeWatcher.App.Windows;
using CpuSpikeWatcher.Core.Engine;
using CpuSpikeWatcher.Core.Logging;
using CpuSpikeWatcher.Core.Settings;

namespace CpuSpikeWatcher.App.Ui;

/// <summary>Everything the window needs, built once at start-up.</summary>
internal sealed class AppServices : IDisposable
{
    private readonly NtSnapshotSource _source;
    private readonly EtwInterruptTracer _tracer;
    private readonly WindowsThermalSource _thermal = new();

    private AppServices(string dataFolder, WatcherSettings settings)
    {
        DataFolder = dataFolder;
        LogFolder = Path.Combine(dataFolder, "logs");
        WindowsSystem.EnableDebugPrivilege();
        var modules = new KernelModules();
        var describer = new DriverDescriber();
        _source = new NtSnapshotSource();
        _tracer = new EtwInterruptTracer(modules, describer);
        Watcher = new SpikeWatcher(
            _source,
            new WindowsProcessInspector(),
            _tracer,
            new KernelThreadResolver(modules, describer),
            new WindowsContext(),
            new SpikeLog(LogFolder),
            new PerformanceLog(LogFolder, TimeSpan.FromSeconds(settings.PerformanceLogSeconds)),
            settings);
    }

    public string DataFolder { get; }
    public string LogFolder { get; }
    public string SettingsPath => Path.Combine(DataFolder, "settings.json");
    public SpikeWatcher Watcher { get; }
    public Core.Thermal.IThermalSource Thermal => _thermal;
    public bool IsAdministrator => WindowsSystem.IsAdministrator();

    public static AppServices Create()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CpuSpikeWatcher");
        Directory.CreateDirectory(folder);
        var settings = JsonStore.Load(Path.Combine(folder, "settings.json"), () => new WatcherSettings()).Normalize();
        return new AppServices(folder, settings);
    }

    public void SaveSettings(WatcherSettings settings)
    {
        Watcher.ApplySettings(settings);
        JsonStore.Save(SettingsPath, Watcher.Settings);
    }

    public void Dispose()
    {
        Watcher.Dispose();
        _tracer.Dispose();
        _thermal.Dispose();
        _source.Dispose();
    }
}
