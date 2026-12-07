using System.Diagnostics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;
using Windows.UI;

namespace NotchWave.Views;

/// <summary>
/// The Apps tab: up to eight apps, files, folders or websites, pinned on the Notch page,
/// each a tile with its own icon (a website's own icon, fetched once and kept). Click one and it opens.
/// </summary>
internal sealed class LauncherView : StackPanel
{
    public const int Max = 8;
    private const int Columns = 4;
    private static readonly SolidColorBrush Chip = new(Color.FromArgb(18, 255, 255, 255));

    private readonly Grid grid;
    private readonly TextBlock empty;
    private List<string> items = new();

    private static readonly HttpClient Http = CreateClient();
    private static readonly string IconFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NotchWave", "Icons");

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersion.UserAgent);
        return client;
    }

    /// <summary>Something was opened (the notch can close).</summary>
    public event Action? Launched;

    public LauncherView()
    {
        Spacing = 8;
        Children.Add(new TextBlock { Text = "Quick launch", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.White, Margin = new Thickness(2, 0, 0, 0) });
        grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        for (int c = 0; c < Columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(72) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(72) });
        Children.Add(grid);
        empty = new TextBlock
        {
            Text = "Nothing pinned yet. Add apps, folders and websites on NotchWave's Notch page.",
            FontSize = 12,
            Foreground = Theme.Faint,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 4, 2, 0),
            Visibility = Visibility.Collapsed,
        };
        Children.Add(empty);
    }

    /// <summary>What's pinned (the setting).</summary>
    public void SetItems(IEnumerable<string> pinned)
    {
        var next = pinned.Take(Max).ToList();
        if (next.SequenceEqual(items) && grid.Children.Count == next.Count) return;
        items = next;
        grid.Children.Clear();
        for (int i = 0; i < items.Count; i++)
        {
            var tile = Tile(items[i]);
            Grid.SetColumn(tile, i % Columns);
            Grid.SetRow(tile, i / Columns);
            grid.Children.Add(tile);
        }
        empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Border Tile(string item)
    {
        var well = new Border { Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center };
        LoadIcon(well, item);
        var name = new TextBlock
        {
            Text = NameOf(item),
            FontSize = 11,
            Foreground = Theme.White,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(6, 6, 6, 0),
        };
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(well);
        stack.Children.Add(name);
        var tile = new Border { CornerRadius = new CornerRadius(14), Background = Chip, Child = stack };
        ToolTipService.SetToolTip(tile, item);
        tile.PointerEntered += (_, _) => tile.Background = Theme.Hover;
        tile.PointerExited += (_, _) => tile.Background = Chip;
        tile.Tapped += (_, e) =>
        {
            e.Handled = true;
            if (Open(item)) Launched?.Invoke();
        };
        return tile;
    }

    /// <summary>Opens a pinned item the way a double-click in Explorer would.</summary>
    public static bool Open(string item)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Resolve(item)) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"launcher: couldn't open {item}: {ex.Message}");
            return false;
        }
    }

    /// <summary>"%USERPROFILE%\Downloads" and "calc.exe" made into real paths; web and settings links as they are.</summary>
    public static string Resolve(string item)
    {
        string e = Environment.ExpandEnvironmentVariables(item.Trim());
        if (IsLink(e) || Path.IsPathRooted(e)) return e;
        foreach (string dir in new[] { Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.Windows) })
        {
            string candidate = Path.Combine(dir, e);
            if (File.Exists(candidate)) return candidate;
        }
        return e;
    }

    /// <summary>A link ("https://…", "ms-settings:"), not a file ("C:\…").</summary>
    public static bool IsLink(string s)
    {
        int colon = s.IndexOf(':');
        return colon > 1 && !s.StartsWith(@"\\", StringComparison.Ordinal);
    }

    /// <summary>A short name for a tile: the app's own name, the folder's name, or the website.</summary>
    public static string NameOf(string item)
    {
        string path = Resolve(item);
        if (IsLink(path))
        {
            if (path.StartsWith("ms-settings", StringComparison.OrdinalIgnoreCase)) return "Settings";
            try { return new Uri(path).Host.Replace("www.", ""); } catch { return path; }
        }
        if (Directory.Exists(path)) return new DirectoryInfo(path).Name;
        try
        {
            string? described = Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) ? FileVersionInfo.GetVersionInfo(path).FileDescription : null;
            if (!string.IsNullOrWhiteSpace(described))
            {
                foreach (string prefix in new[] { "Windows ", "Microsoft " })
                    if (described.StartsWith(prefix, StringComparison.Ordinal)) described = described[prefix.Length..];
                return described.Trim();
            }
        }
        catch { }
        return Path.GetFileNameWithoutExtension(path);
    }

    /// <summary>The icon Explorer would show; a symbol for links.</summary>
    private static async void LoadIcon(Border well, string item)
    {
        try
        {
            string path = Resolve(item);
            if (IsLink(path))
            {
                bool settings = path.StartsWith("ms-settings", StringComparison.OrdinalIgnoreCase);
                well.Child = Glyph(settings ? "\uE713" : "\uE774"); // a globe until the site's icon arrives
                if (settings) return;
                var icon = await SiteIcon(path);
                if (icon != null) well.Child = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(8), Background = new ImageBrush { ImageSource = icon, Stretch = Stretch.UniformToFill } };
                return;
            }
            StorageItemThumbnail? thumb = null;
            if (Directory.Exists(path)) thumb = await (await StorageFolder.GetFolderFromPathAsync(path)).GetThumbnailAsync(ThumbnailMode.SingleItem, 64);
            else if (File.Exists(path)) thumb = await (await StorageFile.GetFileFromPathAsync(path)).GetThumbnailAsync(ThumbnailMode.SingleItem, 64);
            if (thumb == null)
            {
                well.Child = Glyph("\uE8A5");
                return;
            }
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(thumb);
            well.Child = new Image { Source = bitmap, Width = 32, Height = 32 };
        }
        catch
        {
            well.Child = Glyph("\uE8A5");
        }
    }

    /// <summary>
    /// A website's own icon: its big touch icon if it has one, else its favicon (asked of the
    /// site, then of Google's favicon service). Kept on disk, so each site is fetched once.
    /// </summary>
    private static async Task<BitmapImage?> SiteIcon(string url)
    {
        Uri uri;
        try { uri = new Uri(url); } catch { return null; }
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        string host = uri.Host;
        string kept = Path.Combine(IconFolder, string.Concat(host.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_')) + ".img");
        if (File.Exists(kept))
        {
            var known = await Decode(await File.ReadAllBytesAsync(kept));
            if (known != null) return known;
        }
        string[] candidates =
        {
            $"https://{host}/apple-touch-icon.png",
            $"https://{host}/favicon.ico",
            $"https://www.google.com/s2/favicons?domain={Uri.EscapeDataString(host)}&sz=128",
        };
        foreach (string candidate in candidates)
        {
            try
            {
                using var response = await Http.GetAsync(candidate);
                if (!response.IsSuccessStatusCode) continue;
                string type = response.Content.Headers.ContentType?.MediaType ?? "";
                // Some sites answer a missing icon with a web page, and SVG won't draw here.
                if (!type.StartsWith("image/", StringComparison.OrdinalIgnoreCase) || type.Contains("svg", StringComparison.OrdinalIgnoreCase)) continue;
                byte[] data = await response.Content.ReadAsByteArrayAsync();
                if (data.Length < 100) continue;
                var image = await Decode(data);
                if (image == null) continue;
                Directory.CreateDirectory(IconFolder);
                await File.WriteAllBytesAsync(kept, data);
                return image;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"launcher: no icon from {candidate}: {ex.Message}");
            }
        }
        return null;
    }

    private static async Task<BitmapImage?> Decode(byte[] data)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(data);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            return bitmap;
        }
        catch
        {
            return null; // not a picture Windows can read
        }
    }

    private static FontIcon Glyph(string glyph) => new() { Glyph = glyph, FontFamily = Theme.Icons, FontSize = 22, Foreground = Theme.White };
}
