using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Markup;
using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI;
using NotchWave.Desktop;
using NotchWave.Media;
using NotchWave.Native;
using NotchWave.Settings;
using NotchWave.Weather;
using static NotchWave.Native.Win32;

namespace NotchWave.Main;

/// <summary>
/// NotchWave's control centre: black, with flat dark cards, lime accents and a
/// floating dock at the bottom for the pages. Changes save at once.
/// </summary>
public sealed partial class MainWindow : Window
{
    // ----- palette (from the design mockup) -----
    private static readonly Color AccentColor = Color.FromArgb(255, 200, 255, 62); // electric lime
    private static readonly SolidColorBrush Accent = new(AccentColor);
    private static readonly SolidColorBrush AccentInk = new(Color.FromArgb(255, 10, 10, 10));
    private static readonly SolidColorBrush Ink = new(Color.FromArgb(255, 243, 243, 248));
    private static readonly SolidColorBrush Dim = new(Color.FromArgb(255, 183, 183, 201));
    private static readonly SolidColorBrush Faint = new(Color.FromArgb(255, 157, 157, 179));
    private static readonly SolidColorBrush Card = new(Color.FromArgb(18, 255, 255, 255));
    private static readonly SolidColorBrush CardOn = new(Color.FromArgb(31, 255, 255, 255));
    private static readonly SolidColorBrush Edge = new(Color.FromArgb(31, 255, 255, 255));
    private static readonly SolidColorBrush EdgeOn = new(Color.FromArgb(46, 255, 255, 255));
    private static readonly SolidColorBrush Divider = new(Color.FromArgb(18, 255, 255, 255));
    private static readonly SolidColorBrush Hover = new(Color.FromArgb(18, 255, 255, 255));
    private static readonly SolidColorBrush Clear = new(Colors.Transparent);
    private static readonly SolidColorBrush White = new(Color.FromArgb(255, 244, 244, 250));
    private static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly AppSettings settings;
    private readonly IslandWindow island;
    private readonly Action toggleNotch;
    private readonly Action lockNow;
    private readonly DispatcherQueueTimer progressTimer;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private Grid layoutRoot = null!;
    private Border dock = null!;
    private GradientStop? dockFade;
    private readonly Action quit;

    private TextBlock pageTitle = new();
    private readonly List<(Button Item, PageInfo Page, TextBlock State)> nav = new();
    private int currentPage = -1;
    private Grid pageBody = null!;          // holds the page layers; two only while they cross-fade
    private FrameworkElement? pageLayer;      // the page on screen
    private ScrollViewer pageScroller = null!;
    private Storyboard? pageEntrance;

    private sealed record PageInfo(string Glyph, string Title, Func<UIElement> Build, Func<bool>? IsOn = null, bool Bottom = false);

    private PageInfo[] Pages => new PageInfo[]
    {
        new("", "Now Playing", NowPlayingPage),
        new("", "Notch", NotchPage, () => settings.NotchEnabled),
        new("", "Lock Screen", LockPage),
        new("", "Desktop", DesktopPage, () => settings.DesktopLyrics),
        new("", "Lyrics", LyricsPage),
        new("", "Sound", SoundPage),
        new("", "Weather", WeatherPage, () => settings.Weather),
        new("", "Displays", DisplaysPage, Bottom: true),
        new("", "General", GeneralPage, Bottom: true),
    };

    public MainWindow(AppSettings settings, IslandWindow island, Action toggleNotch, Action lockNow, Action quit)
    {
        this.lockNow = lockNow;
        this.quit = quit;
        this.settings = settings;
        this.island = island;
        this.toggleNotch = () =>
        {
            toggleNotch();
            RefreshNavStates();
        };
        Title = "NotchWave";
        ExtendsContentIntoTitleBar = true;

        // ----- navigation: a floating dock at the bottom of the window -----
        var tabs = dockTabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = DockGap };
        var pages = Pages;
        for (int i = 0; i < pages.Length; i++)
        {
            int index = i;
            if (pages[i].Bottom && !pages[i - 1].Bottom)
            {
                // A thin divider before the less-used tabs.
                tabs.Children.Add(new Border { Width = 1, Height = 22, Margin = new Thickness((DockDividerWidth - 1) / 2, 0, (DockDividerWidth - 1) / 2, 0), Background = new SolidColorBrush(Color.FromArgb(255, 48, 48, 48)), VerticalAlignment = VerticalAlignment.Center });
            }
            var (item, state) = NavItem(pages[i]);
            item.Click += (_, _) => Show(index);
            nav.Add((item, pages[i], state));
            tabs.Children.Add(item);
        }
        dockPill = new Border
        {
            Height = 40,
            CornerRadius = new CornerRadius(20),
            Background = Accent,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = dockPillMove,
            IsHitTestVisible = false,
        };
        var dockInner = new Grid();
        dockInner.Children.Add(dockPill);
        dockInner.Children.Add(tabs);
        dock = new Border
        {
            Child = dockInner,
            Background = new SolidColorBrush(Color.FromArgb(230, 18, 18, 18)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 55, 55, 55)),
            BorderThickness = new Thickness(1),
            // Use half the actual height: oversized radii distort this wide border.
            Height = 54,
            CornerRadius = new CornerRadius(27),
            Padding = new Thickness(6),
            Margin = new Thickness(0, 0, 0, 20),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        // The little wordmark at top-left, in the draggable strip.
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(18, 16, 0, 0), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
        string brandIcon = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "NotchWave.png");
        if (File.Exists(brandIcon))
            brand.Children.Add(new Image { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(brandIcon)), Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center });
        brand.Children.Add(new TextBlock { Text = "NotchWave", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Dim });

        // ----- content: one centred column -----
        var content = pageBody = new Grid { Padding = new Thickness(28, 26, 28, 110), HorizontalAlignment = HorizontalAlignment.Center };
        var scroller = pageScroller = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Disabled };
        // A fixed column width, set from the window: up to 880, centred. Nothing inside
        // (a long name, a lyric) can widen or shift the page.
        scroller.SizeChanged += (_, e) => content.Width = Math.Min(880, Math.Max(320, e.NewSize.Width));

        // ----- layout: the top strip drags the window; the dock floats over the content -----
        var dragBar = new Grid { Height = 56, VerticalAlignment = VerticalAlignment.Top, Background = Clear };
        var layout = layoutRoot = new Grid { RequestedTheme = ElementTheme.Dark };
        ThemeControls(layout.Resources);
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(scroller, 1);
        layout.Background = new SolidColorBrush(Color.FromArgb(255, 5, 5, 5)); // the one look: black
        layout.Children.Add(dragBar);
        layout.Children.Add(brand);
        layout.Children.Add(scroller);
        // Content fades out under the dock instead of colliding with it.
        dockFade = new GradientStop { Offset = 1, Color = Color.FromArgb(255, 5, 5, 5) };
        var fade = new Rectangle
        {
            Height = 120,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Fill = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops = { new GradientStop { Offset = 0, Color = Color.FromArgb(0, 5, 5, 5) }, new GradientStop { Offset = 0.55, Color = Color.FromArgb(0, 5, 5, 5) }, dockFade },
            },
        };
        Grid.SetRowSpan(fade, 2);
        layout.Children.Add(fade);
        Grid.SetRowSpan(dock, 2);
        layout.Children.Add(dock);
        Content = layout;
        SetTitleBar(dragBar);

        // Caption buttons that sit quietly on black.
        AppWindow.TitleBar.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Tall;
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonForegroundColor = Color.FromArgb(255, 200, 200, 200);
        AppWindow.TitleBar.ButtonHoverBackgroundColor = Color.FromArgb(255, 28, 28, 28);

        // ----- size, place, icon -----
        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        double scale = GetDpiForWindow(hwnd) / 96.0;
        var size = new SizeInt32((int)(1100 * scale), (int)(720 * scale));
        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - size.Width) / 2, area.Y + (area.Height - size.Height) / 2, size.Width, size.Height));
        string ico = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "NotchWave.ico");
        if (File.Exists(ico)) AppWindow.SetIcon(ico);

        // ----- timers and live updates -----
        var queue = DispatcherQueue.GetForCurrentThread();
        progressTimer = queue.CreateTimer();
        progressTimer.Interval = TimeSpan.FromMilliseconds(500);
        progressTimer.Tick += (_, _) => UpdateProgress();

        island.MediaUpdated += OnMedia;
        settings.Changed += RefreshNavStates;
        Closed += (_, _) =>
        {
            pageEntrance?.Stop();
            dockPillSlide?.Stop();
            dockLabelFade?.Stop();
            dockInkTimer?.Stop();
            island.MediaUpdated -= OnMedia;
            settings.Changed -= RefreshNavStates;
            progressTimer.Stop();
            soundTimer?.Stop();
            StopPreview();
        };

        Show(0);
    }

    /// <summary>Opens a page by its title ("Sound", say).</summary>
    public void ShowPage(string title)
    {
        int i = Array.FindIndex(Pages, p => p.Title == title);
        if (i >= 0) Show(i);
    }

    /// <summary>Switches, sliders and buttons take the lime accent.</summary>
    private static void ThemeControls(ResourceDictionary r)
    {
        var accentHover = new SolidColorBrush(Color.FromArgb(255, 163, 175, 255));
        var accentPressed = new SolidColorBrush(Color.FromArgb(255, 125, 140, 240));
        foreach (var key in new[] { "ToggleSwitchFillOn", "SliderTrackValueFill", "SliderThumbBackground", "AccentButtonBackground", "TextControlBorderBrushFocused" })
        {
            r[key] = Accent;
        }
        foreach (var key in new[] { "ToggleSwitchFillOnPointerOver", "SliderTrackValueFillPointerOver", "SliderThumbBackgroundPointerOver", "AccentButtonBackgroundPointerOver" })
        {
            r[key] = accentHover;
        }
        foreach (var key in new[] { "ToggleSwitchFillOnPressed", "SliderTrackValueFillPressed", "SliderThumbBackgroundPressed", "AccentButtonBackgroundPressed" })
        {
            r[key] = accentPressed;
        }
        foreach (var key in new[] { "ToggleSwitchKnobFillOn", "ToggleSwitchKnobFillOnPointerOver", "ToggleSwitchKnobFillOnPressed", "AccentButtonForeground", "AccentButtonForegroundPointerOver", "AccentButtonForegroundPressed" })
        {
            r[key] = AccentInk;
        }
        r["ToggleSwitchStrokeOn"] = Accent;
        r["TextControlBackground"] = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
        r["TextControlBackgroundPointerOver"] = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255));
        r["TextControlBackgroundFocused"] = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0));
        r["TextControlBorderBrush"] = Edge;
    }

    // =====================================================================
    //  Navigation
    // =====================================================================

    private void Show(int index)
    {
        if (index == currentPage) return;
        int previousPage = currentPage;
        bool animate = previousPage >= 0 && MotionEnabled;

        pageEntrance?.Stop();
        pageEntrance = null;
        // A layer left over from an interrupted cross-fade goes now.
        for (int i = pageBody.Children.Count - 1; i >= 0; i--)
        {
            if (pageBody.Children[i] != pageLayer) pageBody.Children.RemoveAt(i);
        }

        currentPage = index;
        playerCover = null;
        StopPreview();
        progressTimer.Stop();
        soundTimer?.Stop();
        var p = Pages[index];
        RefreshNavStates(animate);

        // The new page is its own layer: title + content.
        pageTitle = new TextBlock { Text = p.Title, FontSize = 30, FontWeight = FontWeights.Bold, CharacterSpacing = -20, Margin = new Thickness(0, 0, 0, 20) };
        var layer = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        layer.Children.Add(pageTitle);
        var body = p.Build(); // may hide the title (Now Playing)
        layer.Children.Add(body);
        var old = pageLayer;
        pageLayer = layer;

        if (!animate || old == null)
        {
            pageBody.Children.Clear();
            pageBody.Children.Add(layer);
            pageScroller.ChangeView(null, 0, null, true);
            if (index == 0) OnMedia();
            return;
        }

        // Cross-fade: the old page sinks and fades while the new one rises in above it.
        // Something is always on screen, so the window never blinks empty.
        var oldMove = new TranslateTransform();
        old.RenderTransform = oldMove;
        old.IsHitTestVisible = false;
        var newMove = new TranslateTransform { Y = 16 };
        layer.RenderTransform = newMove;
        layer.Opacity = 0;
        pageBody.Children.Add(layer);
        pageScroller.ChangeView(null, 0, null, true);
        if (index == 0) OnMedia();

        var ease = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5 };
        pageEntrance = new Storyboard();
        void Tween(DependencyObject target, string property, double from, double to, int ms, int delay = 0)
        {
            var a = new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromMilliseconds(ms), BeginTime = TimeSpan.FromMilliseconds(delay), EasingFunction = ease };
            Storyboard.SetTarget(a, target);
            Storyboard.SetTargetProperty(a, property);
            pageEntrance.Children.Add(a);
        }
        Tween(old, "Opacity", 1, 0, 160);
        Tween(oldMove, "Y", 0, -10, 200);
        Tween(layer, "Opacity", 0, 1, 260, 70);
        Tween(newMove, "Y", 16, 0, 380, 70);
        var finishing = pageEntrance;
        pageEntrance.Completed += (_, _) =>
        {
            if (pageEntrance == finishing) pageBody.Children.Remove(old);
        };
        pageEntrance.Begin();
    }

    private bool MotionEnabled => !Motion.Calm && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;

    // ----- the dock -----
    // Every button is a fixed 44 px cell; the open one is wider by a fixed amount
    // (room for the longest name), so the dock's own width never changes and it
    // never re-centres. A single lime pill slides behind the buttons, the buttons
    // glide to their new places, and the name fades in once the pill arrives.
    private const double DockCell = 44, DockGap = 4, DockDividerWidth = 9;
    private static readonly TimeSpan DockGlide = TimeSpan.FromMilliseconds(300);
    private static readonly SolidColorBrush DockIdle = new(Color.FromArgb(255, 150, 150, 150));
    private static readonly SolidColorBrush DockHover = new(Color.FromArgb(255, 36, 36, 36));
    private static readonly SolidColorBrush DockBright = new(Colors.White);
    private double dockRoom;
    private StackPanel dockTabs = null!;
    private readonly TranslateTransform dockPillMove = new();
    private Border dockPill = null!;
    private Storyboard? dockPillSlide, dockLabelFade;
    private DispatcherQueueTimer? dockInkTimer;

    /// <summary>A dock button: its icon, plus its name when it's the open tab.</summary>
    private (Button Item, TextBlock State) NavItem(PageInfo page)
    {
        FrameworkElement icon;
        Action<Brush> paint;
        if (page.Title == "Notch")
        {
            // Our own mark: a little notch, so it doesn't share a monitor icon with Displays.
            var shape = new Border { Width = 17, Height = 7, CornerRadius = new CornerRadius(0, 0, 4, 4), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -4, 0, 0) };
            icon = shape;
            paint = b => shape.Background = b;
        }
        else
        {
            var glyph = new FontIcon { Glyph = page.Glyph, FontFamily = Icons, FontSize = 16 };
            icon = glyph;
            paint = b => glyph.Foreground = b;
        }
        paint(DockIdle);
        var label = new TextBlock { Text = page.Title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = AccentInk, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Opacity = 0, Visibility = Visibility.Collapsed };
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var iconSlot = new Grid { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
        iconSlot.Children.Add(icon);
        row.Children.Add(iconSlot);
        row.Children.Add(label);
        var item = new Button { Content = row, BorderThickness = new Thickness(0), Width = DockCell, Height = 40, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0), CornerRadius = new CornerRadius(20), Background = Clear, Tag = paint };
        item.Template = (ControlTemplate)XamlReader.Load("<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'><Border Background='{TemplateBinding Background}' CornerRadius='{TemplateBinding CornerRadius}' Padding='{TemplateBinding Padding}'><ContentPresenter Content='{TemplateBinding Content}' HorizontalAlignment='Center' VerticalAlignment='Center'/></Border></ControlTemplate>");
        item.UseSystemFocusVisuals = true;
        AutomationProperties.SetName(item, page.Title);
        ToolTipService.SetToolTip(item, page.Title);
        item.PointerEntered += (_, _) => { if (!IsOpenTab(item)) { item.Background = DockHover; paint(DockBright); } };
        item.PointerExited += (_, _) => { if (!IsOpenTab(item)) { item.Background = Clear; paint(DockIdle); } };
        item.Loaded += (_, _) => GlideOnLayout(item);

        // The open tab's extra room: enough for the longest name.
        var measure = new TextBlock { Text = page.Title, FontSize = 13, FontWeight = FontWeights.SemiBold };
        measure.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        dockRoom = Math.Max(dockRoom, measure.DesiredSize.Width + 8 + 12);
        return (item, label);
    }

    private bool IsOpenTab(Button item) => currentPage >= 0 && currentPage < nav.Count && nav[currentPage].Item == item;

    /// <summary>When the layout moves a button, it glides there instead of jumping.</summary>
    private void GlideOnLayout(UIElement element)
    {
        if (!MotionEnabled) return;
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(element);
        var c = visual.Compositor;
        var glide = c.CreateVector3KeyFrameAnimation();
        glide.Target = "Offset";
        glide.InsertExpressionKeyFrame(1f, "this.FinalValue", c.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.2f, 0.9f), new System.Numerics.Vector2(0.25f, 1f)));
        glide.Duration = DockGlide;
        var set = c.CreateImplicitAnimationCollection();
        set["Offset"] = glide;
        visual.ImplicitAnimations = set;
    }

    /// <summary>Moves the lime pill to the open tab and gives that tab its name.</summary>
    private void RefreshNavStates() => RefreshNavStates(false);

    private void RefreshNavStates(bool animate)
    {
        if (dockPill == null) return;
        animate &= MotionEnabled;
        dockPill.Width = DockCell + dockRoom;
        dockInkTimer?.Stop();

        for (int i = 0; i < nav.Count; i++)
        {
            var (item, _, label) = nav[i];
            bool on = i == currentPage;
            item.Width = on ? DockCell + dockRoom : DockCell;
            item.Background = Clear;
            if (!on)
            {
                label.Visibility = Visibility.Collapsed;
                label.Opacity = 0;
                ((Action<Brush>)item.Tag)(DockIdle);
            }
        }
        if (currentPage < 0 || currentPage >= nav.Count) return;
        var (openItem, _, openLabel) = nav[currentPage];
        var paintOpen = (Action<Brush>)openItem.Tag;
        openLabel.Visibility = Visibility.Visible;

        // Where the open tab will sit: the widths of everything before it.
        double x = 0;
        foreach (var child in dockTabs.Children)
        {
            if (child == openItem) break;
            x += (child is Button ? DockCell : DockDividerWidth) + DockGap;
        }

        dockPillSlide?.Stop();
        dockLabelFade?.Stop();
        if (!animate)
        {
            dockPillMove.X = x;
            openLabel.Opacity = 1;
            paintOpen(AccentInk);
            return;
        }

        // The pill slides over…
        dockPillSlide = new Storyboard();
        var slide = new DoubleAnimation { To = x, Duration = DockGlide, EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6 } };
        Storyboard.SetTarget(slide, dockPillMove);
        Storyboard.SetTargetProperty(slide, "X");
        dockPillSlide.Children.Add(slide);
        dockPillSlide.Begin();

        // …the icon turns dark as the pill reaches it, and the name fades in after.
        paintOpen(DockBright);
        dockInkTimer = DispatcherQueue.CreateTimer();
        dockInkTimer.Interval = TimeSpan.FromMilliseconds(150);
        dockInkTimer.IsRepeating = false;
        dockInkTimer.Tick += (_, _) => paintOpen(AccentInk);
        dockInkTimer.Start();

        dockLabelFade = new Storyboard();
        var fadeIn = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(200), BeginTime = TimeSpan.FromMilliseconds(140) };
        Storyboard.SetTarget(fadeIn, openLabel);
        Storyboard.SetTargetProperty(fadeIn, "Opacity");
        dockLabelFade.Children.Add(fadeIn);
        dockLabelFade.Begin();
    }

    // =====================================================================
    //  Now Playing
    // =====================================================================

    private Border? playerCover;
    private TextBlock? playerTitle, playerArtist, playerElapsed, playerTotal;
    private TextBlock? playerSource;
    private ImageBrush? playerWash;
    private string playerWashKey = "-";
    private FontIcon? playerPlay;
    private ScaleTransform? playerFill;
    private Grid? playerProgressRow;
    private readonly List<ScaleTransform> waveBars = new();
    private readonly List<(Audio.AppSound? App, ScaleTransform Bar, TextBlock Percent)> mixRows = new();
    private int playerTicks;

    private UIElement NowPlayingPage()
    {
        var root = new StackPanel { Spacing = 18 };
        pageTitle.Visibility = Visibility.Collapsed; // the player is the headline here

        // =============== the stage: the song, big ===============
        // Behind it: the cover, blurred, so every song tints the card its own colour.
        // A brush, not an Image: a brush can't make the card taller.
        playerWash = new ImageBrush { Stretch = Stretch.UniformToFill, Opacity = 0.8 };
        var shade = new Rectangle
        {
            IsHitTestVisible = false,
            Fill = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0.4),
                GradientStops =
                {
                    new GradientStop { Offset = 0, Color = Color.FromArgb(110, 0, 0, 0) },
                    new GradientStop { Offset = 0.55, Color = Color.FromArgb(175, 0, 0, 0) },
                    new GradientStop { Offset = 1, Color = Color.FromArgb(215, 0, 0, 0) },
                },
            },
        };

        playerCover = new Border
        {
            Width = 208,
            Height = 208,
            CornerRadius = new CornerRadius(26),
            Background = Card,
            BorderBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Top,
        };

        // Small "Now playing · Spotify" line with the live bars.
        var wave = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Height = 14 };
        waveBars.Clear();
        for (int i = 0; i < 4; i++)
        {
            var t = new ScaleTransform { ScaleY = 0.35 };
            waveBars.Add(t);
            wave.Children.Add(new Border { Width = 3, Height = 14, CornerRadius = new CornerRadius(1.5), Background = Accent, RenderTransform = t, RenderTransformOrigin = new Point(0.5, 1) });
        }
        playerSource = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Accent, CharacterSpacing = 60, VerticalAlignment = VerticalAlignment.Center };
        var kicker = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        kicker.Children.Add(wave);
        kicker.Children.Add(playerSource);

        playerTitle = new TextBlock { FontSize = 34, FontWeight = FontWeights.Bold, CharacterSpacing = -25, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 12, 0, 0), Foreground = new SolidColorBrush(Colors.White) };
        playerArtist = new TextBlock { FontSize = 16, Foreground = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };

        // Progress, with the times at both ends.
        playerFill = new ScaleTransform { ScaleX = 0 };
        var bar = new Grid { Height = 4, VerticalAlignment = VerticalAlignment.Center };
        bar.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), CornerRadius = new CornerRadius(2) });
        bar.Children.Add(new Border { Background = new SolidColorBrush(Colors.White), CornerRadius = new CornerRadius(2), RenderTransform = playerFill });
        playerElapsed = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)), VerticalAlignment = VerticalAlignment.Center, MinWidth = 34 };
        playerTotal = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)), VerticalAlignment = VerticalAlignment.Center, MinWidth = 34, TextAlignment = TextAlignment.Right };
        var progress = new Grid { ColumnSpacing = 12 };
        progress.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        progress.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        progress.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(bar, 1);
        Grid.SetColumn(playerTotal, 2);
        progress.Children.Add(playerElapsed);
        progress.Children.Add(bar);
        progress.Children.Add(playerTotal);

        // Controls: previous, a big lime play, next.
        playerPlay = new FontIcon { Glyph = "", FontFamily = Icons, FontSize = 20, Foreground = AccentInk };
        var glassButton = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255));
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new Thickness(0, 14, 0, 0) };
        controls.Children.Add(RoundButton(new FontIcon { Glyph = "", FontFamily = Icons, FontSize = 15, Foreground = new SolidColorBrush(Colors.White) }, () => _ = island.Previous(), 44, glassButton));
        controls.Children.Add(RoundButton(playerPlay, () => _ = island.PlayPause(), 56, Accent));
        controls.Children.Add(RoundButton(new FontIcon { Glyph = "", FontFamily = Icons, FontSize = 15, Foreground = new SolidColorBrush(Colors.White) }, () => _ = island.Next(), 44, glassButton));

        playerProgressRow = new Grid();
        var bottom = new StackPanel();
        bottom.Children.Add(progress);
        bottom.Children.Add(controls);
        playerProgressRow.Children.Add(bottom);

        var info = new Grid { Margin = new Thickness(30, 0, 0, 0) };
        info.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        info.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        info.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var names = new StackPanel();
        names.Children.Add(kicker);
        names.Children.Add(playerTitle);
        names.Children.Add(playerArtist);
        Grid.SetRow(playerProgressRow, 2);
        playerProgressRow.Margin = new Thickness(0, 18, 0, 0);
        info.Children.Add(names);
        info.Children.Add(playerProgressRow);

        var player = new Grid { Padding = new Thickness(26) };
        player.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        player.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(info, 1);
        player.Children.Add(playerCover);
        player.Children.Add(info);

        var stage = new Grid { MinHeight = 260, Background = playerWash };
        stage.Children.Add(shade);
        stage.Children.Add(player);
        root.Children.Add(new Border
        {
            Child = stage,
            Background = new SolidColorBrush(Color.FromArgb(255, 10, 10, 10)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 34, 34, 34)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(34),
        });

        // =============== quick switches ===============
        var quick = new Grid { ColumnSpacing = 12 };
        for (int c = 0; c < 4; c++) quick.ColumnDefinitions.Add(new ColumnDefinition());
        var switches = new (string Glyph, string Name, Func<string> Status, Func<bool> IsOn, Action Tap)[]
        {
            ("", "Notch", () => settings.NotchEnabled ? "On" : "Off", () => settings.NotchEnabled, () => toggleNotch()),
            ("", "Desktop lyrics", () => settings.DesktopLyrics ? settings.DesktopStyle.ToString() : "Off", () => settings.DesktopLyrics,
                () => { settings.DesktopLyrics = !settings.DesktopLyrics; settings.Save(); }),
            ("", "Keep awake", () => settings.KeepScreenOn ? "Screen stays on" : "Off", () => settings.KeepScreenOn,
                () => { settings.KeepScreenOn = !settings.KeepScreenOn; settings.Save(); }),
            ("", "Lock now", () => settings.LockHotkey ? "Ctrl+Alt+L" : "Lyrics lock screen", () => false, () => lockNow()),
        };
        for (int i = 0; i < switches.Length; i++)
        {
            var s = switches[i];
            var card = QuickSwitch(s.Glyph, s.Name, s.Status, s.IsOn, s.Tap);
            Grid.SetColumn(card, i);
            quick.Children.Add(card);
        }
        root.Children.Add(quick);

        // =============== the notch pet ===============
        root.Children.Add(PetShowcase(customise: false));

        // =============== weather and sound ===============
        var lower = new Grid { ColumnSpacing = 12 };
        lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });

        var w = island.Weather;
        var weatherBody = new Grid();
        weatherBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        weatherBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        weatherBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var weatherHead = new Grid();
        weatherHead.Children.Add(new TextBlock { Text = w?.Place ?? "Weather", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = AccentInk });
        weatherHead.Children.Add(new FontIcon { Glyph = "", FontFamily = Icons, FontSize = 16, Foreground = AccentInk, HorizontalAlignment = HorizontalAlignment.Right });
        var temp = new TextBlock { Text = w?.Short ?? "–", FontSize = 56, FontWeight = FontWeights.Bold, CharacterSpacing = -40, Foreground = AccentInk, VerticalAlignment = VerticalAlignment.Center };
        var cond = new TextBlock { Text = w == null ? (settings.HasCity ? "Loading…" : "Set a city") : w.Condition, FontSize = 13, Foreground = AccentInk, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetRow(temp, 1);
        Grid.SetRow(cond, 2);
        weatherBody.Children.Add(weatherHead);
        weatherBody.Children.Add(temp);
        weatherBody.Children.Add(cond);
        var weatherTile = new Border { Child = weatherBody, Background = Accent, CornerRadius = new CornerRadius(28), Padding = new Thickness(22, 20, 22, 20), MinHeight = 176 };
        Pressable(weatherTile, () => ShowPage("Weather"));
        lower.Children.Add(weatherTile);

        var outputs = Audio.AudioControl.Outputs();
        var mix = new StackPanel { Spacing = 14 };
        mixRows.Clear();
        var soundHead = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        soundHead.Children.Add(new TextBlock { Text = "Sound", FontSize = 13, FontWeight = FontWeights.SemiBold });
        soundHead.Children.Add(new TextBlock { Text = outputs.FirstOrDefault(o => o.IsDefault)?.Name ?? "", FontSize = 12, Foreground = Faint, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260, HorizontalAlignment = HorizontalAlignment.Right });
        mix.Children.Add(soundHead);
        mix.Children.Add(MixRow("Master", null, Audio.AudioControl.MasterVolume));
        foreach (var app in Audio.AudioControl.Apps().Where(a => a.ProcessId != 0).Take(2)) mix.Children.Add(MixRow(app.Name, app, app.Volume));
        var soundTile = new Border
        {
            Child = mix,
            Background = new SolidColorBrush(Color.FromArgb(255, 14, 14, 14)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 30, 30)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(28),
            Padding = new Thickness(22, 20, 22, 20),
        };
        Pressable(soundTile, () => ShowPage("Sound"));
        Grid.SetColumn(soundTile, 1);
        lower.Children.Add(soundTile);
        root.Children.Add(lower);

        progressTimer.Interval = TimeSpan.FromMilliseconds(120);
        progressTimer.Start(); // wave, progress, lyric and mixer
        return root;
    }

    /// <summary>
    /// The notch pet, alive: the same little friend as in the notch, big, hanging from a little
    /// screen, hopping to whatever is playing; with what it does and its switch.
    /// </summary>
    private FrameworkElement PetShowcase(bool customise)
    {
        var pet = new global::NotchWave.Views.NotchPet();
        pet.Dress(settings.PetColor, settings.PetAccessory);
        void Music() => pet.SetMusic(island.Playing);
        Music();
        island.MediaUpdated += Music;

        var screenFill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        screenFill.GradientStops.Add(new GradientStop { Offset = 0, Color = Color.FromArgb(255, 30, 36, 58) });
        screenFill.GradientStops.Add(new GradientStop { Offset = 1, Color = Color.FromArgb(255, 12, 13, 20) });
        var notch = new Border
        {
            Width = 210,
            Height = 92,
            CornerRadius = new CornerRadius(0, 0, 46, 46),
            Background = new SolidColorBrush(Color.FromArgb(255, 6, 6, 8)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Child = new Viewbox { Height = 74, Margin = new Thickness(0, 4, 0, 10), Child = pet },
        };
        var stage = new Border { Width = 290, Height = 140, CornerRadius = new CornerRadius(22), Background = screenFill, Child = notch, VerticalAlignment = VerticalAlignment.Center };
        stage.Tapped += (_, _) => pet.Celebrate(); // a little cheer, to see it
        ToolTipService.SetToolTip(stage, "Click to cheer it on");

        var tag = new Border
        {
            Background = Accent,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 2, 8, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = "NEW", FontSize = 11, FontWeight = FontWeights.Bold, CharacterSpacing = 80, Foreground = AccentInk },
        };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 6, Margin = new Thickness(24, 0, 16, 0) };
        text.Children.Add(tag);
        var petTitle = new TextBlock { Text = settings.PetName.Length > 0 ? settings.PetName : "Your notch pet", FontSize = 22, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        text.Children.Add(petTitle);
        text.Children.Add(new TextBlock
        {
            Text = "Lives in the notch. It hops to the beat and sings along, follows your mouse, nods along when you type, celebrates when a timer ends, wakes up for alarms, and naps when it's quiet. Open the notch's Pet tab to pat it, feed it or dance together.",
            FontSize = 13,
            Foreground = Faint,
            TextWrapping = TextWrapping.Wrap,
        });

        var toggle = Switch(settings.NotchPet, on => { settings.NotchPet = on; settings.Save(); stage.Opacity = on ? 1 : 0.45; });
        toggle.VerticalAlignment = VerticalAlignment.Center;
        stage.Opacity = settings.NotchPet ? 1 : 0.45;

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(text, 1);
        Grid.SetColumn(toggle, 2);
        row.Children.Add(stage);
        row.Children.Add(text);
        row.Children.Add(toggle);
        UIElement body = row;
        if (customise) body = WithCustomiser(row, pet, petTitle);
        else
        {
            var dressUp = new HyperlinkButton { Content = "Customise ›", Padding = new Thickness(0), Margin = new Thickness(0, 2, 0, 0) };
            dressUp.Click += (_, _) => ShowPage("Notch");
            text.Children.Add(dressUp);
        }
        var card = new Border
        {
            Child = body,
            Background = new SolidColorBrush(Color.FromArgb(255, 14, 14, 14)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 30, 30)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(28),
            Padding = new Thickness(14),
        };
        card.Unloaded += (_, _) => island.MediaUpdated -= Music; // the page is rebuilt each visit
        return card;
    }

    /// <summary>Under the pet: its name, its colour and what it wears, shown on it at once.</summary>
    private UIElement WithCustomiser(UIElement top, global::NotchWave.Views.NotchPet pet, TextBlock petTitle)
    {
        var panel = new StackPanel { Spacing = 14 };
        panel.Children.Add(top);
        var inner = new StackPanel { Spacing = 14, Padding = new Thickness(10, 6, 10, 8) };

        // ----- name -----
        var name = new TextBox { PlaceholderText = "Give it a name", Text = settings.PetName, MaxLength = 16, Width = 240, CornerRadius = new CornerRadius(10), HorizontalAlignment = HorizontalAlignment.Left };
        name.TextChanged += (_, _) =>
        {
            settings.PetName = name.Text.Trim();
            settings.SaveQuietly(); // nothing on screen but this title needs redoing
            petTitle.Text = settings.PetName.Length > 0 ? settings.PetName : "Your notch pet";
        };
        name.LostFocus += (_, _) => settings.Save(); // the notch picks the name up for its notes
        inner.Children.Add(CustomRow("Name", name));

        // ----- colour -----
        var colours = new (string Key, string Label)[]
        {
            ("album", "The album's colour"), ("C8FF3E", "Lime"), ("FF5F8F", "Pink"), ("FF9F43", "Orange"), ("FFD166", "Sun"),
            ("5EEAD4", "Mint"), ("7FB2FF", "Sky"), ("A78BFA", "Lilac"), ("F4F4F5", "Snow"),
        };
        var swatchRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var swatches = new List<(string Key, Border Ring)>();
        void PaintSwatches() { foreach (var (k, ring) in swatches) ring.BorderBrush = new SolidColorBrush(k == settings.PetColor ? Colors.White : Colors.Transparent); }
        foreach (var (key, label) in colours)
        {
            Brush fill;
            if (key == "album")
            {
                var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
                g.GradientStops.Add(new GradientStop { Offset = 0, Color = Color.FromArgb(255, 255, 154, 98) });
                g.GradientStops.Add(new GradientStop { Offset = 0.5, Color = Color.FromArgb(255, 224, 60, 124) });
                g.GradientStops.Add(new GradientStop { Offset = 1, Color = Color.FromArgb(255, 74, 42, 154) });
                fill = g;
            }
            else
            {
                uint v = Convert.ToUInt32(key, 16);
                fill = new SolidColorBrush(Color.FromArgb(255, (byte)(v >> 16), (byte)(v >> 8), (byte)v));
            }
            var dot = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = fill };
            if (key == "album") dot.Child = new FontIcon { Glyph = "\uE8D6", FontFamily = Icons, FontSize = 11, Foreground = new SolidColorBrush(Colors.White) };
            var ring = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), BorderThickness = new Thickness(2), Child = dot, Background = new SolidColorBrush(Colors.Transparent) };
            ToolTipService.SetToolTip(ring, label);
            ring.Tapped += (_, _) =>
            {
                settings.PetColor = key;
                settings.Save();
                pet.Dress(settings.PetColor, settings.PetAccessory);
                PaintSwatches();
            };
            swatches.Add((key, ring));
            swatchRow.Children.Add(ring);
        }
        PaintSwatches();
        inner.Children.Add(CustomRow("Colour", swatchRow));

        // ----- something to wear -----
        var outfits = new (global::NotchWave.Views.PetAccessory Kind, string Label)[]
        {
            (global::NotchWave.Views.PetAccessory.None, "Nothing"), (global::NotchWave.Views.PetAccessory.Headphones, "Headphones"),
            (global::NotchWave.Views.PetAccessory.Sunglasses, "Sunglasses"), (global::NotchWave.Views.PetAccessory.PartyHat, "Party hat"),
            (global::NotchWave.Views.PetAccessory.Crown, "Crown"), (global::NotchWave.Views.PetAccessory.Bow, "Bow"),
        };
        var outfitRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var chips = new List<(global::NotchWave.Views.PetAccessory Kind, Border Chip, TextBlock Label)>();
        void PaintChips()
        {
            foreach (var (k, chip, label) in chips)
            {
                bool on = k == settings.PetAccessory;
                chip.Background = on ? Accent : new SolidColorBrush(Color.FromArgb(255, 28, 28, 28));
                label.Foreground = on ? AccentInk : new SolidColorBrush(Colors.White);
            }
        }
        foreach (var (kind, label) in outfits)
        {
            var text = new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var chip = new Border { Height = 34, Padding = new Thickness(14, 0, 14, 0), CornerRadius = new CornerRadius(17), Child = text };
            chip.Tapped += (_, _) =>
            {
                settings.PetAccessory = kind;
                settings.Save();
                pet.Dress(settings.PetColor, settings.PetAccessory);
                PaintChips();
            };
            chips.Add((kind, chip, text));
            outfitRow.Children.Add(chip);
        }
        PaintChips();
        inner.Children.Add(CustomRow("Wears", new ScrollViewer { Content = outfitRow, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled }));

        // ----- breaks -----
        var breaks = Switch(settings.PetBreaks, on => { settings.PetBreaks = on; settings.Save(); });
        var breakRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        breakRow.Children.Add(breaks);
        breakRow.Children.Add(new TextBlock { Text = "After 50 minutes at the PC it stretches and asks you to take a break", FontSize = 12, Foreground = Faint, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 380 });
        inner.Children.Add(CustomRow("Breaks", breakRow));

        panel.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(255, 30, 30, 30)), Margin = new Thickness(10, 0, 10, 0) });
        panel.Children.Add(inner);
        return panel;
    }

    private static Grid CustomRow(string caption, UIElement control)
    {
        var g = new Grid { ColumnSpacing = 16 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(new TextBlock { Text = caption, FontSize = 13, Foreground = Faint, VerticalAlignment = VerticalAlignment.Center });
        if (control is FrameworkElement fe) { Grid.SetColumn(fe, 1); fe.VerticalAlignment = VerticalAlignment.Center; }
        g.Children.Add(control);
        return g;
    }

    /// <summary>A small square switch: icon, name, status. Lime when on.</summary>
    private Border QuickSwitch(string glyph, string name, Func<string> status, Func<bool> isOn, Action tap)
    {
        var icon = new FontIcon { Glyph = glyph, FontFamily = Icons, FontSize = 18 };
        var iconWell = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(19), Child = icon, HorizontalAlignment = HorizontalAlignment.Left };
        var title = new TextBlock { Text = name, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        var state = new TextBlock { FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        var stack = new StackPanel();
        stack.Children.Add(iconWell);
        stack.Children.Add(title);
        stack.Children.Add(state);
        var card = new Border
        {
            Child = stack,
            CornerRadius = new CornerRadius(24),
            Padding = new Thickness(16),
            BorderThickness = new Thickness(1),
        };
        void Paint()
        {
            bool on = isOn();
            card.Background = on ? new SolidColorBrush(Color.FromArgb(255, 22, 26, 12)) : new SolidColorBrush(Color.FromArgb(255, 14, 14, 14));
            card.BorderBrush = on ? new SolidColorBrush(Color.FromArgb(110, 200, 255, 62)) : new SolidColorBrush(Color.FromArgb(255, 30, 30, 30));
            iconWell.Background = on ? Accent : new SolidColorBrush(Color.FromArgb(255, 30, 30, 30));
            icon.Foreground = on ? AccentInk : Ink;
            state.Text = status();
            state.Foreground = on ? Accent : Faint;
        }
        Paint();
        Pressable(card, () => { tap(); Paint(); });
        return card;
    }

    /// <summary>Hover and press feedback for a tappable card.</summary>
    private static void Pressable(Border b, Action tap)
    {
        var scale = new ScaleTransform();
        b.RenderTransform = scale;
        b.RenderTransformOrigin = new Point(0.5, 0.5);
        b.PointerEntered += (_, _) => b.Opacity = 0.92;
        b.PointerExited += (_, _) => { b.Opacity = 1; scale.ScaleX = scale.ScaleY = 1; };
        b.PointerPressed += (_, _) => scale.ScaleX = scale.ScaleY = 0.98;
        b.PointerReleased += (_, _) => scale.ScaleX = scale.ScaleY = 1;
        b.Tapped += (_, _) => tap();
    }

    /// <summary>"Spotify", "Chrome"… from the media app's id.</summary>
    private static string SourceName(string appId)
    {
        string id = appId.ToLowerInvariant();
        foreach (var (key, name) in new[] { ("spotify", "Spotify"), ("chrome", "Chrome"), ("msedge", "Edge"), ("brave", "Brave"), ("firefox", "Firefox"), ("opera", "Opera"), ("zunemusic", "Media Player"), ("applemusic", "Apple Music"), ("itunes", "iTunes"), ("vlc", "VLC"), ("youtube", "YouTube"), ("amazon", "Amazon Music"), ("tidal", "Tidal"), ("deezer", "Deezer") })
        {
            if (id.Contains(key)) return name;
        }
        string tail = appId.Split('!', '\\', '/').Last();
        return System.IO.Path.GetFileNameWithoutExtension(tail);
    }

    private Grid MixRow(string name, Audio.AppSound? app, float volume)
    {
        var fill = new ScaleTransform { ScaleX = volume };
        var percent = new TextBlock { Text = $"{volume * 100:0}%", FontSize = 12, Foreground = Faint, Width = 38, TextAlignment = TextAlignment.Right };
        var track = new Grid { Height = 6, VerticalAlignment = VerticalAlignment.Center };
        track.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(255, 34, 34, 34)), CornerRadius = new CornerRadius(3) });
        track.Children.Add(new Border { Background = app == null ? Ink : Accent, CornerRadius = new CornerRadius(3), RenderTransform = fill });
        var g = new Grid { ColumnSpacing = 12 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new TextBlock { Text = name, FontSize = 13, Foreground = Dim, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(track, 1);
        Grid.SetColumn(percent, 2);
        g.Children.Add(track);
        g.Children.Add(percent);
        mixRows.Add((app, fill, percent));
        return g;
    }

    private async void OnMedia()
    {
        try { await OnMediaAsync(); }
        catch (Exception ex) { CrashLog.Write("Now Playing page: new song", ex); }
    }

    private async Task OnMediaAsync()
    {
        if (playerCover == null) return;
        var np = island.Playing;
        if (np == null)
        {
            playerTitle!.Text = "Nothing playing";
            playerArtist!.Text = "Play something in Spotify, YouTube or any music app";
            playerSource!.Text = "IDLE";
            playerCover.Background = Card;
            playerCover.Child = new FontIcon { Glyph = "\uE8D6", FontFamily = Icons, FontSize = 44, Foreground = Faint };
            playerProgressRow!.Visibility = Visibility.Collapsed;
            playerPlay!.Glyph = "\uE768";
            playerWash!.ImageSource = null;
            playerWashKey = "";
            return;
        }

        playerTitle!.Text = np.Title;
        playerArtist!.Text = np.Artist;
        playerSource!.Text = ((np.IsPlaying ? "NOW PLAYING" : "PAUSED") + " · " + SourceName(np.AppId)).ToUpperInvariant();
        var cover = island.Cover;
        playerCover.Child = cover == null ? new FontIcon { Glyph = "\uE8D6", FontFamily = Icons, FontSize = 44, Foreground = Faint } : null;
        playerCover.Background = cover != null ? new ImageBrush { ImageSource = cover, Stretch = Stretch.UniformToFill } : Card;
        playerProgressRow!.Visibility = Visibility.Visible;
        playerPlay!.Glyph = np.IsPlaying ? "\uE769" : "\uE768";
        UpdateProgress();

        // The blurred cover behind the card, once per song.
        if (np.ArtKey != playerWashKey)
        {
            playerWashKey = np.ArtKey;
            var wash = playerWash!;
            var image = await ImageBlur.FromBytesAsync(np.Art, 0.9);
            if (playerWash == wash && playerWashKey == np.ArtKey) wash.ImageSource = image;
        }
    }

    /// <summary>Every ~0.1 s on Now Playing: the wave, the progress, the lyric and the mixer.</summary>
    private void UpdateProgress()
    {
        var np = island.Playing;
        if (playerFill == null) return;
        playerTicks++;

        double t = clock.Elapsed.TotalSeconds;
        for (int i = 0; i < waveBars.Count; i++)
        {
            double target = np?.IsPlaying == true ? 0.35 + 0.65 * Math.Abs(Math.Sin(t * (5 + i * 1.3) + i)) : 0.3;
            waveBars[i].ScaleY += (target - waveBars[i].ScaleY) * 0.5;
        }

        if (np != null)
        {
            var pos = np.EstimatedPosition;
            playerFill.ScaleX = np.HasTimeline ? Math.Clamp(pos.TotalSeconds / np.Duration.TotalSeconds, 0, 1) : 0;
            playerElapsed!.Text = np.HasTimeline ? Time(pos) : "";
            playerTotal!.Text = np.HasTimeline ? Time(np.Duration) : "";

        }

        // The mixer tile, twice a second.
        if (playerTicks % 4 == 0)
        {
            foreach (var (app, fill, percent) in mixRows)
            {
                float v = app == null ? Audio.AudioControl.MasterVolume : app.Volume;
                fill.ScaleX = v;
                percent.Text = $"{v * 100:0}%";
            }
        }
    }

    private static string Time(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    private static Border RoundButton(FrameworkElement content, Action tap, double size, SolidColorBrush rest)
    {
        content.HorizontalAlignment = HorizontalAlignment.Center;
        content.VerticalAlignment = VerticalAlignment.Center;
        var b = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = rest, Child = content, VerticalAlignment = VerticalAlignment.Center };
        b.PointerEntered += (_, _) => b.Opacity = 0.85;
        b.PointerExited += (_, _) => b.Opacity = 1;
        b.PointerPressed += (_, _) => b.Opacity = 0.7;
        b.Tapped += (_, _) => tap();
        return b;
    }

    // =====================================================================
    //  Notch
    // =====================================================================

    private UIElement NotchPage()
    {
        var p = Column(700);
        void Save() => settings.Save();

        // ----- master switch -----
        p.Children.Add(Panel(IconRow("", "Notch", "Music, weather and more around the top of your screen",
            Switch(settings.NotchEnabled, on => { settings.NotchEnabled = on; Save(); }), big: true), 4, 16));

        // ----- style -----
        p.Children.Add(Caps("Style"));
        var style = new StackPanel();
        var scaleValue = new TextBlock { FontWeight = FontWeights.SemiBold, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center };
        var scale = new Slider { Minimum = 80, Maximum = 150, StepFrequency = 5, Value = settings.NotchScale * 100 }; // one control for size
        scaleValue.Text = $"{scale.Value:0}%";
        scale.ValueChanged += (_, e) =>
        {
            scaleValue.Text = $"{e.NewValue:0}%";
            settings.NotchScale = e.NewValue / 100;
            Save();
        };
        style.Children.Add(Divided(IconRow("", "Size", null, scaleValue)));
        var scaleBox = new StackPanel { Padding = new Thickness(18, 0, 18, 12) };
        scaleBox.Children.Add(scale);
        var ends = new Grid();
        ends.Children.Add(new TextBlock { Text = "Smaller", FontSize = 11, Foreground = Faint });
        ends.Children.Add(new TextBlock { Text = "Larger", FontSize = 11, Foreground = Faint, HorizontalAlignment = HorizontalAlignment.Right });
        scaleBox.Children.Add(ends);
        style.Children.Add(scaleBox);
        p.Children.Add(Panel(style, 0, 16));

        // ----- shape -----
        p.Children.Add(Caps("Shape"));
        p.Children.Add(ChoiceCards(new (string, UIElement)[]
        {
            ("Classic", MiniScreen(floating: false)),
            ("Floating", MiniScreen(floating: true)),
        }, settings.NotchFloating ? 1 : 0, i => { settings.NotchFloating = i == 1; Save(); },
        new[] { "Attached to the top edge, like a notch", "A pill just under the top, like on iPhone" }));

        // ----- the pet -----
        p.Children.Add(Caps("Notch pet"));
        p.Children.Add(PetShowcase(customise: true));

        // ----- timer, stopwatch and alarms -----
        p.Children.Add(Caps("Timer & alarms"));
        var clockTool = Tools.ClockTool.Shared;
        var presets = new StackPanel();
        var rowA = new StackPanel { Orientation = Orientation.Horizontal };
        var rowB = new StackPanel { Orientation = Orientation.Horizontal };
        presets.Children.Add(rowA);
        presets.Children.Add(rowB);
        Button Pill(string text, Action run)
        {
            var b = new Button { Content = text, CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 8) };
            b.Click += (_, _) => run();
            return b;
        }
        foreach (int minutes in new[] { 1, 5, 10, 25, 45, 60 })
        {
            (minutes <= 25 ? rowA : rowB).Children.Add(Pill(minutes < 60 ? $"{minutes} min" : "1 hour", () => clockTool.StartTimer(TimeSpan.FromMinutes(minutes))));
        }
        rowB.Children.Add(Pill("Stopwatch", clockTool.StartStopwatch));
        var running = new TextBlock { FontSize = 26, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var pause = Pill("Pause", clockTool.PauseResume);
        var stop = Pill("Stop", clockTool.Stop);
        var live = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        var liveButtons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        liveButtons.Children.Add(pause);
        liveButtons.Children.Add(stop);
        live.Children.Add(running);
        live.Children.Add(liveButtons);
        void ShowClock()
        {
            bool on = clockTool.Mode != Tools.ClockTool.Kind.None;
            live.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            running.Text = on ? (clockTool.Mode == Tools.ClockTool.Kind.Timer ? "Timer · " : "Stopwatch · ") + clockTool.Display : "";
            pause.Content = clockTool.Running ? "Pause" : "Resume";
        }
        clockTool.Changed += ShowClock;
        p.Unloaded += (_, _) => clockTool.Changed -= ShowClock;
        ShowClock();
        // Alarms: pick a time, add it; each rings once, with a chime and a note in the notch.
        var alarms = Tools.AlarmTool.Shared;
        var soon = DateTime.Now.AddHours(1);
        var alarmPicker = new TimePicker { ClockIdentifier = "12HourClock", Time = new TimeSpan(soon.Hour, soon.Minute / 5 * 5, 0), VerticalAlignment = VerticalAlignment.Center };
        var addAlarm = Pill("Add alarm", () => alarms.Add(alarmPicker.Time));
        addAlarm.Margin = new Thickness(10, 0, 0, 0);
        addAlarm.VerticalAlignment = VerticalAlignment.Center;
        var alarmRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        alarmRow.Children.Add(new FontIcon { Glyph = "\uEA8F", FontFamily = Icons, FontSize = 16, Foreground = Dim, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
        alarmRow.Children.Add(alarmPicker);
        alarmRow.Children.Add(addAlarm);
        var alarmChips = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        void ShowAlarms()
        {
            alarmChips.Children.Clear();
            var list = alarms.Alarms;
            if (list.Count == 0)
            {
                alarmChips.Children.Add(new TextBlock { Text = "No alarms set", FontSize = 12, Foreground = Faint, Margin = new Thickness(0, 0, 0, 8) });
                return;
            }
            foreach (var at in list)
            {
                var chip = Pill($"{Tools.AlarmTool.Format(at)}   \u2715", () => alarms.Remove(at));
                ToolTipService.SetToolTip(chip, $"Rings {Tools.AlarmTool.Until(at)} · click to remove");
                alarmChips.Children.Add(chip);
            }
        }
        alarms.Changed += ShowAlarms;
        p.Unloaded += (_, _) => alarms.Changed -= ShowAlarms;
        ShowAlarms();
        var timerBox = new StackPanel { Padding = new Thickness(18, 16, 18, 10) };
        timerBox.Children.Add(presets);
        timerBox.Children.Add(live);
        timerBox.Children.Add(alarmRow);
        timerBox.Children.Add(alarmChips);
        p.Children.Add(Panel(timerBox, 0, 16));
        p.Children.Add(Note("Also in the notch itself: open it and pick the Clock tab to start a timer or set an alarm. A running timer shows in place of the clock, dimmed while paused, and chimes \"Time's up\" when it ends. An alarm rings once, then goes away."));

        // ----- quick launcher -----
        p.Children.Add(Caps("Quick launcher"));
        var launchList = new StackPanel();
        var launchAdd = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(18, 12, 18, 14) };
        void ShowLaunch()
        {
            launchList.Children.Clear();
            foreach (string item in settings.Launcher.ToList())
            {
                var remove = new Button { Content = new FontIcon { Glyph = "\uE711", FontFamily = Icons, FontSize = 11 }, Padding = new Thickness(9), CornerRadius = new CornerRadius(8) };
                ToolTipService.SetToolTip(remove, "Remove");
                remove.Click += (_, _) => { settings.Launcher.Remove(item); Save(); ShowLaunch(); };
                launchList.Children.Add(Divided(IconRow("\uE71D", global::NotchWave.Views.LauncherView.NameOf(item), item, remove)));
            }
            if (settings.Launcher.Count == 0)
                launchList.Children.Add(new TextBlock { Text = "Nothing pinned yet.", Foreground = Faint, FontSize = 13, Margin = new Thickness(18, 14, 18, 2) });
            bool room = settings.Launcher.Count < global::NotchWave.Views.LauncherView.Max;
            foreach (var control in launchAdd.Children.OfType<Control>()) control.IsEnabled = room;
        }
        void Pin(string path)
        {
            if (settings.Launcher.Count >= global::NotchWave.Views.LauncherView.Max || settings.Launcher.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
            settings.Launcher.Add(path);
            Save();
            ShowLaunch();
        }
        var addApp = new Button { Content = "Add an app or file…", CornerRadius = new CornerRadius(10) };
        addApp.Click += async (_, _) =>
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync();
            if (file != null) Pin(file.Path);
        };
        var addFolder = new Button { Content = "Add a folder…", CornerRadius = new CornerRadius(10) };
        addFolder.Click += async (_, _) =>
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var folder = await picker.PickSingleFolderAsync();
            if (folder != null) Pin(folder.Path);
        };
        var site = new TextBox { PlaceholderText = "or a website, e.g. youtube.com", Width = 240, CornerRadius = new CornerRadius(10) };
        var addSite = new Button { Content = "Add", CornerRadius = new CornerRadius(10) };
        void AddSite()
        {
            string text = site.Text.Trim();
            if (text.Length == 0) return;
            if (!text.Contains("://", StringComparison.Ordinal) && !text.StartsWith("ms-", StringComparison.OrdinalIgnoreCase)) text = "https://" + text;
            Pin(text);
            site.Text = "";
        }
        addSite.Click += (_, _) => AddSite();
        site.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) AddSite(); };
        launchAdd.Children.Add(addApp);
        launchAdd.Children.Add(addFolder);
        launchAdd.Children.Add(site);
        launchAdd.Children.Add(addSite);
        var launchBox = new StackPanel();
        launchBox.Children.Add(launchList);
        launchBox.Children.Add(launchAdd);
        ShowLaunch();
        p.Children.Add(Panel(launchBox, 0, 16));
        p.Children.Add(Note("Up to 8, in the notch's Apps tab (the grid icon at the top of the open notch). A click opens it, the way a double-click in Explorer would."));

        // ----- calendar -----
        p.Children.Add(Caps("Calendar"));
        var calendar = ((App)Application.Current).Calendar;
        var link = new TextBox { PlaceholderText = "Paste your calendar's private iCal link", Text = settings.CalendarLink, CornerRadius = new CornerRadius(10) };
        var saveLink = new Button { Content = "Save", Margin = new Thickness(8, 0, 0, 0), CornerRadius = new CornerRadius(10), Padding = new Thickness(18, 6, 18, 6) };
        var calStatus = new TextBlock { Foreground = Faint, FontSize = 12, Margin = new Thickness(4, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        void ShowNext(Calendar.CalendarEvent? next, bool ok)
        {
            calStatus.Text = settings.CalendarLink.Length == 0 ? "No calendar linked."
                : !ok ? "Couldn't read that link. Check it's the private iCal address, and your internet."
                : next == null ? "✓ Linked · nothing in the next two days"
                : $"✓ Linked · next: {next.Title}, {(next.Start.Date == DateTime.Today ? "today" : next.Start.ToString("ddd"))} {next.Start:h:mm tt}";
        }
        ShowNext(calendar.Next, true);
        calendar.Updated += ShowNext;
        p.Unloaded += (_, _) => calendar.Updated -= ShowNext;
        saveLink.Click += async (_, _) =>
        {
            settings.CalendarLink = link.Text.Trim();
            settings.Save();
            calStatus.Text = settings.CalendarLink.Length == 0 ? "No calendar linked." : "Reading your calendar…";
            if (settings.CalendarLink.Length > 0) await calendar.Refresh();
        };
        var linkRow = new Grid { Padding = new Thickness(18, 14, 18, 4) };
        linkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        linkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(saveLink, 1);
        linkRow.Children.Add(link);
        linkRow.Children.Add(saveLink);
        var calBox = new StackPanel();
        calBox.Children.Add(linkRow);
        calBox.Children.Add(new Border { Padding = new Thickness(14, 0, 18, 8), Child = calStatus });
        calBox.Children.Add(IconRow("\uE787", "Remind me", "Before each event, in the notch",
            Segmented(new[] { "5 min", "10 min", "15 min" }, settings.CalendarRemind <= 5 ? 0 : settings.CalendarRemind <= 10 ? 1 : 2,
                k => { settings.CalendarRemind = k == 0 ? 5 : k == 1 ? 10 : 15; Save(); }, compact: true)));
        p.Children.Add(Panel(calBox, 0, 16));
        p.Children.Add(Note("Google Calendar: Settings → your calendar → Integrate calendar → Secret address in iCal format. Outlook: Settings → Calendar → Shared calendars → Publish a calendar → ICS. The link stays on this PC; it's checked every 15 minutes."));

        // ----- lyrics -----
        p.Children.Add(Caps("Lyrics"));
        p.Children.Add(Panel(IconRow("\uE8D2", "Lyrics in the notch", "The line being sung, beside the song",
            Switch(settings.Lyrics, on => { settings.Lyrics = on; Save(); })), 0, 16));
        p.Children.Add(Note("Only the notch. Lyrics on your desktop and lock screen have their own settings."));

        // ----- the browser -----
        p.Children.Add(Caps("Music & videos in the browser"));
        var browserRows = new StackPanel();
        browserRows.Children.Add(Divided(IconRow("", "Music & videos in the browser", "Spotify, YouTube Music, YouTube and others, in Chrome, Edge, Brave, Opera or Firefox",
            Switch(settings.BrowserVideos, on => { settings.BrowserVideos = on; Save(); }))));
        browserRows.Children.Add(IconRow("\uE8B9", "Album art online", "When a site sends no cover, or it's a music video, find the real album cover",
            Switch(settings.OnlineArt, on => { settings.OnlineArt = on; Save(); })));
        p.Children.Add(Panel(browserRows, 0, 16));
        p.Children.Add(Note("Music sites show like any player: the song, the artist, the album cover, previous and next, and lyrics. A video shows its picture and 15 seconds back or forward. Album art online asks Apple's public music search (just the artist and song, no account); only a sure match is used."));

        // ----- moments -----
        p.Children.Add(Caps("Moments"));
        var momentRows = new StackPanel();
        momentRows.Children.Add(Divided(IconRow("", "Volume & brightness", "Each change as a level",
            Switch(settings.VolumeMoments, on => { settings.VolumeMoments = on; Save(); }))));
        momentRows.Children.Add(Divided(IconRow("", "Charging", "The battery filling up",
            Switch(settings.ChargingMoments, on => { settings.ChargingMoments = on; Save(); }))));
        momentRows.Children.Add(Divided(IconRow("\uE714", "Camera & microphone", "A green or orange dot while an app uses them, and who it is",
            Switch(settings.PrivacyDots, on => { settings.PrivacyDots = on; Save(); }))));
        momentRows.Children.Add(IconRow("\uE7F6", "Earbuds & controllers", "Their battery when they connect",
            Switch(settings.DeviceBattery, on => { settings.DeviceBattery = on; Save(); })));
        p.Children.Add(Panel(momentRows, 0, 16));
        p.Children.Add(Note("The notch shows these for a moment, then gets out of the way. Open the notch for the Music, Controls and Calendar tabs (scroll over it to switch)."));


        // ----- screen -----
        p.Children.Add(Caps("Screen"));
        var screen = new StackPanel();
        screen.Children.Add(Divided(IconRow("", "Notch on", null,
            Segmented(new[] { "Main display", "With the mouse" }, settings.NotchFollowsMouse ? 1 : 0, i => { settings.NotchFollowsMouse = i == 1; Save(); }, compact: true))));
        screen.Children.Add(Divided(IconRow("", "Away in full screen", "Out of the way of full-screen videos (and games, when game mode is off)",
            Switch(settings.HideInFullScreen, on => { settings.HideInFullScreen = on; Save(); }))));
        screen.Children.Add(IconRow("\uE7FC", "Game mode", "While a full-screen game runs",
            Segmented(new[] { "Show stats", "Hide", "Off" }, (int)settings.GameMode, k => { settings.GameMode = (Native.GameMode)k; Save(); }, compact: true)));
        p.Children.Add(Panel(screen, 0, 16));
        p.Children.Add(Note("Game mode tells a game from a full-screen video by how hard it works the graphics card. Show stats keeps a slim notch with GPU, CPU and memory use and the time. (Frame rates would need hooks inside games, which NotchWave doesn't do.)"));
        return p;
    }

    /// <summary>A row with a small icon tile, a title, an optional line under it, and a control.</summary>
    private static Grid IconRow(string glyph, string title, string? detail, FrameworkElement? control, bool big = false, double padTop = 14)
    {
        var g = new Grid { Padding = new Thickness(big ? 14 : 18, padTop, 14, big ? 14 : 12), ColumnSpacing = 14 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        double tile = big ? 40 : 28;
        g.Children.Add(new Border
        {
            Width = tile,
            Height = tile,
            CornerRadius = new CornerRadius(big ? 12 : 8),
            Background = new SolidColorBrush(Color.FromArgb(big ? (byte)36 : (byte)22, 255, 255, 255)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = glyph, FontFamily = Icons, FontSize = big ? 17 : 13 },
        });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontSize = big ? 16 : 14, FontWeight = big ? FontWeights.Bold : FontWeights.Normal });
        if (detail != null) text.Children.Add(new TextBlock { Text = detail, FontSize = 12, Foreground = Faint, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        if (control != null)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(control, 2);
            g.Children.Add(control);
        }
        return g;
    }

    private static FrameworkElement Divided(FrameworkElement row) => new Border { Child = row, BorderBrush = Divider, BorderThickness = new Thickness(0, 0, 0, 1) };

    private static FrameworkElement Pad(FrameworkElement inner, double top = 0) => new Border { Child = inner, Padding = new Thickness(14, top, 14, 14) };

    /// <summary>
    /// Side-by-side picture cards; the chosen one gets an accent outline and a tick.
    /// With <paramref name="captions"/>, the title and caption sit under each card instead of inside it.
    /// </summary>
    private static Grid ChoiceCards((string Title, UIElement Art)[] options, int selected, Action<int> pick, string[]? captions = null)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        var cards = new List<(Border Card, Border Tick, TextBlock Title)>();
        void Paint(int chosen)
        {
            for (int i = 0; i < cards.Count; i++)
            {
                bool on = i == chosen;
                cards[i].Card.BorderBrush = on ? Accent : Divider;
                cards[i].Card.Background = on ? new SolidColorBrush(Color.FromArgb(34, AccentColor.R, AccentColor.G, AccentColor.B)) : new SolidColorBrush(Color.FromArgb(10, 255, 255, 255));
                cards[i].Tick.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                cards[i].Title.Foreground = on ? Ink : Dim;
                cards[i].Title.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
        for (int i = 0; i < options.Length; i++)
        {
            int index = i;
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var title = new TextBlock { Text = options[i].Title, FontSize = 14, HorizontalAlignment = captions == null ? HorizontalAlignment.Center : HorizontalAlignment.Left };
            var tick = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                Background = Accent,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 8, 8, 0),
                Child = new FontIcon { Glyph = "", FontFamily = Icons, FontSize = 10, Foreground = AccentInk },
            };
            var inside = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            inside.Children.Add(options[i].Art);
            if (captions == null) inside.Children.Add(title);
            var face = new Grid();
            face.Children.Add(inside);
            face.Children.Add(tick);
            var card = new Border
            {
                Child = face,
                MinHeight = captions == null ? 84 : 110,
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(2),
                Padding = new Thickness(captions == null ? 8 : 0),
            };
            card.Tapped += (_, _) =>
            {
                Paint(index);
                pick(index);
            };
            cards.Add((card, tick, title));

            FrameworkElement cell = card;
            if (captions != null)
            {
                var col = new StackPanel { Spacing = 2 };
                col.Children.Add(card);
                title.Margin = new Thickness(2, 8, 0, 0);
                col.Children.Add(title);
                col.Children.Add(new TextBlock { Text = captions[i], FontSize = 12, Foreground = Faint, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 0) });
                cell = col;
            }
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
        }
        Paint(selected);
        return grid;
    }

    // Small drawings for the choice cards.

    private static Grid MiniScreen(bool floating)
    {
        var screen = new Grid { Height = 96, HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 220 };
        var bars = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 12, 0) };
        foreach (double h in new[] { 5.0, 9, 6, 4 }) bars.Children.Add(new Border { Width = 2, Height = h, Background = Dim });
        var notch = new Grid
        {
            Width = 150,
            Height = 26,
            Background = new SolidColorBrush(Colors.Black),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, floating ? 8 : 0, 0, 0),
            CornerRadius = floating ? new CornerRadius(13) : new CornerRadius(0, 0, 13, 13),
        };
        notch.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = Faint, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(12, 0, 0, 0) });
        notch.Children.Add(bars);
        screen.Children.Add(notch);
        return screen;
    }

    // =====================================================================
    //  Lock Screen
    // =====================================================================

    private UIElement LockPage()
    {
        var p = Column(720);
        void Save() => settings.Save();

        // ----- what it is, and a button to try it -----
        var lockNowButton = new Button { Content = "Lock now", CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 6, 16, 6) };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentStyle) && accentStyle is Style st) lockNowButton.Style = st;
        lockNowButton.Click += (_, _) => lockNow();
        p.Children.Add(Panel(IconRow("", "NotchWave Lock", "A big clock and your music over the whole screen", lockNowButton, big: true), 4, 16));

        // ----- background -----
        p.Children.Add(Caps("Background"));
        var bg = new StackPanel();
        var choose = new Button { Content = "Choose picture…", CornerRadius = new CornerRadius(9), Margin = new Thickness(14, 0, 14, 12), Visibility = settings.LockBackdrop == Lock.LockBackground.Picture ? Visibility.Visible : Visibility.Collapsed };
        choose.Click += async (_, _) =>
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            foreach (var ext in new[] { ".jpg", ".jpeg", ".png", ".webp", ".bmp" }) picker.FileTypeFilter.Add(ext);
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;
            settings.LockPicture = file.Path;
            Save();
        };
        string[] bgHints =
        {
            "The album blurred, with a glow of its colours",
            "The album, with water flowing over it",
            "Plain black",
            "Plain white, with dark text",
            "Your desktop wallpaper",
            "A picture of your own",
        };
        var bgHint = new TextBlock { FontSize = 12, Foreground = Faint, Margin = new Thickness(18, 8, 18, 0), Text = bgHints[(int)settings.LockBackdrop] };
        bg.Children.Add(Pad(ChoiceCards(new (string, UIElement)[]
        {
            ("Aura", Glyph("\uE706")),
            ("Cover", Glyph("\uE81E")),
            ("Black", Glyph("\uE91F")),
            ("White", Glyph("\uEA3A")),
            ("Desktop", Glyph("\uE7F4")),
            ("Picture", Glyph("\uE91B")),
        }, (int)settings.LockBackdrop, i =>
        {
            settings.LockBackdrop = (Lock.LockBackground)i;
            choose.Visibility = i == (int)Lock.LockBackground.Picture ? Visibility.Visible : Visibility.Collapsed;
            bgHint.Text = bgHints[i];
            Save();
        }), top: 14));
        bg.Children.Add(bgHint);
        bg.Children.Add(choose);
        bg.Children.Add(Divided(IconRow("\uE790", "Black and white", "The background, the vinyl and the lyrics without colour",
            Switch(settings.LockBlackWhite, on => { settings.LockBlackWhite = on; Save(); }))));
        bg.Children.Add(SliderRow("", "Blur", settings.LockBlur, "Sharp", "Soft", v => { settings.LockBlur = v; Save(); }));
        p.Children.Add(Panel(bg, 0, 16));
        p.Children.Add(Note("One background for the whole lock screen: behind the clock, the lyrics and the vinyl. Blur softens Aura, Desktop and Picture. With no music playing, Aura and Cover show your desktop."));

        // ----- clock -----
        p.Children.Add(Caps("Clock"));
        var clockBox = new StackPanel();
        clockBox.Children.Add(IconRow("", "Style", null, null, padTop: 12));
        var styles = new (string Name, FontFamily Font, Windows.UI.Text.FontWeight Weight)[]
        {
            ("Rounded", new FontFamily("Segoe UI Variable Display, Segoe UI"), FontWeights.SemiBold),
            ("Classic", new FontFamily("Segoe UI"), FontWeights.SemiBold),
            ("Light", new FontFamily("Segoe UI Variable Display, Segoe UI"), FontWeights.ExtraLight),
            ("Serif", new FontFamily("Georgia, Cambria"), FontWeights.Normal),
            ("Mono", new FontFamily("Cascadia Mono, Consolas"), FontWeights.Normal),
            ("Tall", new FontFamily("Bahnschrift, Segoe UI"), FontWeights.Bold),
        };
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        for (int c = 0; c < 3; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int r = 0; r < 3; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var cards = new List<(Border Card, Lock.ClockStyle Style)>();
        void PaintClocks()
        {
            foreach (var (card, style) in cards)
            {
                bool on = style == settings.ClockStyle;
                card.Background = on ? new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)) : new SolidColorBrush(Color.FromArgb(10, 255, 255, 255));
                card.BorderBrush = on ? EdgeOn : Divider;
            }
        }
        Border ClockCard(Lock.ClockStyle style, UIElement face, string name)
        {
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Spacing = 2 };
            stack.Children.Add(face);
            stack.Children.Add(new TextBlock { Text = name, FontSize = 11, Foreground = Dim, HorizontalAlignment = HorizontalAlignment.Center });
            var card = new Border { Child = stack, Padding = new Thickness(8, 10, 8, 10), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1) };
            card.Tapped += (_, _) =>
            {
                settings.ClockStyle = style;
                Save();
                PaintClocks();
            };
            cards.Add((card, style));
            return card;
        }
        for (int i = 0; i < styles.Length; i++)
        {
            var face = new TextBlock { Text = "9:41", FontSize = 26, FontFamily = styles[i].Font, FontWeight = styles[i].Weight, HorizontalAlignment = HorizontalAlignment.Center };
            if (styles[i].Name == "Tall") face.FontStretch = Windows.UI.Text.FontStretch.Condensed;
            var card = ClockCard((Lock.ClockStyle)i, face, styles[i].Name);
            Grid.SetRow(card, i / 3);
            Grid.SetColumn(card, i % 3);
            grid.Children.Add(card);
        }
        var weekday = ClockCard(Lock.ClockStyle.Weekday,
            new TextBlock { Text = DateTime.Now.ToString("dddd").ToUpperInvariant(), FontSize = 20, FontWeight = FontWeights.Light, CharacterSpacing = 700, HorizontalAlignment = HorizontalAlignment.Center },
            "Weekday");
        Grid.SetRow(weekday, 2);
        Grid.SetColumnSpan(weekday, 3);
        grid.Children.Add(weekday);
        PaintClocks();
        clockBox.Children.Add(Pad(grid));
        clockBox.Children.Add(Divided(IconRow("", "Glass", "See-through figures, lit at the top",
            Switch(settings.ClockGlass, on => { settings.ClockGlass = on; Save(); }))));
        clockBox.Children.Add(SliderRow("", "Size", settings.ClockSize, "Smaller", "Larger", v => { settings.ClockSize = v; Save(); }));
        p.Children.Add(Panel(clockBox, 0, 16));

        // ----- now playing: the vinyl and the lyrics -----
        p.Children.Add(Caps("Now playing"));
        var music = new StackPanel();
        music.Children.Add(Divided(IconRow("\uE958", "Vinyl", "The album spinning, with the song's progress under it (off hides both)",
            Switch(settings.PlayerRecord, on => { settings.PlayerRecord = on; Save(); }))));
        music.Children.Add(Divided(SliderRow("\uE740", "Vinyl size", settings.PlayerSize, "Smaller", "Larger", v => { settings.PlayerSize = v; Save(); })));
        music.Children.Add(Divided(IconRow("\uE8D6", "Open on the lyrics", "Start with the words instead of the clock",
            Switch(settings.LyricsOnLock, on => { settings.LyricsOnLock = on; Save(); }))));
        music.Children.Add(SliderRow("\uE8D2", "Lyrics size", settings.LockLyricSize, "Smaller", "Larger", v => { settings.LockLyricSize = v; Save(); }));
        p.Children.Add(Panel(music, 0, 16));
        p.Children.Add(Note("The lyrics use the style picked on the Lyrics page."));

        // ----- other screens -----
        p.Children.Add(Caps("Other screens"));
        p.Children.Add(Panel(SliderRow("\uE7F4", "Album size", settings.LockCardSize, "Smaller", "Larger", v => { settings.LockCardSize = v; Save(); }), 0, 16));
        p.Children.Add(Note("Every other monitor shows the album art, the song and its progress on the same background."));

        // ----- sounds -----
        p.Children.Add(Caps("Sounds"));
        var sounds = new StackPanel();
        sounds.Children.Add(Divided(IconRow("", "Lock sound", "A click as the screen locks, like a phone",
            WithPlay("lock", Switch(settings.LockSound, on => { settings.LockSound = on; Save(); })))));
        sounds.Children.Add(IconRow("", "Unlock sound", "Light clicks as it unlocks",
            WithPlay("unlock", Switch(settings.UnlockSound, on => { settings.UnlockSound = on; Save(); }))));
        p.Children.Add(Panel(sounds, 0, 16));

        // ----- shortcut and idle -----
        p.Children.Add(Caps("Shortcut & idle"));
        var keys = new StackPanel();
        var shortcut = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        shortcut.Children.Add(new Border
        {
            Padding = new Thickness(10, 4, 10, 4),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "Ctrl+Alt+L", FontSize = 12, FontWeight = FontWeights.SemiBold },
        });
        shortcut.Children.Add(Switch(settings.LockHotkey, on => { settings.LockHotkey = on; Save(); }));
        keys.Children.Add(Divided(IconRow("", "Lock with a shortcut", "From anywhere", shortcut)));
        int[] minutes = { 0, 5, 10, 15, 30 };
        keys.Children.Add(IconRow("", "Lock when idle", null,
            Segmented(new[] { "Off", "5 min", "10 min", "15 min", "30 min" }, Math.Max(0, Array.IndexOf(minutes, settings.LockIdleMinutes)),
                i => { settings.LockIdleMinutes = minutes[i]; Save(); }, compact: true)));
        p.Children.Add(Panel(keys, 0, 16));
        // ----- tips -----
        p.Children.Add(Caps("Tips"));
        var tips = new StackPanel();
        tips.Children.Add(IconRow("", "Space or a click", "Switches between the clock and the lyrics; twice quickly, or Esc, unlocks", null));
        p.Children.Add(Panel(tips, 0, 16));

        p.Children.Add(Note("NotchWave Lock covers your screen with your music; it doesn't lock your PC. Windows' own lock is Win+L."));
        p.Children.Add(Note("Windows doesn't let apps change its own lock-screen picture this way, so NotchWave Lock is a separate screen of its own."));
        return p;
    }

    /// <summary>A slider row with an icon, a percentage and captions at both ends.</summary>
    private Grid SliderRow(string glyph, string title, double value, string low, string high, Action<double> set, Func<double, string>? label = null)
    {
        label ??= v => $"{v * 100:0}%"; // what the number on the right says (0…1 in)
        var percent = new TextBlock { FontWeight = FontWeights.SemiBold, Foreground = Dim, Text = label(value) };
        var slider = new Slider { Minimum = 0, Maximum = 100, StepFrequency = 1, Value = value * 100 };
        slider.ValueChanged += (_, e) =>
        {
            percent.Text = label(e.NewValue / 100);
            set(e.NewValue / 100);
        };
        var ends = new Grid();
        ends.Children.Add(new TextBlock { Text = low, FontSize = 11, Foreground = Faint });
        ends.Children.Add(new TextBlock { Text = high, FontSize = 11, Foreground = Faint, HorizontalAlignment = HorizontalAlignment.Right });
        var bottom = new StackPanel { Padding = new Thickness(18, 0, 18, 12) };
        bottom.Children.Add(slider);
        bottom.Children.Add(ends);
        var g = new Grid();
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var head = IconRow(glyph, title, null, percent);
        Grid.SetRow(bottom, 1);
        g.Children.Add(head);
        g.Children.Add(bottom);
        return g;
    }

    /// <summary>A small round ▶ that previews a sound, beside its switch.</summary>
    private static StackPanel WithPlay(string sound, FrameworkElement control)
    {
        var play = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = "", FontFamily = Icons, FontSize = 11 },
        };
        ToolTipService.SetToolTip(play, "Play");
        play.Tapped += (_, _) => Lock.LockSounds.Play(sound);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.Add(play);
        row.Children.Add(control);
        return row;
    }

    private static FontIcon Glyph(string glyph) => new() { Glyph = glyph, FontFamily = Icons, FontSize = 20 };

    // =====================================================================
    //  Desktop
    // =====================================================================

    private UIElement DesktopPage()
    {
        var p = Column(720);
        void Save() => settings.Save();

        p.Children.Add(Panel(IconRow("", "Album on the desktop", "Behind your icons while music plays",
            Switch(settings.DesktopLyrics, on => { settings.DesktopLyrics = on; Save(); }), big: true), 4, 16));

        // ----- style -----
        p.Children.Add(Caps("Style"));
        var styles = new (DesktopStyle Style, string Glyph, string Name)[]
        {
            (DesktopStyle.Turntable, "", "Turntable"),
            (DesktopStyle.Sleeve, "", "Sleeve"),
            (DesktopStyle.Aura, "", "Aura"),
            (DesktopStyle.Lyrics, "", "Lyrics"),
        };
        p.Children.Add(StyleTiles(styles.Select(s => (s.Glyph, s.Name)).ToArray(), Array.FindIndex(styles, s => s.Style == settings.DesktopStyle),
            i => { settings.DesktopStyle = styles[i].Style; Save(); }));
        p.Children.Add(Note("Turntable, Sleeve and Aura sit on a soft wash of the cover, with the song and its progress. Lyrics uses the look from the Lyrics tab."));

        // ----- other screens -----
        p.Children.Add(Caps("Other screens"));
        var others = new StackPanel();
        others.Children.Add(Divided(IconRow("\uE7F4", "Album on other screens", "Every other monitor shows the album art and the song's progress, on the same background",
            Switch(settings.DesktopOtherScreens, on => { settings.DesktopOtherScreens = on; Save(); }))));
        others.Children.Add(SliderRow("\uE740", "Size", settings.DesktopCardSize, "Smaller", "Larger", v => { settings.DesktopCardSize = v; Save(); }));
        p.Children.Add(Panel(others, 0, 16));
        p.Children.Add(Note("The lyrics (or the album scene) stay on the screen picked in Displays. NotchWave Lock always does the same on every screen."));

        return p;
    }

    /// <summary>A row of square style tiles; the chosen one fills with the accent.</summary>
    /// <param name="heroes">Tiles to mark with a lime star (the showcase styles).</param>
    private static Grid StyleTiles((string Glyph, string Name)[] items, int selected, Action<int> pick, int columns = 0, ISet<int>? heroes = null)
    {
        if (columns <= 0) columns = items.Length;
        var row = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        for (int c = 0; c < columns; c++) row.ColumnDefinitions.Add(new ColumnDefinition());
        for (int r = 0; r < (items.Length + columns - 1) / columns; r++) row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var tiles = new List<(Border Tile, Border Icon, FontIcon Glyph, TextBlock Label)>();
        void Paint(int chosen)
        {
            for (int i = 0; i < tiles.Count; i++)
            {
                bool on = i == chosen;
                var (tile, icon, g, label) = tiles[i];
                icon.Background = on ? Accent : new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
                g.Foreground = on ? AccentInk : Ink;
                tile.Background = on ? CardOn : new SolidColorBrush(Color.FromArgb(10, 255, 255, 255));
                tile.BorderBrush = on ? EdgeOn : Divider;
                label.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
        for (int i = 0; i < items.Length; i++)
        {
            int index = i;
            var g = new FontIcon { Glyph = items[i].Glyph, FontFamily = Icons, FontSize = 18 };
            var icon = new Border { Width = 42, Height = 42, CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Center, Child = g };
            var label = new TextBlock { Text = items[i].Name, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
            var stack = new StackPanel();
            stack.Children.Add(icon);
            stack.Children.Add(label);
            var tile = new Border { Child = stack, Padding = new Thickness(4, 12, 4, 10), CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1) };
            if (heroes?.Contains(i) == true)
            {
                // A hero style: a small lime star in the corner.
                var face = new Grid();
                tile.Child = null;
                face.Children.Add(stack);
                face.Children.Add(new Border
                {
                    Width = 18,
                    Height = 18,
                    CornerRadius = new CornerRadius(9),
                    Background = new SolidColorBrush(Color.FromArgb(255, 0xC8, 0xFF, 0x3E)),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, -6, 0, 0),
                    Child = new FontIcon { Glyph = "\uE735", FontFamily = Icons, FontSize = 10, Foreground = new SolidColorBrush(Color.FromArgb(255, 10, 10, 10)) },
                });
                tile.Child = face;
                ToolTipService.SetToolTip(tile, $"{items[i].Name} · a hero style");
            }
            tile.Tapped += (_, _) =>
            {
                Paint(index);
                pick(index);
            };
            Grid.SetColumn(tile, i % columns);
            Grid.SetRow(tile, i / columns);
            row.Children.Add(tile);
            tiles.Add((tile, icon, g, label));
        }
        Paint(selected);
        return row;
    }


    // =====================================================================
    //  Lyrics
    // =====================================================================

    private static readonly (string Hex, string Name)[] TextColors =
    {
        ("FFFFFF", "White"), ("111111", "Black"), ("FFD34E", "Yellow"), ("FF8A3D", "Orange"), ("FF4D5E", "Red"), ("FF6EC7", "Pink"),
        ("B07CFF", "Purple"), ("4D9BFF", "Blue"), ("3FD8C9", "Teal"), ("6CE06C", "Green"),
    };

    private static readonly string[] DemoLines =
    {
        "you're the one I've been waiting for", "dancing through the city lights", "hold on and never let go", "we were young and wild and free",
    };

    private LyricsCanvas? preview;
    private DispatcherQueueTimer? previewTimer;
    private int previewIndex = int.MinValue;
    private string previewArt = "-";
    private bool previewDemo;

    private UIElement LyricsPage()
    {
        var p = Column(700);

        // ----- live preview: a small copy of your desktop, drawn by the real renderer -----
        preview = new LyricsCanvas { Width = 1600, Height = 900 };
        preview.Apply(settings);
        p.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(16),
            BorderBrush = EdgeOn,
            BorderThickness = new Thickness(1),
            Child = new Viewbox { Child = preview, Stretch = Stretch.Uniform },
        });
        StartPreview();

        // ----- style -----
        p.Children.Add(Caps("Style"));
        var styles = new (LyricStyle Style, string Glyph, string Name)[]
        {
            (LyricStyle.Lines, "\uE8FD", "Lines"),
            (LyricStyle.BigWords, "\uE8D2", "Big Words"),
            (LyricStyle.Collage, "\uE8B9", "Collage"),
            (LyricStyle.Block, "\uE71A", "Block"),
            (LyricStyle.Tiles, "\uE80A", "Tiles"),
            (LyricStyle.Swirl, "\uE72C", "Swirl"),
            (LyricStyle.Metro, "\uE7C0", "Metro"),
            (LyricStyle.Chrome, "\uE794", "Chrome"),
            (LyricStyle.String, "\uE76F", "String"),
            (LyricStyle.Rush, "\uEB9D", "Rush"),
            (LyricStyle.Globe, "\uE909", "Globe"),
            (LyricStyle.Origami, "\uE8F9", "Origami"),
            (LyricStyle.Typewriter, "\uE765", "Typewriter"),
            (LyricStyle.Glow, "\uE706", "Glow"),
            (LyricStyle.Slot, "\uE8CB", "Slot"),
            (LyricStyle.Bounce, "\uE8B1", "Bounce"),
            (LyricStyle.Flip, "\uE8AB", "Flip"),
            (LyricStyle.Lens, "\uE722", "Lens"),
            (LyricStyle.Fisheye, "\uE8A3", "Fisheye"),
            (LyricStyle.Stars, "\uE735", "Stars"),
        };
        p.Children.Add(StyleTiles(styles.Select(x => (x.Glyph, x.Name)).ToArray(), Array.FindIndex(styles, x => x.Style == settings.LyricStyle), i =>
        {
            settings.LyricStyle = styles[i].Style;
            settings.Save();
            preview?.Apply(settings);
        }, columns: 6, heroes: Enumerable.Range(0, styles.Length)
            .Where(i => styles[i].Style is LyricStyle.BigWords or LyricStyle.Lines or LyricStyle.Lens or LyricStyle.Fisheye or LyricStyle.Stars)
            .ToHashSet()));
        p.Children.Add(Note("★ Hero styles: Big Words, Lines, Lens, Fisheye and Stars. The desktop and the lock screen both use the style you pick; on the lock screen, a click or Space switches to the lyrics."));

        // ----- background -----
        p.Children.Add(Caps("Background"));
        string[] bgHints =
        {
            "Plain black", "Plain white, with dark text", "The album, with water smearing across it", "The album blurred like the lock screen, with a glow of its colours",
        };
        var bgHint = new TextBlock { FontSize = 12, Foreground = Faint, Margin = new Thickness(4, 4, 0, 0), Text = bgHints[(int)settings.LyricBackground] };
        var coverBlur = Panel(SliderRow("\uE727", "Cover blur", settings.LyricCoverBlur, "Sharp", "Soft", v =>
        {
            settings.LyricCoverBlur = v;
            settings.Save();
        }), 0, 16);
        coverBlur.Margin = new Thickness(0, 12, 0, 0);
        coverBlur.Visibility = settings.LyricBackground == LyricBackground.Cover ? Visibility.Visible : Visibility.Collapsed;
        p.Children.Add(Segmented(new[] { "Black", "White", "Cover", "Aura" }, (int)settings.LyricBackground, i =>
        {
            settings.LyricBackground = (LyricBackground)i;
            settings.Save();
            bgHint.Text = bgHints[i];
            coverBlur.Visibility = i == (int)LyricBackground.Cover ? Visibility.Visible : Visibility.Collapsed;
            preview?.Apply(settings);
        }));
        p.Children.Add(bgHint);
        p.Children.Add(coverBlur);

        // ----- size -----
        p.Children.Add(Caps("Size"));
        p.Children.Add(Panel(SliderRow("\uE8D2", "Lyrics size", settings.LyricSize, "Smaller", "Larger", v =>
        {
            settings.LyricSize = v;
            settings.Save();
            preview?.Apply(settings);
        }), 0, 16));
        p.Children.Add(Note("For the desktop. The lock screen has its own size on the Lock page."));

        // ----- sync -----
        p.Children.Add(Caps("Sync"));
        // The slider's middle is "on time"; its ends are a second earlier or later.
        p.Children.Add(Panel(SliderRow("\uE916", "Lyrics sync", settings.LyricOffset / 2 + 0.5, "Earlier", "Later", v =>
        {
            settings.LyricOffset = Math.Round((v - 0.5) * 2, 2);
            settings.Save();
        }, v =>
        {
            double s = Math.Round((v - 0.5) * 2, 2);
            return Math.Abs(s) < 0.005 ? "On time" : $"{Math.Abs(s):0.00} s {(s > 0 ? "later" : "earlier")}";
        }), 0, 16));
        p.Children.Add(Note("Lyrics a little early? Bluetooth headphones delay the sound — slide towards Later. For one song that's out, press Ctrl + Alt + [ (earlier) or Ctrl + Alt + ] (later) while it plays; it's remembered for that song."));

        // ----- text colour -----
        p.Children.Add(Caps("Text colour"));
        var swatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var colorHint = new TextBlock { FontSize = 12, Foreground = Faint, Margin = new Thickness(4, 4, 0, 0) };
        var rings = new List<(Border Ring, string Value, string Name)>();
        void AddSwatch(Brush fill, string value, string name)
        {
            var ring = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(17),
                BorderThickness = new Thickness(2),
                Padding = new Thickness(3),
                Child = new Border { CornerRadius = new CornerRadius(12), Background = fill },
            };
            ring.Tapped += (_, _) =>
            {
                settings.LyricColor = value;
                settings.Save();
                PaintSwatches();
            };
            ToolTipService.SetToolTip(ring, name);
            rings.Add((ring, value, name));
            swatches.Children.Add(ring);
        }
        var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        foreach (var (offset, hex) in new[] { (0.0, "FF4D5E"), (0.25, "FFD34E"), (0.5, "6CE06C"), (0.75, "4D9BFF"), (1.0, "B07CFF") })
        {
            rainbow.GradientStops.Add(new GradientStop { Offset = offset, Color = Hex(hex) });
        }
        AddSwatch(rainbow, "album", "From the album cover");
        foreach (var (hex, name) in TextColors) AddSwatch(new SolidColorBrush(Hex(hex)), hex, name);
        void PaintSwatches()
        {
            foreach (var (ring, value, name) in rings)
            {
                bool on = value == settings.LyricColor;
                ring.BorderBrush = on ? White : Clear;
                if (on) colorHint.Text = name;
            }
            preview?.Apply(settings);
        }
        PaintSwatches();
        p.Children.Add(Panel(new ScrollViewer { Content = swatches, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Auto, VerticalScrollMode = ScrollMode.Disabled }, 10, 12));
        p.Children.Add(colorHint);

        // ----- movement -----
        p.Children.Add(Caps("Movement"));
        var (scatterRow, scatter) = MovementSlider("Scatter", "How far lines drift from the middle", settings.LyricScatter, v => settings.LyricScatter = v);
        var (tiltRow, tilt) = MovementSlider("Tilt", "How much they lean", settings.LyricTilt, v => settings.LyricTilt = v);
        var reset = new Button { Content = "Reset to default", HorizontalAlignment = HorizontalAlignment.Center, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 2, 0, 0) };
        reset.Click += (_, _) =>
        {
            scatter.Value = AppSettings.DefaultScatter * 100;
            tilt.Value = AppSettings.DefaultTilt * 100;
        };
        var movement = new StackPanel { Spacing = 8 };
        movement.Children.Add(scatterRow);
        movement.Children.Add(tiltRow);
        movement.Children.Add(reset);
        p.Children.Add(Panel(movement, 14, 12));
        p.Children.Add(Panel(IconRow("\uE734", "Pictures", "Little icons beside words like love, night or fire",
            Switch(settings.LyricPictures, on => { settings.LyricPictures = on; settings.Save(); preview?.Apply(settings); })), 0, 16));

        // ----- where the lyrics show -----
        p.Children.Add(Caps("Where"));
        var where = new StackPanel();
        // On = the desktop shows lyrics (the Lyrics style on the Desktop tab).
        where.Children.Add(Divided(IconRow("\uE7F8", "On the desktop", "The words behind your icons while music plays",
            Switch(settings.DesktopLyrics && settings.DesktopStyle == DesktopStyle.Lyrics, on =>
            {
                settings.DesktopLyrics = on;
                if (on) settings.DesktopStyle = DesktopStyle.Lyrics;
                settings.Save();
            }))));
        where.Children.Add(IconRow("\uE706", "Keep screen on", "Your screen won't dim or sleep while music plays",
            Switch(settings.KeepScreenOn, on => { settings.KeepScreenOn = on; settings.Save(); })));
        p.Children.Add(Panel(where, 0, 16));

        p.Children.Add(Note("Lyrics come from LRCLIB. Songs it doesn't know won't show lyrics, and the desktop stays as it is."));
        return p;
    }

    private (Grid Row, Slider Slider) MovementSlider(string title, string hint, double value, Action<double> set)
    {
        var slider = new Slider { Minimum = 0, Maximum = 100, StepFrequency = 1, Value = value * 100 };
        slider.ValueChanged += (_, e) =>
        {
            set(e.NewValue / 100);
            settings.Save();
            preview?.Apply(settings);
        };
        var head = new Grid();
        head.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
        head.Children.Add(new TextBlock { Text = hint, FontSize = 12, Foreground = Faint, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
        var g = new Grid();
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(slider, 1);
        g.Children.Add(head);
        g.Children.Add(slider);
        return (g, slider);
    }

    // ----- the preview's own little player -----

    private void StartPreview()
    {
        previewIndex = int.MinValue;
        previewArt = "-";
        if (previewTimer == null)
        {
            previewTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            previewTimer.Interval = TimeSpan.FromMilliseconds(33);
            previewTimer.Tick += (_, _) => PreviewFrame();
        }
        previewTimer.Start();
    }

    private void StopPreview()
    {
        previewTimer?.Stop();
        preview = null;
    }

    private async void PreviewFrame()
    {
        try { await PreviewFrameAsync(); }
        catch (Exception ex) { CrashLog.Write("Lyrics page: preview", ex); }
    }

    private async Task PreviewFrameAsync()
    {
        var canvas = preview;
        if (canvas == null) return;
        double now = clock.Elapsed.TotalSeconds;

        var np = island.Playing;
        var lyrics = island.Lyrics;
        bool real = np != null && lyrics != null && np.HasTimeline;

        // Colours follow the current cover; the demo uses the default palette.
        string art = real ? np!.ArtKey : "";
        if (art != previewArt)
        {
            previewArt = art;
            var look = await ArtPalette.FromAsync(real ? np!.Art : null);
            if (previewArt != art || preview != canvas) return;
            canvas.SetArt(look);
        }

        if (real == previewDemo || previewIndex == int.MinValue)
        {
            previewDemo = !real;
            previewIndex = int.MinValue + 1; // force a fresh line below
        }

        canvas.Tick(now);
        if (real)
        {
            var pos = Media.LyricClock.Now(np!);
            int i = lyrics!.IndexAt(pos);
            if (i != previewIndex)
            {
                previewIndex = i;
                canvas.ShowLine(DesktopLyricsWindow.LineFor(np!, lyrics, i), now);
            }
            canvas.UpdateLine(pos);
        }
        else
        {
            // Nothing playing: loop sample lines, 3.2 s each.
            const double each = 3.2;
            int i = (int)(now / each) % DemoLines.Length;
            if (i != previewIndex)
            {
                previewIndex = i;
                canvas.ShowLine(new LineInfo(DemoLines[i], TimeSpan.Zero, TimeSpan.FromSeconds(each), DemoLines[(i + 1) % DemoLines.Length], 1000 + i,
                    After: Enumerable.Range(1, 4).Select(k => DemoLines[(i + k) % DemoLines.Length]).ToList()), now);
            }
            canvas.UpdateLine(TimeSpan.FromSeconds(now % each));
        }
    }

    // =====================================================================
    //  Sound
    // =====================================================================

    private DispatcherQueueTimer? soundTimer;

    private UIElement SoundPage()
    {
        var p = Column(720);

        // ----- output devices -----
        p.Children.Add(Caps("Output"));
        var outputs = new StackPanel();
        var devices = Audio.AudioControl.Outputs();
        if (devices.Count == 0) outputs.Children.Add(IconRow("", "No speakers or headphones found", null, null));
        foreach (var d in devices)
        {
            var tick = new FontIcon { Glyph = "", FontFamily = Icons, FontSize = 14, Foreground = Accent, Visibility = d.IsDefault ? Visibility.Visible : Visibility.Collapsed };
            string glyph = d.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("HDMI", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("Display", StringComparison.OrdinalIgnoreCase) ? ""
                : d.Name.Contains("Headphone", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("Headset", StringComparison.OrdinalIgnoreCase) ? "" : "";
            var row = IconRow(glyph, d.Name, null, tick);
            ((TextBlock)((StackPanel)row.Children[1]).Children[0]).FontWeight = d.IsDefault ? FontWeights.SemiBold : FontWeights.Normal;
            var clickable = new Border { Child = row, Background = Clear };
            clickable.Tapped += (_, _) =>
            {
                if (Audio.AudioControl.SetDefault(d.Id))
                {
                    currentPage = -1;
                    ShowPage("Sound"); // redraw with the new tick
                }
            };
            outputs.Children.Add(Divided(clickable));
        }

        // Master volume, with a live level under it.
        var volumeMeter = Meter();
        outputs.Children.Add(LevelSlider("", "Volume", Audio.AudioControl.MasterVolume, v => Audio.AudioControl.MasterVolume = (float)v, volumeMeter.Bar));
        p.Children.Add(Panel(outputs, 0, 16));

        // ----- display brightness -----
        p.Children.Add(Caps("Display"));
        int? brightness = Brightness.Get();
        if (brightness is int b)
        {
            p.Children.Add(Panel(LevelSlider("", "Brightness", b / 100.0, v => Brightness.Set((int)Math.Round(v * 100)), null), 0, 16));
        }
        else
        {
            p.Children.Add(Panel(IconRow("", "Brightness", "Your monitors don't share their brightness. Turn on DDC/CI in each monitor's own menu, then reopen this page.", null), 0, 16));
        }

        // ----- each app -----
        p.Children.Add(Caps("Apps"));
        var apps = new StackPanel();
        var appPanel = Panel(apps, 0, 16);
        p.Children.Add(appPanel);
        p.Children.Add(Note("Each app's own volume. An app shows here while it has sound open."));

        var meters = new List<(Audio.AppSound App, ScaleTransform Bar)>();
        string shownKeys = "";
        void Rebuild()
        {
            var list = Audio.AudioControl.Apps();
            string keys = string.Join(",", list.Select(a => a.Key));
            if (keys == shownKeys) return;
            shownKeys = keys;
            apps.Children.Clear();
            meters.Clear();
            if (list.Count == 0) apps.Children.Add(IconRow("", "No apps are playing sound", null, null));
            for (int i = 0; i < list.Count; i++)
            {
                var app = list[i];
                var meter = Meter();
                var mute = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Background = Clear };
                var muteIcon = new FontIcon { Glyph = app.Muted ? "" : "", FontFamily = Icons, FontSize = 14, Foreground = app.Muted ? Faint : Ink };
                mute.Child = muteIcon;
                ToolTipService.SetToolTip(mute, "Mute");
                mute.Tapped += (_, _) =>
                {
                    app.Muted = !app.Muted;
                    muteIcon.Glyph = app.Muted ? "" : "";
                    muteIcon.Foreground = app.Muted ? Faint : Ink;
                };
                var row = LevelSlider(null, app.Name, app.Volume, v => app.Volume = (float)v, meter.Bar, mute, AppIcon(app.ExePath));
                apps.Children.Add(i < list.Count - 1 ? Divided(row) : row);
                meters.Add((app, meter.Transform));
            }
        }
        Rebuild();

        // Live meters ~20 times a second; the app list every two seconds.
        int ticks = 0;
        soundTimer ??= DispatcherQueue.GetForCurrentThread().CreateTimer();
        soundTimer.Interval = TimeSpan.FromMilliseconds(50);
        soundTimer.Tick -= SoundTick;
        soundTick = () =>
        {
            volumeMeter.Transform.ScaleX = Audio.AudioControl.MasterPeak;
            foreach (var (app, bar) in meters) bar.ScaleX = app.Peak;
            if (++ticks % 40 == 0) Rebuild();
        };
        soundTimer.Tick += SoundTick;
        soundTimer.Start();
        return p;
    }

    private Action? soundTick;
    private void SoundTick(DispatcherQueueTimer sender, object args) => soundTick?.Invoke();

    /// <summary>A thin bar that shows how loud something is right now.</summary>
    private static (Grid Bar, ScaleTransform Transform) Meter()
    {
        var t = new ScaleTransform { ScaleX = 0 };
        var g = new Grid { Height = 3, Margin = new Thickness(0, 4, 0, 0) };
        g.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)), CornerRadius = new CornerRadius(1.5) });
        g.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(170, AccentColor.R, AccentColor.G, AccentColor.B)), CornerRadius = new CornerRadius(1.5), RenderTransform = t });
        return (g, t);
    }

    /// <summary>A row: icon, name, a slider with its percentage, an optional level meter and control.</summary>
    private Grid LevelSlider(string? glyph, string title, double value, Action<double> set, Grid? meter, FrameworkElement? trailing = null, UIElement? picture = null)
    {
        var percent = new TextBlock { Text = $"{value * 100:0}%", FontSize = 12, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center, MinWidth = 38, TextAlignment = TextAlignment.Right };
        var slider = new Slider { Minimum = 0, Maximum = 100, StepFrequency = 1, Value = value * 100, Margin = new Thickness(0, -6, 0, -6) };
        slider.ValueChanged += (_, e) =>
        {
            percent.Text = $"{e.NewValue:0}%";
            set(e.NewValue / 100);
        };
        var middle = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        middle.Children.Add(new TextBlock { Text = title, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
        middle.Children.Add(slider);
        if (meter != null) middle.Children.Add(meter);

        var g = new Grid { Padding = new Thickness(16, 10, 12, 10), ColumnSpacing = 14 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = picture ?? new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = glyph ?? "", FontFamily = Icons, FontSize = 13 },
        };
        Grid.SetColumn(middle, 1);
        Grid.SetColumn(percent, 2);
        g.Children.Add(icon);
        g.Children.Add(middle);
        g.Children.Add(percent);
        if (trailing != null)
        {
            trailing.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(trailing, 3);
            g.Children.Add(trailing);
        }
        return g;
    }

    /// <summary>The app's own icon (from its .exe), or a speaker if there isn't one.</summary>
    private static UIElement AppIcon(string? exe)
    {
        var host = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(7), VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)) };
        host.Child = new FontIcon { Glyph = "", FontFamily = Icons, FontSize = 13 };
        if (exe != null)
        {
            _ = Task.Run(() => Audio.AppIcons.Png(exe)).ContinueWith(async t =>
            {
                if (t.Result == null) return;
                var image = await ImageBlur.FromBytesAsync(t.Result, 0);
                if (image != null)
                {
                    host.Background = Clear;
                    host.Child = new Image { Source = image, Width = 24, Height = 24 };
                }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        return host;
    }

    // =====================================================================
    //  Displays
    // =====================================================================

    private UIElement DisplaysPage()
    {
        var p = Column(720);
        var screens = Displays.All();

        // ----- a little map of your screens, as Windows arranges them -----
        p.Children.Add(Caps("Connected"));
        var list = new StackPanel();
        var map = new Canvas { Height = 120, Margin = new Thickness(0, 14, 0, 10) };
        if (screens.Count > 0)
        {
            int minX = screens.Min(d => d.Bounds.X), minY = screens.Min(d => d.Bounds.Y);
            int maxX = screens.Max(d => d.Bounds.X + d.Bounds.Width), maxY = screens.Max(d => d.Bounds.Y + d.Bounds.Height);
            double k = Math.Min(400.0 / (maxX - minX), 110.0 / (maxY - minY));
            double offsetX = (620 - (maxX - minX) * k) / 2;
            for (int i = 0; i < screens.Count; i++)
            {
                var d = screens[i];
                bool notchHere = d.DeviceName == island.DisplayDeviceName;
                var box = new Border
                {
                    Width = d.Bounds.Width * k - 4,
                    Height = d.Bounds.Height * k - 4,
                    CornerRadius = new CornerRadius(6),
                    Background = new SolidColorBrush(Color.FromArgb(notchHere ? (byte)50 : (byte)26, 255, 255, 255)),
                    BorderBrush = notchHere ? Accent : Edge,
                    BorderThickness = new Thickness(notchHere ? 2 : 1),
                };
                var inner = new Grid();
                inner.Children.Add(new TextBlock { Text = (i + 1).ToString(), FontSize = 18, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                if (notchHere) inner.Children.Add(new Border { Width = 18, Height = 4, CornerRadius = new CornerRadius(2), Background = Ink, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0) });
                box.Child = inner;
                Canvas.SetLeft(box, offsetX + (d.Bounds.X - minX) * k);
                Canvas.SetTop(box, (d.Bounds.Y - minY) * k);
                map.Children.Add(box);

                var badge = new Border
                {
                    Padding = new Thickness(6, 2, 6, 2),
                    CornerRadius = new CornerRadius(4),
                    Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)),
                    Visibility = d.IsMain ? Visibility.Visible : Visibility.Collapsed,
                    Child = new TextBlock { Text = "MAIN", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = Dim },
                };
                var row = IconRow("", d.Name, $"{d.Bounds.Width} × {d.Bounds.Height} · {d.ScalePercent}%", badge);
                ((Border)row.Children[0]).Child = new TextBlock { Text = (i + 1).ToString(), FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                list.Children.Add(i < screens.Count - 1 ? Divided(row) : row);
            }
        }
        var connected = new StackPanel();
        connected.Children.Add(Divided(map));
        connected.Children.Add(list);
        p.Children.Add(Panel(connected, 0, 16));

        // ----- which screen each part goes on -----
        p.Children.Add(Caps("Show on"));
        var show = new StackPanel();
        string[] names = screens.Select(d => d.Name).ToArray();

        var notchChoices = new List<string> { "Main display", "With the mouse" };
        notchChoices.AddRange(names);
        int notchIndex = settings.NotchFollowsMouse ? 1 : Math.Max(0, screens.FindIndex(d => d.DeviceName == settings.NotchDisplayName && !d.IsMain) is int ni && ni >= 0 ? ni + 2 : 0);
        show.Children.Add(Divided(IconRow("", "Notch", "At the top of the screen", Combo(notchChoices, notchIndex, i =>
        {
            settings.NotchFollowsMouse = i == 1;
            settings.NotchDisplayName = i >= 2 ? screens[i - 2].DeviceName : "";
            settings.Save();
        }))));

        int deskIndex = Math.Max(0, screens.FindIndex(d => d.DeviceName == settings.DesktopDisplayName));
        if (settings.DesktopDisplayName.Length == 0) deskIndex = Math.Max(0, screens.FindIndex(d => d.IsMain));
        show.Children.Add(IconRow("", "Album on the desktop", "Behind the icons, with the clock and player", Combo(names.ToList(), deskIndex, i =>
        {
            settings.DesktopDisplayName = screens[i].DeviceName;
            settings.Save();
        })));

        p.Children.Add(Panel(show, 0, 16));
        p.Children.Add(Note("A screen picked and then unplugged hands its part to the main one until it's plugged in again."));

        p.Children.Add(Panel(IconRow("", "NotchWave Lock", "Always covers every display", new TextBlock { Text = "All displays", Foreground = Dim, FontSize = 13 }), 0, 16));
        return p;
    }

    private ComboBox Combo(List<string> items, int selected, Action<int> pick)
    {
        var c = new ComboBox { MinWidth = 180, CornerRadius = new CornerRadius(8) };
        foreach (var item in items) c.Items.Add(item);
        c.SelectedIndex = Math.Clamp(selected, 0, Math.Max(0, items.Count - 1));
        c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) pick(c.SelectedIndex); };
        return c;
    }

    // =====================================================================
    //  General
    // =====================================================================

    /// <summary>
    /// The logo, alive: the lime tile with the black pill, its four bars bouncing like a
    /// level meter (they hold still with Effects set to Light). Drawn in code so it stays sharp.
    /// </summary>
    private static FrameworkElement AnimatedLogo(double size)
    {
        double k = size / 512.0;                       // drawn on the app icon's 512 grid
        var lime = new SolidColorBrush(Color.FromArgb(255, 0xC8, 0xFF, 0x3E));
        var tile = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center };
        tile.Children.Add(new Border { CornerRadius = new CornerRadius(112 * k), Background = lime });
        var pill = new Border
        {
            Width = 356 * k,
            Height = 136 * k,
            CornerRadius = new CornerRadius(68 * k),
            Background = new SolidColorBrush(Color.FromArgb(255, 13, 13, 13)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var bars = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24 * k, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var story = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        var heights = new[] { 46.0, 92, 62, 32 };
        var speeds = new[] { 0.52, 0.38, 0.47, 0.61 };
        for (int i = 0; i < heights.Length; i++)
        {
            var scale = new ScaleTransform { ScaleY = 1 };
            var bar = new Border
            {
                Width = 17 * k,
                Height = heights[i] * k,
                CornerRadius = new CornerRadius(8.5 * k),
                Background = lime,
                RenderTransform = scale,
                RenderTransformOrigin = new Point(0.5, 0.5),
                VerticalAlignment = VerticalAlignment.Center,
            };
            bars.Children.Add(bar);
            var bounce = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
            {
                From = 0.45,
                To = i == 1 ? 1.15 : 1.45,
                Duration = TimeSpan.FromSeconds(speeds[i]),
                AutoReverse = true,
                RepeatBehavior = Microsoft.UI.Xaml.Media.Animation.RepeatBehavior.Forever,
                BeginTime = TimeSpan.FromSeconds(i * 0.13),
                EasingFunction = new Microsoft.UI.Xaml.Media.Animation.SineEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseInOut },
            };
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(bounce, scale);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(bounce, "ScaleY");
            story.Children.Add(bounce);
        }
        pill.Child = bars;
        tile.Children.Add(pill);
        tile.Loaded += (_, _) => { if (!Native.Motion.Calm) story.Begin(); };
        tile.Unloaded += (_, _) => story.Stop();
        return tile;
    }

    private UIElement GeneralPage()
    {
        var p = Column(720);
        void Save() => settings.Save();

        // ----- who we are -----
        var head = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Spacing = 4, Margin = new Thickness(0, 0, 0, 8) };
        head.Children.Add(AnimatedLogo(80));
        head.Children.Add(new TextBlock { Text = "NotchWave", FontSize = 22, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
        head.Children.Add(new TextBlock { Text = $"Version {((App)Application.Current).Updater.Version} · made by Ayush Pandey", Foreground = Dim, HorizontalAlignment = HorizontalAlignment.Center });
        var coffee = new Button
        {
            Content = new TextBlock { Text = "☕  Buy me a coffee", FontWeight = FontWeights.SemiBold },
            Background = new SolidColorBrush(Color.FromArgb(255, 255, 221, 0)),
            Foreground = new SolidColorBrush(Color.FromArgb(255, 13, 12, 10)),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(18, 8, 18, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0),
        };
        ToolTipService.SetToolTip(coffee, "buymeacoffee.com/ayush_wg218");
        coffee.Click += async (_, _) => await Windows.System.Launcher.LaunchUriAsync(new Uri("https://buymeacoffee.com/ayush_wg218"));
        head.Children.Add(coffee);
        head.Children.Add(new TextBlock { Text = "NotchWave is free. If you enjoy it, a coffee keeps it going.", FontSize = 12, Foreground = Faint, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });
        p.Children.Add(head);

        // ----- updates -----
        p.Children.Add(Caps("Updates"));
        var updater = ((App)Application.Current).Updater;
        var updateStatus = new TextBlock { Foreground = Dim, FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var checkNow = new Button { Content = "Check now", CornerRadius = new CornerRadius(9) };
        var restart = new Button { Content = "Restart to update", CornerRadius = new CornerRadius(9), Margin = new Thickness(8, 0, 0, 0) };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentButton) && accentButton is Style accentStyle) restart.Style = accentStyle;
        void ShowUpdate()
        {
            updateStatus.Text = updater.Status.Length > 0 ? updater.Status
                : updater.Installed ? $"Version {updater.Version}. Checks for new versions on its own." : "Updates work in the installed app (this is a dev build).";
            restart.Visibility = updater.ReadyVersion != null ? Visibility.Visible : Visibility.Collapsed;
        }
        updater.Changed += ShowUpdate;
        p.Unloaded += (_, _) => updater.Changed -= ShowUpdate;
        checkNow.Click += async (_, _) => await updater.CheckAsync();
        restart.Click += (_, _) => updater.RestartToUpdate();
        ShowUpdate();
        var updateButtons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        updateButtons.Children.Add(checkNow);
        updateButtons.Children.Add(restart);
        var updateRow = new Grid { Padding = new Thickness(18, 14, 18, 14), ColumnSpacing = 12 };
        updateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        updateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(updateButtons, 1);
        updateRow.Children.Add(updateStatus);
        updateRow.Children.Add(updateButtons);
        p.Children.Add(Panel(updateRow, 0, 16));
        p.Children.Add(Note("New versions come from NotchWave's GitHub releases. They download in the background and go in when NotchWave restarts."));

        // ----- startup -----
        p.Children.Add(Caps("Startup"));
        var startup = Switch(SafeStartsWithWindows(), _ => { });
        startup.Toggled += (_, _) =>
        {
            try { AppSettings.StartsWithWindows = startup.IsOn; }
            catch { startup.IsOn = SafeStartsWithWindows(); }
        };
        p.Children.Add(Panel(IconRow("", "Open at login", "NotchWave starts with Windows", startup), 0, 16));

        // ----- performance -----
        p.Children.Add(Caps("Performance"));
        p.Children.Add(Panel(IconRow("", "Effects", "How smoothly everything moves: the desktop, the lock screen and this window",
            Segmented(new[] { "Best", "Balanced", "Light" }, settings.Effects, i => { settings.Effects = i; Save(); }, compact: true)), 0, 16));
        p.Children.Add(Note("Best draws on every refresh of your screen. Balanced stops at 60 frames a second. Light stops at 30, holds the backgrounds still and turns off page animations: for older or battery-powered PCs."));

        // ----- data and quitting -----
        p.Children.Add(Caps("Data"));
        var folder = new Button { Content = "Open folder", CornerRadius = new CornerRadius(9) };
        folder.Click += (_, _) =>
        {
            string path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NotchWave");
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        };
        p.Children.Add(Panel(IconRow("", "Settings and saved lyrics", null, folder), 0, 16));

        p.Children.Add(Caps("Uninstall"));
        var uninstall = new Button { Content = "Uninstall NotchWave", CornerRadius = new CornerRadius(9), IsEnabled = Updates.InstallationRegistration.Root != null };
        var uninstallStatus = new TextBlock { Text = uninstall.IsEnabled
            ? "Windows will ask you to confirm. Your settings and saved lyrics are kept."
            : "Uninstall is available in the installed app.", Foreground = Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        uninstall.Click += (_, _) =>
        {
            try { Updates.InstallationRegistration.Uninstall(); }
            catch (Exception ex) { uninstallStatus.Text = $"Couldn't open the uninstaller: {ex.Message}"; }
        };
        p.Children.Add(Panel(IconRow("\uE74D", "Remove the app", "Also available in Windows Settings and Control Panel", uninstall), 0, 16));
        p.Children.Add(uninstallStatus);

        var quitButton = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(12), Padding = new Thickness(0, 10, 0, 10), Margin = new Thickness(0, 14, 0, 0) };
        var quitLabel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        quitLabel.Children.Add(new FontIcon { Glyph = "", FontFamily = Icons, FontSize = 13 });
        quitLabel.Children.Add(new TextBlock { Text = "Quit NotchWave" });
        quitButton.Content = quitLabel;
        quitButton.Click += (_, _) => quit();
        p.Children.Add(quitButton);
        p.Children.Add(Note("Lyrics: LRCLIB · Weather: Open-Meteo, MET Norway"));
        return p;
    }

    // =====================================================================
    //  Weather
    // =====================================================================

    private UIElement WeatherPage()
    {
        var p = Column(560);

        // Current reading, big.
        var now = island.Weather;
        var reading = new Grid();
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock { Text = now?.Short ?? "–", FontSize = 44, FontWeight = FontWeights.Bold });
        left.Children.Add(new TextBlock { Text = now == null ? "Set a city to see the weather" : $"{now.Condition} · {now.Place}", Foreground = Dim });
        reading.Children.Add(left);
        reading.Children.Add(new TextBlock { Text = now?.Emoji ?? "", FontSize = 44, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
        p.Children.Add(Panel(reading, 22, 18));

        p.Children.Add(Row("Show weather when no music is playing", Switch(settings.Weather, on => { settings.Weather = on; settings.Save(); }), divider: false, padding: 4));

        var status = new TextBlock { Foreground = Faint, FontSize = 12, Margin = new Thickness(4, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        status.Text = settings.HasCity ? $"✓ {settings.City}{(settings.CityDetail.Length > 0 ? ", " + settings.CityDetail : "")} · updates every 20 minutes" : "Set a city to see the weather.";
        var box = new TextBox { PlaceholderText = "Your city, e.g. Mumbai", Text = settings.City, CornerRadius = new CornerRadius(10) };
        var set = new Button { Content = "Set", Margin = new Thickness(8, 0, 0, 0), CornerRadius = new CornerRadius(10), Padding = new Thickness(18, 6, 18, 6) };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentStyle) && accentStyle is Style style) set.Style = style;
        async void SetCity()
        {
            string name = box.Text.Trim();
            if (name.Length == 0)
            {
                settings.City = settings.CityDetail = "";
                settings.Save();
                status.Text = "Set a city to see the weather.";
                return;
            }
            set.IsEnabled = false;
            status.Text = "Looking it up…";
            try
            {
                var place = await WeatherService.FindPlaceAsync(name);
                if (place == null)
                {
                    status.Text = $"Couldn't find \"{name}\". Try the nearest big city.";
                    return;
                }
                settings.City = place.Name;
                settings.CityDetail = place.Detail;
                settings.Latitude = place.Latitude;
                settings.Longitude = place.Longitude;
                settings.Save();
                box.Text = place.Name;
                status.Text = $"✓ {place.Name}{(place.Detail.Length > 0 ? ", " + place.Detail : "")} · updates every 20 minutes";
            }
            catch (Exception)
            {
                status.Text = "Couldn't reach the weather service. Check your internet and try again.";
            }
            finally
            {
                set.IsEnabled = true;
            }
        }
        set.Click += (_, _) => SetCity();
        box.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) SetCity(); };

        var cityRow = new Grid();
        cityRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cityRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(set, 1);
        cityRow.Children.Add(box);
        cityRow.Children.Add(set);

        // Find my location: the city is worked out automatically; typing one turns it off.
        void ShowAuto(bool auto)
        {
            box.IsEnabled = set.IsEnabled = !auto;
            if (auto) box.Text = settings.City;
        }
        var auto = Switch(settings.AutoLocation, async on =>
        {
            settings.AutoLocation = on;
            settings.Save();
            ShowAuto(on);
            if (!on) return;
            status.Text = "Finding where you are…";
            await ((App)Application.Current).LocateNow();
            box.Text = settings.City;
            status.Text = settings.HasCity
                ? $"✓ {settings.City}{(settings.CityDetail.Length > 0 ? ", " + settings.CityDetail : "")} · found automatically · updates every 20 minutes"
                : "Couldn't find your location. Turn this off and type your city.";
        });
        ShowAuto(settings.AutoLocation);
        if (settings.AutoLocation && settings.HasCity)
            status.Text = $"✓ {settings.City}{(settings.CityDetail.Length > 0 ? ", " + settings.CityDetail : "")} · found automatically · updates every 20 minutes";

        p.Children.Add(Caps("City"));
        p.Children.Add(Panel(IconRow("\uE81D", "Find my location", "Uses Windows location if it's on, otherwise your internet connection", auto), 0, 16));
        p.Children.Add(cityRow);
        p.Children.Add(status);
        p.Children.Add(Caps("Units"));
        p.Children.Add(Segmented(new[] { "Celsius (°C)", "Fahrenheit (°F)" }, settings.Fahrenheit ? 1 : 0, i => { settings.Fahrenheit = i == 1; settings.Save(); }));
        p.Children.Add(Note("Weather from Open-Meteo, with MET Norway as a backup."));
        return p;
    }


    // =====================================================================
    //  Building blocks
    // =====================================================================

    private static StackPanel Column(double maxWidth) => new() { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Stretch }; // all pages share the centred column

    /// <summary>A card: flat black with soft corners.</summary>
    private static FrameworkElement Panel(UIElement child, double padding, double radius) => new Border
        {
            Child = child,
            Padding = new Thickness(padding),
            CornerRadius = new CornerRadius(Math.Max(radius, 22)),
            Background = new SolidColorBrush(Color.FromArgb(255, 14, 14, 14)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 28, 28, 28)),
            BorderThickness = new Thickness(1),
        };



    /// <summary>A settings row: label on the left, control on the right.</summary>
    private static Grid Row(string label, FrameworkElement control, bool divider, double padding = 18)
    {
        var g = new Grid
        {
            Padding = new Thickness(padding, 12, padding - 4, 12),
            BorderBrush = Divider,
            BorderThickness = new Thickness(0, 0, 0, divider ? 1 : 0),
            ColumnSpacing = 12,
        };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        g.Children.Add(text);
        g.Children.Add(control);
        return g;
    }

    /// <summary>A bare on/off switch (the label sits in the row beside it).</summary>
    private ToggleSwitch Switch(bool on, Action<bool> set)
    {
        var t = new ToggleSwitch { IsOn = on, OnContent = "", OffContent = "", MinWidth = 0, Margin = new Thickness(0, -4, -12, -4) };
        t.Toggled += (_, _) =>
        {
            set(t.IsOn);
            RefreshNavStates();
        };
        return t;
    }

    /// <summary>A pill-shaped choice of a few options; the chosen one fills with the accent.</summary>
    private static Border Segmented(string[] items, int selected, Action<int> pick, bool compact = false)
    {
        var grid = new Grid { ColumnSpacing = 4 };
        var buttons = new List<(Border Button, TextBlock Text)>();
        void Paint(int chosen)
        {
            for (int i = 0; i < buttons.Count; i++)
            {
                bool on = i == chosen;
                buttons[i].Button.Background = on ? Accent : Clear;
                buttons[i].Text.Foreground = on ? AccentInk : Dim;
                buttons[i].Text.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
        for (int i = 0; i < items.Length; i++)
        {
            int index = i;
            grid.ColumnDefinitions.Add(compact ? new ColumnDefinition { Width = GridLength.Auto } : new ColumnDefinition());
            var text = new TextBlock { Text = items[i], FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center };
            var b = new Border { Child = text, CornerRadius = new CornerRadius(8), Padding = new Thickness(compact ? 16 : 6, 8, compact ? 16 : 6, 8), Background = Clear };
            b.Tapped += (_, _) =>
            {
                Paint(index);
                pick(index);
            };
            Grid.SetColumn(b, i);
            grid.Children.Add(b);
            buttons.Add((b, text));
        }
        Paint(selected);
        return new Border
        {
            Child = grid,
            Padding = new Thickness(4),
            CornerRadius = new CornerRadius(12),
            Background = compact ? new SolidColorBrush(Color.FromArgb(64, 0, 0, 0)) : Card,
            BorderBrush = compact ? Clear : Divider,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = compact ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
        };
    }

    private static TextBlock Caps(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 11,
        FontWeight = FontWeights.SemiBold,
        Foreground = Faint,
        CharacterSpacing = 80,
        Margin = new Thickness(4, 14, 0, 2),
    };

    private static TextBlock Note(string text) => new()
    {
        Text = text,
        Foreground = Faint,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(4, 6, 0, 0),
    };

    private static Color Hex(string hex) => Color.FromArgb(255,
        Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16));

    private static LinearGradientBrush Gradient(string from, string to) => new()
    {
        StartPoint = new Point(0, 0),
        EndPoint = new Point(1, 1),
        GradientStops = { new GradientStop { Color = Hex(from), Offset = 0 }, new GradientStop { Color = Hex(to), Offset = 1 } },
    };

    private static bool SafeStartsWithWindows()
    {
        try { return AppSettings.StartsWithWindows; }
        catch { return false; }
    }
}
