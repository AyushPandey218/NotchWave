using Microsoft.UI;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace NotchWave.Views;

internal static class Theme
{
    public static readonly Color Black = ColorHelper.FromArgb(255, 6, 6, 8);
    public static readonly Color AccentColor = ColorHelper.FromArgb(255, 120, 170, 255);

    public static readonly SolidColorBrush Background = new(Black);
    public static readonly SolidColorBrush White = new(Colors.White);
    public static readonly SolidColorBrush Dim = new(ColorHelper.FromArgb(255, 160, 160, 170));
    public static readonly SolidColorBrush Faint = new(ColorHelper.FromArgb(255, 110, 110, 120));
    public static readonly SolidColorBrush Track = new(ColorHelper.FromArgb(60, 255, 255, 255));
    public static readonly SolidColorBrush Hover = new(ColorHelper.FromArgb(34, 255, 255, 255));
    public static readonly SolidColorBrush Clear = new(Colors.Transparent);
    public static readonly SolidColorBrush ArtPlaceholder = new(ColorHelper.FromArgb(255, 30, 30, 36));

    /// <summary>The accent follows the album art; this brush is updated in place.</summary>
    public static readonly SolidColorBrush Accent = new(AccentColor);

    public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public const string GlyphPlay = "";
    public const string GlyphPause = "";
    public const string GlyphPrevious = "";
    public const string GlyphNext = "";
    public const string GlyphMusic = "";
}
