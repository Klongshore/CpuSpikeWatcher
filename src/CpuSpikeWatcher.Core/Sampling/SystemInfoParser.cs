using System.Buffers.Binary;
using System.Text;

namespace CpuSpikeWatcher.Core.Sampling;

/// <summary>
/// Reads the buffers that NtQuerySystemInformation fills on 64-bit Windows. Kept apart from the P/Invoke so the
/// byte layout can be tested anywhere.
/// </summary>
public static class SystemInfoParser
{
    /// <summary>sizeof(SYSTEM_PROCESS_INFORMATION) on x64.</summary>
    public const int ProcessEntrySize = 0x100;

    /// <summary>sizeof(SYSTEM_THREAD_INFORMATION) on x64.</summary>
    public const int ThreadEntrySize = 0x50;

    /// <summary>sizeof(SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION).</summary>
    public const int ProcessorEntrySize = 48;

    /// <summary>
    /// Parses a SystemProcessInformation (class 5) buffer. Process names are pointers into the same buffer, so the
    /// buffer's own address is needed to find them. A damaged entry ends the list rather than throwing.
    /// </summary>
    public static IReadOnlyList<RawProcess> ParseProcesses(ReadOnlySpan<byte> buffer, ulong bufferAddress)
    {
        var list = new List<RawProcess>();
        var offset = 0;
        while (offset >= 0 && offset + ProcessEntrySize <= buffer.Length)
        {
            var entry = buffer[offset..];
            var next = BinaryPrimitives.ReadUInt32LittleEndian(entry);
            var threadCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(entry[0x04..]);
            var createTime = BinaryPrimitives.ReadInt64LittleEndian(entry[0x20..]);
            var userTime = BinaryPrimitives.ReadInt64LittleEndian(entry[0x28..]);
            var kernelTime = BinaryPrimitives.ReadInt64LittleEndian(entry[0x30..]);
            var nameBytes = BinaryPrimitives.ReadUInt16LittleEndian(entry[0x38..]);
            var namePointer = BinaryPrimitives.ReadUInt64LittleEndian(entry[0x40..]);
            var pid = (int)BinaryPrimitives.ReadUInt64LittleEndian(entry[0x50..]);
            var parentPid = (int)BinaryPrimitives.ReadUInt64LittleEndian(entry[0x58..]);
            var sessionId = (int)BinaryPrimitives.ReadUInt32LittleEndian(entry[0x64..]);

            var name = ReadName(buffer, bufferAddress, namePointer, nameBytes) ?? DefaultName(pid);
            var threads = new List<RawThread>(Math.Max(0, Math.Min(threadCount, 4096)));
            for (var i = 0; i < threadCount; i++)
            {
                var start = ProcessEntrySize + (i * ThreadEntrySize);
                if (start + ThreadEntrySize > entry.Length)
                {
                    break;
                }

                var t = entry.Slice(start, ThreadEntrySize);
                threads.Add(new RawThread(
                    ThreadId: (int)BinaryPrimitives.ReadUInt64LittleEndian(t[0x30..]),
                    KernelTime: BinaryPrimitives.ReadInt64LittleEndian(t),
                    UserTime: BinaryPrimitives.ReadInt64LittleEndian(t[0x08..]),
                    StartAddress: BinaryPrimitives.ReadUInt64LittleEndian(t[0x20..]),
                    State: (int)BinaryPrimitives.ReadUInt32LittleEndian(t[0x44..]),
                    WaitReason: (int)BinaryPrimitives.ReadUInt32LittleEndian(t[0x48..])));
            }

            list.Add(new RawProcess(pid, parentPid, name, createTime, kernelTime, userTime, sessionId, threads));
            if (next == 0)
            {
                break;
            }

            offset += (int)next;
        }

        return list;
    }

    /// <summary>Parses a SystemProcessorPerformanceInformation (class 8) buffer: one entry per logical processor, summed.</summary>
    public static RawCpuTimes ParseProcessorTimes(ReadOnlySpan<byte> buffer)
    {
        long idle = 0, kernel = 0, user = 0, dpc = 0, interrupt = 0;
        var count = buffer.Length / ProcessorEntrySize;
        for (var i = 0; i < count; i++)
        {
            var e = buffer.Slice(i * ProcessorEntrySize, ProcessorEntrySize);
            idle += BinaryPrimitives.ReadInt64LittleEndian(e);
            kernel += BinaryPrimitives.ReadInt64LittleEndian(e[8..]);
            user += BinaryPrimitives.ReadInt64LittleEndian(e[16..]);
            dpc += BinaryPrimitives.ReadInt64LittleEndian(e[24..]);
            interrupt += BinaryPrimitives.ReadInt64LittleEndian(e[32..]);
        }

        return new RawCpuTimes(idle, kernel, user, dpc, interrupt, count);
    }

    private static string? ReadName(ReadOnlySpan<byte> buffer, ulong bufferAddress, ulong pointer, int byteLength)
    {
        if (pointer == 0 || byteLength == 0 || pointer < bufferAddress)
        {
            return null;
        }

        var start = pointer - bufferAddress;
        if (start + (ulong)byteLength > (ulong)buffer.Length)
        {
            return null;
        }

        return Encoding.Unicode.GetString(buffer.Slice((int)start, byteLength));
    }

    private static string DefaultName(int pid) => pid switch
    {
        0 => "Idle",
        4 => "System",
        _ => $"Process {pid}",
    };
}
