using RailWerkz.Core.Settings;

namespace Highball.World;

/// A moment on the route's clock: its date, its time of day (hours), and the zone whose clock it's on (a time zone's id: the route's
/// railroad time, LocalTime.Route). Named as the Settings' sky date and time are.
public readonly record struct SkyMoment(int SkyYear, int SkyMonth, int SkyDay, float SkyHour, string SkyRegion);

/// The world's date and time of day, one moment for every player in a game, kept on the route's railroad time (LocalTime.Route): the
/// host's in a joined game (sent with the weather in each snapshot: Protocol), else this player's own (Settings' sky date and time, on
/// the route's clock). Everything that lights the world or reads the season reads it here, the sun from that moment where each player
/// is, so players far apart see it as they would; a joined player's own settings are left as they were, for when they play alone or host.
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
            return new SkyMoment(s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour, LocalTime.Route.Zone.Id);
        }
    }

    /// Whether it's the host's (joined), not to be changed here.
    public static bool Hosted => _host is not null;

    /// The host's moment taken (joined).
    public static void Take(SkyMoment moment) => _host = moment;

    /// Back to this player's own (the game left).
    public static void Release() => _host = null;
}
