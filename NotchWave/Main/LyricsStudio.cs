using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NAudio.CoreAudioApi;
using Windows.Foundation;
using Windows.Storage.Pickers;
using Windows.UI;
using NotchWave.Lyrics;
using NotchWave.Media;
using VirtualKey = Windows.System.VirtualKey;

namespace NotchWave.Main;

/// <summary>
/// The lyrics studio: giving the playing song your own lyrics, in a screen over the main
/// window drawn in NotchWave's own look (not a Windows dialog). From the Now Playing card:
///   • Pick another version: lrclib's other versions of the song.
///   • Add my own: paste plain lyrics (or open a .txt / .lrc), then time them —
///       Tap to sync (Space as each line starts), Auto sync (an AI hears the words; downloaded
///       only if you agree), Listen & sync (fits the lines to the song's loudness), or
///       Quick sync (instant, by line length).
/// What you make is kept as your version of the song and used from then on.
/// </summary>
public sealed partial class MainWindow
{
    private Grid? studio;
    private ContentControl? studioFocus;
    private ContentControl studioBody = null!;
    private TextBlock studioSubtitle = null!;
    private Action<VirtualKey>? studioKeys;   // what the keyboard does in the current step
    private Action? studioClosing;            // stops whatever the current step started
    private Action? studioDone;               // refreshes the Now Playing card

    private void OpenStudio(bool versions, Action? done)
    {
        var np = island.Playing;
        if (np == null) return;
        studioDone = done;
        if (studio == null)
        {
            var title = new TextBlock { Text = "Lyrics studio", FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Ink };
            studioSubtitle = new TextBlock { FontSize = 13, Foreground = Dim, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
            var heading = new StackPanel();
            heading.Children.Add(title);
            heading.Children.Add(studioSubtitle);
            var close = Pill("", false, CloseStudio, icon: true);
            close.HorizontalAlignment = HorizontalAlignment.Right;
            close.VerticalAlignment = VerticalAlignment.Top;
            var head = new Grid { Margin = new Thickness(0, 0, 0, 18) };
            head.Children.Add(heading);
            head.Children.Add(close);

            studioBody = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
            var inside = new Grid();
            inside.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            inside.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(studioBody, 1);
            inside.Children.Add(head);
            inside.Children.Add(studioBody);

            var card = new Border
            {
                MaxWidth = 720,
                Margin = new Thickness(28, 64, 28, 96),
                Padding = new Thickness(28, 24, 28, 24),
                CornerRadius = new CornerRadius(28),
                Background = new SolidColorBrush(Color.FromArgb(255, 16, 16, 16)),
                BorderBrush = EdgeOn,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = inside,
            };
            // A focusable host, so the keyboard comes to the studio (Space for tap sync, Esc to close).
            studioFocus = new ContentControl { IsTabStop = true, Content = card, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center, UseSystemFocusVisuals = false };
            studio = new Grid { Background = new SolidColorBrush(Color.FromArgb(235, 5, 5, 5)) };
            studio.Children.Add(studioFocus);
            studio.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == VirtualKey.Escape) { CloseStudio(); e.Handled = true; return; }
                if (studioKeys == null || e.OriginalSource is TextBox) return;
                studioKeys(e.Key);
                e.Handled = true;
            };
            Grid.SetRowSpan(studio, 2);
        }
        studioSubtitle.Text = $"{np.Title} — {np.Artist}";
        if (!layoutRoot.Children.Contains(studio)) layoutRoot.Children.Add(studio);
        if (versions) StudioVersions(np); else StudioWrite(np, null);
    }

    private void CloseStudio()
    {
        studioClosing?.Invoke();
        studioClosing = null;
        studioKeys = null;
        if (studio != null) layoutRoot.Children.Remove(studio);
        studioDone?.Invoke();
    }

    private void Step(UIElement content)
    {
        studioClosing?.Invoke();
        studioClosing = null;
        studioKeys = null;
        studioBody.Content = content;
        studioFocus?.Focus(FocusState.Programmatic);
    }

    private void Keep(NowPlaying np, string lrc, string what)
    {
        LyricsService.SaveMine(np.Artist, np.Title, np.AppId, lrc);
        island.ReloadLyrics();
        island.ShowNote("", what, TimeSpan.FromSeconds(3));
        CloseStudio();
    }

    // ---------- pieces in NotchWave's look ----------

    /// <summary>A rounded button: lime (primary) or a soft dark one.</summary>
    private static Border Pill(string text, bool primary, Action tap, bool icon = false)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = icon ? 13 : 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = primary ? AccentInk : Ink,
            FontFamily = icon ? Icons : FontFamily.XamlAutoFontFamily,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var b = new Border
        {
            Height = 40,
            MinWidth = icon ? 40 : 0,
            Padding = new Thickness(icon ? 0 : 20, 0, icon ? 0 : 20, 0),
            CornerRadius = new CornerRadius(20),
            Background = primary ? Accent : Card,
            BorderBrush = primary ? null : Edge,
            BorderThickness = new Thickness(primary ? 0 : 1),
            Child = label,
        };
        Pressable(b, tap);
        return b;
    }

    /// <summary>A choice card: a lime icon, a title and a line under it.</summary>
    private static Border Choice(string glyph, string title, string detail, Action tap)
    {
        var text = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Ink });
        text.Children.Add(new TextBlock { Text = detail, FontSize = 12, Foreground = Dim, TextWrapping = TextWrapping.Wrap });
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var dot = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(18),
            Background = new SolidColorBrush(Color.FromArgb(30, 200, 255, 62)),
            Child = new FontIcon { Glyph = glyph, FontFamily = Icons, FontSize = 15, Foreground = Accent },
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(text, 1);
        row.Children.Add(dot);
        row.Children.Add(text);
        var b = new Border { Padding = new Thickness(14), CornerRadius = new CornerRadius(18), Background = Card, BorderBrush = Edge, BorderThickness = new Thickness(1), Child = row };
        Pressable(b, tap);
        return b;
    }

    private static StackPanel Buttons(params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 16, 0, 0) };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }

    private static TextBlock Say(string text, double size = 13, SolidColorBrush? colour = null) =>
        new() { Text = text, FontSize = size, Foreground = colour ?? Dim, TextWrapping = TextWrapping.Wrap };

    private static ProgressBar Progress(double max) => new()
    {
        Maximum = Math.Max(1, max),
        Height = 6,
        Foreground = Accent,
        Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
        CornerRadius = new CornerRadius(3),
        Margin = new Thickness(0, 14, 0, 8),
    };

    private static string Clock(double s) => $"{(int)Math.Max(0, s) / 60}:{(int)Math.Max(0, s) % 60:00}";

    // ---------- Pick another version ----------

    private void StudioVersions(NowPlaying np)
    {
        var status = Say("Looking on lrclib…");
        var list = new StackPanel { Spacing = 8 };
        var scroll = new ScrollViewer { Content = list, MaxHeight = 360, Margin = new Thickness(0, 12, 0, 0) };
        var page = new StackPanel();
        page.Children.Add(status);
        page.Children.Add(scroll);
        page.Children.Add(Buttons(Pill("Add my own instead", false, () => StudioWrite(np, null))));
        Step(page);

        _ = Task.Run(async () =>
        {
            List<LyricsChoice>? found = null;
            try { found = await LyricsService.ChoicesAsync(np.Artist, np.Title, np.AppId, np.Duration); } catch { }
            page.DispatcherQueue.TryEnqueue(() =>
            {
                if (found == null) { status.Text = "Couldn't reach lrclib. Check your internet."; return; }
                status.Text = found.Count == 0 ? "lrclib doesn't have this song — add your own instead." : $"{found.Count} versions. Pick the one that matches:";
                foreach (var c in found)
                {
                    string kind = c.Synced != null ? "synced" : "words only — you'll time them";
                    string detail = $"{(c.Album.Length > 0 ? c.Album + " · " : "")}{(c.Seconds > 0 ? Clock(c.Seconds) : "?:??")} · {kind}";
                    list.Children.Add(Choice(c.Synced != null ? "" : "", $"{c.Track} — {c.Artist}", detail, () =>
                    {
                        if (c.Synced != null) Keep(np, c.Synced, "Lyrics changed for this song");
                        else StudioWrite(np, c.Plain);
                    }));
                }
            });
        });
    }

    // ---------- Add my own: paste, then choose how to time it ----------

    private void StudioWrite(NowPlaying np, string? prefill)
    {
        var box = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 240,
            Text = prefill ?? "",
            FontSize = 14,
            PlaceholderText = "Paste the lyrics here — one line per line, a blank line between verses.",
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(14, 12, 14, 12),
        };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        var problem = Say("", 12, new SolidColorBrush(Color.FromArgb(255, 255, 120, 100)));
        var open = Pill("Open a file…", false, async () =>
        {
            var picker = new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            picker.FileTypeFilter.Add(".txt");
            picker.FileTypeFilter.Add(".lrc");
            var file = await picker.PickSingleFileAsync();
            if (file != null) box.Text = await File.ReadAllTextAsync(file.Path);
        });

        // Checks the text, then runs the chosen way of timing it.
        void Go(Action<List<string?>, double> how)
        {
            string text = box.Text;
            if (string.IsNullOrWhiteSpace(text)) { problem.Text = "Paste the lyrics first."; return; }
            if (LyricsMaker.IsLrc(text)) { Keep(np, text, "Your lyrics are on"); return; } // already timed
            var lines = LyricsMaker.Tidy(text);
            if (lines.All(l => l == null)) { problem.Text = "There are no lines to sing in that."; return; }
            how(lines, np.HasTimeline ? np.Duration.TotalSeconds : 210);
        }

        var choices = new Grid { ColumnSpacing = 10, RowSpacing = 10, Margin = new Thickness(0, 16, 0, 0) };
        choices.ColumnDefinitions.Add(new ColumnDefinition());
        choices.ColumnDefinitions.Add(new ColumnDefinition());
        choices.RowDefinitions.Add(new RowDefinition());
        choices.RowDefinitions.Add(new RowDefinition());
        var cards = new[]
        {
            Choice("", "Tap to sync", "Play along and press Space as each line starts. The most accurate.", () => Go((l, s) => StudioTap(np, l, s))),
            Choice("", "Auto sync", "An AI hears the words and times every line. Runs on your PC.", () => Go((l, s) => StudioAuto(np, l, s))),
            Choice("", "Listen & sync", "Plays the song once and fits the lines to its pauses.", () => Go((l, s) => StudioListen(np, l, s))),
            Choice("", "Quick sync", "Instant: spread over the song by how long each line is.", () => Go((l, s) =>
                Keep(np, LyricsMaker.ToLrc(LyricsMaker.QuickSync(l, s), np.Artist, np.Title), "Lyrics quick-synced — tap-sync them if they're off"))),
        };
        for (int i = 0; i < cards.Length; i++)
        {
            Grid.SetColumn(cards[i], i % 2);
            Grid.SetRow(cards[i], i / 2);
            choices.Children.Add(cards[i]);
        }

        var page = new StackPanel();
        page.Children.Add(box);
        page.Children.Add(Buttons(open));
        page.Children.Add(problem);
        page.Children.Add(choices);
        Step(page);
    }

    // ---------- Tap to sync ----------

    private void StudioTap(NowPlaying np, List<string?> lines, double seconds)
    {
        var sing = lines.Where(l => l != null).Select(l => l!).ToList();
        var stamps = new List<double>();
        TextBlock Line(double size, double opacity, Windows.UI.Text.FontWeight weight) => new()
        {
            FontSize = size,
            Opacity = opacity,
            FontWeight = weight,
            Foreground = Ink,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var before = Line(15, 0.4, FontWeights.Normal);
        var now = Line(26, 1, FontWeights.SemiBold);
        now.Margin = new Thickness(0, 12, 0, 12);
        var after = Line(15, 0.4, FontWeights.Normal);
        var count = Say("", 12);
        count.HorizontalAlignment = HorizontalAlignment.Center;
        count.Margin = new Thickness(0, 14, 0, 0);
        var bar = Progress(sing.Count);

        // When the line was heard: the player's position, less the Lyrics sync setting and a tap's reaction time.
        double Heard() => (island.Playing?.EstimatedPosition.TotalSeconds ?? 0) - LyricClock.Offset - 0.12;
        void Show()
        {
            int i = stamps.Count;
            before.Text = i > 0 ? sing[i - 1] : " ";
            now.Text = i < sing.Count ? sing[i] : "All done";
            after.Text = i + 1 < sing.Count ? sing[i + 1] : " ";
            count.Text = $"Line {Math.Min(i + 1, sing.Count)} of {sing.Count}";
            bar.Value = i;
        }
        void Save()
        {
            if (stamps.Count == 0) return;
            var timed = sing.Take(stamps.Count).Select((l, i) => (stamps[i], l)).ToList();
            bool done = stamps.Count == sing.Count;
            if (!done)
            {
                // Lines not tapped yet are spread over the rest of the song.
                double from = stamps[^1] + 2;
                foreach (var (t, l) in LyricsMaker.QuickSync(sing.Skip(stamps.Count).Select(x => (string?)x).ToList(), Math.Max(10, seconds - from)))
                    timed.Add((t + from, l));
            }
            Keep(np, LyricsMaker.ToLrc(timed, np.Artist, np.Title), done ? "Your synced lyrics are on" : "Saved — the untapped lines are estimated");
        }
        void Tap()
        {
            if (stamps.Count >= sing.Count) return;
            stamps.Add(Math.Max(0, Heard()));
            Show();
            if (stamps.Count == sing.Count) Save(); // finished
        }

        var tap = Pill("Tap  ·  Space", true, Tap);
        tap.HorizontalAlignment = HorizontalAlignment.Center;
        tap.Height = 48;
        var actions = Buttons(
            Pill("Save", false, Save),
            Pill("Start over", false, async () => { stamps.Clear(); Show(); await island.SeekTo(TimeSpan.Zero); }),
            Pill("Back", false, () => StudioWrite(np, string.Join("\n", lines.Select(l => l ?? "")))));
        actions.HorizontalAlignment = HorizontalAlignment.Center;

        var page = new StackPanel();
        page.Children.Add(Say("Press Space (or Tap) the moment each line starts.  Backspace undoes  ·  ↑ ↓ move the last line a little earlier or later.", 12));
        page.Children.Add(bar);
        page.Children.Add(before);
        page.Children.Add(now);
        page.Children.Add(after);
        page.Children.Add(new Border { Height = 18 });
        page.Children.Add(tap);
        page.Children.Add(count);
        page.Children.Add(actions);
        Step(page);
        Show();
        studioKeys = key =>
        {
            switch (key)
            {
                case VirtualKey.Space:
                case VirtualKey.Enter:
                    Tap();
                    break;
                case VirtualKey.Back:
                    if (stamps.Count > 0) stamps.RemoveAt(stamps.Count - 1);
                    Show();
                    break;
                case VirtualKey.Up:
                case VirtualKey.Down:
                    if (stamps.Count > 0) stamps[^1] = Math.Max(0, stamps[^1] + (key == VirtualKey.Up ? -0.1 : 0.1));
                    break;
            }
        };
    }

    // ---------- playing the song through (Listen & sync, Auto sync) ----------

    /// <summary>
    /// Plays the song from the start, calling <paramref name="each"/> ten times a second with the
    /// position and the speakers' level, and <paramref name="end"/> when it reaches the end (true)
    /// or the song changes (false). Returns a way to stop early.
    /// </summary>
    private Action PlayThrough(NowPlaying np, double seconds, ProgressBar bar, TextBlock time, Action<double, double> each, Action<bool> end)
    {
        MMDevice? speakers = null;
        try { speakers = new MMDeviceEnumerator().GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); } catch { }
        string key = LyricClock.Key(np);
        var timer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(100);
        bool over = false;
        void Finish(bool reached)
        {
            if (over) return;
            over = true;
            timer.Stop();
            speakers?.Dispose();
            end(reached);
        }
        timer.Tick += (_, _) =>
        {
            var song = island.Playing;
            if (song == null || LyricClock.Key(song) != key) { Finish(false); return; }
            double at = song.EstimatedPosition.TotalSeconds;
            double level = 0;
            try { level = speakers?.AudioMeterInformation.MasterPeakValue ?? 0; } catch { }
            if (song.IsPlaying) each(at, level);
            bar.Value = Math.Min(bar.Maximum, at);
            time.Text = $"{Clock(at)} / {Clock(seconds)}";
            if (at >= seconds - 1.5) Finish(true);
        };
        _ = island.SeekTo(TimeSpan.Zero);
        timer.Start();
        return () => { if (!over) { over = true; timer.Stop(); speakers?.Dispose(); } };
    }

    // ---------- Listen & sync ----------

    private void StudioListen(NowPlaying np, List<string?> lines, double seconds)
    {
        var readings = new List<(double Time, double Level)>();
        var bar = Progress(seconds);
        var time = Say("", 12);
        Action stop = () => { };
        void Done(bool reached)
        {
            if (!reached && readings.Count == 0) { StudioWrite(np, string.Join("\n", lines.Select(l => l ?? ""))); return; }
            var heard = LyricsMaker.Analyse(readings);
            Keep(np, LyricsMaker.ToLrc(LyricsMaker.QuickSync(lines, seconds, heard), np.Artist, np.Title),
                heard != null ? "Lyrics synced by listening — tap-sync them if they're off" : "Lyrics quick-synced");
        }
        var page = new StackPanel();
        page.Children.Add(Say("Playing from the start and listening to where the singing starts, stops and pauses. Leave it playing — only how loud it is is noted, never the sound.", 14, Ink));
        page.Children.Add(bar);
        page.Children.Add(time);
        page.Children.Add(Buttons(Pill("Finish now", true, () => { stop(); Done(true); }), Pill("Cancel", false, () => StudioWrite(np, string.Join("\n", lines.Select(l => l ?? ""))))));
        Step(page);
        stop = PlayThrough(np, seconds, bar, time, (at, level) => readings.Add((at, level)), Done);
        studioClosing = stop;
    }

    // ---------- Auto sync (AI) ----------

    private void StudioAuto(NowPlaying np, List<string?> lines, double seconds)
    {
        var sing = lines.Where(l => l != null).Select(l => l!).ToList();
        string text = string.Join("\n", lines.Select(l => l ?? ""));
        if (!AutoSync.Installed) { StudioAutoOffer(np, lines, seconds, text); return; }

        var bar = Progress(seconds);
        var time = Say("", 12);
        var status = Say("Playing from the start. Leave it playing — the song is recorded on this PC only, then deleted.", 14, Ink);
        var cancel = new CancellationTokenSource();
        AutoSync.Recorder? recorder = null;
        double startedAt = 0;
        bool started = false;
        Action stop = () => { };

        async void Done(bool reached)
        {
            if (recorder != null) await recorder.StopAsync(); // the file must be finished before it's read
            if (!reached && !started) { StudioWrite(np, text); return; }
            bar.IsIndeterminate = true;
            time.Text = "";
            try
            {
                var timed = await AutoSync.SyncAsync(recorder!.Path, startedAt, sing, seconds, s => DispatcherQueue.TryEnqueue(() => status.Text = s), cancel.Token);
                Keep(np, LyricsMaker.ToLrc(timed, np.Artist, np.Title), "Lyrics auto-synced — tap-sync any line that's off");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                CrashLog.Write("auto sync", ex);
                bar.IsIndeterminate = false;
                status.Text = $"Auto sync didn't work: {ex.Message} Try Tap to sync instead.";
            }
            finally
            {
                recorder?.Dispose();
                try { if (recorder != null) File.Delete(recorder.Path); } catch { }
            }
        }

        var page = new StackPanel();
        page.Children.Add(status);
        page.Children.Add(bar);
        page.Children.Add(time);
        page.Children.Add(Buttons(Pill("Cancel", false, () => { cancel.Cancel(); StudioWrite(np, text); })));
        Step(page);
        studioClosing = () => { cancel.Cancel(); stop(); recorder?.Dispose(); };
        stop = PlayThrough(np, seconds, bar, time, (at, _) =>
        {
            if (started) return;
            // Record from the moment the song is back at the start and playing.
            if (at > 3) return;
            started = true;
            startedAt = at;
            try { recorder = new AutoSync.Recorder(); }
            catch (Exception ex) { CrashLog.Write("auto sync: recording", ex); status.Text = "Couldn't record what's playing. Try Tap to sync instead."; }
        }, Done);
    }

    /// <summary>Auto sync isn't downloaded yet: say what it is and ask.</summary>
    private void StudioAutoOffer(NowPlaying np, List<string?> lines, double seconds, string text)
    {
        var bar = Progress(1);
        bar.Visibility = Visibility.Collapsed;
        var status = Say("", 12);
        var cancel = new CancellationTokenSource();
        var page = new StackPanel();
        page.Children.Add(Say("Auto sync", 18, Ink));
        page.Children.Add(Say($"Auto sync uses Whisper, a speech-recognition AI, to hear the words in the song and time every line. It runs entirely on your PC — nothing is uploaded — but it needs a one-time download ({AutoSync.DownloadSize}). It isn't part of NotchWave's installer; it's only downloaded if you say yes here.", 13));
        page.Children.Add(bar);
        page.Children.Add(status);
        Border? download = null;
        download = Pill($"Download ({AutoSync.DownloadSize})", true, async () =>
        {
            download!.IsHitTestVisible = false;
            download.Opacity = 0.5;
            bar.Visibility = Visibility.Visible;
            try
            {
                await AutoSync.InstallAsync((p, s) => DispatcherQueue.TryEnqueue(() => { bar.Value = p; status.Text = s; }), cancel.Token);
                StudioAuto(np, lines, seconds); // installed: go straight on
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                CrashLog.Write("auto sync: download", ex);
                status.Text = $"The download didn't work ({ex.Message}). Check your internet and try again.";
                download.IsHitTestVisible = true;
                download.Opacity = 1;
            }
        });
        page.Children.Add(Buttons(download, Pill("Not now", false, () => { cancel.Cancel(); StudioWrite(np, text); })));
        Step(page);
        studioClosing = () => cancel.Cancel();
    }
}
