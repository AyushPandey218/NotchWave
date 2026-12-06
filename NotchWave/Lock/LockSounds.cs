using Windows.Media.Core;
using Windows.Media.Playback;

namespace NotchWave.Lock;

/// <summary>The lock and unlock clicks.</summary>
public static class LockSounds
{
    private static readonly Dictionary<string, MediaPlayer> players = new();

    /// <summary>Plays "lock" or "unlock" from Assets\Sounds.</summary>
    public static void Play(string name)
    {
        try
        {
            if (!players.TryGetValue(name, out var player))
            {
                string path = Path.Combine(AppContext.BaseDirectory, "Assets", "Sounds", name + ".wav");
                if (!File.Exists(path)) return;
                player = new MediaPlayer { Source = MediaSource.CreateFromUri(new Uri(path)), Volume = 0.6 };
                // Not a media session: don't show up in Windows' media controls (or in the notch).
                player.CommandManager.IsEnabled = false;
                players[name] = player;
            }
            player.PlaybackSession.Position = TimeSpan.Zero;
            player.Play();
        }
        catch (Exception)
        {
            // A missing sound is never worth an error.
        }
    }
}
