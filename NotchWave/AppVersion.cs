using System.Reflection;

namespace NotchWave;

/// <summary>
/// NotchWave's own version, read from the app itself (the release workflow stamps it),
/// so websites and the crash log always see the real number.
/// </summary>
internal static class AppVersion
{
    /// <summary>"0.1.12", say (without the build's commit hash).</summary>
    public static string Text { get; } = Read();

    /// <summary>How NotchWave introduces itself to lrclib, MET Norway and GitHub.</summary>
    public static string UserAgent { get; } = $"NotchWave/{Text} (+https://github.com/AyushPandey218/NotchWave)";

    private static string Read()
    {
        var assembly = typeof(AppVersion).Assembly;
        string? v = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                    ?? assembly.GetName().Version?.ToString(3);
        if (string.IsNullOrWhiteSpace(v)) return "0.0.0";
        int plus = v.IndexOf('+'); // .NET adds "+<commit>" to the informational version
        return plus > 0 ? v[..plus] : v;
    }
}
