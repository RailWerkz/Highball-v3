using Highball.App;
using RailWerkz.Core.Settings;
using RailWerkz.UI;

namespace Highball.Screens;

/// Settings: Graphics. Every change applies at once (the ground's textures are got ready in the background and swapped in)
/// and is saved on the way out.
public sealed class SettingsScreen : MenuScreen
{
    public SettingsScreen() : base("GRAPHICS")
    {
        Menu.Look = MenuLook.Rows;
        var s = Settings.Current;
        Menu.Add(new MenuItem
        {
            Label = "View distance",
            Value = () => Distance(s.ViewDistance),
            Meter = () => (s.ViewDistance - MetersPerMile) / (MaxViewDistance - MetersPerMile),
            OnChange = d => s.ViewDistance = StepDistance(s.ViewDistance, d),
        });
        Menu.Add(new MenuItem
        {
            Label = "Terrain textures",
            Value = () => World.GroundTextures.SizeName(Sizes[Index(s.TerrainTextures)]),
            OnChange = d => s.TerrainTextures = Sizes[Math.Clamp(Index(s.TerrainTextures) + d, 0, Sizes.Length - 1)],
        });
        Menu.Add(new MenuItem
        {
            Label = "Track textures",
            Value = () => World.GroundTextures.SizeName(Sizes[Index(s.TrackTextures)]),
            OnChange = d => s.TrackTextures = Sizes[Math.Clamp(Index(s.TrackTextures) + d, 0, Sizes.Length - 1)],
        });
        Menu.Add(new MenuItem
        {
            Label = "Road textures",
            Value = () => World.GroundTextures.SizeName(Sizes[Index(s.RoadTextures)]),
            OnChange = d => s.RoadTextures = Sizes[Math.Clamp(Index(s.RoadTextures) + d, 0, Sizes.Length - 1)],
        });
        Menu.Add(new MenuItem
        {
            Label = "Plant textures",
            Value = () => World.GroundTextures.SizeName(PlantSizes[PlantIndex(s.PlantTextures)]),
            OnChange = d => s.PlantTextures = PlantSizes[Math.Clamp(PlantIndex(s.PlantTextures) + d, 0, PlantSizes.Length - 1)],
        });
        Menu.Add(new MenuItem
        {
            Label = "Signage textures",
            Value = () => World.GroundTextures.SizeName(SignSizes[SignIndex(s.SignageTextures)]),
            OnChange = d => s.SignageTextures = SignSizes[Math.Clamp(SignIndex(s.SignageTextures) + d, 0, SignSizes.Length - 1)],
        });
        Menu.Add(new MenuItem
        {
            Label = "Vehicle textures",
            Value = () => World.GroundTextures.SizeName(Sizes[Index(s.VehicleTextures)]),
            OnChange = d => s.VehicleTextures = Sizes[Math.Clamp(Index(s.VehicleTextures) + d, 0, Sizes.Length - 1)],
        });
        Menu.Add(new MenuItem
        {
            Label = "Tree density",
            Value = () => DensityLevels[Math.Clamp(s.TreeDensity, 0, DensityLevels.Length - 1)],
            OnChange = d => s.TreeDensity = Math.Clamp(s.TreeDensity + d, 0, DensityLevels.Length - 1),
        });
        Menu.Add(new MenuItem
        {
            Label = "Grass density",
            Value = () => DensityLevels[Math.Clamp(s.GrassDensity, 0, DensityLevels.Length - 1)],
            OnChange = d => s.GrassDensity = Math.Clamp(s.GrassDensity + d, 0, DensityLevels.Length - 1),
        });
        Menu.Add(new MenuItem
        {
            Label = "Cloud quality",
            Value = () => CloudLevels[Math.Clamp(s.CloudQuality, 0, CloudLevels.Length - 1)],
            OnChange = d => s.CloudQuality = Math.Clamp(s.CloudQuality + d, 0, CloudLevels.Length - 1),
        });
        Menu.Add(new MenuItem
        {
            Label = "Ambient occlusion",
            Value = () => OcclusionLevels[Math.Clamp(s.AmbientOcclusion, 0, OcclusionLevels.Length - 1)],
            OnChange = d => s.AmbientOcclusion = Math.Clamp(s.AmbientOcclusion + d, 0, OcclusionLevels.Length - 1),
        });
        Menu.Add(new MenuItem
        {
            Label = "Volumetric heat blur",
            Value = () => CloudLevels[Math.Clamp(s.HeatBlurQuality, 0, CloudLevels.Length - 1)],
            OnChange = d => s.HeatBlurQuality = Math.Clamp(s.HeatBlurQuality + d, 0, CloudLevels.Length - 1),
        });
        Menu.Add(new MenuItem
        {
            Label = "Volumetric exhaust smoke",
            Value = () => CloudLevels[Math.Clamp(s.SmokeQuality, 0, CloudLevels.Length - 1)],
            OnChange = d => s.SmokeQuality = Math.Clamp(s.SmokeQuality + d, 0, CloudLevels.Length - 1),
        });
        Menu.Add(new MenuItem
        {
            Label = "Solar textures",
            Value = () => World.GroundTextures.SizeName(SolarSizes[SolarIndex(s.SolarTextures)]),
            OnChange = d => s.SolarTextures = SolarSizes[Math.Clamp(SolarIndex(s.SolarTextures) + d, 0, SolarSizes.Length - 1)],
        });
        // (Anti-aliasing: temporal, over frames; and multisampled, each pixel's edges sampled 2, 4 or 8 times (the most the GPU can
        // under it: RenderTarget.Samples), which keeps thin things like wires and rails whole.)
        Menu.Add(new MenuItem { Label = "Temporal AA", Value = () => s.TemporalAA ? "ON" : "OFF", OnChange = _ => s.TemporalAA = !s.TemporalAA });
        Menu.Add(new MenuItem
        {
            Label = "MSAA",
            Value = () => s.Msaa > 1 ? $"{s.Msaa}X" : "OFF",
            OnChange = d => s.Msaa = MsaaSteps[Math.Clamp(Array.IndexOf(MsaaSteps, s.Msaa) + d, 0, MsaaSteps.Length - 1)],
        });
        // (How much of the picture's size the world's drawn at, temporal anti-aliasing building the rest: WorldRenderer.WorldSize.)
        Menu.Add(new MenuItem
        {
            Label = "Render resolution",
            Value = () => $"{s.RenderScale * 100f:0}%",
            Meter = () => (s.RenderScale - MinRenderScale) / (1f - MinRenderScale),
            OnChange = d => s.RenderScale = StepRenderScale(s.RenderScale, d),
            SeparatorAfter = true,
        });

        // The picture's look: the curve that fits it to the screen, its grade, and how bright it's exposed.
        Menu.Add(new MenuItem
        {
            Label = "Tonemapper",
            Value = () => World.Tonemapper.Find(s.Tonemapper).Label.ToUpperInvariant(),
            OnChange = d => s.Tonemapper = Next(World.Tonemapper.All, World.Tonemapper.Find(s.Tonemapper), d).Id,
        });
        Menu.Add(new MenuItem
        {
            Label = "Color grade",
            Value = () => World.ColorGrade.Find(s.ColorGrade).Label.ToUpperInvariant(),
            OnChange = d => s.ColorGrade = Next(World.ColorGrade.All, World.ColorGrade.Find(s.ColorGrade), d).Id,
        });
        Menu.Add(new MenuItem { Label = "Auto exposure", Value = () => s.AutoExposure ? "ON" : "OFF", OnChange = _ => s.AutoExposure = !s.AutoExposure });
        Menu.Add(new MenuItem
        {
            Label = "Exposure",
            Value = () => $"{s.Exposure:0.00}",
            Meter = () => (s.Exposure - 0.1f) / 3.9f,
            OnChange = d => s.Exposure = MathF.Round(Math.Clamp(s.Exposure + d * 0.05f, 0.1f, 4f), 2),
            SeparatorAfter = true,
        });

        // The time of day the world's lit at: its date, its time (a quarter hour a step), or a preset of that day's (worked out where
        // the main menu's scene is: Lighting's own).
        Menu.Add(new MenuItem { Label = "Year", Value = () => s.SkyYear.ToString(), OnChange = d => SetDate(s.SkyYear + d, s.SkyMonth, s.SkyDay) });
        Menu.Add(new MenuItem { Label = "Month", Value = () => MonthName(s.SkyMonth), OnChange = d => SetDate(s.SkyYear, (s.SkyMonth + d + 11) % 12 + 1, s.SkyDay) });
        Menu.Add(new MenuItem { Label = "Day", Value = () => s.SkyDay.ToString(), OnChange = d => SetDate(s.SkyYear, s.SkyMonth, s.SkyDay + d) });
        Menu.Add(new MenuItem
        {
            Label = "Time",
            Value = () => Clock(s.SkyHour),
            Meter = () => s.SkyHour / 24f,
            OnChange = d => s.SkyHour = ((MathF.Round(s.SkyHour * 4f) + d) / 4f % 24f + 24f) % 24f,
        });
        Menu.Add(new MenuItem
        {
            Label = "Preset",
            Value = () => _preset,
            OnChange = d =>
            {
                var presets = World.Lighting.Presets;
                _preset = presets[(Array.IndexOf(presets, _preset) + d + presets.Length) % presets.Length];
                if (World.Lighting.PresetHour(_preset, World.Lighting.DefaultLatitude, World.Lighting.DefaultLongitude) is { } hour)
                    s.SkyHour = (float)hour;
            },
        });
    }

    /// The preset last picked.
    private string _preset = World.Lighting.Presets[1];

    /// A date set, its day kept within its month.
    private static void SetDate(int year, int month, int day)
    {
        var s = Settings.Current;
        (s.SkyYear, s.SkyMonth) = (Math.Clamp(year, 1900, 2100), month);
        s.SkyDay = Math.Clamp(day, 1, DateTime.DaysInMonth(s.SkyYear, s.SkyMonth));
    }

    /// A month's name.
    public static string MonthName(int month) => System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(Math.Clamp(month, 1, 12)).ToUpperInvariant();

    /// An hour as a 24-hour clock's time.
    public static string Clock(float hour)
    {
        var minutes = (int)MathF.Round(hour * 60f) % 1440;
        return $"{minutes / 60:00}:{minutes % 60:00}";
    }

    /// The next (or previous) of a list after one, round from the end to the start.
    private static T Next<T>(IReadOnlyList<T> all, T current, int direction)
    {
        var at = 0;
        for (var i = 0; i < all.Count; i++)
            if (EqualityComparer<T>.Default.Equals(all[i], current))
                at = i;
        return all[(at + direction + all.Count) % all.Count];
    }

    private static int[] Sizes => World.GroundTextures.Sizes;

    /// The samples MSAA steps through (1: off).
    private static readonly int[] MsaaSteps = [1, 2, 4, 8];

    /// The least of the picture the world's drawn at, and the steps it goes in.
    public const float MinRenderScale = 0.5f;

    public static float StepRenderScale(float scale, int direction) => MathF.Round(Math.Clamp(scale + direction * 0.05f, MinRenderScale, 1f), 2);

    private const float MetersPerMile = (float)Units.MetresPerMile;
    private static bool Imperial => Units.Imperial;

    /// A distance in whole miles or kilometres, as the Units setting has it.
    private static string Distance(float meters) => Imperial ? $"{meters / MetersPerMile:0} MI" : $"{meters / 1000f:0} KM";

    /// As far as the view can reach: 25 miles.
    private const float MaxViewDistance = 25f * MetersPerMile;

    /// The next whole mile (1 to 25) or kilometre (2 to 40) up or down.
    private static float StepDistance(float meters, int direction) => Imperial
        ? Math.Clamp(MathF.Round(meters / MetersPerMile) + direction, 1f, 25f) * MetersPerMile
        : Math.Clamp(MathF.Round(meters / 1000f) + direction, 2f, 40f) * 1000f;

    /// Where a size is among Sizes (2K if it's none of them).
    private static int Index(int size) => Array.IndexOf(Sizes, size) is var i and >= 0 ? i : Array.IndexOf(Sizes, 2048);

    private static int[] PlantSizes => World.Vegetation.TextureSizes;
    private static int[] SignSizes => World.SignMeshes.TextureSizes;
    private static int SignIndex(int size) => Array.IndexOf(SignSizes, size) is var i and >= 0 ? i : 0;
    private static int PlantIndex(int size) => Array.IndexOf(PlantSizes, size) is var i and >= 0 ? i : 0;

    private static int[] SolarSizes => World.Sky.SolarSizes;
    private static readonly string[] CloudLevels = ["LOW", "MEDIUM", "HIGH", "ULTRA"];
    private static readonly string[] OcclusionLevels = ["OFF", "LOW", "MEDIUM", "HIGH", "ULTRA"];
    private static readonly string[] DensityLevels = ["LOW", "MEDIUM", "HIGH", "ULTRA", "INSANE"];
    private static int SolarIndex(int size) => Array.IndexOf(SolarSizes, size) is var i and >= 0 ? i : 0;

    protected override void Back()
    {
        Settings.Save();
        Game.Instance.Pop();
    }

    protected override (string Key, string Action)[] HintKeys() => [("LEFT/RIGHT", "Change"), ("ESC", "Back")];
}
