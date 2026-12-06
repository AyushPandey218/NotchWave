using Microsoft.UI.Dispatching;

namespace NotchWave.Tools;

/// <summary>
/// The timer and stopwatch that live in the notch. One at a time: starting one
/// replaces the other. Shared by the notch, the tray menu and the main window.
/// </summary>
public sealed class ClockTool
{
    public enum Kind { None, Timer, Stopwatch }

    public static ClockTool Shared { get; } = new();

    public Kind Mode { get; private set; }
    public bool Running { get; private set; }

    /// <summary>Fires a few times a second while running, and on every start, pause and stop.</summary>
    public event Action? Changed;

    /// <summary>A timer reached zero.</summary>
    public event Action? Finished;

    private TimeSpan length;      // the timer's full time
    private TimeSpan banked;      // time counted before the last pause
    private DateTime since;       // when it last started running
    private DispatcherQueueTimer? tick;

    public TimeSpan Elapsed => banked + (Running ? DateTime.UtcNow - since : TimeSpan.Zero);
    public TimeSpan Remaining => length - Elapsed > TimeSpan.Zero ? length - Elapsed : TimeSpan.Zero;

    /// <summary>What the notch shows: time left for a timer, time so far for a stopwatch.</summary>
    public string Display => Mode == Kind.Timer ? Format(Remaining, roundUp: true) : Format(Elapsed, roundUp: false);

    public void StartTimer(TimeSpan time)
    {
        Mode = Kind.Timer;
        length = time;
        Begin();
    }

    public void StartStopwatch()
    {
        Mode = Kind.Stopwatch;
        Begin();
    }

    public void PauseResume()
    {
        if (Mode == Kind.None) return;
        if (Running)
        {
            banked = Elapsed;
            Running = false;
            tick?.Stop();
        }
        else
        {
            since = DateTime.UtcNow;
            Running = true;
            tick?.Start();
        }
        Changed?.Invoke();
    }

    public void Stop()
    {
        Mode = Kind.None;
        Running = false;
        tick?.Stop();
        Changed?.Invoke();
    }

    private void Begin()
    {
        banked = TimeSpan.Zero;
        since = DateTime.UtcNow;
        Running = true;
        if (tick == null)
        {
            tick = DispatcherQueue.GetForCurrentThread().CreateTimer();
            tick.Interval = TimeSpan.FromMilliseconds(250);
            tick.Tick += (_, _) => Tick();
        }
        tick.Start();
        Changed?.Invoke();
    }

    private void Tick()
    {
        if (Mode == Kind.Timer && Running && Remaining <= TimeSpan.Zero)
        {
            Stop();
            Finished?.Invoke();
            return;
        }
        Changed?.Invoke();
    }

    private static string Format(TimeSpan t, bool roundUp)
    {
        // A timer shows 0:01 until it really ends; a stopwatch counts whole seconds up.
        int s = roundUp ? (int)Math.Ceiling(t.TotalSeconds) : (int)Math.Floor(t.TotalSeconds);
        return s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
    }
}
