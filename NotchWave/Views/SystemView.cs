using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using NotchWave.Native;

namespace NotchWave.Views;

/// <summary>
/// The System tab: four tiles — CPU, GPU, memory and network — each with its number now and
/// a little graph of the last minute. It only reads the PC while it's on screen.
/// </summary>
internal sealed class SystemView : StackPanel
{
    private sealed class Tile
    {
        public required TextBlock Value;
        public required TextBlock Detail;
        public required Polyline Graph;
        public required Canvas Area;
        public required Grid Inside;  // the tile's content
    }

    private const double TileH = 84, GraphH = 26;
    private static readonly SolidColorBrush Lime = new(Color.FromArgb(255, 0xC8, 0xFF, 0x3E));

    private readonly SystemStats stats = new();
    private readonly DispatcherQueueTimer timer;
    private readonly Tile cpu, gpu, memory, network;
    private readonly ScaleTransform memoryFill = new() { ScaleX = 0 };

    public SystemView()
    {
        Spacing = 8;
        Children.Add(new TextBlock { Text = "System", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.White, Margin = new Thickness(2, 0, 0, 0) });

        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TileH) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TileH) });
        cpu = AddTile(grid, 0, 0, "", "CPU");
        gpu = AddTile(grid, 1, 0, "", "GPU");
        memory = AddTile(grid, 0, 1, "", "Memory");
        network = AddTile(grid, 1, 1, "", "Network");

        // Memory gets a filling bar instead of a graph.
        memory.Graph.Visibility = Visibility.Collapsed;
        var bar = new Grid { Height = 5, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4) };
        bar.Children.Add(new Border { Background = Theme.Track, CornerRadius = new CornerRadius(2.5) });
        bar.Children.Add(new Border { Background = Lime, CornerRadius = new CornerRadius(2.5), RenderTransform = memoryFill, RenderTransformOrigin = new Point(0, 0.5) });
        memory.Area.Children.Clear();
        memory.Inside.Children.Add(bar); // (not via .Parent: WinUI only sets that once it's on screen)

        Children.Add(grid);

        timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += (_, _) => Tick();
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => { if (Visibility == Visibility.Visible) Start(); else timer.Stop(); });
        Unloaded += (_, _) => timer.Stop();
    }

    private static Tile AddTile(Grid grid, int column, int row, string glyph, string name)
    {
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        head.Children.Add(new FontIcon { Glyph = glyph, FontFamily = Theme.Icons, FontSize = 11, Foreground = Theme.Dim });
        head.Children.Add(new TextBlock { Text = name, FontSize = 11, Foreground = Theme.Dim });

        var value = new TextBlock { Text = "—", FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Theme.White, Margin = new Thickness(0, 2, 0, 0) };
        var detail = new TextBlock { FontSize = 10, Foreground = Theme.Faint, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6, 0, 0, 3) };
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(value);
        line.Children.Add(detail);

        var graph = new Polyline { Stroke = Lime, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round };
        var area = new Canvas { Height = GraphH, VerticalAlignment = VerticalAlignment.Bottom };
        area.Children.Add(graph);

        var inside = new Grid();
        var text = new StackPanel();
        text.Children.Add(head);
        text.Children.Add(line);
        inside.Children.Add(text);
        inside.Children.Add(area);

        var tile = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255)),
            Padding = new Thickness(12, 8, 12, 6),
            Child = inside,
        };
        Grid.SetColumn(tile, column);
        Grid.SetRow(tile, row);
        grid.Children.Add(tile);
        return new Tile { Value = value, Detail = detail, Graph = graph, Area = area, Inside = inside };
    }

    /// <summary>The notch opened on this tab: read straight away.</summary>
    public void Refresh() => Start();

    private void Start()
    {
        if (Visibility != Visibility.Visible) return;
        Tick();
        timer.Start();
    }

    private void Tick()
    {
        stats.Sample();

        cpu.Value.Text = double.IsNaN(stats.CpuNow) ? "—" : $"{stats.CpuNow:0}%";
        cpu.Detail.Text = $"{Environment.ProcessorCount} threads";
        Draw(cpu, stats.Cpu, 100);

        if (stats.GpuAvailable)
        {
            gpu.Value.Text = double.IsNaN(stats.GpuNow) ? "—" : $"{stats.GpuNow:0}%";
            gpu.Detail.Text = "3D";
            Draw(gpu, stats.Gpu, 100);
        }
        else
        {
            gpu.Value.Text = "—";
            gpu.Detail.Text = "not available";
        }

        if (stats.MemoryTotal > 0)
        {
            double gb = 1024.0 * 1024 * 1024;
            memory.Value.Text = $"{stats.MemoryUsed / gb:0.0} GB";
            memory.Detail.Text = $"of {stats.MemoryTotal / gb:0} GB";
            memoryFill.ScaleX = stats.MemoryUsed / stats.MemoryTotal;
        }

        network.Value.Text = double.IsNaN(stats.DownNow) ? "—" : "↓ " + Speed(stats.DownNow);
        network.Detail.Text = double.IsNaN(stats.UpNow) ? "" : "↑ " + Speed(stats.UpNow);
        Draw(network, stats.Down, Math.Max(64 * 1024, stats.Down.DefaultIfEmpty(0).Max()));
    }

    private static string Speed(double bytesPerSecond) =>
        bytesPerSecond >= 1024 * 1024 ? $"{bytesPerSecond / (1024 * 1024):0.0} MB/s"
        : bytesPerSecond >= 1024 ? $"{bytesPerSecond / 1024:0} KB/s"
        : $"{bytesPerSecond:0} B/s";

    /// <summary>The last minute as a line along the bottom of the tile.</summary>
    private static void Draw(Tile tile, Queue<double> values, double max)
    {
        double w = tile.Area.ActualWidth;
        if (w <= 0 || values.Count < 2) return;
        var points = new PointCollection();
        int i = 0, n = values.Count;
        double step = w / (SystemStats.History - 1);
        double start = w - (n - 1) * step; // newest on the right
        foreach (var v in values)
        {
            points.Add(new Point(start + i * step, GraphH - 2 - Math.Clamp(v / max, 0, 1) * (GraphH - 4)));
            i++;
        }
        tile.Graph.Points = points;
    }
}
