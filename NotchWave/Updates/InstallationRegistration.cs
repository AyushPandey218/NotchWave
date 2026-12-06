using System.Diagnostics;
using System.Globalization;
using System.Xml.Linq;
using Microsoft.Win32;

namespace NotchWave.Updates;

/// <summary>Repairs incomplete per-user setup using Velopack's own uninstall key.</summary>
internal static class InstallationRegistration
{
    internal const string RegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\NotchWaveApp";

    internal static string? Root
    {
        get
        {
            string? parent = Path.GetDirectoryName(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
            return parent != null && File.Exists(Path.Combine(parent, "Update.exe"))
                && File.Exists(Path.Combine(parent, "current", "sq.version")) ? parent : null;
        }
    }

    internal static void Ensure()
    {
        if (Root is not string root) return;
        try { Register(root); }
        catch (Exception ex) { Debug.WriteLine($"Uninstall registration: {ex.Message}"); }
    }

    internal static void Register(string root)
    {
        root = Path.GetFullPath(root);
        string updater = Path.Combine(root, "Update.exe");
        string app = Path.Combine(root, "current", "NotchWave.exe");
        if (!File.Exists(updater) || !File.Exists(app))
            throw new InvalidOperationException("The installed app or its uninstaller is missing.");
        var manifest = XDocument.Load(Path.Combine(root, "current", "sq.version"));
        var metadata = manifest.Root?.Elements().SingleOrDefault(e => e.Name.LocalName == "metadata")
            ?? throw new InvalidOperationException("Invalid installation manifest.");
        string Value(string name) => metadata.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value ?? "";
        if (Value("id") != "NotchWaveApp" || Value("version").Length == 0)
            throw new InvalidOperationException("This is not a NotchWave installation.");

        using var key = Registry.CurrentUser.CreateSubKey(RegistryPath);
        key.SetValue("DisplayName", "NotchWave");
        key.SetValue("DisplayVersion", Value("version"));
        key.SetValue("Publisher", "Ayush Pandey");
        key.SetValue("DisplayIcon", $"\"{app}\",0");
        key.SetValue("InstallLocation", root);
        key.SetValue("UninstallString", $"\"{updater}\" --uninstall");
        key.SetValue("QuietUninstallString", $"\"{updater}\" --uninstall --silent");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("SystemComponent", 0, RegistryValueKind.DWord);
        if (key.GetValue("InstallDate") == null)
            key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
    }

    internal static void Uninstall()
    {
        string root = Root ?? throw new InvalidOperationException("Uninstall is available in the installed app.");
        // Velopack confirms removal and cleans up files, shortcuts and this registry key.
        var start = new ProcessStartInfo(Path.Combine(root, "Update.exe"))
        {
            UseShellExecute = true,
            WorkingDirectory = root,
        };
        start.ArgumentList.Add("--uninstall");
        Process.Start(start);
    }
}
