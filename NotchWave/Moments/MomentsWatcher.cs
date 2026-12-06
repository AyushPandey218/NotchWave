using System.Diagnostics;
using System.Management;
using Microsoft.UI.Dispatching;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Windows.System.Power;

namespace NotchWave.Moments;

public enum MomentKind { Volume, Muted, Brightness, Charging }

/// <summary>A short event worth showing in the notch for a moment.</summary>
public sealed record Moment(MomentKind Kind, double Level);

/// <summary>
/// Notices system volume and screen brightness changes and the charger being
/// plugged in, and reports them on the UI thread. Each source can be switched
/// on or off; nothing is recorded.
/// </summary>
public sealed class MomentsWatcher : IDisposable, IMMNotificationClient
{
    private readonly DispatcherQueue ui;
    private MMDeviceEnumerator? devices;
    private MMDevice? speaker;
    private ManagementEventWatcher? brightness;
    private bool levels, charging;
    private double lastVolume = -1;
    private bool lastMuted;

    public event Action<Moment>? Happened;

    public MomentsWatcher(DispatcherQueue ui) => this.ui = ui;

    /// <summary>Volume & brightness levels, and charging, each on or off.</summary>
    public void Configure(bool showLevels, bool showCharging)
    {
        if (showLevels != levels)
        {
            levels = showLevels;
            if (levels) StartLevels();
            else StopLevels();
        }
        if (showCharging != charging)
        {
            charging = showCharging;
            if (charging) PowerManager.PowerSupplyStatusChanged += OnPower;
            else PowerManager.PowerSupplyStatusChanged -= OnPower;
        }
    }

    // ---------- volume ----------

    private void StartLevels()
    {
        try
        {
            devices = new MMDeviceEnumerator();
            devices.RegisterEndpointNotificationCallback(this);
            BindSpeaker();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"moments: no volume events: {ex.Message}");
        }

        try
        {
            // Laptop screens report brightness changes through WMI; desktop monitors usually don't.
            brightness = new ManagementEventWatcher(new ManagementScope(@"root\WMI"),
                new EventQuery("SELECT * FROM WmiMonitorBrightnessEvent"));
            brightness.EventArrived += (_, e) =>
            {
                double level = Convert.ToDouble(e.NewEvent.Properties["Brightness"].Value) / 100.0;
                Raise(new Moment(MomentKind.Brightness, level));
            };
            brightness.Start();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"moments: no brightness events on this PC: {ex.Message}");
            brightness = null;
        }
    }

    private void StopLevels()
    {
        UnbindSpeaker();
        try { devices?.UnregisterEndpointNotificationCallback(this); } catch { }
        devices?.Dispose();
        devices = null;
        try { brightness?.Stop(); } catch { }
        brightness?.Dispose();
        brightness = null;
    }

    private void BindSpeaker()
    {
        UnbindSpeaker();
        if (devices == null) return;
        try
        {
            speaker = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            lastVolume = speaker.AudioEndpointVolume.MasterVolumeLevelScalar;
            lastMuted = speaker.AudioEndpointVolume.Mute;
            speaker.AudioEndpointVolume.OnVolumeNotification += OnVolume;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"moments: no speaker: {ex.Message}");
            speaker = null;
        }
    }

    private void UnbindSpeaker()
    {
        if (speaker == null) return;
        try { speaker.AudioEndpointVolume.OnVolumeNotification -= OnVolume; } catch { }
        speaker.Dispose();
        speaker = null;
    }

    private void OnVolume(AudioVolumeNotificationData data)
    {
        // Ignore repeats (some drivers echo the same value).
        if (Math.Abs(data.MasterVolume - lastVolume) < 0.004 && data.Muted == lastMuted) return;
        lastVolume = data.MasterVolume;
        lastMuted = data.Muted;
        Raise(new Moment(data.Muted ? MomentKind.Muted : MomentKind.Volume, data.MasterVolume));
    }

    // Headphones plugged in, etc.: follow the new default speaker.
    void IMMNotificationClient.OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        if (flow == DataFlow.Render && role == Role.Multimedia) ui.TryEnqueue(BindSpeaker);
    }

    void IMMNotificationClient.OnDeviceStateChanged(string deviceId, DeviceState newState) { }
    void IMMNotificationClient.OnDeviceAdded(string pwstrDeviceId) { }
    void IMMNotificationClient.OnDeviceRemoved(string deviceId) { }
    void IMMNotificationClient.OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }

    // ---------- charging ----------

    private void OnPower(object? sender, object e)
    {
        if (PowerManager.BatteryStatus == BatteryStatus.NotPresent) return;
        if (PowerManager.PowerSupplyStatus != PowerSupplyStatus.NotPresent)
        {
            Raise(new Moment(MomentKind.Charging, PowerManager.RemainingChargePercent / 100.0));
        }
    }

    private void Raise(Moment m) => ui.TryEnqueue(() => Happened?.Invoke(m));

    public void Dispose()
    {
        Configure(false, false);
    }
}
