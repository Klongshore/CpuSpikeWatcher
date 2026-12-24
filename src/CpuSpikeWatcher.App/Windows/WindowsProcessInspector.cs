using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using CpuSpikeWatcher.Core.Investigation;
using CpuSpikeWatcher.Core.Sampling;

namespace CpuSpikeWatcher.App.Windows;

/// <summary>Digs into an ordinary busy process. Each lookup is separate, so one refusal doesn't stop the rest.</summary>
internal sealed class WindowsProcessInspector : IProcessInspector
{
    public ProcessDetails Inspect(RawProcess process, RawProcess? parent, IReadOnlyList<ThreadUsage> hotThreads)
    {
        var problems = new List<string>();
        var pid = process.ProcessId;
        string? path = null, commandLine = null, user = null, package = null;
        IReadOnlyList<ThreadInfo> threads = [];

        var handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero)
        {
            problems.Add($"Windows wouldn't let this app look inside the process (error {Marshal.GetLastWin32Error()}). Running as administrator usually helps.");
        }
        else
        {
            try
            {
                path = Native.ProcessImagePath(handle);
                commandLine = Try(problems, "command line", () => ReadCommandLine(handle));
                user = Try(problems, "owner", () => ReadUser(handle));
                package = Try(problems, "app package", () => ReadPackage(handle));
            }
            finally
            {
                Native.CloseHandle(handle);
            }
        }

        FileVersionInfo? version = null;
        (string Status, string? Signer) signature = default;
        if (path is not null && File.Exists(path))
        {
            version = Try(problems, "file version", () => FileVersionInfo.GetVersionInfo(path));
            signature = Signatures.Check(path);
        }

        threads = Try(problems, "busiest threads", () => DescribeThreads(pid, hotThreads)) ?? [];
        var services = Try(problems, "services", () => ServiceLookup.ForProcess(pid)) ?? [];
        var title = Try(problems, "window", () =>
        {
            using var p = Process.GetProcessById(pid);
            return string.IsNullOrWhiteSpace(p.MainWindowTitle) ? null : p.MainWindowTitle;
        });

        return new ProcessDetails
        {
            Path = path,
            CommandLine = commandLine,
            UserName = user,
            Description = Blank(version?.FileDescription),
            Company = Blank(version?.CompanyName),
            Product = Blank(version?.ProductName),
            Version = Blank(version?.ProductVersion ?? version?.FileVersion),
            Signer = signature.Signer,
            Signature = signature.Status,
            ParentProcessId = process.ParentProcessId == 0 ? null : process.ParentProcessId,
            ParentName = parent?.Name,
            ParentPath = parent is null ? null : Native.ProcessImagePath(parent.ProcessId),
            PackageName = package,
            WindowTitle = title,
            StartedAt = process.CreateTime > 0 ? DateTimeOffset.FromFileTime(process.CreateTime) : null,
            Services = services,
            HotThreads = threads,
            Problems = problems,
        };
    }

    private static unsafe string? ReadCommandLine(IntPtr handle)
    {
        Native.NtQueryInformationProcess(handle, Native.ProcessCommandLineInformation, IntPtr.Zero, 0, out var needed);
        if (needed <= 0)
        {
            return null;
        }

        var buffer = Marshal.AllocHGlobal(needed);
        try
        {
            if (Native.NtQueryInformationProcess(handle, Native.ProcessCommandLineInformation, buffer, needed, out _) != 0)
            {
                return null;
            }

            // A UNICODE_STRING whose text follows it in the same buffer.
            // Length is an unsigned 16-bit byte count, and Buffer follows it at pointer alignment.
            var length = (ushort)Marshal.ReadInt16(buffer);
            var text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
            return length <= 0 || text == IntPtr.Zero ? null : Marshal.PtrToStringUni(text, length / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string? ReadUser(IntPtr handle)
    {
        if (!Native.OpenProcessToken(handle, Native.TOKEN_QUERY, out var token))
        {
            return null;
        }

        try
        {
            using var identity = new WindowsIdentity(token);
            return identity.Name;
        }
        finally
        {
            Native.CloseHandle(token);
        }
    }

    private static string? ReadPackage(IntPtr handle)
    {
        var length = 0;
        if (Native.GetPackageFullName(handle, ref length, null) != 122 /* ERROR_INSUFFICIENT_BUFFER */ || length <= 0)
        {
            return null;
        }

        var sb = new StringBuilder(length);
        return Native.GetPackageFullName(handle, ref length, sb) == 0 ? sb.ToString() : null;
    }

    private static IReadOnlyList<ThreadInfo> DescribeThreads(int pid, IReadOnlyList<ThreadUsage> hot)
    {
        if (hot.Count == 0)
        {
            return [];
        }

        var modules = LoadModules(pid);
        var list = new List<ThreadInfo>(hot.Count);
        foreach (var t in hot)
        {
            ulong start = 0;
            string? description = null;
            var thread = Native.OpenThread(Native.THREAD_QUERY_LIMITED_INFORMATION, false, t.ThreadId);
            if (thread != IntPtr.Zero)
            {
                try
                {
                    if (Native.NtQueryInformationThread(thread, Native.ThreadQuerySetWin32StartAddress, out var address, sizeof(ulong), IntPtr.Zero) == 0)
                    {
                        start = address;
                    }

                    if (Native.GetThreadDescription(thread, out var text) >= 0 && text != IntPtr.Zero)
                    {
                        description = Blank(Marshal.PtrToStringUni(text));
                        Native.LocalFree(text);
                    }
                }
                finally
                {
                    Native.CloseHandle(thread);
                }
            }

            var module = start == 0 ? null : modules.Find(start);
            var symbol = module is null ? null : $"{module.Name}+0x{start - module.Base:X}";
            list.Add(new ThreadInfo(t.ThreadId, t.Percent, module?.Name, symbol, description));
        }

        return list;
    }

    private static ModuleMap LoadModules(int pid)
    {
        var handle = Native.OpenProcess(Native.PROCESS_QUERY_INFORMATION | Native.PROCESS_VM_READ, false, pid);
        if (handle == IntPtr.Zero)
        {
            return ModuleMap.Empty;
        }

        try
        {
            var modules = new IntPtr[1024];
            if (!Native.K32EnumProcessModulesEx(handle, modules, modules.Length * IntPtr.Size, out var needed, 3 /* LIST_MODULES_ALL */))
            {
                return ModuleMap.Empty;
            }

            var count = Math.Min(needed / IntPtr.Size, modules.Length);
            var list = new List<KernelModule>(count);
            var name = new StringBuilder(260);
            for (var i = 0; i < count; i++)
            {
                if (!Native.K32GetModuleInformation(handle, modules[i], out var info, Marshal.SizeOf<Native.ModuleInfo>()))
                {
                    continue;
                }

                name.Clear();
                Native.K32GetModuleBaseNameW(handle, modules[i], name, name.Capacity);
                list.Add(new KernelModule(name.ToString(), null, (ulong)info.BaseOfDll, (uint)info.SizeOfImage));
            }

            return new ModuleMap(list);
        }
        finally
        {
            Native.CloseHandle(handle);
        }
    }

    private static T? Try<T>(List<string> problems, string what, Func<T?> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex)
        {
            problems.Add($"{what}: {ex.Message}");
            return default;
        }
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
