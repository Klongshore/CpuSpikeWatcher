using System.Diagnostics;
using System.Runtime.InteropServices;
using CpuSpikeWatcher.Core.Sampling;

namespace CpuSpikeWatcher.App.Windows;

/// <summary>
/// Reads every process and thread's CPU time in one call (the same source Task Manager uses), so it works for
/// protected processes too and needs no administrator rights.
/// </summary>
internal sealed unsafe class NtSnapshotSource : ISnapshotSource, IDisposable
{
    // Room for a full processor group. Environment.ProcessorCount can be lower (it follows the process's affinity
    // and job limits), and Windows refuses a buffer smaller than the group, so don't size the buffer from it.
    private const int MaxProcessorsPerGroup = 64;

    private IntPtr _buffer;
    private int _size = 1024 * 1024;

    public RawSnapshot Take()
    {
        var timestamp = DateTimeOffset.Now;
        var ticks = (long)(Stopwatch.GetTimestamp() * ((double)TimeSpan.TicksPerSecond / Stopwatch.Frequency));
        var cpu = ReadProcessorTimes();
        var processes = ReadProcesses();
        return new RawSnapshot(timestamp, ticks, cpu, processes);
    }

    public void Dispose()
    {
        if (_buffer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_buffer);
            _buffer = IntPtr.Zero;
        }
    }

    private RawCpuTimes ReadProcessorTimes()
    {
        var length = Core.Sampling.SystemInfoParser.ProcessorEntrySize * MaxProcessorsPerGroup;
        var buffer = stackalloc byte[length];
        var status = Native.NtQuerySystemInformation(Native.SystemProcessorPerformanceInformation, (IntPtr)buffer, length, out var returned);
        if (status != 0)
        {
            throw new InvalidOperationException($"Windows didn't give processor times (0x{status:X8}).");
        }

        return SystemInfoParser.ParseProcessorTimes(new ReadOnlySpan<byte>(buffer, Math.Min(returned, length)));
    }

    private IReadOnlyList<RawProcess> ReadProcesses()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (_buffer == IntPtr.Zero)
            {
                _buffer = Marshal.AllocHGlobal(_size);
            }

            var status = Native.NtQuerySystemInformation(Native.SystemProcessInformation, _buffer, _size, out var needed);
            if (status == Native.StatusInfoLengthMismatch)
            {
                Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
                _size = Math.Max(_size * 2, needed + (256 * 1024));
                continue;
            }

            if (status != 0)
            {
                throw new InvalidOperationException($"Windows didn't list processes (0x{status:X8}).");
            }

            return SystemInfoParser.ParseProcesses(new ReadOnlySpan<byte>((void*)_buffer, _size), (ulong)_buffer);
        }

        throw new InvalidOperationException("The process list kept growing while it was being read.");
    }
}
