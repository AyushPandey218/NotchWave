using System.Globalization;
using Microsoft.UI.Dispatching;
using NotchWave.Settings;

namespace NotchWave.Tools;

/// <summary>
/// Alarms set from the notch or the main window: a time of day that rings once,
/// with a chime and a note in the notch, then goes away. They're saved with the
/// settings, so they survive a restart. One that was missed while the PC slept
/// rings if it's less than ten minutes late, and is dropped otherwise.
/// </summary>
public sealed class AlarmTool
{
    public static AlarmTool Shared { get; } = new();

    private static readonly TimeSpan MissedGrace = TimeSpan.FromMinutes(10);

    private readonly List<(TimeSpan At, DateTime Next)> alarms = new();
    private AppSettings? settings;
    private DispatcherQueueTimer? tick;

    /// <summary>An alarm was added, removed or rang.</summary>
    public event Action? Changed;

    /// <summary>An alarm's time came (it's already removed).</summary>
    public event Action<TimeSpan>? Ringing;

    /// <summary>The alarms, soonest first.</summary>
    public IReadOnlyList<TimeSpan> Alarms => alarms.OrderBy(a => a.Next).Select(a => a.At).ToList();

    /// <summary>Reads the saved alarms and starts watching the clock. Call once, on the UI thread.</summary>
    public void Attach(AppSettings appSettings)
    {
        settings = appSettings;
        alarms.Clear();
        foreach (string saved in appSettings.Alarms)
        {
            if (TimeSpan.TryParseExact(saved, @"hh\:mm", CultureInfo.InvariantCulture, out var at) && alarms.All(a => a.At != at))
                alarms.Add((at, NextOf(at)));
        }
        tick ??= DispatcherQueue.GetForCurrentThread().CreateTimer();
        tick.Interval = TimeSpan.FromSeconds(1);
        tick.Tick += (_, _) => Check();
        tick.Start();
    }

    public void Add(TimeSpan at)
    {
        at = new TimeSpan(at.Hours, at.Minutes, 0);
        if (alarms.Any(a => a.At == at)) return;
        alarms.Add((at, NextOf(at)));
        Save();
        Changed?.Invoke();
    }

    public void Remove(TimeSpan at)
    {
        if (alarms.RemoveAll(a => a.At == at) == 0) return;
        Save();
        Changed?.Invoke();
    }

    /// <summary>"7:30 AM".</summary>
    public static string Format(TimeSpan at) => (DateTime.Today + at).ToString("h:mm tt", CultureInfo.InvariantCulture);

    /// <summary>"in 8 h 15 min", "in 5 min".</summary>
    public static string Until(TimeSpan at)
    {
        var left = NextOf(at) - DateTime.Now;
        int minutes = Math.Max(1, (int)Math.Ceiling(left.TotalMinutes));
        return minutes >= 60 ? $"in {minutes / 60} h {minutes % 60} min" : $"in {minutes} min";
    }

    private static DateTime NextOf(TimeSpan at)
    {
        var today = DateTime.Today + at;
        return today > DateTime.Now ? today : today.AddDays(1);
    }

    private void Check()
    {
        var now = DateTime.Now;
        var due = alarms.Where(a => now >= a.Next).ToList();
        if (due.Count == 0) return;
        foreach (var a in due) alarms.Remove(a);
        Save();
        foreach (var a in due)
        {
            if (now - a.Next < MissedGrace) Ringing?.Invoke(a.At);
        }
        Changed?.Invoke();
    }

    private void Save()
    {
        if (settings == null) return;
        settings.Alarms = alarms.OrderBy(a => a.At).Select(a => a.At.ToString(@"hh\:mm", CultureInfo.InvariantCulture)).ToList();
        settings.SaveQuietly();
    }
}
