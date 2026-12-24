using System.Runtime.InteropServices;
using CpuSpikeWatcher.Core.Investigation;

namespace CpuSpikeWatcher.App.Windows;

/// <summary>Which Windows services run inside a process (svchost.exe hosts many).</summary>
internal static class ServiceLookup
{
    private const uint ScManagerEnumerateService = 0x0004;
    private const uint ServiceWin32 = 0x30;
    private const uint ServiceActive = 0x1;
    private const int ScEnumProcessInfo = 0;
    private const int EntrySize = 56; // ENUM_SERVICE_STATUS_PROCESSW on x64
    private const int ProcessIdOffset = 16 + (7 * 4);

    public static IReadOnlyList<ServiceInfo> ForProcess(int processId)
    {
        var found = new List<ServiceInfo>();
        var manager = Native.OpenSCManagerW(null, null, ScManagerEnumerateService);
        if (manager == IntPtr.Zero)
        {
            return found;
        }

        var size = 256 * 1024;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            var resume = 0;
            for (var round = 0; round < 20; round++)
            {
                var ok = Native.EnumServicesStatusExW(manager, ScEnumProcessInfo, ServiceWin32, ServiceActive, buffer, size, out var needed, out var count, ref resume, null);
                for (var i = 0; i < count; i++)
                {
                    var entry = buffer + (i * EntrySize);
                    if (Marshal.ReadInt32(entry, ProcessIdOffset) != processId)
                    {
                        continue;
                    }

                    var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(entry)) ?? "";
                    var display = Marshal.PtrToStringUni(Marshal.ReadIntPtr(entry, IntPtr.Size)) ?? name;
                    found.Add(new ServiceInfo(name, display));
                }

                if (ok || Marshal.GetLastWin32Error() != 234 /* ERROR_MORE_DATA */)
                {
                    break;
                }

                if (needed > size)
                {
                    Marshal.FreeHGlobal(buffer);
                    size = needed + 4096;
                    buffer = Marshal.AllocHGlobal(size);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            Native.CloseServiceHandle(manager);
        }

        return found.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
