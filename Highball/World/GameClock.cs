using RailWerkz.Core.Settings;

namespace Highball.World;

/// The world's date and time run on (a single player's game, or a host's: a joined player's follows the host's, SkyClock): from where
/// Time & Weather has it set, as the simulation runs; or, matched to the computer's clock, the computer's moment on the route's region's
/// clock (LocalTime.Region). Kept to the second here (the settings keep the hour as a float), and written to the settings every minute.
public static class GameClock
{
    /// How often the moment's saved with the settings (seconds run).
    private const double SaveEvery = 60.0;

    private static DateTime? _at;
    private static (int Year, int Month, int Day, float Hour) _wrote;
    private static double _sinceSave;

    /// The moment now, run on so many seconds.
    public static void Run(double seconds)
    {
        var s = Settings.Current;
        DateTime now;
        if (s.SkyMatchComputer)
            now = TimeZoneInfo.ConvertTime(DateTime.UtcNow, LocalTime.Region);
        else
        {
            // (Set again since it was last run on: from there.)
            if (_at is not { } at || (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour) != _wrote)
                at = new DateTime(Math.Clamp(s.SkyYear, 1, 9998), Math.Clamp(s.SkyMonth, 1, 12), 1).AddDays(Math.Max(s.SkyDay, 1) - 1).AddHours(s.SkyHour);
            now = at.AddSeconds(seconds);
        }

        _at = now;
        (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour) = (now.Year, now.Month, now.Day, (float)now.TimeOfDay.TotalHours);
        _wrote = (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour);
        _sinceSave += seconds;
        if (_sinceSave >= SaveEvery)
        {
            _sinceSave = 0.0;
            Settings.Save();
        }
    }
}
