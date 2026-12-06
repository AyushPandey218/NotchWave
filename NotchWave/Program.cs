using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace NotchWave;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Installer and updater hooks come first: Velopack starts the app briefly during
        // install, update and uninstall, and this answers those runs and exits.
        Velopack.VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ =>
            {
                // Leave nothing behind: stop starting with Windows.
                try { Settings.AppSettings.StartsWithWindows = false; } catch { }
            })
            .Run();

        // Only one NotchWave per user session.
        using var mutex = new Mutex(initiallyOwned: true, @"Local\NotchWave.SingleInstance", out bool first);
        if (!first)
        {
            return 0;
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            new App();
        });
        return 0;
    }
}
