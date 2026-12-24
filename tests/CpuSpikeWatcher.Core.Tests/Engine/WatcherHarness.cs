using System.Collections.Concurrent;
using CpuSpikeWatcher.Core.Engine;
using CpuSpikeWatcher.Core.Investigation;
using CpuSpikeWatcher.Core.Logging;
using CpuSpikeWatcher.Core.Sampling;
using CpuSpikeWatcher.Core.Settings;
using CpuSpikeWatcher.Core.Thermal;
using Moq;

namespace CpuSpikeWatcher.Core.Tests.Engine;

/// <summary>A SpikeWatcher wired to Moq mocks and to real logs in a fresh temporary folder.</summary>
internal sealed class WatcherHarness : IDisposable
{
    public const int ChromePid = 1234;
    public const int ExplorerPid = 700;

    private readonly TempFolder _folder = new();
    private readonly Queue<RawSnapshot> _queue = new();
    private SpikeWatcher? _watcher;

    public WatcherHarness()
    {
        Source.Setup(s => s.Take()).Returns(() => _queue.Dequeue());
        Context.Setup(c => c.UserIdleFor()).Returns(TimeSpan.FromMinutes(10));
        Context.Setup(c => c.OnBattery()).Returns(false);
        Inspector
            .Setup(i => i.Inspect(It.IsAny<RawProcess>(), It.IsAny<RawProcess?>(), It.IsAny<IReadOnlyList<ThreadUsage>>()))
            .Returns(ChromeDetails);
    }

    public static ProcessDetails ChromeDetails { get; } = new() { Description = "Google Chrome", Company = "Google LLC", Path = "chrome.exe" };

    public Mock<ISnapshotSource> Source { get; } = new();
    public Mock<IProcessInspector> Inspector { get; } = new();
    public Mock<IInterruptTracer> Tracer { get; } = new();
    public Mock<IKernelThreadResolver> Kernel { get; } = new();
    public Mock<ISystemContext> Context { get; } = new();

    public WatcherSettings Settings { get; set; } = new();

    public string SpikeFolder => _folder.Combine("spikes");
    public string PerformanceFolder { get; set; } = "";

    public ConcurrentQueue<SpikeRecord> Detected { get; } = new();
    public ConcurrentQueue<SpikeRecord> Ended { get; } = new();
    public ConcurrentQueue<SpikeRecord> Updated { get; } = new();
    public ConcurrentQueue<ThermalEvent> ThermalDetected { get; } = new();
    public ConcurrentQueue<ThermalEvent> ThermalEnded { get; } = new();

    public SpikeWatcher Watcher => _watcher ??= Create();

    /// <summary>A script with explorer.exe and chrome.exe running, and its baseline reading.</summary>
    public static SnapshotScript ChromeScript() => new SnapshotScript()
        .WithProcess(ExplorerPid, "explorer.exe", parent: 650, createTime: 500)
        .WithProcess(ChromePid, "chrome.exe", parent: ExplorerPid, createTime: 1_000)
        .WithProcess(SpecialProcesses.SystemProcessId, "System", parent: 0, createTime: 0)
        .Baseline();

    public void Queue(SnapshotScript script)
    {
        foreach (var s in script.Snapshots)
        {
            _queue.Enqueue(s);
        }
    }

    public void Tick(int count)
    {
        for (var i = 0; i < count; i++)
        {
            Watcher.Tick();
        }
    }

    /// <summary>Queues the script, ticks once per snapshot and waits for the digging to finish.</summary>
    public async Task RunAsync(SnapshotScript script)
    {
        Queue(script);
        Tick(_queue.Count);
        await Watcher.WhenIdle();
    }

    public IReadOnlyList<SpikeRecord> ReadLog() => new SpikeLog(SpikeFolder).ReadRecent();

    public IReadOnlyList<ThermalEvent> ReadThermalLog() => new ThermalLog(SpikeFolder).ReadRecent();

    public string ReadThermalText()
    {
        var path = Path.Combine(SpikeFolder, ThermalLog.TextFileName);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    /// <summary>Records one set of sensor readings taken <paramref name="seconds"/> after the start.</summary>
    public void Record(double seconds, IReadOnlyList<SensorReading> readings) => Watcher.RecordThermal(TestTime.At(seconds), readings);

    /// <summary>
    /// Runs CPU and sensors side by side: for each snapshot (taken one second apart from the start), records the
    /// readings for that second, if any, and then ticks, so the sample ending at that second sees them.
    /// </summary>
    public async Task RunTogetherAsync(SnapshotScript script, Func<int, IReadOnlyList<SensorReading>?> readingsAt)
    {
        Queue(script);
        for (var second = 0; second < script.Snapshots.Count; second++)
        {
            if (readingsAt(second) is { } readings)
            {
                Record(second, readings);
            }

            Watcher.Tick();
        }

        await Watcher.WhenIdle();
    }

    public string ReadText()
    {
        var path = Path.Combine(SpikeFolder, SpikeLog.TextFileName);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _folder.Dispose();
    }

    private SpikeWatcher Create()
    {
        var performanceFolder = PerformanceFolder.Length > 0 ? PerformanceFolder : _folder.Combine("perf");
        var watcher = new SpikeWatcher(
            Source.Object,
            Inspector.Object,
            Tracer.Object,
            Kernel.Object,
            Context.Object,
            new SpikeLog(SpikeFolder),
            new PerformanceLog(performanceFolder, TimeSpan.FromSeconds(10)),
            Settings);
        watcher.SpikeDetected += Detected.Enqueue;
        watcher.SpikeEnded += Ended.Enqueue;
        watcher.SpikeUpdated += Updated.Enqueue;
        watcher.ThermalEventDetected += ThermalDetected.Enqueue;
        watcher.ThermalEventEnded += ThermalEnded.Enqueue;
        return watcher;
    }

    public string TempPath(string name) => _folder.Combine(name);
}
