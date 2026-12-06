using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using NotchWave.Desktop;
using NotchWave.Media;
using NotchWave.Native;
using NotchWave.Settings;
using static NotchWave.Native.Win32;

namespace NotchWave.Lock;

/// <summary>
/// Covers one of your other screens while NotchWave Lock is up, with the same background
/// as the main lock screen (Aura, Cover, Black, White, desktop or your picture) and
/// nothing on top of it.
///
/// Placement is done the Win32 way, not with the full-screen presenter: a frameless popup,
/// topmost, set to the screen's exact pixel rectangle. The presenter places a window on
/// whichever screen it thinks it's on, which went wrong on screens with other scaling.
/// </summary>
internal sealed class LockCover : Window
{
    private readonly AppSettings settings;
    private readonly IslandWindow island;
    private readonly DisplayInfo screen;
    private readonly Image picture = new() { Stretch = Stretch.UniformToFill };
    private readonly Rectangle shade;
    private readonly Grid root;
    private readonly SubclassProc subclass; // kept alive: Windows calls it
    private string pictureKey = "-";
    private bool placed;

    private static readonly nint HWND_TOPMOST = -1;

    public LockCover(DisplayInfo screen, AppSettings settings, IslandWindow island)
    {
        this.screen = screen;
        this.settings = settings;
        this.island = island;
        Title = "NotchWave Lock";

        // Same layers as the main lock screen: the picture, then the same shade.
        shade = new Rectangle
        {
            Fill = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(110, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(20, 0, 0, 0), Offset = 0.45 },
                    new GradientStop { Color = Color.FromArgb(150, 0, 0, 0), Offset = 1 },
                },
            },
        };
        root = new Grid { Background = new SolidColorBrush(Colors.Black), RequestedTheme = ElementTheme.Dark };
        root.Children.Add(picture);
        root.Children.Add(shade);
        Content = root;

        // ----- a frameless, topmost popup on exactly this screen -----
        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }
        AppWindow.IsShownInSwitchers = false;
        subclass = (h, msg, w, l, id, data) => msg == WM_NCCALCSIZE && w != 0 ? 0 : DefSubclassProc(h, msg, w, l);
        SetWindowSubclass(hwnd, subclass, 1, 0);
        long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        SetWindowLongPtr(hwnd, GWL_STYLE, (nint)(WS_POPUP | (style & WS_VISIBLE)));
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, GetWindowLongPtr(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW);
        int noRound = DWMWCP_DONOTROUND, noBorder = DWMWA_COLOR_NONE;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref noRound, sizeof(int));
        DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));
        Place(hwnd);
        // Placed once more when first shown (a screen with other scaling can resize it),
        // and never again: Activated also fires whenever focus moves to the main lock
        // screen, and re-placing then redrew the whole screen (a flash on pictures).
        Activated += (_, _) =>
        {
            if (placed) return;
            placed = true;
            Place(hwnd);
        };

        island.MediaUpdated += OnMedia;
        Closed += (_, _) => island.MediaUpdated -= OnMedia;
        _ = LoadBackground();
    }

    private void Place(nint hwnd)
    {
        var b = screen.Bounds;
        SetWindowPos(hwnd, HWND_TOPMOST, b.X, b.Y, b.Width, b.Height, SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    private void OnMedia() => _ = LoadBackground();

    /// <summary>The main lock screen's background, minus everything on top of it.</summary>
    private async Task LoadBackground()
    {
        var np = island.Playing;
        var mode = settings.LockBackdrop;
        double blur = settings.LockBlur;
        bool gray = settings.LockBlackWhite;
        if (mode is LockBackground.Aura or LockBackground.Cover && np?.Art == null) mode = LockBackground.Desktop;

        string key = $"{mode}|{blur:0.00}|{np?.ArtKey}|{settings.LockPicture}|{gray}";
        if (key == pictureKey) return;
        pictureKey = key;
        root.Background = new SolidColorBrush(mode == LockBackground.White ? Colors.White : Colors.Black);
        shade.Visibility = mode is LockBackground.Black or LockBackground.White ? Visibility.Collapsed : Visibility.Visible;
        ImageSource? image = mode switch
        {
            LockBackground.Aura => await ImageBlur.FromBytesAsync(np?.Art, Math.Max(0.35, blur), gray),
            LockBackground.Cover => await ImageBlur.FromBytesAsync(np?.Art, 0, gray),   // the album, as under the water
            LockBackground.Picture => await ImageBlur.FromFileAsync(settings.LockPicture, blur, gray),
            LockBackground.Desktop => await ImageBlur.FromFileAsync(ImageBlur.WallpaperPath(), blur, gray),
            _ => null,                                                                    // Black / White
        };
        if (pictureKey != key) return;
        picture.Source = image;
    }
}
