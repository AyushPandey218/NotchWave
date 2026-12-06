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
/// Covers one of your other screens while NotchWave Lock is up (one per monitor, however
/// many there are): the same background as the main lock screen (shared LockBackdrop),
/// with what's playing on top — the album art, the song and a progress bar.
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
    private readonly Grid root;
    private readonly LockBackdrop backdrop;
    private readonly NowPlayingCard card = new();
    private readonly Native.RenderLoop frame = new();
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private readonly SubclassProc subclass; // kept alive: Windows calls it
    private bool placed;

    private static readonly nint HWND_TOPMOST = -1;

    public LockCover(DisplayInfo screen, AppSettings settings, IslandWindow island)
    {
        this.screen = screen;
        this.settings = settings;
        this.island = island;
        Title = "NotchWave Lock";

        root = new Grid { Background = new SolidColorBrush(Colors.Black), RequestedTheme = ElementTheme.Dark };
        root.Children.Add(card);
        backdrop = new LockBackdrop(settings, island, root); // under the card
        backdrop.ApplyLook();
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
        frame.Tick += () =>
        {
            backdrop.Tick(clock.Elapsed.TotalSeconds);
            card.Tick(island.Playing);
        };
        Closed += (_, _) =>
        {
            frame.Stop();
            island.MediaUpdated -= OnMedia;
        };
        OnMedia();
        frame.Start();
    }

    private void Place(nint hwnd)
    {
        var b = screen.Bounds;
        SetWindowPos(hwnd, HWND_TOPMOST, b.X, b.Y, b.Width, b.Height, SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    /// <summary>A setting changed while locked: follow the main lock screen.</summary>
    public void Restyle()
    {
        backdrop.ApplyLook();
        OnMedia();
    }

    private void OnMedia()
    {
        backdrop.Refresh();
        card.Size = settings.LockCardSize;
        card.SetInk(backdrop.Light);
        card.SetSong(island.Playing, settings.LockBlackWhite);
    }
}
