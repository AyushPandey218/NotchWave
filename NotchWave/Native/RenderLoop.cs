using Microsoft.UI.Xaml.Media;

namespace NotchWave.Native;

/// <summary>
/// Calls <see cref="Tick"/> once per screen refresh, in step with the display
/// (60, 120, 144 Hz…), instead of on a timer that drifts against it. A timer's
/// frames land unevenly between refreshes, which shows as judder and flicker on
/// big moving pictures like the blurred cover behind the desktop scenes.
/// </summary>
internal sealed class RenderLoop
{
    private bool running;
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private double lastTick = double.NegativeInfinity;

    public event Action? Tick;

    public bool IsRunning => running;

    public void Start()
    {
        if (running) return;
        running = true;
        CompositionTarget.Rendering += OnRendering;
    }

    public void Stop()
    {
        if (!running) return;
        running = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, object e)
    {
        // The Effects setting may cap the frame rate (Balanced 60, Light 30).
        double cap = Motion.MaxFps;
        double now = clock.Elapsed.TotalSeconds;
        if (cap > 0 && now - lastTick < 1 / cap - 0.002) return;
        lastTick = now;
        Tick?.Invoke();
    }
}
