using CpuSpikeWatcher.Core.Settings;

namespace CpuSpikeWatcher.Core.Tests.Settings;

[TestClass]
public sealed class JsonStoreTests
{
    [TestMethod]
    public void SavedSettings_Loaded_ComeBackTheSame()
    {
        using var folder = new TempFolder();
        var path = folder.Combine("sub", "settings.json");
        var saved = new WatcherSettings { ThresholdPercent = 40, IgnoredProcesses = ["Game"] };

        JsonStore.Save(path, saved);
        var loaded = JsonStore.Load(path, () => new WatcherSettings());

        Assert.AreEqual((40.0, "Game"), (loaded.ThresholdPercent, loaded.IgnoredProcesses.Single()));
    }

    [TestMethod]
    public void MissingFile_Loaded_ReturnsFallback()
    {
        using var folder = new TempFolder();
        var fallback = new WatcherSettings { ThresholdPercent = 33 };

        var loaded = JsonStore.Load(folder.Combine("none.json"), () => fallback);

        Assert.AreSame(fallback, loaded);
    }

    [TestMethod]
    public void DamagedFile_Loaded_ReturnsFallback()
    {
        using var folder = new TempFolder();
        var path = folder.Combine("settings.json");
        File.WriteAllText(path, "{ \"ThresholdPercent\": ");
        var fallback = new WatcherSettings { ThresholdPercent = 33 };

        var loaded = JsonStore.Load(path, () => fallback);

        Assert.AreSame(fallback, loaded);
    }
}
