using System.Diagnostics;

namespace RailWerkz.Core.Time;

/// The frame clock: seconds since the last frame, and since start.
public static class Time
{
    private static readonly Stopwatch Watch = Stopwatch.StartNew();
    private static double _last;

    /// Seconds since the last frame, held to a tenth of a second so a hitch doesn't jump.
    public static float RealDelta { get; private set; }

    /// Seconds since start, unscaled.
    public static double Now => Watch.Elapsed.TotalSeconds;

    public static void Tick()
    {
        var now = Watch.Elapsed.TotalSeconds;
        RealDelta = (float)Math.Clamp(now - _last, 0.0, 0.1);
        _last = now;
    }
}
