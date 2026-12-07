using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace NotchWave.Views;

/// <summary>
/// The Pet tab: your pet, big, with things to do together. Click it to pat it, or
/// feed it, make it dance, cheer, stretch, or put it down for a nap (and wake it).
/// A heart bar shows how happy it is: playing with it fills it, and it slowly drains
/// when you leave it alone. The tab only shows while the Notch pet setting is on.
/// </summary>
internal sealed class PetView : Grid
{
    private static readonly SolidColorBrush Lime = new(Color.FromArgb(255, 200, 255, 62));
    private static readonly SolidColorBrush Chip = new(Color.FromArgb(20, 255, 255, 255));

    public NotchPet Pet { get; } = new() { BreakReminders = false }; // the notch's own pet does the reminders

    private readonly TextBlock nameText, moodText, napLabel;
    private readonly FontIcon napIcon;
    private readonly ScaleTransform happyFill = new() { ScaleX = 0.6 };
    private readonly DispatcherQueueTimer timer;
    private double happiness = 0.6;
    private DateTime lastTick = DateTime.UtcNow;
    private bool active;

    public PetView()
    {
        ColumnSpacing = 18;
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // ----- the pet, big, on its own little stage -----
        var stageFill = new RadialGradientBrush { Center = new Windows.Foundation.Point(0.5, 0.75), GradientOrigin = new Windows.Foundation.Point(0.5, 0.75), RadiusX = 0.7, RadiusY = 0.6 };
        stageFill.GradientStops.Add(new GradientStop { Offset = 0, Color = Color.FromArgb(40, 255, 255, 255) });
        stageFill.GradientStops.Add(new GradientStop { Offset = 1, Color = Color.FromArgb(8, 255, 255, 255) });
        var stage = new Border
        {
            Width = 150,
            Height = 150,
            CornerRadius = new CornerRadius(24),
            Background = stageFill,
            Child = new Viewbox { Height = 118, Margin = new Thickness(0, 10, 0, 0), Child = Pet },
        };
        ToolTipService.SetToolTip(stage, "Pat it");
        stage.Tapped += (_, e) =>
        {
            e.Handled = true;
            Do(Pet.Pat, 0.06);
        };
        Children.Add(stage);

        // ----- name, mood, happiness and the things to do -----
        nameText = new TextBlock { FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Theme.White, TextTrimming = TextTrimming.CharacterEllipsis };
        moodText = new TextBlock { FontSize = 12, Foreground = Theme.Dim, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
        var heart = new FontIcon { Glyph = "", FontFamily = Theme.Icons, FontSize = 11, Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 95, 143)), VerticalAlignment = VerticalAlignment.Center };
        var bar = new Grid { Height = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        bar.Children.Add(new Border { Background = Theme.Track, CornerRadius = new CornerRadius(3) });
        bar.Children.Add(new Border { Background = Lime, CornerRadius = new CornerRadius(3), RenderTransform = happyFill });
        var happyRow = new Grid { Margin = new Thickness(0, 10, 0, 12) };
        happyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        happyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        SetColumn(bar, 1);
        happyRow.Children.Add(heart);
        happyRow.Children.Add(bar);
        ToolTipService.SetToolTip(happyRow, "How happy it is: play with it to fill this up");

        napIcon = new FontIcon { Glyph = "", FontFamily = Theme.Icons, FontSize = 12, Foreground = Theme.White };
        napLabel = new TextBlock { Text = "Nap", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.White, VerticalAlignment = VerticalAlignment.Center };
        var actions = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (int c = 0; c < 3; c++) actions.ColumnDefinitions.Add(new ColumnDefinition());
        actions.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
        actions.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
        var buttons = new (string Glyph, string Label, Action Run)[]
        {
            ("", "Pat", () => Do(Pet.Pat, 0.06)),
            ("", "Feed", () => Do(Pet.Feed, 0.12)),
            ("", "Dance", () => Do(() => Pet.Dance(5), 0.1)),
            ("", "Cheer", () => Do(Pet.Celebrate, 0.08)),
            ("", "Stretch", () => Do(Pet.Stretch, 0.04)),
        };
        for (int i = 0; i < buttons.Length; i++)
        {
            var (glyph, label, run) = buttons[i];
            var b = ActionButton(new FontIcon { Glyph = glyph, FontFamily = Theme.Icons, FontSize = 12, Foreground = Theme.White },
                new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.White, VerticalAlignment = VerticalAlignment.Center }, run);
            SetColumn(b, i % 3);
            SetRow(b, i / 3);
            actions.Children.Add(b);
        }
        var nap = ActionButton(napIcon, napLabel, () =>
        {
            if (Pet.Napping) Pet.Wake(); else Pet.Nap();
            ShowState();
        });
        SetColumn(nap, 2);
        SetRow(nap, 1);
        actions.Children.Add(nap);

        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(nameText);
        right.Children.Add(moodText);
        right.Children.Add(happyRow);
        right.Children.Add(actions);
        SetColumn(right, 1);
        Children.Add(right);

        timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(0.5);
        timer.Tick += (_, _) => ShowState();
        SetName("");
        Active(false);
    }

    /// <summary>Its name, if it has one.</summary>
    public void SetName(string name) => nameText.Text = name.Length > 0 ? name : "Your pet";

    /// <summary>The tab is showing (the pet runs) or not (it rests, costing nothing).</summary>
    public void Active(bool on)
    {
        active = on;
        Pet.Enabled = on;
        if (on) { timer.Start(); ShowState(); }
        else timer.Stop();
    }

    public void Refresh() => ShowState();

    private void Do(Action action, double joy)
    {
        action();
        happiness = Math.Min(1, happiness + joy);
        ShowState();
    }

    private void ShowState()
    {
        // Happiness drains slowly while it's left alone: about a fifth an hour.
        var now = DateTime.UtcNow;
        happiness = Math.Max(0.05, happiness - (now - lastTick).TotalHours * 0.2);
        lastTick = now;
        happyFill.ScaleX = happiness;
        string mood = Pet.Mood;
        moodText.Text = happiness < 0.25 && mood == "Hanging out" ? "A bit bored. Play with me?" : mood;
        napLabel.Text = Pet.Napping ? "Wake" : "Nap";
        napIcon.Glyph = Pet.Napping ? "" : "";
    }

    private static Border ActionButton(FontIcon icon, TextBlock label, Action run)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(icon);
        row.Children.Add(label);
        var b = new Border { CornerRadius = new CornerRadius(15), Background = Chip, Child = row };
        b.PointerEntered += (_, _) => b.Background = Theme.Hover;
        b.PointerExited += (_, _) => b.Background = Chip;
        b.Tapped += (_, e) =>
        {
            e.Handled = true;
            run();
        };
        return b;
    }
}
