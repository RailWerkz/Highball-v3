using RailWerkz.Core.Settings;

namespace Highball.World;

/// The clock the time of day is set on: a region's (one of the world's time zones, Settings.SkyRegion; the computer's own until one's
/// picked), its daylight saving kept by that region's own rules for the year.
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

    /// The world's regions, by their offsets from UTC and then their names.
    public static IReadOnlyList<TimeZoneInfo> Regions { get; } = TimeZoneInfo.GetSystemTimeZones();

    /// The region the clock's set in.
    public static TimeZoneInfo Region
    {
        get
        {
            var id = Settings.Current.SkyRegion;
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

    /// Hours ahead of UTC as it's written ("UTC−4", "UTC+5:30").
    public static string OffsetName(double hours)
    {
        var minutes = (int)Math.Round(Math.Abs(hours) * 60.0);
        var sign = hours < 0.0 ? "−" : "+";
        return minutes == 0 ? "UTC" : minutes % 60 == 0 ? $"UTC{sign}{minutes / 60}" : $"UTC{sign}{minutes / 60}:{minutes % 60:00}";
    }
}
