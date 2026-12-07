using System.Diagnostics;

namespace NotchWave;

/// <summary>
/// Writes errors to %LOCALAPPDATA%\NotchWave\crash.log, so a problem leaves a trace
/// instead of NotchWave just disappearing. The file is kept small: past 256 KB the
/// old log moves to crash.old.log and a fresh one starts.
/// </summary>
internal static class CrashLog
{
    private const long MaxBytes = 256 * 1024;
    private static readonly object gate = new();

    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NotchWave");

    public static string FilePath { get; } = Path.Combine(Folder, "crash.log");

    /// <summary>Notes an error: where it happened (in plain words) and the details.</summary>
    public static void Write(string where, Exception? ex, bool fatal = false)
    {
        Debug.WriteLine($"{where}: {ex}");
        try
        {
            lock (gate)
            {
                Directory.CreateDirectory(Folder);
                var file = new FileInfo(FilePath);
                if (file.Exists && file.Length > MaxBytes)
                    File.Move(FilePath, Path.Combine(Folder, "crash.old.log"), overwrite: true);

                string entry =
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] NotchWave {AppVersion.Text} · {(fatal ? "CRASH" : "error")} · {where}{Environment.NewLine}" +
                    $"{ex}{Environment.NewLine}{Environment.NewLine}";
                File.AppendAllText(FilePath, entry);
            }
        }
        catch
        {
            // Never let the log itself cause a problem.
        }
    }
}
