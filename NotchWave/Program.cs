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
            .OnAfterInstallFastCallback(_ => Updates.InstallationRegistration.Ensure())
            .OnAfterUpdateFastCallback(_ => Updates.InstallationRegistration.Ensure())
            .OnBeforeUninstallFastCallback(_ =>
            {
                // Leave nothing behind: stop starting with Windows.
                try { Settings.AppSettings.StartsWithWindows = false; } catch { }
            })
            .Run();

        if (args.Length == 1 && args[0] == Updates.InstallerShortcuts.HelperArgument)
            return Updates.InstallerShortcuts.Create();

        Updates.InstallationRegistration.Ensure();

        // Only one NotchWave per user session.
        using var mutex = new Mutex(initiallyOwned: true, @"Local\NotchWave.SingleInstance", out bool first);
        if (!first)
        {
            return 0;
        }

        // Whatever still gets through is written down before NotchWave closes.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            CrashLog.Write("background", e.ExceptionObject as Exception, fatal: e.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.Write("background task", e.Exception);
            e.SetObserved();
        };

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
