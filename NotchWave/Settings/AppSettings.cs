using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace NotchWave.Settings;


/// <summary>
/// Everything the user can change, saved to %LOCALAPPDATA%\NotchWave\settings.json.
/// </summary>
/// <summary>How the main window looks.</summary>

public sealed class AppSettings
{
    public bool Lyrics { get; set; } = true;
    public bool DesktopLyrics { get; set; } = true;          // the album (or lyrics) on the desktop, on/off
    public Desktop.DesktopStyle DesktopStyle { get; set; } = Desktop.DesktopStyle.Lyrics;
    public Desktop.LyricStyle LyricStyle { get; set; } = Desktop.LyricStyle.Lines;
    public Desktop.LyricBackground LyricBackground { get; set; } = Desktop.LyricBackground.Cover;
    public string LyricColor { get; set; } = "album"; // "album" or a hex colour like "FF6EC7"
    public double LyricScatter { get; set; } = DefaultScatter;
    public double LyricTilt { get; set; } = DefaultTilt;
    public bool LyricPictures { get; set; } = true;
    public double LyricCoverBlur { get; set; }              // Cover background: 0 sharp … 1 soft
    public double LyricSize { get; set; } = 0.5;         // desktop lyrics: 0 small … 1 big (0.5 = normal)
    public double LockLyricSize { get; set; } = 0.5;     // lock-screen lyrics: 0 small … 1 big
    public bool LockBlackWhite { get; set; } = true;     // the lock screen in black and white
    public bool LyricsOnLock { get; set; }
    public double LyricOffset { get; set; }             // Lyrics sync: seconds later (+) or earlier (−), every song
    public Dictionary<string, double> SongLyricOffsets { get; set; } = new(); // per-song fixes (Ctrl+Alt+[ / ])
    public bool KeepScreenOn { get; set; }

    public const double DefaultScatter = 0.35, DefaultTilt = 0.2;

    public bool Weather { get; set; } = true;
    public string CalendarLink { get; set; } = "";    // the calendar's private iCal address
    public int CalendarRemind { get; set; } = 10;       // minutes before an event
    public bool AutoLocation { get; set; } = true;     // find the city by itself
    public string City { get; set; } = "";
    public string CityDetail { get; set; } = "";
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public bool Fahrenheit { get; set; }

    // ----- the notch ("island") -----
    public bool NotchEnabled { get; set; } = true;
    public double NotchScale { get; set; } = 1.0;       // 0.8 - 1.3
    public bool NotchFloating { get; set; }
    public bool BrowserVideos { get; set; } = true;
    public bool OnlineArt { get; set; } = true;            // look album covers up online when a browser sends none
    public bool VolumeMoments { get; set; } = true;
    public bool ChargingMoments { get; set; } = true;
    public bool NotchFollowsMouse { get; set; }
    public bool HideInFullScreen { get; set; } = true;

    // ----- Displays ("" = the main screen) -----
    public string NotchDisplayName { get; set; } = "";
    public string DesktopDisplayName { get; set; } = "";
    public bool PrivacyDots { get; set; } = true;          // camera / mic in use: dots in the notch
    public bool DeviceBattery { get; set; } = true;        // earbuds / controller battery when they connect
    public bool NotchPet { get; set; } = true;             // the little friend in the closed notch
    public string PetColor { get; set; } = "album";        // "album", or a hex colour like "C8FF3E"
    public Views.PetAccessory PetAccessory { get; set; }   // what it wears
    public string PetName { get; set; } = "";             // its name, if you give it one
    public bool PetBreaks { get; set; } = true;            // it stretches and asks for a break every 50 minutes
    public List<string> Launcher { get; set; } = new() { "explorer.exe", "ms-settings:", "calc.exe", @"%USERPROFILE%\Downloads" }; // the Apps tab
    public Native.GameMode GameMode { get; set; } = Native.GameMode.Stats; // while a full-screen game runs
    public List<string> Alarms { get; set; } = new();      // alarms as "HH:mm", each rings once
    public bool DesktopOtherScreens { get; set; } = true;    // other monitors: the album and the song's progress
    public double DesktopCardSize { get; set; } = 0.5;       // …how big, on the desktop (0 small … 1 big)
    public double LockCardSize { get; set; } = 0.5;          // …and under NotchWave Lock

    // ----- General -----
    public int Effects { get; set; } = 1;               // 0 best, 1 balanced, 2 light

    // ----- NotchWave Lock (the full-screen lock screen) -----
    public Lock.LockBackground LockBackdrop { get; set; } = Lock.LockBackground.Aura; // the whole lock screen's background
    public double LockBlur { get; set; } = 1.0;           // 0 = sharp, 1 = soft
    public string LockPicture { get; set; } = "";
    public Lock.ClockStyle ClockStyle { get; set; } = Lock.ClockStyle.Rounded;
    public bool ClockGlass { get; set; }
    public double ClockSize { get; set; } = 0.64;
    public bool LockSound { get; set; } = true;
    public bool UnlockSound { get; set; } = true;
    public bool PlayerRecord { get; set; } = true;
    public double PlayerSize { get; set; } = 0.85;
    public bool LockHotkey { get; set; } = true;         // Ctrl+Alt+L
    public int LockIdleMinutes { get; set; }              // 0 = never

    [JsonIgnore]
    public bool HasCity => !string.IsNullOrWhiteSpace(City);

    [JsonIgnore]
    public double SizeFactor => Math.Clamp(NotchScale, 0.8, 1.5);

    /// <summary>Raised after any change is saved.</summary>
    [JsonIgnore]
    public Action? Changed { get; set; }

    // ---------- load & save ----------

    private static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NotchWave");
    private static readonly string FilePath = Path.Combine(Folder, "settings.json");
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                return JsonSerializer.Deserialize<AppSettings>(Upgrade(File.ReadAllText(FilePath)), Json) ?? new AppSettings();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"settings: couldn't read {FilePath}: {ex.Message}; using defaults");
        }
        return new AppSettings();
    }

    /// <summary>
    /// Brings a settings file from an older version up to date before it's read, so
    /// nothing is lost when an option is removed (a removed name would otherwise fail
    /// to load and reset every setting):
    ///  - the notch's old Big size becomes part of the size slider;
    ///  - lyric styles folded into a similar one switch to that one;
    ///  - the desktop's removed Live style becomes Aura; the lock screen's old Cover is Aura (LockBackdrop).
    /// Settings that no longer exist (the old window looks) are simply ignored.
    /// </summary>
    private static string Upgrade(string json)
    {
        if (System.Text.Json.Nodes.JsonNode.Parse(json) is not System.Text.Json.Nodes.JsonObject o) return json;
        if (o["NotchBig"]?.GetValue<bool>() == true)
        {
            double scale = o["NotchScale"]?.GetValue<double>() ?? 1.0;
            o["NotchScale"] = Math.Min(1.5, scale * 1.15);
        }
        o.Remove("NotchBig");
        string? style = o["LyricStyle"]?.GetValue<string>();
        string? kept = style switch
        {
            "Drop" => "Bounce",
            // Removed styles (0.1.12 dropped Poster, Wave, Breath, Reveal, Slide, Swing, Orbit,
            // Elastic, Ripple and Converge; older ones before that) move to Lines.
            "FlyIn" or "Cascade" or "Zoom" or "Spotlight" or "Rise" or "Poster" or "Wave" or "Breath" or "Reveal"
                or "Slide" or "Swing" or "Orbit" or "Elastic" or "Ripple" or "Converge" or "Shatter" or "Melt" or "Ink" => "Lines",
            _ => null,
        };
        if (kept != null) o["LyricStyle"] = kept;
        if (o["DesktopStyle"]?.GetValue<string>() == "Live") o["DesktopStyle"] = "Aura";
        // 0.1.5: one background for the whole lock screen (LockBackdrop). The old
        // LockBackground's "Cover" (the album blurred) is now called Aura.
        if (o["LockBackdrop"] == null)
        {
            o["LockBackdrop"] = o["LockBackground"]?.GetValue<string>() switch
            {
                "Desktop" => "Desktop",
                "Picture" => "Picture",
                _ => "Aura",
            };
        }
        o.Remove("LockBackground");
        o.Remove("LockLyricBackground");
        return o.ToJsonString();
    }

    /// <summary>Writes the file without the Changed event (nothing on screen needs redoing).</summary>
    public void SaveQuietly()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"settings: couldn't save: {ex.Message}");
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"settings: couldn't save: {ex.Message}");
        }
        Changed?.Invoke();
    }

    // ---------- start with Windows ----------
    // Kept in the registry rather than the JSON, so it always reflects reality.

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "NotchWave";

    public static bool StartsWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunName) is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value)
            {
                string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "NotchWave.exe");
                key.SetValue(RunName, $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue(RunName, throwOnMissingValue: false);
            }
        }
    }
}
