using CpuSpikeWatcher.Core.Investigation;
using CpuSpikeWatcher.Core.Reporting;

namespace CpuSpikeWatcher.Core.Tests.Reporting;

[TestClass]
public sealed class ReportFormatterTests
{
    private static SpikeRecord FullProcess(bool ongoing) => TestRecords.Process("chrome.exe", 1234, startSeconds: 0, durationSeconds: 6, ongoing: ongoing) with
    {
        Summary = "chrome.exe (Google Chrome, Google LLC)",
        Explanation = "A web browser.",
        Process = new ProcessDetails
        {
            Path = @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            CommandLine = "chrome.exe --type=renderer",
            Description = "Google Chrome",
            Company = "Google LLC",
            Product = "Google Chrome",
            Version = "131.0",
            Signer = "Google LLC",
            Signature = "valid",
            UserName = @"PC\me",
            ParentProcessId = 700,
            ParentName = "explorer.exe",
            Services = [new ServiceInfo("GoogleUpdater", "Google Updater")],
            HotThreads = [new ThreadInfo(4321, 30, "v8.dll", "v8.dll!Compile", "worker")],
            Problems = ["window title"],
        },
        Context = new SpikeContext
        {
            UserIdleFor = TimeSpan.FromMinutes(12),
            OnBattery = true,
            TotalPercent = 70,
            InterruptPercent = 2,
            OtherBusy = [new ProcessShare("Teams.exe", 900, 12)],
        },
    };

    private static string[] Lines(string text) => text.Split(Environment.NewLine);

    [TestMethod]
    public void OngoingSpike_Formatted_HeaderSaysSoFar()
    {
        var report = ReportFormatter.Format(FullProcess(ongoing: true));

        Assert.AreEqual("2026-12-16 09:00:00  chrome.exe (PID 1234)  peak 60%, average 45%, for 6 s so far", Lines(report)[0]);
    }

    [TestMethod]
    public void EndedSpike_Formatted_HeaderGivesEndTime()
    {
        var report = ReportFormatter.Format(FullProcess(ongoing: false));

        Assert.AreEqual("2026-12-16 09:00:00  chrome.exe (PID 1234)  peak 60%, average 45%, for 6 s, until 2026-12-16 09:00:06", Lines(report)[0]);
    }

    [TestMethod]
    public void ProcessSpike_Formatted_ContainsSummaryAndProcessLines()
    {
        var lines = Lines(ReportFormatter.Format(FullProcess(ongoing: true)));

        CollectionAssert.IsSubsetOf(
            new[]
            {
                "What it was: chrome.exe (Google Chrome, Google LLC)",
                "About it: A web browser.",
                "Process:",
                @"  File: C:\Program Files\Google\Chrome\Application\chrome.exe",
                "  Product: Google Chrome version 131.0",
                "  Signed by: Google LLC · valid",
                "  Command line: chrome.exe --type=renderer",
                @"  Runs as: PC\me",
                "  Started by: explorer.exe (PID 700)",
                "  Services: Google Updater (GoogleUpdater)",
                "    thread 4321       30%  v8.dll!Compile  \"worker\"",
                "  Couldn't read: window title",
            },
            lines);
    }

    [TestMethod]
    public void ContextKnown_Formatted_DescribesWhatWasGoingOn()
    {
        var lines = Lines(ReportFormatter.Format(FullProcess(ongoing: true)));

        CollectionAssert.Contains(lines, "At the time: no keyboard or mouse use for 12 min 00 s · on battery · whole PC 70% · interrupts 2.0% · also busy: Teams.exe 12%");
    }

    [TestMethod]
    public void UserActive_Formatted_SaysYouWereUsingThePc()
    {
        var record = FullProcess(true) with { Context = new SpikeContext { UserIdleFor = TimeSpan.FromSeconds(3), OnBattery = false } };

        StringAssert.Contains(ReportFormatter.Format(record), "At the time: you were using the PC · plugged in");
    }

    [TestMethod]
    public void InterruptsSpikeWithDrivers_Formatted_ListsDriversAndPidNone()
    {
        var record = TestRecords.Process("System interrupts", -1) with
        {
            Kind = SpikeKind.Interrupts,
            Interrupts = new InterruptBreakdown
            {
                Traced = TimeSpan.FromSeconds(10),
                TracedPercent = 30,
                EventsLost = 1500,
                Drivers =
                [
                    new DriverUsage
                    {
                        Module = "ACPI.sys", Percent = 28, DpcPercent = 20, IsrPercent = 8, DpcCount = 12_000, IsrCount = 3_000, LongestMicroseconds = 250,
                        Details = new DriverDetails { FileName = "ACPI.sys", Description = "ACPI Driver for NT", Company = "Microsoft Corporation", Devices = ["Battery"] },
                    },
                ],
            },
        };

        var lines = Lines(ReportFormatter.Format(record));

        CollectionAssert.IsSubsetOf(
            new[]
            {
                "2026-12-16 09:00:00  System interrupts (PID none)  peak 60%, average 45%, for 6 s so far",
                "Drivers while tracing (10 s; interrupts and DPCs used 30% of the whole PC's CPU):",
                "  ACPI.sys              28%  (DPC 20%, ISR 8.0%; 12,000 DPCs, 3,000 ISRs; longest 250 µs)",
                "      ACPI Driver for NT · Microsoft Corporation",
                "      Devices: Battery",
                "  Windows dropped 1,500 events while tracing, so the numbers are a little low.",
            },
            lines);
    }

    [TestMethod]
    public void InterruptsSpikeWithOnlyProblem_Formatted_ShowsTheProblem()
    {
        var record = TestRecords.Process("System interrupts", -1) with { Kind = SpikeKind.Interrupts, Interrupts = InterruptBreakdown.Failed("Needs administrator.") };

        CollectionAssert.Contains(Lines(ReportFormatter.Format(record)), "Drivers: Needs administrator.");
    }

    [TestMethod]
    public void SystemProcessSpikeWithThreads_Formatted_ListsKernelThreads()
    {
        var record = TestRecords.Process("System", 4) with
        {
            Kind = SpikeKind.SystemProcess,
            KernelThreads = [new KernelThreadUsage(41, 30, "ndis.sys", null, null), new KernelThreadUsage(42, 5, null, null, null)],
        };

        CollectionAssert.IsSubsetOf(
            new[] { "Busiest kernel threads:", "  thread 41         30%  ndis.sys", "  thread 42        5.0%  (unknown driver)" },
            Lines(ReportFormatter.Format(record)));
    }

    [TestMethod]
    public void SystemProcessSpikeWithProblem_Formatted_ShowsTheProblem()
    {
        var record = TestRecords.Process("System", 4) with { Kind = SpikeKind.SystemProcess, KernelThreadsProblem = "Needs administrator." };

        CollectionAssert.Contains(Lines(ReportFormatter.Format(record)), "Busiest kernel threads: Needs administrator.");
    }

    [TestMethod]
    public void EndedSpike_FormattedEnd_OneLineWithEndTime()
    {
        var line = ReportFormatter.FormatEnd(TestRecords.Process("chrome.exe", 1234, durationSeconds: 75, ongoing: false));

        Assert.AreEqual("2026-12-16 09:01:15  ended: chrome.exe (PID 1234) lasted 1 min 15 s, peak 60%, average 45%", line);
    }

    [TestMethod]
    public void SpikeStillRunningAtStop_FormattedEnd_SaysItWasStillRunning()
    {
        var record = TestRecords.Process("chrome.exe", 1234, ongoing: true) with { EndedAt = TestTime.At(6) };

        StringAssert.EndsWith(ReportFormatter.FormatEnd(record), "(still running when the watcher stopped)");
    }
}
