using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Gaming.Input;

namespace NotchWave.Native;

/// <summary>
/// Says when earbuds, headphones or a game controller connect, with their battery:
///   • Bluetooth: Windows' own battery reading for the device (the number in
///     Settings → Bluetooth & devices), found on the device's PnP nodes by container;
///   • controllers: the Windows.Gaming.Input battery report (Xbox and most others).
/// Devices already connected when NotchWave starts aren't announced.
/// Events arrive on the UI thread: glyph, name, battery percent (null if unknown).
/// </summary>
internal sealed class DeviceBatteryWatch : IDisposable
{
    // DEVPKEY_Bluetooth_Battery: the battery level Windows shows for Bluetooth devices.
    private const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
    private const string ContainerKey = "System.Devices.Aep.ContainerId";
    private const string Headphones = "", Controller = "", BluetoothGlyph = "";

    private readonly DispatcherQueue ui;
    private readonly List<DeviceWatcher> watchers = new();
    private readonly DateTime started = DateTime.Now;
    private readonly HashSet<string> announced = new();

    public event Action<string, string, int?>? Connected;

    public DeviceBatteryWatch(DispatcherQueue ui)
    {
        this.ui = ui;
        try
        {
            Watch(BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
            Watch(BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"battery: no Bluetooth watch: {ex.Message}");
        }
        try
        {
            RawGameController.RawGameControllerAdded += OnController;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"battery: no controller watch: {ex.Message}");
        }
    }

    // ----- Bluetooth -----

    private void Watch(string selector)
    {
        var watcher = DeviceInformation.CreateWatcher(selector, new[] { ContainerKey }, DeviceInformationKind.AssociationEndpoint);
        bool ready = false; // devices connected before we started aren't news
        watcher.EnumerationCompleted += (_, _) => ready = true;
        watcher.Added += (w, info) =>
        {
            if (!ready) { lock (announced) announced.Add(info.Id); return; }
            _ = Announce(info);
        };
        watcher.Removed += (_, update) => { lock (announced) announced.Remove(update.Id); };
        watcher.Start();
        watchers.Add(watcher);
    }

    private async Task Announce(DeviceInformation info)
    {
        lock (announced) { if (!announced.Add(info.Id)) return; }
        try
        {
            // Windows fills in the battery a moment after the connection.
            int? percent = null;
            for (int attempt = 0; attempt < 4 && percent == null; attempt++)
            {
                await Task.Delay(attempt == 0 ? 2000 : 2500);
                percent = await Battery(info);
            }
            string name = string.IsNullOrWhiteSpace(info.Name) ? "Bluetooth device" : info.Name;
            ui.TryEnqueue(() => Connected?.Invoke(GlyphFor(name), name, percent));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"battery: {ex.Message}");
        }
    }

    private static async Task<int?> Battery(DeviceInformation info)
    {
        if (!info.Properties.TryGetValue(ContainerKey, out object? container) || container is not Guid id) return null;
        var nodes = await DeviceInformation.FindAllAsync(
            $"System.Devices.ContainerId:=\"{{{id}}}\"", new[] { BatteryKey }, DeviceInformationKind.Device);
        foreach (var node in nodes)
        {
            if (node.Properties.TryGetValue(BatteryKey, out object? value) && value != null)
            {
                return Convert.ToInt32(value);
            }
        }
        return null;
    }

    private static string GlyphFor(string name)
    {
        string n = name.ToLowerInvariant();
        string[] audio = { "bud", "pod", "head", "phone", "ear", "audio", "speaker", "sound", "jbl", "boat", "sony", "bose", "wh-", "wf-", "nothing", "oneplus" };
        string[] pads = { "controller", "gamepad", "dualsense", "dualshock", "xbox", "joy-con", "pro controller" };
        if (pads.Any(n.Contains)) return Controller;
        return audio.Any(n.Contains) ? Headphones : BluetoothGlyph;
    }

    // ----- game controllers -----

    private void OnController(object? sender, RawGameController controller)
    {
        if (DateTime.Now - started < TimeSpan.FromSeconds(5)) return; // already plugged in at start
        _ = Task.Run(async () =>
        {
            await Task.Delay(1500); // the first battery report takes a moment
            int? percent = null;
            try
            {
                var report = controller.TryGetBatteryReport();
                if (report?.RemainingCapacityInMilliwattHours is int left && report.FullChargeCapacityInMilliwattHours is int full && full > 0)
                {
                    percent = (int)Math.Round(left * 100.0 / full);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"battery: controller: {ex.Message}");
            }
            string name = string.IsNullOrWhiteSpace(controller.DisplayName) ? "Controller" : controller.DisplayName;
            ui.TryEnqueue(() => Connected?.Invoke(Controller, name, percent));
        });
    }

    public void Dispose()
    {
        foreach (var w in watchers)
        {
            try { w.Stop(); } catch { }
        }
        try { RawGameController.RawGameControllerAdded -= OnController; } catch { }
    }
}
