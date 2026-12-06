using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace NotchWave.Audio;

public sealed record OutputDevice(string Id, string Name, bool IsDefault);

/// <summary>One app's sound: its own volume, mute and level.</summary>
public sealed class AppSound
{
    private readonly AudioSessionControl session;

    internal AppSound(AudioSessionControl session, string name, string? exePath, uint processId)
    {
        this.session = session;
        Name = name;
        ExePath = exePath;
        ProcessId = processId;
    }

    public string Name { get; }
    public string? ExePath { get; }
    public uint ProcessId { get; }
    public string Key => $"{ProcessId}|{Name}";

    public float Volume
    {
        get { try { return session.SimpleAudioVolume.Volume; } catch { return 0; } }
        set { try { session.SimpleAudioVolume.Volume = Math.Clamp(value, 0, 1); } catch { } }
    }

    public bool Muted
    {
        get { try { return session.SimpleAudioVolume.Mute; } catch { return false; } }
        set { try { session.SimpleAudioVolume.Mute = value; } catch { } }
    }

    /// <summary>How loud it is right now, 0..1.</summary>
    public float Peak
    {
        get { try { return session.AudioMeterInformation.MasterPeakValue; } catch { return 0; } }
    }
}

/// <summary>
/// Windows' sound settings, from NotchWave: output devices, the master volume
/// and each app's volume. Uses Windows' own audio APIs; nothing is recorded.
/// </summary>
public static class AudioControl
{
    public static List<OutputDevice> Outputs()
    {
        try
        {
            using var e = new MMDeviceEnumerator();
            string def = e.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia) ? e.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID : "";
            return e.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
                .Select(d => new OutputDevice(d.ID, d.FriendlyName, d.ID == def))
                .OrderBy(d => d.Name)
                .ToList();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"audio: {ex.Message}");
            return new();
        }
    }

    /// <summary>Makes a device the default for everything (music, calls, system sounds).</summary>
    public static bool SetDefault(string id)
    {
        try
        {
            var policy = (IPolicyConfig)new PolicyConfigClient();
            policy.SetDefaultEndpoint(id, 0); // console
            policy.SetDefaultEndpoint(id, 1); // multimedia
            policy.SetDefaultEndpoint(id, 2); // communications
            Marshal.ReleaseComObject(policy);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"audio: couldn't switch output: {ex.Message}");
            return false;
        }
    }

    private static MMDevice? Speaker()
    {
        try
        {
            using var e = new MMDeviceEnumerator();
            return e.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        }
        catch
        {
            return null;
        }
    }

    public static float MasterVolume
    {
        get { using var d = Speaker(); return d?.AudioEndpointVolume.MasterVolumeLevelScalar ?? 0; }
        set { using var d = Speaker(); if (d != null) d.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(value, 0, 1); }
    }

    /// <summary>The speakers' mute.</summary>
    public static bool MasterMuted
    {
        get { using var d = Speaker(); return d?.AudioEndpointVolume.Mute ?? false; }
        set { using var d = Speaker(); if (d != null) d.AudioEndpointVolume.Mute = value; }
    }

    /// <summary>The default microphone's mute; null when there's no microphone.</summary>
    public static bool? MicMuted
    {
        get
        {
            try
            {
                using var e = new MMDeviceEnumerator();
                using var mic = e.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                return mic.AudioEndpointVolume.Mute;
            }
            catch
            {
                return null;
            }
        }
        set
        {
            try
            {
                using var e = new MMDeviceEnumerator();
                using var mic = e.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                mic.AudioEndpointVolume.Mute = value == true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"audio: couldn't mute the mic: {ex.Message}");
            }
        }
    }

    public static float MasterPeak
    {
        get { using var d = Speaker(); return d?.AudioMeterInformation.MasterPeakValue ?? 0; }
    }

    /// <summary>Apps with sound open on the default output, loudest names first.</summary>
    public static List<AppSound> Apps()
    {
        var list = new List<AppSound>();
        try
        {
            var device = Speaker();
            if (device == null) return list;
            var sessions = device.AudioSessionManager.Sessions;
            for (int i = 0; i < sessions.Count; i++)
            {
                var s = sessions[i];
                if (s.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateExpired) continue;
                if (s.IsSystemSoundsSession)
                {
                    list.Add(new AppSound(s, "System sounds", null, 0));
                    continue;
                }
                uint pid = s.GetProcessID;
                string name = s.DisplayName;
                string? exe = null;
                try
                {
                    using var p = Process.GetProcessById((int)pid);
                    exe = p.MainModule?.FileName;
                    string? described = p.MainModule?.FileVersionInfo.FileDescription;
                    if (string.IsNullOrWhiteSpace(name) || name.StartsWith('@')) name = !string.IsNullOrWhiteSpace(described) ? described! : p.ProcessName;
                }
                catch
                {
                    if (string.IsNullOrWhiteSpace(name)) name = $"App {pid}";
                }
                // One row per app, even if it opened several sessions.
                if (list.Any(a => a.ProcessId == pid && pid != 0)) continue;
                list.Add(new AppSound(s, name, exe, pid));
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"audio: {ex.Message}");
        }
        return list;
    }

    // ----- Windows' (undocumented but long-stable) way to change the default device -----

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigClient { }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string id, nint format);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, int defaultFormat, nint format);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, nint endpointFormat, nint mixFormat);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, int defaultPeriod, nint defaultP, nint minP);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, nint period);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, nint mode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, nint mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, nint key, nint value);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, nint key, nint value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
    }
}
