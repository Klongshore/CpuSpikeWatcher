using CpuSpikeWatcher.App.Ui;

namespace CpuSpikeWatcher.App;

internal static class Program
{
    private const string MutexName = @"Local\CpuSpikeWatcher.SingleInstance";
    internal const string ShowEventName = @"Local\CpuSpikeWatcher.Show";

    [STAThread]
    private static void Main(string[] args)
    {
        Mutex? mutex;
        try
        {
            mutex = new Mutex(false, MutexName);
        }
        catch (UnauthorizedAccessException)
        {
            // An administrator copy is running: its mutex isn't open to a normal-rights process.
            mutex = null;
        }

        using var ownedMutex = mutex;
        var waitForOld = args.Contains("--elevated-restart") ? TimeSpan.FromSeconds(15) : TimeSpan.Zero;
        bool owned;
        try
        {
            owned = mutex?.WaitOne(waitForOld) ?? false;
        }
        catch (AbandonedMutexException)
        {
            owned = true;
        }

        if (!owned)
        {
            // Already running: bring that window forward instead of starting a second watcher.
            try
            {
                using var show = EventWaitHandle.OpenExisting(ShowEventName);
                show.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            return;
        }

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
            MessageBox.Show(e.Exception.Message, "CPU Spike Watcher", MessageBoxButtons.OK, MessageBoxIcon.Error);

        using var services = AppServices.Create();
        Application.Run(new MainForm(services, startMinimized: args.Contains("--minimized")));
        mutex!.ReleaseMutex();
    }
}
