using System;
using System.Threading;
using System.Windows.Forms;

namespace Quiver;

internal static class Program
{
    private const string MutexName = @"Local\Quiver.SingleInstance.v1";
    private const string ShowEventName = @"Local\Quiver.Show.v1";

    /// <summary>
    ///   Quiver.exe                → show the popup (or toggle the running instance)
    ///   Quiver.exe --background   → start resident without showing (used by "Start with Windows")
    ///   Quiver.exe --launch "p"   → open p and exit (used by jump list entries)
    /// </summary>
    [STAThread]
    private static void Main(string[] args)
    {
        if (JumpListBuilder.ParseLaunchArgs(args) is { } target)
        {
            string? error = ShellActions.Launch(target, false);
            if (error != null)
            {
                ApplicationConfiguration.Initialize();
                MessageBox.Show(error, "Quiver", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return;
        }

        bool background = Array.Exists(args, a => a.Equals("--background", StringComparison.OrdinalIgnoreCase));

        using var mutex = new Mutex(true, MutexName, out bool firstInstance);
        if (!firstInstance)
        {
            if (background) return;
            // We were started by the user's click, so we hold foreground rights; pass them on
            // so the resident instance can bring its popup to the front.
            Native.AllowSetForegroundWindow(Native.ASFW_ANY);
            try
            {
                using var signal = EventWaitHandle.OpenExisting(ShowEventName);
                signal.Set();
            }
            catch { /* resident instance is shutting down; nothing to do */ }
            return;
        }

        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);

        ApplicationConfiguration.Initialize();
        using var form = new LauncherForm(showEvent);
        form.Start(showNow: !background);
        Application.Run();
        GC.KeepAlive(mutex);
    }
}
