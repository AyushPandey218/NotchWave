using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NotchWave.Media;
using NotchWave.Weather;

namespace NotchWave.Views;

/// <summary>
/// The open card, in tabs along the top (scroll over the card to switch):
///   • Music: a big clock when nothing plays, otherwise the album art, song, artist,
///     progress, playback buttons and lyrics;
///   • Controls: volume, brightness, Wi-Fi, Bluetooth, microphone, output;
///   • Calendar: a month view with your events;
///   • Clock: a timer, the stopwatch and alarms, set right here;
///   • Apps: your pinned apps, folders and websites, a click away;
///   • Pet: your pet, big, to pat, feed, dance with or put down for a nap (only while the pet is on);
///   • Privacy: which apps use the camera and microphone, now and lately;
///   • Devices: the battery of everything connected;
///   • System: CPU, GPU, memory and network, with a minute of history.
/// While the camera or mic is in use, a small pill at the right of the tab strip
/// names the app; clicking it opens Privacy. The button at the far right opens NotchWave.
/// </summary>
internal sealed class ExpandedView : Grid
{
    public const double TabBarH = 30;
    public enum Tab { Music, Controls, Calendar, Clock, Apps, Pet, Privacy, Devices, System }

    private readonly (Border Pill, FontIcon Icon)[] tabs;
    private readonly ControlsView controls;
    private readonly CalendarView calendar;
    private readonly PrivacyView privacyView = new() { VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
    private readonly DevicesView devicesView = new() { VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
    private readonly SystemView systemView = new() { VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
    private readonly ClockView clockView = new() { VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
    private readonly LauncherView launcherView = new() { VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
    private readonly PetView petView = new() { VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
    private bool petOn = true;
    private readonly Border inUsePill;
    private readonly Microsoft.UI.Xaml.Shapes.Ellipse inUseDot;
    private readonly TextBlock inUseText;
    public Tab Current { get; private set; } = Tab.Music;

    /// <summary>The tab changed (the notch resizes for it).</summary>
    public event Action<Tab>? TabChanged;

    /// <summary>The "open NotchWave" button was clicked.</summary>
    public event Action? OpenAppRequested;

    // --- clock card ---
    private readonly Grid clockCard;
    private readonly TextBlock bigTime;
    private readonly TextBlock dateLine;
    private readonly StackPanel weatherPanel;
    private readonly TextBlock weatherBig;
    private readonly TextBlock weatherCondition;
    private readonly TextBlock weatherPlace;

    // --- media card ---
    private readonly Grid mediaCard;
    private readonly Border art;
    private readonly TextBlock artGlyph;
    private readonly TextBlock title;
    private readonly TextBlock artist;
    private readonly TextBlock elapsed;
    private readonly TextBlock remaining;
    private readonly Grid progressRow;
    private readonly ScaleTransform fill;
    private readonly TextBlock playGlyph;
    private readonly TextBlock prevGlyph;
    private readonly TextBlock nextGlyph;

    private readonly StackPanel lyricsPanel;
    private readonly TextBlock lyricBefore;
    private readonly TextBlock lyricNow;
    private readonly TextBlock lyricAfter;
    private readonly TranslateTransform lyricsSlide;

    private NowPlaying? current;

    public ExpandedView(double width, double height, Action previous, Action playPause, Action next, Calendar.CalendarService? calendarService)
    {
        Width = width;
        Height = height;
        Padding = new Thickness(22, 14 + TabBarH, 22, 16);
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Top;

        // ----- clock -----
        bigTime = new TextBlock { Foreground = Theme.White, FontSize = 34, FontWeight = FontWeights.SemiBold };
        dateLine = new TextBlock { Foreground = Theme.Dim, FontSize = 13 };
        var idle = new TextBlock
        {
            Text = "♪  Nothing playing",
            Foreground = Theme.Faint,
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 0),
        };
        var clockText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        clockText.Children.Add(bigTime);
        clockText.Children.Add(dateLine);
        clockText.Children.Add(idle);

        weatherBig = new TextBlock { Foreground = Theme.White, FontSize = 28, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right };
        weatherCondition = new TextBlock { Foreground = Theme.Dim, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Right };
        weatherPlace = new TextBlock { Foreground = Theme.Faint, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0) };
        weatherPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Visibility = Visibility.Collapsed };
        weatherPanel.Children.Add(weatherBig);
        weatherPanel.Children.Add(weatherCondition);
        weatherPanel.Children.Add(weatherPlace);

        clockCard = new Grid { VerticalAlignment = VerticalAlignment.Top, Height = height - Padding.Top - Padding.Bottom };
        clockCard.Children.Add(clockText);
        clockCard.Children.Add(weatherPanel);

        // ----- media -----
        artGlyph = new TextBlock
        {
            Text = Theme.GlyphMusic,
            FontFamily = Theme.Icons,
            FontSize = 30,
            Foreground = Theme.Faint,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        art = new Border
        {
            Width = 92,
            Height = 92,
            CornerRadius = new CornerRadius(14),
            Background = Theme.ArtPlaceholder,
            VerticalAlignment = VerticalAlignment.Center,
            Child = artGlyph,
        };

        title = new TextBlock
        {
            Foreground = Theme.White,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };
        artist = new TextBlock
        {
            Foreground = Theme.Dim,
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Margin = new Thickness(0, 1, 0, 0),
        };

        // progress: elapsed | bar | remaining
        elapsed = new TextBlock { Foreground = Theme.Faint, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, MinWidth = 32 };
        remaining = new TextBlock { Foreground = Theme.Faint, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, MinWidth = 32, TextAlignment = TextAlignment.Right };
        fill = new ScaleTransform { ScaleX = 0 };
        var track = new Grid { Height = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
        track.Children.Add(new Border { Background = Theme.Track, CornerRadius = new CornerRadius(2) });
        track.Children.Add(new Border
        {
            Background = Theme.Accent,
            CornerRadius = new CornerRadius(2),
            RenderTransform = fill,
            RenderTransformOrigin = new Windows.Foundation.Point(0, 0.5),
        });
        progressRow = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(elapsed, 0);
        SetColumn(track, 1);
        SetColumn(remaining, 2);
        progressRow.Children.Add(elapsed);
        progressRow.Children.Add(track);
        progressRow.Children.Add(remaining);

        // buttons
        playGlyph = Glyph(Theme.GlyphPlay, 18);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 14,
            Margin = new Thickness(0, 4, 0, 0),
        };
        prevGlyph = Glyph(Theme.GlyphPrevious, 14);
        nextGlyph = Glyph(Theme.GlyphNext, 14);
        buttons.Children.Add(IconButton(prevGlyph, previous));
        buttons.Children.Add(IconButton(playGlyph, () =>
        {
            // Flip the icon straight away; the real state follows a moment later.
            if (current != null) ShowPlaying(!current.IsPlaying);
            playPause();
        }, size: 36));
        buttons.Children.Add(IconButton(nextGlyph, next));

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        info.Children.Add(title);
        info.Children.Add(artist);
        info.Children.Add(progressRow);
        info.Children.Add(buttons);

        mediaCard = new Grid { Visibility = Visibility.Collapsed };
        mediaCard.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        mediaCard.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        SetColumn(art, 0);
        SetColumn(info, 1);
        mediaCard.Children.Add(art);
        mediaCard.Children.Add(info);

        // ----- lyrics: the line before, the current line, the line after -----
        lyricBefore = LyricText(13, Theme.Faint, FontWeights.Normal);
        lyricNow = LyricText(16, Theme.White, FontWeights.SemiBold);
        lyricAfter = LyricText(13, Theme.Faint, FontWeights.Normal);
        lyricsSlide = new TranslateTransform();
        lyricsPanel = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Spacing = 4,
            Margin = new Thickness(4, 0, 4, 2),
            RenderTransform = lyricsSlide,
            Visibility = Visibility.Collapsed,
        };
        lyricsPanel.Children.Add(lyricBefore);
        lyricsPanel.Children.Add(lyricNow);
        lyricsPanel.Children.Add(lyricAfter);

        // The media card keeps its height at the top; lyrics sit underneath.
        mediaCard.VerticalAlignment = VerticalAlignment.Top;
        mediaCard.Height = height - Padding.Top - Padding.Bottom;

        Children.Add(clockCard);
        Children.Add(mediaCard);
        Children.Add(lyricsPanel);

        // ----- the other tabs -----
        controls = new ControlsView { VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
        calendar = new CalendarView(calendarService) { VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
        Children.Add(controls);
        Children.Add(calendar);
        Children.Add(clockView);
        Children.Add(launcherView);
        Children.Add(petView);
        Children.Add(privacyView);
        Children.Add(devicesView);
        Children.Add(systemView);

        // ----- the tab strip (in the top padding) -----
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        tabs = new[] { ("\uE8D6", Tab.Music), ("\uE9E9", Tab.Controls), ("\uE787", Tab.Calendar), ("\uE916", Tab.Clock), ("\uE71D", Tab.Apps), ("\uE76E", Tab.Pet), ("\uE714", Tab.Privacy), ("\uE83F", Tab.Devices), ("\uE9D9", Tab.System) }
            .Select(t => TabPill(t.Item1, t.Item2))
            .ToArray();
        foreach (var t in tabs) strip.Children.Add(t.Pill);
        // Camera / mic in use: "● Zoom" at the right of the strip (green camera, orange mic).
        inUseDot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
        inUseText = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.White, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 70, TextTrimming = TextTrimming.CharacterEllipsis };
        var inUseRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        inUseRow.Children.Add(inUseDot);
        inUseRow.Children.Add(inUseText);
        inUsePill = new Border
        {
            Height = 22,
            Padding = new Thickness(8, 0, 10, 0),
            CornerRadius = new CornerRadius(11),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(26, 255, 255, 255)),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = inUseRow,
        };
        inUsePill.Tapped += (_, e) =>
        {
            e.Handled = true;
            Show(Tab.Privacy);
        };
        // Open NotchWave (the main window), at the far right of the strip.
        var openApp = new Border
        {
            Width = 30,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Background = Theme.Clear,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = "\uE8A7", FontFamily = Theme.Icons, FontSize = 12, Foreground = Theme.Faint },
        };
        ToolTipService.SetToolTip(openApp, "Open NotchWave");
        openApp.PointerEntered += (_, _) => { openApp.Background = Theme.Hover; ((FontIcon)openApp.Child).Foreground = Theme.White; };
        openApp.PointerExited += (_, _) => { openApp.Background = Theme.Clear; ((FontIcon)openApp.Child).Foreground = Theme.Faint; };
        openApp.Tapped += (_, e) =>
        {
            e.Handled = true;
            OpenAppRequested?.Invoke();
        };
        inUsePill.Margin = new Thickness(0, 0, 34, 0);
        var dots = inUsePill;
        var bar = new Grid { Height = 26, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-6, -TabBarH - 2, -6, 0) };
        bar.Children.Add(strip);
        bar.Children.Add(dots);
        bar.Children.Add(openApp);
        Children.Add(bar);
        PaintTabs();

        // Scroll over the card: the next or previous tab.
        PointerWheelChanged += (_, e) =>
        {
            if (e.Handled) return;
            int delta = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
            int step = delta < 0 ? 1 : -1;
            int next = Math.Clamp((int)Current + step, 0, tabs.Length - 1);
            if ((Tab)next == Tab.Pet && !petOn) next = Math.Clamp(next + step, 0, tabs.Length - 1); // its tab is hidden
            Show((Tab)next);
            e.Handled = true;
        };
    }

    /// <summary>Switches tab (reading the Controls and Calendar fresh).</summary>
    public void Show(Tab tab)
    {
        if (tab == Current) return;
        Current = tab;
        bool music = tab == Tab.Music;
        clockCard.Visibility = music && current == null ? Visibility.Visible : Visibility.Collapsed;
        mediaCard.Visibility = music && current != null ? Visibility.Visible : Visibility.Collapsed;
        lyricsPanel.Opacity = music ? 1 : 0;
        lyricsPanel.IsHitTestVisible = music;
        controls.Visibility = tab == Tab.Controls ? Visibility.Visible : Visibility.Collapsed;
        calendar.Visibility = tab == Tab.Calendar ? Visibility.Visible : Visibility.Collapsed;
        clockView.Visibility = tab == Tab.Clock ? Visibility.Visible : Visibility.Collapsed;
        launcherView.Visibility = tab == Tab.Apps ? Visibility.Visible : Visibility.Collapsed;
        petView.Visibility = tab == Tab.Pet ? Visibility.Visible : Visibility.Collapsed;
        petView.Active(tab == Tab.Pet);
        privacyView.Visibility = tab == Tab.Privacy ? Visibility.Visible : Visibility.Collapsed;
        devicesView.Visibility = tab == Tab.Devices ? Visibility.Visible : Visibility.Collapsed;
        systemView.Visibility = tab == Tab.System ? Visibility.Visible : Visibility.Collapsed;
        RefreshTab();
        PaintTabs();
        TabChanged?.Invoke(tab);
    }

    /// <summary>The notch opened: the open tab reads its values again.</summary>
    public void Opened() => RefreshTab();

    /// <summary>What's pinned in the Apps tab (the Quick launcher setting).</summary>
    public void SetLauncher(IEnumerable<string> pinned) => launcherView.SetItems(pinned);

    /// <summary>The Notch pet settings: off hides the Pet tab; its name, colour and outfit.</summary>
    public void SetPet(bool on, string name, string color, PetAccessory accessory)
    {
        petOn = on;
        tabs[(int)Tab.Pet].Pill.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on && Current == Tab.Pet) Show(Tab.Music);
        petView.SetName(name);
        petView.Pet.Dress(color, accessory);
    }

    private void RefreshTab()
    {
        switch (Current)
        {
            case Tab.Controls: controls.Refresh(); break;
            case Tab.Calendar: calendar.Refresh(); break;
            case Tab.Clock: clockView.Refresh(); break;
            case Tab.Pet: petView.Refresh(); break;
            case Tab.Privacy: privacyView.Refresh(); break;
            case Tab.Devices: devicesView.Refresh(); break;
            case Tab.System: systemView.Refresh(); break;
        }
    }

    /// <summary>The app using the camera / microphone (null: not in use); shown in the strip.</summary>
    public void SetPrivacy(string? cameraApp, string? micApp)
    {
        string? app = cameraApp ?? micApp;
        inUsePill.Visibility = app == null ? Visibility.Collapsed : Visibility.Visible;
        if (app != null)
        {
            inUseDot.Fill = new SolidColorBrush(cameraApp != null
                ? Windows.UI.Color.FromArgb(255, 52, 199, 89)    // green: camera
                : Windows.UI.Color.FromArgb(255, 255, 159, 10)); // orange: microphone
            inUseText.Text = cameraApp != null && micApp != null && micApp != cameraApp ? $"{cameraApp} · {micApp}" : app;
        }
        if (Current == Tab.Privacy) privacyView.Refresh(); // any app starting or stopping
    }

    private (Border, FontIcon) TabPill(string glyph, Tab tab)
    {
        var icon = new FontIcon { Glyph = glyph, FontFamily = Theme.Icons, FontSize = 13 };
        var pill = new Border
        {
            Width = 32,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Child = icon,
        };
        ToolTipService.SetToolTip(pill, tab.ToString());
        pill.PointerEntered += (_, _) => { if (Current != tab) pill.Background = Theme.Hover; };
        pill.PointerExited += (_, _) => PaintTabs();
        pill.Tapped += (_, e) =>
        {
            e.Handled = true;
            Show(tab);
        };
        return (pill, icon);
    }

    private void PaintTabs()
    {
        for (int i = 0; i < tabs.Length; i++)
        {
            bool on = (int)Current == i;
            tabs[i].Pill.Background = on ? new SolidColorBrush(Windows.UI.Color.FromArgb(40, 255, 255, 255)) : Theme.Clear;
            tabs[i].Icon.Foreground = on ? Theme.White : Theme.Faint;
        }
    }

    private static TextBlock LyricText(double size, Brush color, Windows.UI.Text.FontWeight weight) => new()
    {
        FontSize = size,
        Foreground = color,
        FontWeight = weight,
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap,
        TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    /// <summary>Shows three lyric lines, or hides the panel when <paramref name="now"/> is null.</summary>
    public void SetLyrics(string? before, string? now, string? after)
    {
        if (now == null)
        {
            lyricsPanel.Visibility = Visibility.Collapsed;
            return;
        }
        string shown = now.Length == 0 ? "♪" : now;
        bool changed = lyricNow.Text != shown || lyricsPanel.Visibility != Visibility.Visible;
        lyricsPanel.Visibility = Visibility.Visible;
        lyricBefore.Text = before ?? "";
        lyricNow.Text = shown;
        lyricAfter.Text = after ?? "";
        if (changed)
        {
            // Start a little low and slide up, so lines appear to scroll.
            lyricsSlide.Y = 10;
            lyricNow.Opacity = 0.3;
        }
    }

    /// <summary>Called every frame to finish the scroll-in of a new line.</summary>
    /// <summary>The new line glides up and fades in, timed in seconds, not frames.</summary>
    public void FadeTick(double dt)
    {
        if (lyricsSlide.Y > 0) lyricsSlide.Y = Math.Max(0, lyricsSlide.Y - dt * 48);
        if (lyricNow.Opacity < 1) lyricNow.Opacity = Math.Min(1, lyricNow.Opacity + dt / 0.28);
    }

    /// <summary>Shows the weather beside the clock; null hides it.</summary>
    public void SetWeather(WeatherNow? now)
    {
        weatherPanel.Visibility = now == null ? Visibility.Collapsed : Visibility.Visible;
        if (now == null) return;
        weatherBig.Text = $"{now.Emoji} {now.Short}";
        weatherCondition.Text = now.Condition;
        weatherPlace.Text = now.Place;
    }

    public void SetTime(DateTime now, string time)
    {
        bigTime.Text = time;
        dateLine.Text = now.ToString("dddd, d MMMM");
    }

    public void SetMedia(NowPlaying? np, ImageSource? cover)
    {
        current = np;
        petView.Pet.SetMusic(np); // the big pet dances to it too
        bool music = Current == Tab.Music;
        clockCard.Visibility = music && np == null ? Visibility.Visible : Visibility.Collapsed;
        mediaCard.Visibility = music && np != null ? Visibility.Visible : Visibility.Collapsed;
        if (np == null) return;

        title.Text = np.Title;
        artist.Text = np.Artist;
        artist.Visibility = string.IsNullOrWhiteSpace(np.Artist) ? Visibility.Collapsed : Visibility.Visible;
        art.Background = cover != null ? new ImageBrush { ImageSource = cover, Stretch = Stretch.UniformToFill } : Theme.ArtPlaceholder;
        artGlyph.Visibility = cover == null ? Visibility.Visible : Visibility.Collapsed;
        progressRow.Visibility = np.HasTimeline ? Visibility.Visible : Visibility.Collapsed;
        ShowPlaying(np.IsPlaying);
        UpdateProgress();

        // A browser video gets "back 15 s / on 15 s" instead of previous/next (music sites keep them).
        foreach (var (g, glyph, text) in new[] { (prevGlyph, Theme.GlyphPrevious, "−15"), (nextGlyph, Theme.GlyphNext, "+15") })
        {
            g.Text = np.IsVideo ? text : glyph;
            g.FontFamily = np.IsVideo ? new FontFamily("Segoe UI Variable Text, Segoe UI") : Theme.Icons;
            g.FontSize = np.IsVideo ? 12 : 14;
            g.FontWeight = np.IsVideo ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    /// <summary>Moves the progress bar; called a few times a second while open.</summary>
    public void UpdateProgress()
    {
        var np = current;
        if (np == null || !np.HasTimeline) return;
        var pos = np.EstimatedPosition;
        fill.ScaleX = Math.Clamp(pos.TotalSeconds / np.Duration.TotalSeconds, 0, 1);
        elapsed.Text = Format(pos);
        remaining.Text = "-" + Format(np.Duration - pos);
    }

    private void ShowPlaying(bool playing) => playGlyph.Text = playing ? Theme.GlyphPause : Theme.GlyphPlay;

    private static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    private static TextBlock Glyph(string glyph, double size) => new()
    {
        Text = glyph,
        FontFamily = Theme.Icons,
        FontSize = size,
        Foreground = Theme.White,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    // A round, hover-highlighted button built from plain parts
    // (the built-in Button needs XAML theme resources we don't load).
    private static Border IconButton(TextBlock glyph, Action onTap, double size = 30)
    {
        var b = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            Background = Theme.Clear,
            Child = glyph,
        };
        b.PointerEntered += (_, _) => b.Background = Theme.Hover;
        b.PointerExited += (_, _) => b.Background = Theme.Clear;
        b.Tapped += (_, e) =>
        {
            e.Handled = true;
            onTap();
        };
        return b;
    }
}
