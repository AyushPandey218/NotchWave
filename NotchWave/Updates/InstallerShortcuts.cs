using System.Diagnostics;
using System.Runtime.InteropServices;

namespace NotchWave.Updates;

/// <summary>
/// Shell shortcut creation can hang inside Windows. Do it after normal app launch,
/// in a bounded helper process, never inside Velopack's critical install hooks.
/// </summary>
internal static class InstallerShortcuts
{
    internal const string HelperArgument = "--notchwave-create-shortcuts";

    private static string? InstalledRoot()
    {
        string current = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        string? root = Path.GetDirectoryName(current);
        return root != null && File.Exists(Path.Combine(current, "sq.version"))
            && File.Exists(Path.Combine(root, "Update.exe"))
            && File.Exists(Path.Combine(root, "NotchWave.exe")) ? root : null;
    }

    private static IEnumerable<string> Locations()
    {
        foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory })
        {
            string directory = Environment.GetFolderPath(folder);
            if (!string.IsNullOrEmpty(directory)) yield return Path.Combine(directory, "NotchWave.lnk");
        }
    }

    internal static async Task EnsureAsync()
    {
        if (InstalledRoot() == null || Locations().All(File.Exists)) return;
        try
        {
            // This process never owns or closes the installer or the main app.
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            start.ArgumentList.Add(HelperArgument);
            using var helper = Process.Start(start);
            if (helper == null) return;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try { await helper.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!helper.HasExited) helper.Kill();
                Log("Shortcut creation timed out; setup and the app are unaffected. Will retry on next launch.");
            }
        }
        catch (Exception ex) { Log($"Could not start shortcut helper: {ex.Message}"); }
    }

    // Runs on Program.Main's STA thread in the helper process, before WinUI starts.
    internal static int Create()
    {
        string? root = InstalledRoot();
        if (root == null) return 0;
        object? shell = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell")
                ?? throw new InvalidOperationException("Windows Script Host is unavailable.");
            shell = Activator.CreateInstance(shellType)!;
            foreach (string path in Locations())
            {
                if (File.Exists(path)) continue; // Respect existing/user-customized shortcuts.
                object? shortcut = null;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    shortcut = ((dynamic)shell).CreateShortcut(path);
                    dynamic link = shortcut;
                    link.TargetPath = Path.Combine(root, "NotchWave.exe"); // stable update-safe stub
                    link.WorkingDirectory = root;
                    link.IconLocation = Path.Combine(root, "current", "Assets", "NotchWave.ico");
                    link.Description = "NotchWave";
                    link.Save();
                }
                finally { if (shortcut != null) Marshal.FinalReleaseComObject(shortcut); }
            }
            return 0;
        }
        catch (Exception ex) { Log($"Shortcut creation failed: {ex.Message}"); return 1; }
        finally { if (shell != null) Marshal.FinalReleaseComObject(shell); }
    }

    private static void Log(string message)
    {
        try
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NotchWave");
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "shortcuts.log"), $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch { Debug.WriteLine(message); }
    }
}
