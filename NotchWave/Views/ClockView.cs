using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NotchWave.Tools;
using Windows.UI;

namespace NotchWave.Views;

/// <summary>
/// The Clock tab: start a timer or the stopwatch, and set alarms, right from the notch.
///   • Timer: 1, 5, 10 or 25 minutes in one click, or any length with − / + (or the wheel);
///   • Alarm: pick a time (scroll over the hour or the minutes, click AM/PM), then Set;
///     the alarms you've set show underneath, each with an × to remove it;
///   • Whatever is running shows at the bottom, with pause / resume and stop.
/// Built from plain parts, like the rest of the notch (no XAML theme resources here).
/// </summary>
internal sealed class ClockView : StackPanel
{
    private static readonly SolidColorBrush Lime = new(Color.FromArgb(255, 200, 255, 62));
    private static readonly SolidColorBrush Ink = new(Color.FromArgb(255, 8, 8, 8));
    private static readonly SolidColorBrush Chip = new(Color.FromArgb(22, 255, 255, 255));

    private int customMinutes = 15;
    private TimeSpan alarmAt;

    private readonly TextBlock customText;
    private readonly TextBlock hourText, minuteText, ampmText;
    private readonly StackPanel alarmList;
    private readonly TextBlock runningText;
    private readonly TextBlock pauseGlyph;
    private readonly Border runningRow;
    private readonly Border stopwatchPill;

    public ClockView()
    {
        Spacing = 9;

        // A sensible first alarm: an hour from now, on the next five minutes.
        var soon = DateTime.Now.AddHours(1);
        alarmAt = new TimeSpan(soon.Hour, soon.Minute / 5 * 5, 0);

        // ----- timer -----
        var timerRow = Row("Timer");
        foreach (int m in new[] { 1, 5, 10, 25 })
            timerRow.Children.Add(Pill($"{m}m", () => ClockTool.Shared.StartTimer(TimeSpan.FromMinutes(m)), width: 40));
        timerRow.Children.Add(Gap());
        customText = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.White, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, Width = 50 };
        var custom = new StackPanel { Orientation = Orientation.Horizontal, Background = Theme.Clear };
        custom.Children.Add(Round("", () => StepCustom(-1)));
        custom.Children.Add(customText);
        custom.Children.Add(Round("", () => StepCustom(1)));
        Wheel(custom, StepCustom);
        ToolTipService.SetToolTip(custom, "Scroll to change");
        timerRow.Children.Add(custom);
        timerRow.Children.Add(Round("", () => ClockTool.Shared.StartTimer(TimeSpan.FromMinutes(customMinutes)), accent: true));
        Children.Add(timerRow);

        // ----- alarm -----
        var alarmRow = Row("Alarm");
        hourText = Digits();
        minuteText = Digits();
        ampmText = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.Dim, VerticalAlignment = VerticalAlignment.Center };
        var hourBox = Hit(hourText, 26);
        var minuteBox = Hit(minuteText, 26);
        var ampmBox = Hit(ampmText, 30);
        Wheel(hourBox, d => StepAlarm(TimeSpan.FromHours(d)));
        Wheel(minuteBox, d => StepAlarm(TimeSpan.FromMinutes(5 * d)));
        ampmBox.Tapped += (_, e) => { e.Handled = true; StepAlarm(TimeSpan.FromHours(12)); };
        hourBox.Tapped += (_, e) => { e.Handled = true; StepAlarm(TimeSpan.FromHours(1)); };
        minuteBox.Tapped += (_, e) => { e.Handled = true; StepAlarm(TimeSpan.FromMinutes(5)); };
        ToolTipService.SetToolTip(hourBox, "Scroll or click: the hour");
        ToolTipService.SetToolTip(minuteBox, "Scroll or click: the minutes");
        ToolTipService.SetToolTip(ampmBox, "AM / PM");
        var time = new StackPanel { Orientation = Orientation.Horizontal, Padding = new Thickness(4, 0, 4, 0) };
        time.Children.Add(hourBox);
        time.Children.Add(new TextBlock { Text = ":", FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Theme.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 2) });
        time.Children.Add(minuteBox);
        time.Children.Add(ampmBox);
        var timeChip = new Border { Height = 30, CornerRadius = new CornerRadius(15), Background = Chip, Child = time, Margin = new Thickness(0, 0, 6, 0) };
        alarmRow.Children.Add(Round("", () => StepAlarm(TimeSpan.FromMinutes(-5))));
        alarmRow.Children.Add(timeChip);
        alarmRow.Children.Add(Round("", () => StepAlarm(TimeSpan.FromMinutes(5))));
        alarmRow.Children.Add(Gap());
        alarmRow.Children.Add(Pill("Set", () => AlarmTool.Shared.Add(alarmAt), width: 52, accent: true));
        Children.Add(alarmRow);

        // The alarms that are set, as little chips: "⏰ 7:30 AM ×".
        alarmList = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(58, -2, 0, 0), Height = 22 };
        Children.Add(alarmList);

        // ----- what's running -----
        runningText = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.White, VerticalAlignment = VerticalAlignment.Center };
        pauseGlyph = new TextBlock { FontFamily = Theme.Icons, FontSize = 12, Foreground = Theme.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var live = new Grid();
        live.Children.Add(runningText);
        var liveButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right };
        liveButtons.Children.Add(Round(pauseGlyph, ClockTool.Shared.PauseResume));
        liveButtons.Children.Add(Round("", ClockTool.Shared.Stop));
        live.Children.Add(liveButtons);
        runningRow = new Border { Height = 34, CornerRadius = new CornerRadius(17), Background = Chip, Padding = new Thickness(14, 0, 3, 0), Child = live };
        stopwatchPill = Pill("Start the stopwatch", ClockTool.Shared.StartStopwatch, width: 0);
        stopwatchPill.HorizontalAlignment = HorizontalAlignment.Left;
        var bottom = new Grid { Margin = new Thickness(58, 0, 0, 0) };
        bottom.Children.Add(runningRow);
        bottom.Children.Add(stopwatchPill);
        Children.Add(bottom);

        StepCustom(0);
        StepAlarm(TimeSpan.Zero);
        ShowAlarms();
        ShowRunning();
        ClockTool.Shared.Changed += ShowRunning;
        AlarmTool.Shared.Changed += ShowAlarms;
    }

    /// <summary>The tab opened: the "in 8 h" hints read the clock again.</summary>
    public void Refresh()
    {
        ShowAlarms();
        ShowRunning();
    }

    private void StepCustom(int by)
    {
        // 1 … 10 in ones, then fives up to an hour, then quarter hours up to three hours.
        int step = customMinutes + (by > 0 ? 0 : -1) < 10 ? 1 : customMinutes + (by > 0 ? 0 : -1) < 60 ? 5 : 15;
        customMinutes = Math.Clamp(customMinutes + by * step, 1, 180);
        customText.Text = customMinutes < 60 ? $"{customMinutes} min" : customMinutes % 60 == 0 ? $"{customMinutes / 60} h" : $"{customMinutes / 60}h{customMinutes % 60:00}";
    }

    private void StepAlarm(TimeSpan by)
    {
        double minutes = ((alarmAt + by).TotalMinutes % 1440 + 1440) % 1440;
        alarmAt = TimeSpan.FromMinutes(minutes);
        var shown = DateTime.Today + alarmAt;
        hourText.Text = shown.ToString("%h");
        minuteText.Text = shown.ToString("mm");
        ampmText.Text = shown.Hour < 12 ? "AM" : "PM";
    }

    private void ShowAlarms()
    {
        alarmList.Children.Clear();
        var list = AlarmTool.Shared.Alarms;
        if (list.Count == 0)
        {
            alarmList.Children.Add(new TextBlock { Text = "No alarms yet", FontSize = 11, Foreground = Theme.Faint, VerticalAlignment = VerticalAlignment.Center });
            return;
        }
        foreach (var at in list.Take(3))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            row.Children.Add(new TextBlock { Text = "", FontFamily = Theme.Icons, FontSize = 10, Foreground = Lime, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = AlarmTool.Format(at), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.White, VerticalAlignment = VerticalAlignment.Center });
            var x = new TextBlock { Text = "", FontFamily = Theme.Icons, FontSize = 8, Foreground = Theme.Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 1, 0, 0) };
            row.Children.Add(x);
            var chip = new Border { Height = 22, CornerRadius = new CornerRadius(11), Background = Chip, Padding = new Thickness(8, 0, 8, 0), Child = row };
            ToolTipService.SetToolTip(chip, $"Rings {AlarmTool.Until(at)} · click to remove");
            Hover(chip, Chip);
            chip.Tapped += (_, e) => { e.Handled = true; AlarmTool.Shared.Remove(at); };
            alarmList.Children.Add(chip);
        }
        if (list.Count > 3)
            alarmList.Children.Add(new TextBlock { Text = $"+{list.Count - 3}", FontSize = 11, Foreground = Theme.Faint, VerticalAlignment = VerticalAlignment.Center });
    }

    private void ShowRunning()
    {
        var tool = ClockTool.Shared;
        bool on = tool.Mode != ClockTool.Kind.None;
        runningRow.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        stopwatchPill.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        if (!on) return;
        runningText.Text = (tool.Mode == ClockTool.Kind.Timer ? "Timer   " : "Stopwatch   ") + tool.Display;
        runningText.Opacity = tool.Running ? 1 : 0.55;
        pauseGlyph.Text = tool.Running ? Theme.GlyphPause : Theme.GlyphPlay;
    }

    // ---------- little parts ----------

    private static StackPanel Row(string caption)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Height = 30 };
        row.Children.Add(new TextBlock
        {
            Text = caption.ToUpperInvariant(),
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            CharacterSpacing = 120,
            Foreground = Theme.Faint,
            Width = 58,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return row;
    }

    private static FrameworkElement Gap() => new Border { Width = 8 };

    private static TextBlock Digits() => new()
    {
        FontSize = 17,
        FontWeight = FontWeights.SemiBold,
        Foreground = Theme.White,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    private static Border Hit(TextBlock text, double width)
    {
        var b = new Border { Width = width, Height = 28, CornerRadius = new CornerRadius(8), Background = Theme.Clear, Child = text };
        text.HorizontalAlignment = HorizontalAlignment.Center;
        Hover(b, Theme.Clear);
        return b;
    }

    private static void Wheel(FrameworkElement e, Action<int> step)
    {
        e.PointerWheelChanged += (_, args) =>
        {
            args.Handled = true; // not the tab switch
            step(args.GetCurrentPoint(e).Properties.MouseWheelDelta > 0 ? 1 : -1);
        };
    }

    private static void Hover(Border b, Brush rest)
    {
        b.PointerEntered += (_, _) => b.Background = Theme.Hover;
        b.PointerExited += (_, _) => b.Background = rest;
    }

    private static Border Pill(string text, Action onTap, double width, bool accent = false)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = accent ? Ink : Theme.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var b = new Border
        {
            Height = 28,
            MinWidth = width,
            Padding = new Thickness(width > 0 ? 0 : 14, 0, width > 0 ? 0 : 14, 0),
            Margin = new Thickness(0, 0, 4, 0),
            CornerRadius = new CornerRadius(14),
            Background = accent ? Lime : Chip,
            VerticalAlignment = VerticalAlignment.Center,
            Child = label,
        };
        if (!accent) Hover(b, Chip);
        else
        {
            b.PointerEntered += (_, _) => b.Opacity = 0.85;
            b.PointerExited += (_, _) => b.Opacity = 1;
        }
        b.Tapped += (_, e) =>
        {
            e.Handled = true;
            onTap();
        };
        return b;
    }

    private static Border Round(string glyph, Action onTap, bool accent = false) =>
        Round(new TextBlock { Text = glyph, FontFamily = Theme.Icons, FontSize = 11, Foreground = accent ? Ink : Theme.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, onTap, accent);

    private static Border Round(TextBlock glyph, Action onTap, bool accent = false)
    {
        var b = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Background = accent ? Lime : Theme.Clear,
            VerticalAlignment = VerticalAlignment.Center,
            Child = glyph,
        };
        if (!accent) Hover(b, Theme.Clear);
        b.Tapped += (_, e) =>
        {
            e.Handled = true;
            onTap();
        };
        return b;
    }
}
