using RailWerkz.Core.Audio;
using RailWerkz.Core.Time;

namespace Highball.World;

/// The world round the camera (the Ambience bank: Tools/Audio/Project/ambience.js), as Run8's Env: played where the camera is while
/// it's outside a cab (the chase and free views), by day (Day: the sun's height, Run8's: its sine ten times over, -1 to 1) and in high
/// summer (Cicada: Run8's days 143 to 221 of the year, by day; Run8 also wants it hot, and the world has no temperature), and in
/// the rain (Rain: how hard, 0 to 1). Each eased to where it's going (Ease a second), so a shower starting or the clock set on fades
/// its sounds in and out; the event fades in as it starts and out as it's let go (its own envelope).
public sealed class AmbienceSounds : IDisposable
{
    private const string Bank = "Ambience";

    /// How far each parameter moves in a second at most.
    private const float Ease = 0.25f;

    private Emitter? _env;
    private bool _bank;
    private float _day, _cicada, _rain;
    private double _at;

    /// Brought up to date for this frame: whether the camera's outside a cab, the way to the sun (a unit vector, y up), and the day it is.
    public void Update(bool outside, float3 sun, int month, int day)
    {
        if (!outside)
        {
            if (_env is not null)
            {
                _env.Dispose();
                _env = null;
            }

            return;
        }

        if (!_bank)
        {
            AudioEngine.LoadBank(Bank);
            _bank = true;
        }

        var made = _env is null;
        if ((_env ??= Emitter.Make("event:/Ambience/Env")) is not { } env)
            return;
        var daylight = Math.Clamp(sun.Y * 10f, -1f, 1f);
        var dayOfYear = new DateTime(2001, Math.Clamp(month, 1, 12), Math.Clamp(day, 1, DateTime.DaysInMonth(2001, Math.Clamp(month, 1, 12)))).DayOfYear;
        var cicada = dayOfYear > 142 && dayOfYear < 222 ? Math.Max(daylight, 0f) : 0f;
        var weather = Highball.Sim.Weather.Now;
        var rain = weather.Raining ? Math.Clamp(weather.Rate, 0f, 1f) : 0f;
        // (Just made: where they are at once, the event's own fade bringing it in.)
        var now = Time.Now;
        var step = made ? float.PositiveInfinity : (float)Math.Clamp(now - _at, 0.0, 1.0) * Ease;
        _at = now;
        _day = Toward(_day, daylight, step);
        _cicada = Toward(_cicada, cicada, step);
        _rain = Toward(_rain, rain, step);
        env.Place(new float3(0f, 0f, 0f), default, new float3(0f, 0f, 1f), new float3(0f, 1f, 0f));
        env.Set("Day", _day);
        env.Set("Cicada", _cicada);
        env.Set("Rain", _rain);
        env.Start();
    }

    private static float Toward(float from, float to, float step) => Math.Abs(to - from) <= step ? to : from + MathF.CopySign(step, to - from);

    public void Dispose()
    {
        _env?.Dispose();
        _env = null;
    }
}
