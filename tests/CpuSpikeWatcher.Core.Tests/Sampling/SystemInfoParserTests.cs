using CpuSpikeWatcher.Core.Sampling;

namespace CpuSpikeWatcher.Core.Tests.Sampling;

[TestClass]
public sealed class SystemInfoParserTests
{
    private const ulong Address = 0x0000_0200_1234_0000;

    private static readonly ProcessEntry Chrome = new(
        ProcessId: 1234,
        ParentProcessId: 700,
        Name: "chrome.exe",
        CreateTime: 133_000_000_000_000_000,
        KernelTime: 5_000_000,
        UserTime: 7_000_000,
        SessionId: 1,
        new ThreadEntry(4321, 1_000, 2_000, 0x7FF6_1000_2000, 5, 6),
        new ThreadEntry(4322, 3_000, 4_000, 0x7FF6_1000_3000, 2, 0));

    private static readonly ProcessEntry Explorer = new(
        ProcessId: 700,
        ParentProcessId: 650,
        Name: "explorer.exe",
        CreateTime: 132_000_000_000_000_000,
        KernelTime: 11,
        UserTime: 22,
        SessionId: 2,
        new ThreadEntry(701, 33, 44, 0x7FF7_0000_0010, 5, 13));

    [TestMethod]
    public void TwoChainedEntries_Parsed_ReadsBothProcesses()
    {
        var buffer = ProcessBuffer.Build(Address, Chrome, Explorer);

        var processes = SystemInfoParser.ParseProcesses(buffer, Address);

        Assert.HasCount(2, processes);
        Assert.AreEqual(1234, processes[0].ProcessId);
        Assert.AreEqual(700, processes[1].ProcessId);
    }

    [TestMethod]
    public void ProcessEntry_Parsed_ReadsProcessFields()
    {
        var buffer = ProcessBuffer.Build(Address, Chrome, Explorer);

        var p = SystemInfoParser.ParseProcesses(buffer, Address)[0];

        Assert.AreEqual(new RawProcess(1234, 700, "chrome.exe", 133_000_000_000_000_000, 5_000_000, 7_000_000, 1, p.Threads), p);
    }

    [TestMethod]
    public void SecondEntryAfterFirst_Parsed_ReadsItsOwnNameAndSession()
    {
        var buffer = ProcessBuffer.Build(Address, Chrome, Explorer);

        var p = SystemInfoParser.ParseProcesses(buffer, Address)[1];

        Assert.AreEqual("explorer.exe", p.Name);
        Assert.AreEqual(650, p.ParentProcessId);
        Assert.AreEqual(2, p.SessionId);
        Assert.AreEqual(132_000_000_000_000_000, p.CreateTime);
    }

    [TestMethod]
    public void ProcessWithTwoThreads_Parsed_ReadsEveryThreadField()
    {
        var buffer = ProcessBuffer.Build(Address, Chrome, Explorer);

        var threads = SystemInfoParser.ParseProcesses(buffer, Address)[0].Threads;

        CollectionAssert.AreEqual(
            new[]
            {
                new RawThread(4321, 1_000, 2_000, 0x7FF6_1000_2000, 5, 6),
                new RawThread(4322, 3_000, 4_000, 0x7FF6_1000_3000, 2, 0),
            },
            threads.ToArray());
    }

    [TestMethod]
    [DataRow(0, "Idle")]
    [DataRow(4, "System")]
    [DataRow(88, "Process 88")]
    public void EntryWithoutName_Parsed_FallsBackToWellKnownName(int pid, string expected)
    {
        var buffer = ProcessBuffer.Build(Address, new ProcessEntry(pid, 0, null, 0, 0, 0, 0));

        var p = SystemInfoParser.ParseProcesses(buffer, Address).Single();

        Assert.AreEqual(expected, p.Name);
    }

    [TestMethod]
    public void NamePointerPastBufferEnd_Parsed_FallsBackToProcessId()
    {
        var entry = Chrome with { NamePointer = Address + 0x10_0000 };
        var buffer = ProcessBuffer.Build(Address, entry);

        var p = SystemInfoParser.ParseProcesses(buffer, Address).Single();

        Assert.AreEqual("Process 1234", p.Name);
    }

    [TestMethod]
    public void NamePointerBeforeBuffer_Parsed_FallsBackToProcessId()
    {
        var entry = Chrome with { NamePointer = Address - 0x100 };
        var buffer = ProcessBuffer.Build(Address, entry);

        var p = SystemInfoParser.ParseProcesses(buffer, Address).Single();

        Assert.AreEqual("Process 1234", p.Name);
    }

    [TestMethod]
    public void NamePointerNearTopOfAddressSpace_Parsed_FallsBackToProcessIdWithoutThrowing()
    {
        var entry = Chrome with { NamePointer = ulong.MaxValue - 4 };
        var buffer = ProcessBuffer.Build(Address, entry);

        var p = SystemInfoParser.ParseProcesses(buffer, Address).Single();

        Assert.AreEqual("Process 1234", p.Name);
    }

    [TestMethod]
    public void SecondEntryCutShort_Parsed_ReturnsOnlyTheWholeEntry()
    {
        var full = ProcessBuffer.Build(Address, Chrome, Explorer);
        var firstBlock = (int)BitConverter.ToUInt32(full, 0);
        var truncated = full.AsSpan(0, firstBlock + 0x80).ToArray();

        var processes = SystemInfoParser.ParseProcesses(truncated, Address);

        Assert.AreEqual("chrome.exe", processes.Single().Name);
    }

    [TestMethod]
    public void ThreadsCutShort_Parsed_KeepsTheThreadsThatFit()
    {
        var buffer = ProcessBuffer.Build(Address, Chrome with { Name = null });
        var truncated = buffer.AsSpan(0, SystemInfoParser.ProcessEntrySize + SystemInfoParser.ThreadEntrySize + 0x10).ToArray();

        var p = SystemInfoParser.ParseProcesses(truncated, Address).Single();

        Assert.AreEqual(4321, p.Threads.Single().ThreadId);
    }

    [TestMethod]
    public void NextOffsetPastBufferEnd_Parsed_StopsAfterFirstEntry()
    {
        var buffer = ProcessBuffer.Build(Address, Chrome, Explorer);
        BitConverter.GetBytes(0x7FFF_0000u).CopyTo(buffer, 0);

        var processes = SystemInfoParser.ParseProcesses(buffer, Address);

        Assert.AreEqual("chrome.exe", processes.Single().Name);
    }

    [TestMethod]
    public void BufferSmallerThanOneEntry_Parsed_ReturnsNothing()
    {
        var processes = SystemInfoParser.ParseProcesses(new byte[SystemInfoParser.ProcessEntrySize - 1], Address);

        Assert.IsEmpty(processes);
    }

    [TestMethod]
    public void ThreeProcessorEntries_ParsedProcessorTimes_SumsEveryField()
    {
        var buffer = ProcessBuffer.Processors((1, 10, 100, 1000, 10000), (2, 20, 200, 2000, 20000), (3, 30, 300, 3000, 30000));

        var cpu = SystemInfoParser.ParseProcessorTimes(buffer);

        Assert.AreEqual(new RawCpuTimes(6, 60, 600, 6000, 60000, 3), cpu);
    }

    [TestMethod]
    public void PartialTrailingProcessorEntry_ParsedProcessorTimes_IgnoresIt()
    {
        var buffer = ProcessBuffer.Processors((1, 10, 100, 1000, 10000), (2, 20, 200, 2000, 20000));

        var cpu = SystemInfoParser.ParseProcessorTimes(buffer.AsSpan(0, 48 + 20));

        Assert.AreEqual(new RawCpuTimes(1, 10, 100, 1000, 10000, 1), cpu);
    }
}
