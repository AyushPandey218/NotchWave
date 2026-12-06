using System.Runtime.InteropServices;

namespace NotchWave.Native;

/// <summary>Asks Windows not to dim or sleep the screen (only while it's wanted).</summary>
internal static class Awake
{
    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
    private const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x1, ES_DISPLAY_REQUIRED = 0x2;

    private static bool on;

    /// <summary>Call from the UI thread; the request lasts until it's switched off or the app quits.</summary>
    public static void Keep(bool keep)
    {
        if (keep == on) return;
        on = keep;
        SetThreadExecutionState(keep ? ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED : ES_CONTINUOUS);
    }
}
