namespace NotchWave.Native;

/// <summary>
/// The Effects setting (General → Performance), shared by everything that moves.
///
///  Best     — every refresh of the screen (60, 120, 144 Hz…), everything moving.
///  Balanced — at most 60 frames a second, everything moving.
///  Light    — at most 30 frames a second; backgrounds hold still (the drifting cover,
///             the colour glows, the water); no page or dock animations.
/// </summary>
internal static class Motion
{
    public const int Best = 0, Balanced = 1, Light = 2;

    public static int Level { get; private set; } = Best;

    /// <summary>Fires when the level changes, for things that animate on their own (the water).</summary>
    public static event Action? Changed;

    public static void Set(int level)
    {
        level = Math.Clamp(level, Best, Light);
        if (level == Level) return;
        Level = level;
        Changed?.Invoke();
    }

    /// <summary>The frame-rate cap; 0 = none, draw on every screen refresh.</summary>
    public static double MaxFps => Level switch { Best => 0, Balanced => 60, _ => 30 };

    /// <summary>Backgrounds hold still.</summary>
    public static bool Calm => Level == Light;
}
