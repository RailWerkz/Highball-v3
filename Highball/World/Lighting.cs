using RailWerkz.Core.Settings;

namespace Highball.World;

/// Puts the Settings screen's sky, time of day and exposure onto a world renderer. The sun comes from the date and time and the
/// route's place on Earth. A skybox brings its own sun, so they only apply to the procedural sky.
public sealed class Lighting
{
    private readonly WorldRenderer _renderer;
    private readonly double _latitude;
    private readonly double _longitude;
    /// How far true north is turned from the world's north (-z), degrees clockwise: the sun, moon and stars turn with it.
    private readonly double _gridNorth;
    private (string Sky, int Version, int Year, int Month, int Day, float Hour, float Overcast) _applied = ("", -1, 0, 0, 0, 0f, 0f);

    private string _skySetting = Settings.Current.Skybox;

    /// Barstow, for a scene with no route of its own.
    public Lighting(WorldRenderer renderer, double latitude = 34.9, double longitude = -117.09, double gridNorth = 0.0)
    {
        _renderer = renderer;
        _latitude = latitude;
        _longitude = longitude;
        _gridNorth = gridNorth;
    }

    /// Where the sun is at the Settings' date and time.
    public SunPosition Sun()
    {
        var s = Settings.Current;
        return SunPosition.At(_latitude, _longitude, s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour);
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
                const float overcast = 0f;
            var key = (sky.Name, sky.Version, s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour, overcast);
            if (key != _applied)
            {
                var sun = Sun();
                sky.SetSun(sun.Elevation, (float)(sun.Azimuth + _gridNorth),
                    ToGrid(MoonPosition.At(_latitude, _longitude, s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour)),
                    ToGrid(MoonPosition.StarTurn(_latitude, _longitude, s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour)),
                    overcast);
                _applied = key;
            }
        }

        _renderer.Exposure = s.Exposure;
        _renderer.MeasureExposure = s.AutoExposure;
    }

}
