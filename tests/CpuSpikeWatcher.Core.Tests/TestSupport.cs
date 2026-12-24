using System.Buffers.Binary;
using System.Text;
using CpuSpikeWatcher.Core.Investigation;
using CpuSpikeWatcher.Core.Sampling;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace CpuSpikeWatcher.Core.Tests;

/// <summary>A fresh temporary folder per test, deleted again on dispose.</summary>
internal sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CpuSpikeWatcherTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal static class TestTime
{
    /// <summary>A fixed moment in Eastern Standard Time.</summary>
    public static readonly DateTimeOffset Start = new(2026, 12, 16, 9, 0, 0, TimeSpan.FromHours(-5));

    public static DateTimeOffset At(double seconds) => Start + TimeSpan.FromSeconds(seconds);
}

/// <summary>Builders for the raw and computed sampling types.</summary>
internal static class Raw
{
    public static RawThread Thread(int id, long kernel = 0, long user = 0, ulong start = 0, int state = 5, int waitReason = 0) =>
        new(id, kernel, user, start, state, waitReason);

    public static RawProcess Process(int pid, string name, long kernel = 0, long user = 0, long createTime = 1_000, int parent = 700, int session = 1, params RawThread[] threads) =>
        new(pid, parent, name, createTime, kernel, user, session, threads);

    public static RawCpuTimes Cpu(long idle = 0, long kernel = 0, long user = 0, long dpc = 0, long interrupt = 0, int processors = 4) =>
        new(idle, kernel, user, dpc, interrupt, processors);

    public static RawSnapshot Snapshot(double seconds, RawCpuTimes cpu, params RawProcess[] processes) =>
        new(TestTime.At(seconds), TimeSpan.FromSeconds(seconds).Ticks, cpu, processes);

    public static ProcessUsage Usage(int pid, string name, double percent, long createTime = 1_000) =>
        new(new ProcessKey(pid, createTime), name, percent, 0);

    public static ProcessUsage Interrupts(double percent) =>
        new(SpecialProcesses.Interrupts, SpecialProcesses.InterruptsName, percent, percent);

    /// <summary>A sample ending <paramref name="seconds"/> after the start, covering <paramref name="intervalSeconds"/>.</summary>
    public static UsageSample Sample(double seconds, double intervalSeconds = 1, double total = 0, double interrupts = 0, double dpc = 0, params ProcessUsage[] processes) =>
        new(TestTime.At(seconds), TimeSpan.FromSeconds(intervalSeconds), TimeSpan.FromSeconds(intervalSeconds).Ticks * 4, total, interrupts, dpc, processes);
}

internal sealed record ThreadEntry(int ThreadId, long KernelTime, long UserTime, ulong StartAddress, int State, int WaitReason);

internal sealed record ProcessEntry(
    int ProcessId,
    int ParentProcessId,
    string? Name,
    long CreateTime,
    long KernelTime,
    long UserTime,
    int SessionId,
    params ThreadEntry[] Threads)
{
    /// <summary>Overrides the name pointer written into the entry (to point it somewhere wrong).</summary>
    public ulong? NamePointer { get; init; }
}

/// <summary>
/// Builds a little-endian SYSTEM_PROCESS_INFORMATION buffer as 64-bit Windows lays it out, using the offsets in
/// SystemInfoParser: each entry is followed by its threads and then its UTF-16 name.
/// </summary>
internal static class ProcessBuffer
{
    public static byte[] Build(ulong bufferAddress, params ProcessEntry[] entries)
    {
        var sizes = entries.Select(BlockSize).ToArray();
        var buffer = new byte[sizes.Sum()];
        var offset = 0;
        for (var i = 0; i < entries.Length; i++)
        {
            var e = entries[i];
            var span = buffer.AsSpan(offset, sizes[i]);
            var nameOffset = SystemInfoParser.ProcessEntrySize + (e.Threads.Length * SystemInfoParser.ThreadEntrySize);
            var nameBytes = e.Name is null ? [] : Encoding.Unicode.GetBytes(e.Name);

            BinaryPrimitives.WriteUInt32LittleEndian(span, i == entries.Length - 1 ? 0u : (uint)sizes[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(span[0x04..], (uint)e.Threads.Length);
            BinaryPrimitives.WriteInt64LittleEndian(span[0x20..], e.CreateTime);
            BinaryPrimitives.WriteInt64LittleEndian(span[0x28..], e.UserTime);
            BinaryPrimitives.WriteInt64LittleEndian(span[0x30..], e.KernelTime);
            BinaryPrimitives.WriteUInt16LittleEndian(span[0x38..], (ushort)nameBytes.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(span[0x3A..], (ushort)(nameBytes.Length + 2));
            var pointer = e.NamePointer ?? (e.Name is null ? 0UL : bufferAddress + (ulong)(offset + nameOffset));
            BinaryPrimitives.WriteUInt64LittleEndian(span[0x40..], pointer);
            BinaryPrimitives.WriteUInt64LittleEndian(span[0x50..], (ulong)e.ProcessId);
            BinaryPrimitives.WriteUInt64LittleEndian(span[0x58..], (ulong)e.ParentProcessId);
            BinaryPrimitives.WriteUInt32LittleEndian(span[0x64..], (uint)e.SessionId);

            for (var t = 0; t < e.Threads.Length; t++)
            {
                var th = e.Threads[t];
                var ts = span.Slice(SystemInfoParser.ProcessEntrySize + (t * SystemInfoParser.ThreadEntrySize), SystemInfoParser.ThreadEntrySize);
                BinaryPrimitives.WriteInt64LittleEndian(ts, th.KernelTime);
                BinaryPrimitives.WriteInt64LittleEndian(ts[0x08..], th.UserTime);
                BinaryPrimitives.WriteUInt64LittleEndian(ts[0x20..], th.StartAddress);
                BinaryPrimitives.WriteUInt64LittleEndian(ts[0x28..], (ulong)e.ProcessId);
                BinaryPrimitives.WriteUInt64LittleEndian(ts[0x30..], (ulong)th.ThreadId);
                BinaryPrimitives.WriteUInt32LittleEndian(ts[0x44..], (uint)th.State);
                BinaryPrimitives.WriteUInt32LittleEndian(ts[0x48..], (uint)th.WaitReason);
            }

            nameBytes.CopyTo(span[nameOffset..]);
            offset += sizes[i];
        }

        return buffer;
    }

    /// <summary>A SystemProcessorPerformanceInformation buffer: one 48-byte entry per processor.</summary>
    public static byte[] Processors(params (long Idle, long Kernel, long User, long Dpc, long Interrupt)[] processors)
    {
        var buffer = new byte[processors.Length * SystemInfoParser.ProcessorEntrySize];
        for (var i = 0; i < processors.Length; i++)
        {
            var e = buffer.AsSpan(i * SystemInfoParser.ProcessorEntrySize, SystemInfoParser.ProcessorEntrySize);
            var p = processors[i];
            BinaryPrimitives.WriteInt64LittleEndian(e, p.Idle);
            BinaryPrimitives.WriteInt64LittleEndian(e[8..], p.Kernel);
            BinaryPrimitives.WriteInt64LittleEndian(e[16..], p.User);
            BinaryPrimitives.WriteInt64LittleEndian(e[24..], p.Dpc);
            BinaryPrimitives.WriteInt64LittleEndian(e[32..], p.Interrupt);
            BinaryPrimitives.WriteUInt32LittleEndian(e[40..], 1234);
        }

        return buffer;
    }

    private static int BlockSize(ProcessEntry e)
    {
        var size = SystemInfoParser.ProcessEntrySize
            + (e.Threads.Length * SystemInfoParser.ThreadEntrySize)
            + (e.Name is null ? 0 : Encoding.Unicode.GetByteCount(e.Name));
        return (size + 7) & ~7;
    }
}

/// <summary>Builders for spike records used by the reporting and logging tests.</summary>
internal static class TestRecords
{
    public static SpikeRecord Process(string name = "chrome.exe", int pid = 1234, double startSeconds = 0, double durationSeconds = 6, bool ongoing = true) =>
        new()
        {
            ProcessName = name,
            ProcessId = pid,
            Kind = SpikeKind.Process,
            StartedAt = TestTime.At(startSeconds),
            DetectedAt = TestTime.At(startSeconds + durationSeconds),
            EndedAt = ongoing ? null : TestTime.At(startSeconds + durationSeconds),
            Duration = TimeSpan.FromSeconds(durationSeconds),
            PeakPercent = 60,
            AveragePercent = 45,
            Ongoing = ongoing,
            Summary = name,
        };
}
