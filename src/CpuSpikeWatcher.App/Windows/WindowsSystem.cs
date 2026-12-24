using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using CpuSpikeWatcher.Core.Investigation;
using CpuSpikeWatcher.Core.Windows;
using Microsoft.Win32;

namespace CpuSpikeWatcher.App.Windows;

internal static class WindowsSystem
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "CpuSpikeWatcher";
    private static readonly Lazy<bool> Admin = new(() =>
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    });

    public static bool IsAdministrator() => Admin.Value;

    /// <summary>Starts a second copy as administrator (Windows asks first). False if the user said no.</summary>
    public static bool RestartAsAdministrator()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--elevated-restart") { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Turns on the debug privilege administrators have but don't use by default. Newer Windows 11 only gives
    /// drivers' addresses to processes that have it on.
    /// </summary>
    public static void EnableDebugPrivilege()
    {
        using var self = Process.GetCurrentProcess();
        if (!IsAdministrator() || !Native.OpenProcessToken(self.Handle, Native.TOKEN_ADJUST_PRIVILEGES | Native.TOKEN_QUERY, out var token))
        {
            return;
        }

        try
        {
            if (Native.LookupPrivilegeValueW(null, "SeDebugPrivilege", out var luid))
            {
                var state = new Native.TokenPrivileges { Count = 1, Luid = luid, Attributes = 2 /* SE_PRIVILEGE_ENABLED */ };
                Native.AdjustTokenPrivileges(token, false, ref state, Marshal.SizeOf<Native.TokenPrivileges>(), IntPtr.Zero, IntPtr.Zero);
            }
        }
        finally
        {
            Native.CloseHandle(token);
        }
    }

    public static bool IsStartupTaskInstalled() => RunSchtasks($"/Query /TN \"{StartupTask.TaskName}\"", out _) == 0;

    public static bool IsRunKeySet()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) is not null;
    }

    /// <summary>
    /// As administrator: a Task Scheduler entry that starts it as administrator with no prompt. Otherwise: your
    /// own sign-in's Run key (it then runs without administrator rights). Returns a problem to show, or null.
    /// </summary>
    public static string? SetStartWithWindows(bool enabled)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            key.DeleteValue(RunValue, throwOnMissingValue: false);
            if (enabled && !IsAdministrator())
            {
                key.SetValue(RunValue, $"\"{Environment.ProcessPath}\" --minimized");
                return null;
            }
        }

        if (!IsAdministrator())
        {
            if (IsStartupTaskInstalled())
            {
                return "The administrator start-up entry can only be removed while running as administrator.";
            }

            return null;
        }

        if (!enabled)
        {
            if (IsStartupTaskInstalled() && RunSchtasks($"/Delete /TN \"{StartupTask.TaskName}\" /F", out var deleteOutput) != 0)
            {
                return "Task Scheduler wouldn't remove the start-up entry: " + deleteOutput;
            }

            return null;
        }

        // A fresh random name, created new and held open without write sharing while schtasks reads it, so another
        // program can't swap in its own task definition between writing and registering.
        var file = Path.Combine(Path.GetTempPath(), "CpuSpikeWatcher-task-" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            var user = WindowsIdentity.GetCurrent().Name;
            var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(StartupTask.BuildXml(Environment.ProcessPath!, user))).ToArray();
            using var held = new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
            held.Write(bytes);
            held.Flush(flushToDisk: true);
            return RunSchtasks($"/Create /TN \"{StartupTask.TaskName}\" /XML \"{file}\" /F", out var output) == 0
                ? null
                : "Task Scheduler wouldn't add the start-up entry: " + output;
        }
        finally
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    private static int RunSchtasks(string arguments, out string output)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit(15_000);
        output = (stderr + " " + stdout.Result).Trim();
        return process.HasExited ? process.ExitCode : -1;
    }
}

internal sealed class WindowsContext : ISystemContext
{
    public TimeSpan? UserIdleFor()
    {
        var info = new Native.LastInputInfo { Size = Marshal.SizeOf<Native.LastInputInfo>() };
        if (!Native.GetLastInputInfo(ref info))
        {
            return null;
        }

        var now = (uint)Native.GetTickCount64();
        return TimeSpan.FromMilliseconds(unchecked(now - info.Time));
    }

    public bool? OnBattery() => SystemInformation.PowerStatus.PowerLineStatus switch
    {
        PowerLineStatus.Offline => true,
        PowerLineStatus.Online => false,
        _ => null,
    };
}
