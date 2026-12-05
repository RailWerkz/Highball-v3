using RailWerkz.Core.Audio;

namespace Highball.World;

/// The world round the camera (the Ambience bank: Tools/Audio/Project/ambience.js), as Run8's Env: played where the camera is while
/// it's outside a cab (the chase and free views), by day (Day: the sun's height, Run8's: its sine ten times over, -1 to 1) and in high
/// summer (Cicada: Run8's days 143 to 221 of the year, by day; Run8 also wants it hot, and the world has no temperature).
public sealed class AmbienceSounds : IDisposable
{
    private const string Bank = "Ambience";
    private Emitter? _env;
    private bool _bank;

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

        if ((_env ??= Emitter.Make("event:/Ambience/Env")) is not { } env)
            return;
        var daylight = Math.Clamp(sun.Y * 10f, -1f, 1f);
        var dayOfYear = new DateTime(2001, Math.Clamp(month, 1, 12), Math.Clamp(day, 1, DateTime.DaysInMonth(2001, Math.Clamp(month, 1, 12)))).DayOfYear;
        env.Place(new float3(0f, 0f, 0f), default, new float3(0f, 0f, 1f), new float3(0f, 1f, 0f));
        env.Set("Day", daylight);
        env.Set("Cicada", dayOfYear > 142 && dayOfYear < 222 ? Math.Max(daylight, 0f) : 0f);
        env.Start();
    }

    public void Dispose()
    {
        _env?.Dispose();
        _env = null;
    }
}
