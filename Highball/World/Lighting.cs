using RailWerkz.Core.Settings;

namespace Highball.World;

/// Puts the Settings screen's sky, time of day and exposure onto a world renderer. The sun comes from the date and time and the
/// camera's place on Earth. A skybox brings its own sun, so they only apply to the procedural sky.
public sealed class Lighting
{
    private readonly WorldRenderer _renderer;
    private double _latitude;
    private double _longitude;
    /// How far true north is turned from the world's north (-z), degrees clockwise: the sun, moon and stars turn with it.
    private double _gridNorth;
    private (string Sky, int Version, int Year, int Month, int Day, float Hour, string Region, float Overcast, int Lighting, double Latitude, double Longitude) _applied = ("", -1, 0, 0, 0, 0f, "", 0f, 0, 0.0, 0.0);

    private string _skySetting = Settings.Current.Skybox;

    /// Barstow, for a scene with no route of its own (the main menu's).
    public const double DefaultLatitude = 34.9, DefaultLongitude = -117.09;

    public Lighting(WorldRenderer renderer, double latitude = DefaultLatitude, double longitude = DefaultLongitude, double gridNorth = 0.0)
    {
        _renderer = renderer;
        _latitude = latitude;
        _longitude = longitude;
        _gridNorth = gridNorth;
    }

    /// The sky's moved to a place on Earth (where the camera is), to the hundredth of a degree: about a kilometre.
    public void Over(double latitude, double longitude)
    {
        (_latitude, _longitude) = (Math.Round(latitude, 2), Math.Round(longitude, 2));
        _gridNorth = Tiles.Convergence(_longitude);
    }

    /// Where the sky's seen from on Earth.
    public double Latitude => _latitude;
    public double Longitude => _longitude;

    /// The times of day a preset's for, by name: dawn (sunrise), noon (the sun at its highest), dusk (sunset) and midnight (solar
    /// midnight: the sun at its lowest, half a day from noon).
    public static readonly string[] Presets = ["Dawn", "Noon", "Dusk", "Midnight"];

    /// The hour of a preset at a place on Earth, on its own clock (zone) on its date there (s); or none, where the sun doesn't rise or
    /// set that day (near the poles: dawn and dusk).
    public static double? PresetHour(string preset, double latitude, double longitude, SkyMoment s, TimeZoneInfo zone)
    {
        var day = SunPosition.At(latitude, longitude, s.SkyYear, s.SkyMonth, s.SkyDay, 12.0, zone.GetUtcOffset(new DateTime(s.SkyYear, s.SkyMonth, s.SkyDay, 12, 0, 0)).TotalHours);
        var hour = preset switch
        {
            "Dawn" => day.Sunrise,
            "Noon" => day.SolarNoon,
            "Dusk" => day.Sunset,
            _ => day.SolarNoon + 12.0,
        };
        return double.IsNaN(hour) ? null : (hour % 24.0 + 24.0) % 24.0;
    }

    /// Where the sun is at the sky clock's date and time.
    public SunPosition Sun()
    {
        var s = SkyClock.Now;
        return SunPosition.At(_latitude, _longitude, s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour, Zone());
    }

    /// The region's clock's hours ahead of UTC at the sky clock's date and time.
    private static double Zone()
    {
        var s = SkyClock.Now;
        return LocalTime.Offset(s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour);
    }

    /// The moon from true east and south to the world's, turned by _gridNorth.
    private MoonPosition ToGrid(MoonPosition moon)
    {
        var (sin, cos) = Math.SinCos(_gridNorth * Math.PI / 180.0);
        var (east, north) = ((double)moon.East, -(double)moon.South);
        return new MoonPosition((float)(east * cos + north * sin), moon.Up, (float)-(north * cos - east * sin));
    }

    /// The star turn's east and south columns swapped for the world's east and south, turned by _gridNorth.
    private float[] ToGrid(float[] turn)
    {
        var (sin, cos) = MathF.SinCos((float)(_gridNorth * Math.PI / 180.0));
        var result = (float[])turn.Clone();
        for (var k = 0; k < 3; k++)
        {
            var (east, south) = (turn[k], turn[6 + k]);
            result[k] = east * cos - south * sin;
            result[6 + k] = east * sin + south * cos;
        }

        return result;
    }

    /// Brings the sky and the exposure up to date. Call before the frame's world is recorded.
    public void Apply()
    {
        var s = Settings.Current;
        var sky = _renderer.Sky;
        if (s.Skybox != _skySetting)
        {
            _skySetting = s.Skybox;
            sky.Use(s.Skybox);
        }

        _renderer.Shadows = s.SunShadows;
        if (sky.Name == Sky.Procedural)
        {
            var weather = Highball.Sim.Weather.Now;
            // (Stepped in 1/64s, so a sky turning slowly isn't worked out again every frame.)
            var overcast = MathF.Round(CloudPreset.OvercastOf(weather.CloudsFrom, weather.Clouds, weather.CloudsBlend) * 64f) / 64f;
            var t = SkyClock.Now;
            var key = (sky.Name, sky.Version, t.SkyYear, t.SkyMonth, t.SkyDay, t.SkyHour, t.SkyRegion, overcast, s.SkyLightingKey(), _latitude, _longitude);
            if (key != _applied)
            {
                var sun = Sun();
                sky.SetSun(sun.Elevation, (float)(sun.Azimuth + _gridNorth),
                    ToGrid(MoonPosition.At(_latitude, _longitude, t.SkyYear, t.SkyMonth, t.SkyDay, t.SkyHour, Zone())),
                    ToGrid(MoonPosition.StarTurn(_latitude, _longitude, t.SkyYear, t.SkyMonth, t.SkyDay, t.SkyHour, Zone())),
                    overcast);
                _applied = key;
            }
        }

        _renderer.Exposure = s.Exposure;
        _renderer.MeasureExposure = s.AutoExposure;
    }

}
