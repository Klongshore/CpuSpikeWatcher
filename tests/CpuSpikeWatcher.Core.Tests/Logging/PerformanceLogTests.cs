using CpuSpikeWatcher.Core.Logging;
using CpuSpikeWatcher.Core.Sampling;

namespace CpuSpikeWatcher.Core.Tests.Logging;

[TestClass]
public sealed class PerformanceLogTests
{
    private static UsageSample Second(int second, double total = 10, params ProcessUsage[] processes) => Raw.Sample(second, total: total, processes: processes);

    [TestMethod]
    public void SamplesShortOfInterval_Added_WriteNothing()
    {
        using var folder = new TempFolder();
        var log = new PerformanceLog(folder.Combine("perf"), TimeSpan.FromSeconds(10));

        var rows = Enumerable.Range(1, 9).Select(i => log.Add(Second(i))).ToList();

        Assert.IsTrue(rows.All(r => r is null) && !Directory.Exists(log.Folder));
    }

    [TestMethod]
    public void SampleCompletingInterval_Added_WritesRowToDailyFile()
    {
        using var folder = new TempFolder();
        var log = new PerformanceLog(folder.Path, TimeSpan.FromSeconds(10));
        for (var i = 1; i < 10; i++)
        {
            log.Add(Second(i));
        }

        var row = log.Add(Second(10));

        CollectionAssert.AreEqual(new[] { PerformanceLog.Header, row }, File.ReadAllLines(folder.Combine("perf-2026-12-16.csv")));
    }

    [TestMethod]
    public void SecondRowSameDay_Added_HeaderWrittenOnlyOnce()
    {
        using var folder = new TempFolder();
        var log = new PerformanceLog(folder.Path, TimeSpan.FromSeconds(1));

        var first = log.Add(Second(1));
        var second = log.Add(Second(2));

        CollectionAssert.AreEqual(new[] { PerformanceLog.Header, first, second }, File.ReadAllLines(folder.Combine("perf-2026-12-16.csv")));
    }

    [TestMethod]
    public void RowOnNextDay_Added_GoesToNewFileWithHeader()
    {
        using var folder = new TempFolder();
        var log = new PerformanceLog(folder.Path, TimeSpan.FromSeconds(1));
        log.Add(Second(1));

        var row = log.Add(Raw.Sample(TimeSpan.FromDays(1).TotalSeconds));

        CollectionAssert.AreEqual(new[] { PerformanceLog.Header, row }, File.ReadAllLines(folder.Combine("perf-2026-12-17.csv")));
    }

    [TestMethod]
    public void SamplesOfDifferentLengths_Added_RowHasWeightedAveragesAndMaxima()
    {
        using var folder = new TempFolder();
        var log = new PerformanceLog(folder.Path, TimeSpan.FromSeconds(4));
        log.Add(Raw.Sample(1, intervalSeconds: 1, total: 20, interrupts: 2, dpc: 1));

        var row = log.Add(Raw.Sample(4, intervalSeconds: 3, total: 40, interrupts: 6, dpc: 3));

        Assert.AreEqual("2026-12-16 09:00:04,35.0,40.0,5.0,6.0,2.5,,,,,", row);
    }

    [TestMethod]
    public void SeveralProcessesWithSameName_Added_BusiestGroupedByName()
    {
        using var folder = new TempFolder();
        var log = new PerformanceLog(folder.Path, TimeSpan.FromSeconds(1));

        var row = log.Add(Second(1, 50,
            Raw.Usage(1, "chrome.exe", 10),
            Raw.Usage(2, "chrome.exe", 15),
            Raw.Usage(3, "Teams.exe", 5),
            Raw.Usage(4, "tiny.exe", 0.4),
            Raw.Interrupts(50)));

        StringAssert.EndsWith(row, ",chrome.exe 25.0%; Teams.exe 5.0%");
    }

    [TestMethod]
    public void SameNameInDifferentCase_Added_GroupedTogether()
    {
        using var folder = new TempFolder();
        var log = new PerformanceLog(folder.Path, TimeSpan.FromSeconds(1));

        var row = log.Add(Second(1, 50, Raw.Usage(1, "chrome.exe", 10), Raw.Usage(2, "Chrome.EXE", 15)));

        StringAssert.Matches(row, new System.Text.RegularExpressions.Regex(@",chrome\.exe 25\.0%$", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    }

    [TestMethod]
    public void BusyInterruptsRow_Added_LeftOutOfBusiest()
    {
        using var folder = new TempFolder();
        var log = new PerformanceLog(folder.Path, TimeSpan.FromSeconds(1));

        var row = log.Add(Second(1, 50, Raw.Interrupts(50)));

        StringAssert.EndsWith(row, ",");
    }

    [TestMethod]
    public void SevenBusyPrograms_Added_BusiestListsTopFive()
    {
        using var folder = new TempFolder();
        var log = new PerformanceLog(folder.Path, TimeSpan.FromSeconds(1));

        var row = log.Add(Second(1, 50, [.. Enumerable.Range(1, 7).Select(i => Raw.Usage(i, $"p{i}.exe", i))]));

        StringAssert.EndsWith(row, ",p7.exe 7.0%; p6.exe 6.0%; p5.exe 5.0%; p4.exe 4.0%; p3.exe 3.0%");
    }

    [TestMethod]
    public void NameWithCommaAndQuote_Added_BusiestFieldQuoted()
    {
        using var folder = new TempFolder();
        var log = new PerformanceLog(folder.Path, TimeSpan.FromSeconds(1));

        var row = log.Add(Second(1, 50, Raw.Usage(1, "Weird, \"App\".exe", 30)));

        StringAssert.EndsWith(row, ",\"Weird, \"\"App\"\".exe 30.0%\"");
    }

    [TestMethod]
    [DataRow("plain", "plain")]
    [DataRow("a,b", "\"a,b\"")]
    [DataRow("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [DataRow("two\nlines", "\"two\nlines\"")]
    public void Value_CsvEscaped_QuotedOnlyIfNeeded(string value, string expected)
    {
        Assert.AreEqual(expected, PerformanceLog.Csv(value));
    }

    [TestMethod]
    public void DailyFilesOfSeveralDays_Pruned_DeletesOnlyOlderDays()
    {
        using var folder = new TempFolder();
        foreach (var name in new[] { "perf-2026-11-01.csv", "perf-2026-11-30.csv", "perf-2026-12-01.csv", "perf-2026-12-16.csv", "perf-notes.csv", "other.txt" })
        {
            File.WriteAllText(folder.Combine(name), "x");
        }

        var deleted = new PerformanceLog(folder.Path, TimeSpan.FromSeconds(10)).Prune(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.FromHours(-5)));

        Assert.AreEqual(2, deleted);
        CollectionAssert.AreEquivalent(
            new[] { "perf-2026-12-01.csv", "perf-2026-12-16.csv", "perf-notes.csv", "other.txt" },
            Directory.GetFiles(folder.Path).Select(Path.GetFileName).ToArray());
    }

    [TestMethod]
    public void MissingFolder_Pruned_DeletesNothing()
    {
        using var folder = new TempFolder();

        var deleted = new PerformanceLog(folder.Combine("none"), TimeSpan.FromSeconds(10)).Prune(TestTime.Start);

        Assert.AreEqual(0, deleted);
    }
}
