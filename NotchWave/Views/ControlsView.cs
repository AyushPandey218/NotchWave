using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Devices.Radios;
using Windows.UI;
using NotchWave.Audio;

namespace NotchWave.Views;

/// <summary>
/// The notch's Controls tab: volume and brightness sliders, then four tiles —
/// Wi-Fi, Bluetooth, the microphone and the sound output (tap to switch to the next).
/// Everything is read fresh each time the tab is shown.
/// </summary>
internal sealed class ControlsView : StackPanel
{
    private static readonly SolidColorBrush TileOff = new(Color.FromArgb(22, 255, 255, 255));
    private static readonly SolidColorBrush TileOn = new(Color.FromArgb(255, 0xC8, 0xFF, 0x3E));
    private static readonly SolidColorBrush InkOn = new(Color.FromArgb(255, 10, 10, 10));

    private readonly DispatcherQueue ui;
    private readonly NotchSlider volume = new(), brightness = new();
    private readonly TextBlock volumeText, brightnessText, volumeIcon;
    private readonly Grid brightnessRow;
    private readonly (Border Tile, FontIcon Icon, TextBlock Label, TextBlock State) wifi, bluetooth, mic, output;
    private Radio? wifiRadio, bluetoothRadio;
    private bool radiosAsked;

    public ControlsView()
    {
        ui = DispatcherQueue.GetForCurrentThread();
        Spacing = 6;

        // ----- sliders -----
        volumeIcon = Icon("");
        volumeText = Percent();
        var volumeRow = SliderRow(volumeIcon, volume, volumeText);
        volumeIcon.Tapped += (_, e) =>
        {
            e.Handled = true;
            AudioControl.MasterMuted = !AudioControl.MasterMuted; // tap the speaker to mute
            ShowVolume();
        };
        volume.Changed += v =>
        {
            AudioControl.MasterVolume = (float)v;
            if (AudioControl.MasterMuted && v > 0) AudioControl.MasterMuted = false;
            ShowVolume();
        };

        brightnessText = Percent();
        brightnessRow = SliderRow(Icon(""), brightness, brightnessText);
        brightnessRow.Visibility = Visibility.Collapsed; // until a screen says it can
        brightness.Changed += v =>
        {
            int p = (int)Math.Round(v * 100);
            Native.Brightness.Set(p);
            brightnessText.Text = $"{p}%";
        };

        Children.Add(volumeRow);
        Children.Add(brightnessRow);

        // ----- tiles -----
        wifi = Tile("", "Wi-Fi", () => _ = Toggle(wifiRadio));
        bluetooth = Tile("", "Bluetooth", () => _ = Toggle(bluetoothRadio));
        mic = Tile("", "Microphone", () =>
        {
            if (AudioControl.MicMuted is bool muted) AudioControl.MicMuted = !muted;
            ShowMic();
        });
        output = Tile("", "Output", NextOutput);
        var tiles = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        int col = 0;
        foreach (var t in new[] { wifi, bluetooth, mic, output })
        {
            tiles.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(t.Tile, col++);
            tiles.Children.Add(t.Tile);
        }
        Children.Add(tiles);
    }

    /// <summary>Reads everything again (each time the tab opens).</summary>
    public void Refresh()
    {
        ShowVolume();
        ShowMic();
        ShowOutput();
        _ = ShowRadios();
        Task.Run(() =>
        {
            int? level = Native.Brightness.Get(); // WMI / DDC: slow, so off the UI thread
            ui.TryEnqueue(() =>
            {
                brightnessRow.Visibility = level == null ? Visibility.Collapsed : Visibility.Visible;
                if (level is int l)
                {
                    brightness.Value = l / 100.0;
                    brightnessText.Text = $"{l}%";
                }
            });
        });
    }

    // ----- volume, mic, output -----

    private void ShowVolume()
    {
        float v = AudioControl.MasterVolume;
        bool muted = AudioControl.MasterMuted;
        volume.Value = v;
        volumeText.Text = muted ? "Muted" : $"{Math.Round(v * 100)}%";
        volumeIcon.Text = muted ? "" : v < 0.01 ? "" : v < 0.34 ? "" : v < 0.67 ? "" : "";
    }

    private void ShowMic()
    {
        bool? muted = AudioControl.MicMuted;
        Paint(mic, on: muted == false, state: muted == null ? "None" : muted.Value ? "Muted" : "On");
        mic.Icon.Glyph = muted == true ? "" : "";
    }

    private void ShowOutput()
    {
        var current = AudioControl.Outputs().FirstOrDefault(o => o.IsDefault);
        Paint(output, on: false, state: Short(current?.Name ?? "None"));
    }

    private void NextOutput()
    {
        var all = AudioControl.Outputs();
        if (all.Count < 2) return;
        int i = all.FindIndex(o => o.IsDefault);
        AudioControl.SetDefault(all[(i + 1) % all.Count].Id);
        ShowOutput();
        ShowVolume(); // each device has its own volume
    }

    /// <summary>"Speakers (Realtek(R) Audio)" → "Speakers".</summary>
    private static string Short(string name)
    {
        int cut = name.IndexOf(" (", StringComparison.Ordinal);
        string s = cut > 0 ? name[..cut] : name;
        return s.Length > 12 ? s[..11] + "…" : s;
    }

    // ----- Wi-Fi and Bluetooth (Windows' own radio switches) -----

    private async Task ShowRadios()
    {
        try
        {
            if (!radiosAsked)
            {
                radiosAsked = true;
                await Radio.RequestAccessAsync();
                foreach (var r in await Radio.GetRadiosAsync())
                {
                    if (r.Kind == RadioKind.WiFi) wifiRadio ??= r;
                    else if (r.Kind == RadioKind.Bluetooth) bluetoothRadio ??= r;
                    r.StateChanged += (_, _) => ui.TryEnqueue(PaintRadios);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"controls: radios: {ex.Message}");
        }
        PaintRadios();
    }

    private void PaintRadios()
    {
        Paint(wifi, wifiRadio?.State == RadioState.On, wifiRadio == null ? "None" : wifiRadio.State == RadioState.On ? "On" : "Off");
        Paint(bluetooth, bluetoothRadio?.State == RadioState.On, bluetoothRadio == null ? "None" : bluetoothRadio.State == RadioState.On ? "On" : "Off");
    }

    private async Task Toggle(Radio? radio)
    {
        if (radio == null) return;
        try
        {
            await radio.SetStateAsync(radio.State == RadioState.On ? RadioState.Off : RadioState.On);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"controls: couldn't switch {radio.Kind}: {ex.Message}");
        }
        PaintRadios();
    }

    // ----- parts -----

    private static Grid SliderRow(FrameworkElement icon, NotchSlider slider, TextBlock text)
    {
        var row = new Grid { ColumnSpacing = 10, Height = 30 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        Grid.SetColumn(slider, 1);
        Grid.SetColumn(text, 2);
        row.Children.Add(icon);
        row.Children.Add(slider);
        row.Children.Add(text);
        return row;
    }

    private static TextBlock Icon(string glyph) => new()
    {
        Text = glyph,
        FontFamily = Theme.Icons,
        FontSize = 16,
        Foreground = Theme.White,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    private static TextBlock Percent() => new()
    {
        FontSize = 12,
        Foreground = Theme.Dim,
        VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Right,
        HorizontalAlignment = HorizontalAlignment.Right,
    };

    private static (Border, FontIcon, TextBlock, TextBlock) Tile(string glyph, string label, Action tap)
    {
        var icon = new FontIcon { Glyph = glyph, FontFamily = Theme.Icons, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Left };
        var name = new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        var state = new TextBlock { FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis };
        var stack = new StackPanel();
        stack.Children.Add(icon);
        stack.Children.Add(name);
        stack.Children.Add(state);
        var tile = new Border { Child = stack, CornerRadius = new CornerRadius(14), Padding = new Thickness(10, 9, 8, 8), Background = TileOff };
        tile.Tapped += (_, e) =>
        {
            e.Handled = true;
            tap();
        };
        return (tile, icon, name, state);
    }

    private static void Paint((Border Tile, FontIcon Icon, TextBlock Label, TextBlock State) t, bool on, string state)
    {
        t.Tile.Background = on ? TileOn : TileOff;
        var ink = on ? InkOn : Theme.White;
        t.Icon.Foreground = ink;
        t.Label.Foreground = ink;
        t.State.Foreground = on ? new SolidColorBrush(Color.FromArgb(190, 10, 10, 10)) : Theme.Dim;
        t.State.Text = state;
    }
}
