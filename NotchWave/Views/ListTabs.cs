using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using NotchWave.Native;

namespace NotchWave.Views;

/// <summary>A notch tab that's a short list: a title line, then rows of icon · name · value.</summary>
internal abstract class ListTab : StackPanel
{
    protected const int MaxRows = 5;
    protected static readonly SolidColorBrush Green = new(Color.FromArgb(255, 52, 199, 89));
    protected static readonly SolidColorBrush Orange = new(Color.FromArgb(255, 255, 159, 10));
    protected static readonly SolidColorBrush Lime = new(Color.FromArgb(255, 0xC8, 0xFF, 0x3E));
    protected static readonly SolidColorBrush Red = new(Color.FromArgb(255, 255, 90, 80));

    private readonly TextBlock heading;
    private readonly StackPanel rows = new() { Spacing = 2 };

    protected ListTab()
    {
        Spacing = 4;
        heading = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.White, Margin = new Thickness(2, 0, 0, 4) };
        Children.Add(heading);
        Children.Add(rows);
    }

    public abstract void Refresh();

    protected void Show(string title, IEnumerable<FrameworkElement> items, string empty, int more = 0)
    {
        heading.Text = title;
        rows.Children.Clear();
        foreach (var item in items) rows.Children.Add(item);
        if (rows.Children.Count == 0)
        {
            rows.Children.Add(new TextBlock { Text = empty, FontSize = 12, Foreground = Theme.Dim, Margin = new Thickness(2, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
        }
        if (more > 0)
        {
            rows.Children.Add(new TextBlock { Text = $"+{more} more", FontSize = 11, Foreground = Theme.Faint, Margin = new Thickness(36, 2, 0, 0) });
        }
    }

    /// <summary>icon in a soft circle · name (and a line under it) · something on the right.</summary>
    protected static Grid Row(string glyph, Brush glyphColor, string name, string? detail, FrameworkElement? right)
    {
        var row = new Grid { Height = 34, ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Background = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = glyph, FontFamily = Theme.Icons, FontSize = 12, Foreground = glyphColor },
        };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.White, TextTrimming = TextTrimming.CharacterEllipsis });
        if (detail != null) text.Children.Add(new TextBlock { Text = detail, FontSize = 10.5, Foreground = Theme.Dim, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(text, 1);
        row.Children.Add(icon);
        row.Children.Add(text);
        if (right != null)
        {
            right.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(right, 2);
            row.Children.Add(right);
        }
        return row;
    }

    protected static string Ago(DateTime? t)
    {
        if (t == null) return "";
        var d = DateTime.Now - t.Value;
        if (d < TimeSpan.FromMinutes(1)) return "just now";
        if (d < TimeSpan.FromHours(1)) return $"{(int)d.TotalMinutes} min ago";
        if (t.Value.Date == DateTime.Today) return t.Value.ToString("t", CultureInfo.CurrentCulture);
        return "yesterday " + t.Value.ToString("t", CultureInfo.CurrentCulture);
    }
}

/// <summary>
/// The Privacy tab: which apps are using the camera (green) or the microphone (orange)
/// right now, and which used them in the last day.
/// </summary>
internal sealed class PrivacyView : ListTab
{
    private readonly DispatcherQueueTimer tick;

    public PrivacyView()
    {
        // While the tab is on screen: redraw now and then so "12 min ago" stays true
        // (starts and stops redraw it straight away, from the watcher).
        tick = DispatcherQueue.GetForCurrentThread().CreateTimer();
        tick.Interval = TimeSpan.FromSeconds(20);
        tick.Tick += (_, _) => { if (Visibility == Visibility.Visible) Refresh(); else tick.Stop(); };
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) =>
        {
            if (Visibility == Visibility.Visible) tick.Start(); else tick.Stop();
        });
    }

    public override void Refresh()
    {
        var uses = PrivacyWatch.Snapshot();
        int live = uses.Where(u => u.Active).Select(u => u.App).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        string title = live == 0 ? "Nothing is using your camera or mic" : live == 1 ? "1 app using your camera or mic" : $"{live} apps using your camera or mic";
        var rows = uses.Take(MaxRows).Select(u =>
        {
            var color = u.Camera ? Green : Orange;
            string what = u.Camera ? "Camera" : "Microphone";
            FrameworkElement right = u.Active
                ? Pill("In use", color)
                : new TextBlock { Text = Ago(u.Stopped), FontSize = 11, Foreground = Theme.Faint };
            string? detail = u.Active && u.Since != null ? $"{what} · since {u.Since?.ToString("t", CultureInfo.CurrentCulture)}" : what;
            return (FrameworkElement)Row(u.Camera ? "" : "", u.Active ? color : Theme.Dim, u.App, detail, right);
        }).ToList();
        Show(title, rows, "No app has used them in the last day.", Math.Max(0, uses.Count - MaxRows));
    }

    private static Border Pill(string text, Brush color) => new()
    {
        CornerRadius = new CornerRadius(9),
        Padding = new Thickness(8, 2, 8, 3),
        Background = color,
        Child = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromArgb(255, 10, 10, 10)) },
    };
}

/// <summary>
/// The Devices tab: everything connected with a battery — this PC, Bluetooth earbuds,
/// headphones, mice and keyboards, game controllers — as a percentage and a small bar.
/// </summary>
internal sealed class DevicesView : ListTab
{
    private readonly DispatcherQueue ui = DispatcherQueue.GetForCurrentThread();
    private int request;
    private bool shownOnce;

    public override void Refresh()
    {
        int mine = ++request;
        if (!shownOnce) Show("Devices", Array.Empty<FrameworkElement>(), "Looking for devices…");
        _ = Task.Run(async () =>
        {
            var list = await DeviceBatteryWatch.ListAsync();
            ui.TryEnqueue(() =>
            {
                if (mine != request) return;
                shownOnce = true;
                var rows = list.Take(MaxRows).Select(d => (FrameworkElement)Row(d.Glyph, Theme.White, d.Name,
                    d.Percent == null ? "Connected · battery not reported" : d.Charging ? "Charging" : null,
                    d.Percent is int p ? Level(p, d.Charging) : null)).ToList();
                int count = list.Count;
                Show(count == 0 ? "Devices" : count == 1 ? "1 device" : $"{count} devices", rows,
                    "Nothing with a battery is connected. Earbuds, controllers and wireless mice show up here.",
                    Math.Max(0, count - MaxRows));
            });
        });
    }

    /// <summary>"80%" with a little bar: lime when fine, red under 20 %.</summary>
    private static StackPanel Level(int percent, bool charging)
    {
        var fill = new Border
        {
            Width = 26 * Math.Clamp(percent, 0, 100) / 100.0,
            Height = 8,
            CornerRadius = new CornerRadius(2),
            Background = percent < 20 && !charging ? Red : Lime,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        var bar = new Border
        {
            Width = 30,
            Height = 12,
            CornerRadius = new CornerRadius(3),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)),
            Padding = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = fill,
        };
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = $"{percent}%", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.White, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(bar);
        return panel;
    }
}
