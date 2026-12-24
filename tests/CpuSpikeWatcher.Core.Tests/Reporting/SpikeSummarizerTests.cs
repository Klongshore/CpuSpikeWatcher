using CpuSpikeWatcher.Core.Investigation;
using CpuSpikeWatcher.Core.Reporting;

namespace CpuSpikeWatcher.Core.Tests.Reporting;

[TestClass]
public sealed class SpikeSummarizerTests
{
    private static readonly DriverDetails Battery = new()
    {
        FileName = "ACPI.sys",
        Description = "ACPI Driver for NT",
        Company = "Microsoft Corporation",
        Devices = ["Microsoft ACPI-Compliant Control Method Battery"],
    };

    private static SpikeRecord Process(string name, ProcessDetails? details) => TestRecords.Process(name) with { Process = details };

    private static SpikeRecord Interrupts(InterruptBreakdown? breakdown) =>
        TestRecords.Process("System interrupts", -1) with { Kind = SpikeKind.Interrupts, Interrupts = breakdown };

    private static SpikeRecord SystemProcess(params KernelThreadUsage[] threads) =>
        TestRecords.Process("System", 4) with { Kind = SpikeKind.SystemProcess, KernelThreads = threads };

    private static ServiceInfo[] Services(int count) =>
        [.. new[] { new ServiceInfo("wuauserv", "Windows Update"), new ServiceInfo("BITS", "Background Intelligent Transfer Service"), new ServiceInfo("Dnscache", "DNS Client"), new ServiceInfo("Foo", "Foo Service") }.Take(count)];

    [TestMethod]
    public void SvchostWithTwoServices_Summarized_NamesTheServices()
    {
        var record = Process("svchost.exe", new ProcessDetails { Services = Services(2) });

        Assert.AreEqual("svchost.exe running services Windows Update (wuauserv), Background Intelligent Transfer Service (BITS)", SpikeSummarizer.SummaryFor(record));
    }

    [TestMethod]
    public void SvchostWithOneService_Summarized_UsesSingularService()
    {
        var record = Process("svchost.exe", new ProcessDetails { Services = Services(1) });

        Assert.AreEqual("svchost.exe running service Windows Update (wuauserv)", SpikeSummarizer.SummaryFor(record));
    }

    [TestMethod]
    public void SvchostWithFourServices_Summarized_ListsThreeAndCountsTheRest()
    {
        var record = Process("svchost.exe", new ProcessDetails { Services = Services(4) });

        StringAssert.EndsWith(SpikeSummarizer.SummaryFor(record), "DNS Client (Dnscache) and 1 more");
    }

    [TestMethod]
    public void SvchostWithKnownServices_Explained_AddsHostAndServiceNotes()
    {
        var record = Process("svchost.exe", new ProcessDetails { Services = Services(2) });

        Assert.AreEqual(
            "Hosts Windows services. The services listed below are the ones in this process. wuauserv: Windows Update. BITS: Background download service (used by Windows Update and others).",
            SpikeSummarizer.ExplanationFor(record));
    }

    [TestMethod]
    public void ProcessWithDescriptionAndCompany_Summarized_AddsBoth()
    {
        var record = Process("chrome.exe", new ProcessDetails { Description = "Google Chrome", Company = "Google LLC" });

        Assert.AreEqual("chrome.exe (Google Chrome, Google LLC)", SpikeSummarizer.SummaryFor(record));
    }

    [TestMethod]
    public void DescriptionSameAsFileName_Summarized_DescriptionLeftOut()
    {
        var record = Process("chrome.exe", new ProcessDetails { Description = "Chrome", Company = "Google LLC" });

        Assert.AreEqual("chrome.exe (Google LLC)", SpikeSummarizer.SummaryFor(record));
    }

    [TestMethod]
    public void NoDetails_Summarized_JustTheName()
    {
        Assert.AreEqual("mystery.exe", SpikeSummarizer.SummaryFor(Process("mystery.exe", null)));
    }

    [TestMethod]
    public void HotThreadInAnotherModule_Summarized_NamesThatModule()
    {
        var details = new ProcessDetails { HotThreads = [new ThreadInfo(1, 40, "nvwgf2umx.dll", null, null), new ThreadInfo(2, 5, "game.exe", null, null)] };

        Assert.AreEqual("game.exe, busiest code in nvwgf2umx.dll", SpikeSummarizer.SummaryFor(Process("game.exe", details)));
    }

    [TestMethod]
    public void HotThreadInTheProgramItself_Summarized_NoModuleAdded()
    {
        var details = new ProcessDetails { HotThreads = [new ThreadInfo(1, 40, "game.exe", null, null)] };

        Assert.AreEqual("game.exe", SpikeSummarizer.SummaryFor(Process("game.exe", details)));
    }

    [TestMethod]
    public void HotThreadUnderHalfOfThreadTotal_Summarized_NoModuleAdded()
    {
        var details = new ProcessDetails { HotThreads = [new ThreadInfo(1, 10, "a.dll", null, null), new ThreadInfo(2, 9, "b.dll", null, null), new ThreadInfo(3, 9, "c.dll", null, null)] };

        Assert.AreEqual("game.exe", SpikeSummarizer.SummaryFor(Process("game.exe", details)));
    }

    [TestMethod]
    public void KnownProcess_Explained_GivesItsNote()
    {
        var record = Process("SearchIndexer.exe", new ProcessDetails());

        Assert.AreEqual("Windows Search building its index of your files. Usually runs when the PC has been idle.", SpikeSummarizer.ExplanationFor(record));
    }

    [TestMethod]
    public void UnknownProcess_Explained_GivesNull()
    {
        Assert.IsNull(SpikeSummarizer.ExplanationFor(Process("mystery.exe", new ProcessDetails())));
    }

    [TestMethod]
    public void InterruptsWithTopDriverAndDevice_Summarized_NamesDriverDeviceAndCompany()
    {
        var record = Interrupts(new InterruptBreakdown { Drivers = [new DriverUsage { Module = "ACPI.sys", Percent = 20, Details = Battery }] });

        Assert.AreEqual("System interrupts from ACPI.sys (Microsoft ACPI-Compliant Control Method Battery, Microsoft Corporation)", SpikeSummarizer.SummaryFor(record));
    }

    [TestMethod]
    public void TopDriverWithSeveralDevices_Summarized_CountsTheOtherDevices()
    {
        var details = Battery with { Devices = ["Battery", "Lid", "Thermal zone"] };
        var record = Interrupts(new InterruptBreakdown { Drivers = [new DriverUsage { Module = "ACPI.sys", Percent = 20, Details = details }] });

        Assert.AreEqual("System interrupts from ACPI.sys (Battery (+2 more), Microsoft Corporation)", SpikeSummarizer.SummaryFor(record));
    }

    [TestMethod]
    public void SecondDriverAtLeastHalfAsBusy_Summarized_NamesItToo()
    {
        var record = Interrupts(new InterruptBreakdown
        {
            Drivers = [new DriverUsage { Module = "ACPI.sys", Percent = 20 }, new DriverUsage { Module = "ndis.sys", Percent = 10 }],
        });

        Assert.AreEqual("System interrupts from ACPI.sys and ndis.sys", SpikeSummarizer.SummaryFor(record));
    }

    [TestMethod]
    public void SecondDriverUnderHalfAsBusy_Summarized_LeavesItOut()
    {
        var record = Interrupts(new InterruptBreakdown
        {
            Drivers = [new DriverUsage { Module = "ACPI.sys", Percent = 20 }, new DriverUsage { Module = "ndis.sys", Percent = 9.9 }],
        });

        Assert.AreEqual("System interrupts from ACPI.sys", SpikeSummarizer.SummaryFor(record));
    }

    [TestMethod]
    public void InterruptsWithProblemAndNoDrivers_Summarized_GivesTheProblem()
    {
        var record = Interrupts(InterruptBreakdown.Failed("Driver tracing needs administrator rights."));

        Assert.AreEqual("System interrupts (driver unknown: Driver tracing needs administrator rights)", SpikeSummarizer.SummaryFor(record));
    }

    [TestMethod]
    public void InterruptsNeverTraced_Summarized_SaysSo()
    {
        Assert.AreEqual("System interrupts (drivers weren't traced)", SpikeSummarizer.SummaryFor(Interrupts(null)));
    }

    [TestMethod]
    public void InterruptsTracedWithNoDrivers_Summarized_SaysNoneStoodOut()
    {
        Assert.AreEqual("System interrupts (no driver stood out while tracing)", SpikeSummarizer.SummaryFor(Interrupts(new InterruptBreakdown())));
    }

    [TestMethod]
    public void InterruptsWithNotedTopDriver_Explained_GivesDriverNote()
    {
        var record = Interrupts(new InterruptBreakdown { Drivers = [new DriverUsage { Module = "ACPI.sys", Percent = 20, Note = "Battery firmware." }] });

        Assert.AreEqual("Battery firmware.", SpikeSummarizer.ExplanationFor(record));
    }

    [TestMethod]
    public void SystemProcessWithKernelThreads_Summarized_NamesBusiestDriver()
    {
        var record = SystemProcess(new KernelThreadUsage(40, 30, null, null, null), new KernelThreadUsage(41, 20, "ACPI.sys", Battery, null));

        Assert.AreEqual("System process, busiest driver ACPI.sys (Microsoft ACPI-Compliant Control Method Battery, Microsoft Corporation)", SpikeSummarizer.SummaryFor(record));
    }

    [TestMethod]
    public void SystemProcessWithoutNamedThreads_Summarized_SaysDriverUnknown()
    {
        Assert.AreEqual("System process (Windows kernel and drivers; busiest driver unknown)", SpikeSummarizer.SummaryFor(SystemProcess()));
    }

    [TestMethod]
    public void SystemProcessWithNotedThread_Explained_GivesThreadNoteBeforeSystemNote()
    {
        var record = SystemProcess(new KernelThreadUsage(41, 20, "ndis.sys", null, "Networking."));

        Assert.AreEqual("Networking. Windows' kernel and drivers' worker threads. The busy-thread list below names the driver each one belongs to.", SpikeSummarizer.ExplanationFor(record));
    }

    [TestMethod]
    public void DriverWithDescriptionButNoDevices_Labelled_UsesDescription()
    {
        Assert.AreEqual("ACPI.sys (ACPI Driver for NT, Microsoft Corporation)", SpikeSummarizer.DriverLabel("ACPI.sys", Battery with { Devices = [] }));
    }

    [TestMethod]
    public void DriverWithoutDetails_Labelled_JustTheModule()
    {
        Assert.AreEqual("ACPI.sys", SpikeSummarizer.DriverLabel("ACPI.sys", null));
    }

    [TestMethod]
    public void Record_Summarized_FillsSummaryAndExplanation()
    {
        var record = Process("svchost.exe", new ProcessDetails { Services = Services(1) }) with { Summary = "", Explanation = null };

        var summarized = SpikeSummarizer.Summarize(record);

        Assert.AreEqual(
            ("svchost.exe running service Windows Update (wuauserv)", "Hosts Windows services. The services listed below are the ones in this process. wuauserv: Windows Update."),
            (summarized.Summary, summarized.Explanation));
    }
}
