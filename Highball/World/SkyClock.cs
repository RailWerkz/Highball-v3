using RailWerkz.Core.Settings;

namespace Highball.World;

/// A moment on the route's clock: its date, its time of day (hours), and the region whose clock it's on (a time zone's id; the
/// computer's own when empty). Named as the Settings' sky date and time are.
public readonly record struct SkyMoment(int SkyYear, int SkyMonth, int SkyDay, float SkyHour, string SkyRegion);

/// The world's date and time of day: the host's in a joined game (sent with the weather in each snapshot: Protocol), else this player's
/// own (Settings' sky date and time). Everything that lights the world or reads the season reads it here, so every player in a game
/// sees the same sky; a joined player's own settings are left as they were, for when they play alone or host.
public static class SkyClock
{
    private static SkyMoment? _host;

    public static SkyMoment Now
    {
        get
        {
            if (_host is { } host)
                return host;
            var s = Settings.Current;
            return new SkyMoment(s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour, s.SkyRegion);
        }
    }

    /// Whether it's the host's (joined), not to be changed here.
    public static bool Hosted => _host is not null;

    /// The host's moment taken (joined).
    public static void Take(SkyMoment moment) => _host = moment;

    /// Back to this player's own (the game left).
    public static void Release() => _host = null;
}
