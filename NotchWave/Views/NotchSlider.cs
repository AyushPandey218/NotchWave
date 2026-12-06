using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace NotchWave.Views;

/// <summary>
/// A slim slider drawn from plain parts (the notch doesn't load the XAML control
/// styles): a track, a fill in the accent, and a round thumb. Click or drag anywhere
/// on it; the scroll wheel nudges it.
/// </summary>
internal sealed class NotchSlider : Grid
{
    private readonly ScaleTransform fill = new() { ScaleX = 0 };
    private readonly TranslateTransform thumbAt = new();
    private readonly Ellipse thumb;
    private double value;
    private bool dragging;

    /// <summary>0 … 1, while dragging too.</summary>
    public event Action<double>? Changed;

    public NotchSlider()
    {
        Height = 26;
        Background = Theme.Clear; // hit-testable across its whole height
        var track = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = Theme.Track, VerticalAlignment = VerticalAlignment.Center };
        var bar = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = Theme.White,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = fill,
            RenderTransformOrigin = new Windows.Foundation.Point(0, 0.5),
        };
        thumb = new Ellipse
        {
            Width = 12,
            Height = 12,
            Fill = Theme.White,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = thumbAt,
        };
        Children.Add(track);
        Children.Add(bar);
        Children.Add(thumb);

        PointerPressed += (_, e) =>
        {
            dragging = CapturePointer(e.Pointer);
            Pick(e);
            e.Handled = true;
        };
        PointerMoved += (_, e) => { if (dragging) Pick(e); };
        PointerReleased += (_, e) => { dragging = false; ReleasePointerCapture(e.Pointer); e.Handled = true; };
        PointerCaptureLost += (_, _) => dragging = false;
        PointerWheelChanged += (_, e) =>
        {
            int delta = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
            Set(value + Math.Sign(delta) * 0.04, notify: true);
            e.Handled = true; // the wheel here moves the slider, not the tabs
        };
        SizeChanged += (_, _) => Place();
    }

    public double Value
    {
        get => value;
        set { if (!dragging) Set(value, notify: false); }
    }

    private void Pick(PointerRoutedEventArgs e)
    {
        double x = e.GetCurrentPoint(this).Position.X;
        Set(ActualWidth > 0 ? x / ActualWidth : 0, notify: true);
    }

    private void Set(double v, bool notify)
    {
        value = Math.Clamp(v, 0, 1);
        Place();
        if (notify) Changed?.Invoke(value);
    }

    private void Place()
    {
        fill.ScaleX = value;
        thumbAt.X = Math.Max(0, value * ActualWidth - thumb.Width / 2);
        thumbAt.X = Math.Min(thumbAt.X, Math.Max(0, ActualWidth - thumb.Width));
    }
}
