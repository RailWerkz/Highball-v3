using RailWerkz.Core.Settings;
using static RailWerkz.UI.Style;

namespace Highball.Options;

/// The Graphics page's presets: each sets every quality setting at once. What's taste or the GPU's to run (anti-aliasing, upscaling, frame
/// generation, the picture, industry smoke, lens flare) is left as it is. Which one's on is read from the settings themselves: none, once
/// one of them's been changed (Custom).
public static class GraphicsPresets
{
    public static readonly string[] Names = ["Low", "Medium", "High", "Ultra", "Insane"];

    private const float Mile = (float)Units.MetresPerMile;

    /// One setting, and what each preset has it at.
    private sealed record Row(Func<Settings, float> Get, Action<Settings, float> Set, float[] At);

    private static readonly Row[] Rows =
    [
        new(s => s.ViewDistance, (s, v) => s.ViewDistance = v, [3f * Mile, 5f * Mile, 8f * Mile, 15f * Mile, 25f * Mile]),
        Level(s => s.Quality, (s, v) => s.Quality = v, 0, 1, 2, 3, 3),
        Level(s => s.TerrainTextures, (s, v) => s.TerrainTextures = v, 1024, 2048, 2048, 4096, 4096),
        Level(s => s.TrackTextures, (s, v) => s.TrackTextures = v, 1024, 2048, 2048, 4096, 4096),
        Level(s => s.RoadTextures, (s, v) => s.RoadTextures = v, 1024, 1024, 2048, 4096, 4096),
        Level(s => s.PlantTextures, (s, v) => s.PlantTextures = v, 1024, 1024, 2048, 2048, 2048),
        Level(s => s.SignageTextures, (s, v) => s.SignageTextures = v, 1024, 1024, 1024, 4096, 4096),
        Level(s => s.VehicleTextures, (s, v) => s.VehicleTextures = v, 1024, 2048, 2048, 4096, 4096),
        Level(s => s.TreeDensity, (s, v) => s.TreeDensity = v, 0, 1, 2, 3, 4),
        Level(s => s.TreeDistance, (s, v) => s.TreeDistance = v, 0, 0, 1, 2, 3),
        Level(s => s.GrassDensity, (s, v) => s.GrassDensity = v, 0, 1, 2, 3, 4),
        Level(s => s.GrassDistance, (s, v) => s.GrassDistance = v, 0, 1, 2, 3, 3),
        Level(s => s.CloudQuality, (s, v) => s.CloudQuality = v, 0, 1, 2, 3, 3),
        Level(s => s.AmbientOcclusion, (s, v) => s.AmbientOcclusion = v, 0, 2, 3, 4, 4),
        Level(s => s.HeatBlurQuality, (s, v) => s.HeatBlurQuality = v, 0, 1, 2, 3, 3),
        Level(s => s.SmokeQuality, (s, v) => s.SmokeQuality = v, 0, 1, 2, 3, 3),
        Level(s => s.SolarTextures, (s, v) => s.SolarTextures = v, 2048, 2048, 2048, 8192, 8192),
        Level(s => s.VolumetricLights, (s, v) => s.VolumetricLights = v, 1, 2, 3, 4, 4),
        Level(s => s.Particles, (s, v) => s.Particles = v, 1, 2, 3, 4, 4),
        Level(s => s.LampShadows, (s, v) => s.LampShadows = v, 0, 1, 2, 3, 3),
        Level(s => s.WeatherQuality, (s, v) => s.WeatherQuality = v, 0, 1, 2, 3, 3),
        Level(s => s.WaterQuality, (s, v) => s.WaterQuality = v, 1, 2, 3, 3, 3),
    ];

    private static Row Level(Func<Settings, int> get, Action<Settings, int> set, params int[] at) =>
        new(s => get(s), (s, v) => set(s, (int)v), [.. at.Select(v => (float)v)]);

    /// The preset the settings are at (its place in Names), or -1: none of them.
    public static int Of(Settings s) => Array.FindIndex(Names, name => Rows.All(r => MathF.Abs(r.Get(s) - r.At[Array.IndexOf(Names, name)]) < 1f));

    public static void Put(Settings s, int preset)
    {
        foreach (var row in Rows)
            row.Set(s, row.At[preset]);
    }
}
