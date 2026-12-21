using RailWerkz.Core.Settings;

namespace Highball.World;

/// The clocks: the route's (its railroad time: the time zone where it is, RailroadClock at its middle, so one clock for its timetables,
/// dispatching and interlockings however far it runs), which the world's moment is kept on (SkyClock: a single moment for every player
/// in a game); and a player's own, the time zone where they are (RailroadClock where the camera is), that same moment on it. Each zone's
/// daylight saving kept by its own rules for the year.
public static class LocalTime
{
    /// A month's name (1 to 12).
    public static string MonthName(int month) =>
        System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(Math.Clamp(month, 1, 12));

    /// An hour as a 24-hour clock's time.
    public static string Clock(float hour)
    {
        var minutes = (int)MathF.Round(hour * 60f) % 1440;
        return $"{minutes / 60:00}:{minutes % 60:00}";
    }

    private static (string Id, TimeZoneInfo Zone) _region = ("", TimeZoneInfo.Local);

    /// The route's railroad time (RailroadClock at its middle; Barstow's, with none loaded): its letter and zone.
    public static (char Letter, TimeZoneInfo Zone) Route { get; private set; } = RailroadClock(Lighting.DefaultLatitude, Lighting.DefaultLongitude);

    /// A route loaded, its middle where it is on Earth (degrees).
    public static void UseRoute(double latitude, double longitude) => Route = RailroadClock(latitude, longitude);

    /// The zone the world's moment is kept on: the route's (or, joined, the host's, the same route's).
    public static TimeZoneInfo Region
    {
        get
        {
            var id = SkyClock.Now.SkyRegion;
            if (id == Route.Zone.Id)
                return Route.Zone;
            if (id == _region.Id)
                return _region.Zone;
            TimeZoneInfo zone;
            try
            {
                zone = string.IsNullOrEmpty(id) ? TimeZoneInfo.Local : TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                zone = TimeZoneInfo.Local;
            }

            _region = (id, zone);
            return zone;
        }
    }

    /// A moment on the region's clock.
    private static DateTime Moment(int year, int month, int day, double hour) =>
        new DateTime(year, month, Math.Clamp(day, 1, DateTime.DaysInMonth(year, month)), 0, 0, 0, DateTimeKind.Unspecified).AddHours(hour);

    /// The region's clock's hours ahead of UTC at a time on it, daylight saving and all.
    public static double Offset(int year, int month, int day, double hour) => Region.GetUtcOffset(Moment(year, month, day, hour)).TotalHours;

    /// Whether the region's on daylight saving at a time on its clock.
    public static bool Daylight(int year, int month, int day, double hour) => Region.IsDaylightSavingTime(Moment(year, month, day, hour));

    /// The region's clock's name at a time on it ("Eastern Daylight Time").
    public static string ClockName(int year, int month, int day, double hour) =>
        Daylight(year, month, day, hour) ? Region.DaylightName : Region.StandardName;

    /// The clock the railroads keep at a place (degrees): its letter (E, C, M, P) and time zone. By its longitude, the line between
    /// Eastern and Central as it bends through Indiana, Kentucky and Tennessee; Arizona on Mountain time without daylight saving.
    public static (char Letter, TimeZoneInfo Zone) RailroadClock(double latitude, double longitude)
    {
        if (longitude is > -114.8 and < -109.05 && latitude is > 31.3 and < 37.0)
            return ('M', TimeZoneInfo.FindSystemTimeZoneById("US Mountain Standard Time"));
        var eastern = latitude > 41.8 ? -87.0 : latitude > 38.0 ? -87.3 : latitude > 36.6 ? -86.0 : -85.3;
        var (letter, id) = longitude > eastern ? ('E', "Eastern Standard Time") : longitude > -101.5 ? ('C', "Central Standard Time")
            : longitude > -114.5 ? ('M', "Mountain Standard Time") : ('P', "Pacific Standard Time");
        return (letter, TimeZoneInfo.FindSystemTimeZoneById(id));
    }

    /// A moment on the route's clock, on another clock.
    public static DateTime At(SkyMoment moment, TimeZoneInfo zone)
    {
        var here = Moment(moment.SkyYear, Math.Clamp(moment.SkyMonth, 1, 12), moment.SkyDay, moment.SkyHour);
        var utc = DateTime.SpecifyKind(here - Region.GetUtcOffset(here), DateTimeKind.Utc);
        return TimeZoneInfo.ConvertTimeFromUtc(utc, zone);
    }

    /// A moment on another clock (local: its date and time there) on the route's clock.
    public static DateTime ToRoute(DateTime local, TimeZoneInfo zone)
    {
        var utc = DateTime.SpecifyKind(DateTime.SpecifyKind(local, DateTimeKind.Unspecified) - zone.GetUtcOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified)),
            DateTimeKind.Utc);
        return TimeZoneInfo.ConvertTimeFromUtc(utc, Region);
    }

    /// Hours ahead of UTC as it's written ("UTC−4", "UTC+5:30").
    public static string OffsetName(double hours)
    {
        var minutes = (int)Math.Round(Math.Abs(hours) * 60.0);
        var sign = hours < 0.0 ? "−" : "+";
        return minutes == 0 ? "UTC" : minutes % 60 == 0 ? $"UTC{sign}{minutes / 60}" : $"UTC{sign}{minutes / 60}:{minutes % 60:00}";
    }
}
