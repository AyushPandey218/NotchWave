# NotchWave

A Dynamic-Island-style notch for Windows, plus music on your desktop and lock screen.
Inspired by Needle (needlemac.com). C# · WinUI 3 · .NET 8 · Windows App SDK 1.8, unpackaged.

## What it does

- **The notch** — hangs from the top of your screen. Shows what's playing (Spotify, any
  media app, or a video in your browser), the lyric line being sung, the time and the
  weather; opens into a card with the cover, controls and lyrics. Briefly shows volume,
  brightness and charging changes. Classic or floating, any size, follows the mouse or
  stays on one display, steps aside in full-screen apps.
- **Desktop** — a layer behind your icons while music plays: **Turntable**, **Sleeve**,
  **Aura** (album scenes with title and progress) or **Lyrics**, with a clock on top if
  you like.
- **Lyrics** — synced lyrics from lrclib.net, word-perfect when the lyrics carry word
  timing (estimated by syllables otherwise), in 20 styles (Lines, Big Words, Poster,
  Typewriter, Glow, Wave, Slot, Breath, Reveal, Slide, Bounce, Flip, Swing, Orbit,
  Elastic, Ripple, Converge, Lens, Fisheye, Stars), each in its own typeface, on a Black,
  White, Cover (water flowing over the album) or Aura background. Hindi supported.
- **NotchWave Lock** — Ctrl+Alt+L or after idle: a full-screen clock, the cover and the
  lyrics, with lock and unlock sounds; other screens show the same background.
- **Sound** — output device, master and per-app volume with live meters.
- **Weather** — finds your city by itself (Windows location, or your connection).
- **Timer and stopwatch** — run in the notch; a timer chimes when it ends.
- **Calendar** — paste your Google/Outlook iCal link; the notch says "Class in 10 min".
- **Updates** — checks NotchWave's GitHub releases and updates itself.
- **Effects** — Best / Balanced / Light: frame rate and how much moves.

## Install

Download **NotchWaveApp-win-Setup.exe** from the
[latest release](https://github.com/AyushPandey218/NotchWave/releases/latest) and run it.
No wizard: NotchWave's splash shows while it installs (for you only, no admin needed),
then it starts. It updates itself from then on.

Setup uses the branded splash without a second progress bar. Start-menu and desktop
shortcuts are created after the app launches, in a separate helper with a 10-second
timeout, so a stalled Windows shell cannot hold the installer open. Existing shortcuts
are preserved. If Windows cannot create them, launch the installed
`%LOCALAPPDATA%\NotchWaveApp\NotchWave.exe`; shortcut creation retries on the next launch.

## Uninstall

Use **Windows Settings → Apps → Installed apps → NotchWave → Uninstall**, Control
Panel's **Programs and Features**, or **General → Uninstall NotchWave** inside the app.
All three use Velopack's bundled uninstaller (`Update.exe --uninstall`). Your saved
settings and lyric cache are kept. Installed builds repair a missing Control Panel
entry on startup; source and portable builds do not register themselves.

## Run from source

```
cd NotchWave
dotnet run
```
Needs the .NET 8 SDK on Windows 10 1809+ / Windows 11. Left-click the tray icon for the
main window; right-click for Lock, hide notch, Quit.

## Where things are

| Folder | What's in it |
|---|---|
| `App.cs`, `Program.cs` | Start-up, single instance, tray, hotkeys, timers, lock |
| `IslandWindow.cs`, `Views/` | The notch: shape, compact and expanded views |
| `Main/MainWindow.cs` | The main window: dock, home page and every settings page |
| `Desktop/` | Desktop layer (`DesktopLyricsWindow`, `WallpaperHost`), album scenes, lyric canvas and every lyric style (`Scenes`, `MotionWordsScene`, `LensScene`, `FisheyeScene`, `StarsScene`), the water (`WaterLayer`) |
| `Lock/` | NotchWave Lock, other-screen covers, sounds |
| `Media/` | Now-playing (Windows media controls), cover colours and blur |
| `Lyrics/` | LRC parsing, lrclib lookup and cache |
| `Audio/`, `Moments/` | Volume and devices; volume, brightness and charging moments |
| `Weather/` | Open-Meteo (MET Norway as backup), location finding |
| `Tools/`, `Calendar/` | Timer and stopwatch; calendar link reading and reminders |
| `Updates/` | In-app updates from GitHub releases (Velopack) |
| `installer/`, `.github/workflows/release.yml` | Installer icon and splash; the release build |
| `Native/` | Win32 calls, displays, full-screen and idle detection, keep-awake, `RenderLoop` (frames in step with the screen), `Motion` (the Effects setting) |
| `Settings/` | Settings, saved in `%LOCALAPPDATA%\NotchWave\settings.json` (old files are upgraded as they load) |

## Releasing a version

Bump nothing by hand — the version you release is the version. Either:

- **GitHub → Actions → Release → Run workflow**, type the version (e.g. `0.2.0`), Run; or
- push a tag: `git tag v0.2.0` then `git push origin v0.2.0`.

GitHub Actions builds NotchWave on Windows, wraps it with Velopack (custom splash, no
wizard) and publishes a release with the installer and the update packages. Installed
copies pick the update up within a few hours, or straight away from General → Updates.
