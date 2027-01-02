# FAQ & Troubleshooting

## Install & run

### "Windows protected your PC" pops up
NotchWave is not code-signed, so SmartScreen shows this warning on first run. Click **More info → Run anyway**. That's expected — the download is the official installer from GitHub Releases.

### I ran the installer but NotchWave didn't start
Check your tray. If it's missing, launch `%LOCALAPPDATA%\NotchWaveApp\NotchWave.exe` yourself. Start-menu and desktop shortcuts are created by a separate helper after launch (10-second timeout), so if Windows' shell was busy they may not appear — shortcut creation retries on the next launch.

### Do I need admin rights?
No. The install runs without admin rights, and updates too.

## Music & the notch

### The notch isn't showing anything while I play music
NotchWave reads Windows' media session controls, so it picks up anything actively playing: Spotify (desktop or web), YouTube Music, YouTube, and most media apps. If nothing shows:

- Make sure something is actually playing (not just paused).
- Check the notch is enabled: right-click the tray icon and make sure the notch is on.
- Try **Settings → Help → Report a problem** if it persists — it collects your setup and log automatically.

### The notch covers my taskbar / I can't find it
The notch hangs from the top of the screen. It can be set to **Classic** or **floating**, any size, and it follows your mouse across displays or stays put — all in Settings. It stays above normal and maximized windows without taking focus.

### Game mode
During a full-screen game, the notch shrinks to GPU, CPU and memory use plus the time — or hides completely. Configure it in Settings.

## Lyrics

### No lyrics found for a song
Lyrics come from [lrclib.net](https://lrclib.net) with a local cache. If a song has none online, open **Lyrics → Lyrics Studio** and write your own (see the Getting started guide or the Features reference for the full workflow). Your saved version always takes priority over cached and online lyrics.

### Lyrics are out of sync
- **Globally** (e.g. with Bluetooth headphones): use the **Lyrics sync** setting in Settings.
- **For one song**: press <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>[</kbd> / <kbd>]</kbd> to shift this song's lyrics 0.1 s earlier/later — the correction is remembered.
- **Word-by-word timing**: lyrics that carry word timing follow each word exactly; others are estimated by syllable. If you need precision, fix the timing in Lyrics Studio.

### Can I use Hindi lyrics?
Yes, Hindi lyrics are supported.

### How do I import my own lyrics?
Lyrics Studio imports and exports TXT, LRC, enhanced LRC (.elrc) and SRT. Drafts and finished songs stay in `%LOCALAPPDATA%\NotchWave\LyricsStudio`.

## Desktop & lock screen

### The desktop scene disappeared
The living desktop fades in when music starts and fades back to your normal wallpaper a few seconds after you pause. If music is playing and nothing appears, check the desktop scene setting in Settings.

### Other monitors look different
By default, other monitors show the album art and song progress on the same background. You can set them to plain black or white in Settings.

### Snowfall isn't showing
Snowfall is a winter option in Settings. It works over any wallpaper (live ones too) and every window but NotchWave's own.

### The lock screen looks wrong
Lock and unlock with <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>L</kbd>. On the lock screen, Space or a click swaps between the clock and the lyrics; press twice or press <kbd>Esc</kbd> to dismiss. Edge lighting on the lock screen can be enabled independently of notch lyrics in Settings.

## Performance

### NotchWave is slowing things down
**Settings → Effects** offers **Best**, **Balanced** and **Light** — choose Light for fewer animations and a lighter frame rate. Every animation runs in step with your display either way.

## Camera, microphone & privacy

### What are the green and orange dots?
Green and orange dots in the notch report camera and microphone activity. Microphone activity comes from live Windows capture sessions; camera activity uses Windows usage records checked against running apps, so stale records from exited apps are ignored. The **Privacy** tab shows which apps are using your camera and mic.

Some protected apps and drivers may not expose activity.

## Updates

### How do I update?
NotchWave checks GitHub releases every few hours and downloads updates quietly. Restart into the new version from the tray menu or **Settings → Updates**. If a check ever fails it gives up cleanly and retries later — it never gets stuck.

## Reporting problems

**Settings → Help → Report a problem** opens a GitHub issue already filled in with your setup and the log, for you to finish and send.