using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using NotchWave.Calendar;

namespace NotchWave.Views;

/// <summary>
/// The notch's Calendar tab: a plain month view. Today is circled in lime, days with
/// events (from the calendar link in Settings → Notch) get a dot, and the picked day's
/// events are listed underneath. ‹ › change month; "Today" comes back.
/// </summary>
internal sealed class CalendarView : StackPanel
{
    private static readonly SolidColorBrush Lime = new(Color.FromArgb(255, 0xC8, 0xFF, 0x3E));
    private static readonly SolidColorBrush OnLime = new(Color.FromArgb(255, 10, 10, 10));
    private static readonly SolidColorBrush Ring = new(Color.FromArgb(120, 255, 255, 255));

    private readonly CalendarService? calendar;
    private readonly TextBlock month;
    private readonly Border todayButton;
    private readonly Grid days;
    private readonly TextBlock dayEvents;
    private DateTime shown = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private DateTime picked = DateTime.Today;

    public CalendarView(CalendarService? calendar)
    {
        this.calendar = calendar;
        Spacing = 2;

        // ----- December 2026            Today  ‹  › -----
        month = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.White, VerticalAlignment = VerticalAlignment.Center };
        todayButton = Button("Today", () => { shown = new(DateTime.Today.Year, DateTime.Today.Month, 1); picked = DateTime.Today; Draw(); }, wide: true);
        var arrows = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right };
        arrows.Children.Add(todayButton);
        arrows.Children.Add(Button("", () => { shown = shown.AddMonths(-1); Draw(); }));
        arrows.Children.Add(Button("", () => { shown = shown.AddMonths(1); Draw(); }));
        var head = new Grid { Height = 28 };
        head.Children.Add(month);
        head.Children.Add(arrows);
        Children.Add(head);

        // ----- M T W T F S S -----
        var names = new Grid { Height = 18 };
        var first = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        for (int c = 0; c < 7; c++)
        {
            names.ColumnDefinitions.Add(new ColumnDefinition());
            var d = (DayOfWeek)(((int)first + c) % 7);
            var t = new TextBlock
            {
                Text = CultureInfo.CurrentCulture.DateTimeFormat.GetShortestDayName(d)[..1].ToUpperInvariant(),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Faint,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            Grid.SetColumn(t, c);
            names.Children.Add(t);
        }
        Children.Add(names);

        // ----- the six weeks -----
        days = new Grid();
        for (int c = 0; c < 7; c++) days.ColumnDefinitions.Add(new ColumnDefinition());
        for (int r = 0; r < 6; r++) days.RowDefinitions.Add(new RowDefinition { Height = new GridLength(27) });
        Children.Add(days);

        dayEvents = new TextBlock
        {
            FontSize = 12,
            Foreground = Theme.Dim,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(4, 6, 4, 0),
        };
        Children.Add(dayEvents);

        if (calendar != null) calendar.Updated += (_, _) => Draw();
        Draw();
    }

    /// <summary>Back to this month each time the tab opens after a day has passed.</summary>
    public void Refresh()
    {
        if (picked.Date < DateTime.Today && shown.Month == picked.Month)
        {
            shown = new(DateTime.Today.Year, DateTime.Today.Month, 1);
            picked = DateTime.Today;
        }
        Draw();
    }

    private void Draw()
    {
        month.Text = shown.ToString("MMMM yyyy", CultureInfo.CurrentCulture);
        bool thisMonth = shown.Year == DateTime.Today.Year && shown.Month == DateTime.Today.Month;
        todayButton.Visibility = thisMonth ? Visibility.Collapsed : Visibility.Visible;

        var events = calendar?.Events ?? Array.Empty<CalendarEvent>();
        var busy = new HashSet<DateTime>();
        foreach (var e in events)
        {
            for (var d = e.Start.Date; d <= e.End.AddSeconds(-1).Date && d <= e.Start.Date.AddDays(31); d = d.AddDays(1)) busy.Add(d);
        }

        days.Children.Clear();
        int lead = ((int)shown.DayOfWeek - (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek + 7) % 7;
        var start = shown.AddDays(-lead);
        for (int i = 0; i < 42; i++)
        {
            var day = start.AddDays(i);
            bool inMonth = day.Month == shown.Month;
            bool today = day == DateTime.Today;
            bool isPicked = day == picked.Date && !today;

            var number = new TextBlock
            {
                Text = day.Day.ToString(CultureInfo.CurrentCulture),
                FontSize = 12,
                FontWeight = today ? FontWeights.Bold : FontWeights.Normal,
                Foreground = today ? OnLime : inMonth ? Theme.White : Theme.Faint,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var circle = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Background = today ? Lime : Theme.Clear,
                BorderBrush = isPicked ? Ring : null,
                BorderThickness = new Thickness(isPicked ? 1 : 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = number,
            };
            var cell = new Grid { Background = Theme.Clear };
            cell.Children.Add(circle);
            if (busy.Contains(day))
            {
                cell.Children.Add(new Ellipse
                {
                    Width = 4,
                    Height = 4,
                    Fill = today ? OnLime : Lime,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, today ? 4 : 0),
                });
            }
            var d0 = day;
            cell.Tapped += (_, e) =>
            {
                e.Handled = true;
                picked = d0;
                if (d0.Month != shown.Month) shown = new DateTime(d0.Year, d0.Month, 1);
                Draw();
            };
            cell.PointerEntered += (_, _) => { if (!today) circle.Background = Theme.Hover; };
            cell.PointerExited += (_, _) => { if (!today) circle.Background = Theme.Clear; };
            Grid.SetRow(cell, i / 7);
            Grid.SetColumn(cell, i % 7);
            days.Children.Add(cell);
        }

        // ----- the picked day's events -----
        string when = picked.Date == DateTime.Today ? "Today" : picked.Date == DateTime.Today.AddDays(1) ? "Tomorrow" : picked.ToString("ddd d MMM", CultureInfo.CurrentCulture);
        if (calendar == null || !calendar.Linked)
        {
            dayEvents.Text = $"{when} · link a calendar in Settings → Notch to see events";
            return;
        }
        var list = events.Where(e => e.Start.Date <= picked.Date && e.End > picked.Date).OrderBy(e => e.Start).ToList();
        dayEvents.Text = list.Count == 0
            ? $"{when} · nothing planned"
            : $"{when} · " + string.Join("  ·  ", list.Take(3).Select(e =>
                (e.Start.TimeOfDay == TimeSpan.Zero && e.End - e.Start >= TimeSpan.FromHours(23) ? "" : e.Start.ToString("t", CultureInfo.CurrentCulture) + " ") + e.Title))
              + (list.Count > 3 ? $"  +{list.Count - 3}" : "");
    }

    private static Border Button(string text, Action tap, bool wide = false)
    {
        var label = new TextBlock
        {
            Text = text,
            FontFamily = wide ? new FontFamily("Segoe UI Variable Text, Segoe UI") : Theme.Icons,
            FontSize = wide ? 11 : 11,
            FontWeight = wide ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = Theme.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var b = new Border
        {
            Height = 24,
            MinWidth = 24,
            Padding = new Thickness(wide ? 10 : 0, 0, wide ? 10 : 0, 0),
            CornerRadius = new CornerRadius(12),
            Background = Theme.Clear,
            Child = label,
        };
        b.PointerEntered += (_, _) => b.Background = Theme.Hover;
        b.PointerExited += (_, _) => b.Background = Theme.Clear;
        b.Tapped += (_, e) =>
        {
            e.Handled = true;
            tap();
        };
        return b;
    }
}
