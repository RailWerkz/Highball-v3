using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.Core.Settings;
using RailWerkz.UI;

namespace Highball.Screens;

/// Settings: Graphics. Every change applies at once (the ground's textures are got ready in the background and swapped in)
/// and is saved on the way out.
public sealed class SettingsScreen : MenuScreen
{
    private readonly Menu _menu = new() { Look = MenuLook.Rows };

    public SettingsScreen()
    {
        var s = Settings.Current;
        _menu.Add(new MenuItem
        {
            Label = "View distance",
            Value = () => Distance(s.ViewDistance),
            Meter = () => (s.ViewDistance - MetersPerMile) / (MaxViewDistance - MetersPerMile),
            OnChange = d => s.ViewDistance = StepDistance(s.ViewDistance, d),
        });
        _menu.Add(new MenuItem
        {
            Label = "Terrain textures",
            Value = () => World.GroundTextures.SizeName(Sizes[Index(s.TerrainTextures)]),
            OnChange = d => s.TerrainTextures = Sizes[Math.Clamp(Index(s.TerrainTextures) + d, 0, Sizes.Length - 1)],
        });
        _menu.Add(new MenuItem
        {
            Label = "Track textures",
            Value = () => World.GroundTextures.SizeName(Sizes[Index(s.TrackTextures)]),
            OnChange = d => s.TrackTextures = Sizes[Math.Clamp(Index(s.TrackTextures) + d, 0, Sizes.Length - 1)],
        });
        _menu.Add(new MenuItem
        {
            Label = "Road textures",
            Value = () => World.GroundTextures.SizeName(Sizes[Index(s.RoadTextures)]),
            OnChange = d => s.RoadTextures = Sizes[Math.Clamp(Index(s.RoadTextures) + d, 0, Sizes.Length - 1)],
        });
        _menu.Add(new MenuItem
        {
            Label = "Plant textures",
            Value = () => World.GroundTextures.SizeName(PlantSizes[PlantIndex(s.PlantTextures)]),
            OnChange = d => s.PlantTextures = PlantSizes[Math.Clamp(PlantIndex(s.PlantTextures) + d, 0, PlantSizes.Length - 1)],
        });
        _menu.Add(new MenuItem
        {
            Label = "Signage textures",
            Value = () => World.GroundTextures.SizeName(SignSizes[SignIndex(s.SignageTextures)]),
            OnChange = d => s.SignageTextures = SignSizes[Math.Clamp(SignIndex(s.SignageTextures) + d, 0, SignSizes.Length - 1)],
        });
        _menu.Add(new MenuItem
        {
            Label = "Vehicle textures",
            Value = () => World.GroundTextures.SizeName(Sizes[Index(s.VehicleTextures)]),
            OnChange = d => s.VehicleTextures = Sizes[Math.Clamp(Index(s.VehicleTextures) + d, 0, Sizes.Length - 1)],
        });
        _menu.Add(new MenuItem
        {
            Label = "Tree density",
            Value = () => DensityLevels[Math.Clamp(s.TreeDensity, 0, DensityLevels.Length - 1)],
            OnChange = d => s.TreeDensity = Math.Clamp(s.TreeDensity + d, 0, DensityLevels.Length - 1),
        });
        _menu.Add(new MenuItem
        {
            Label = "Grass density",
            Value = () => DensityLevels[Math.Clamp(s.GrassDensity, 0, DensityLevels.Length - 1)],
            OnChange = d => s.GrassDensity = Math.Clamp(s.GrassDensity + d, 0, DensityLevels.Length - 1),
        });
        _menu.Add(new MenuItem
        {
            Label = "Cloud quality",
            Value = () => CloudLevels[Math.Clamp(s.CloudQuality, 0, CloudLevels.Length - 1)],
            OnChange = d => s.CloudQuality = Math.Clamp(s.CloudQuality + d, 0, CloudLevels.Length - 1),
        });
        _menu.Add(new MenuItem
        {
            Label = "Ambient occlusion",
            Value = () => OcclusionLevels[Math.Clamp(s.AmbientOcclusion, 0, OcclusionLevels.Length - 1)],
            OnChange = d => s.AmbientOcclusion = Math.Clamp(s.AmbientOcclusion + d, 0, OcclusionLevels.Length - 1),
        });
        _menu.Add(new MenuItem
        {
            Label = "Volumetric heat blur",
            Value = () => CloudLevels[Math.Clamp(s.HeatBlurQuality, 0, CloudLevels.Length - 1)],
            OnChange = d => s.HeatBlurQuality = Math.Clamp(s.HeatBlurQuality + d, 0, CloudLevels.Length - 1),
        });
        _menu.Add(new MenuItem
        {
            Label = "Volumetric exhaust smoke",
            Value = () => CloudLevels[Math.Clamp(s.SmokeQuality, 0, CloudLevels.Length - 1)],
            OnChange = d => s.SmokeQuality = Math.Clamp(s.SmokeQuality + d, 0, CloudLevels.Length - 1),
        });
        _menu.Add(new MenuItem
        {
            Label = "Solar textures",
            Value = () => World.GroundTextures.SizeName(SolarSizes[SolarIndex(s.SolarTextures)]),
            OnChange = d => s.SolarTextures = SolarSizes[Math.Clamp(SolarIndex(s.SolarTextures) + d, 0, SolarSizes.Length - 1)],
        });
        // (Anti-aliasing: multisampled, each pixel's edges sampled 2, 4 or 8 times (the most the GPU can under it: RenderTarget.Samples),
        // or over frames, by ours, FSR or DLSS (those this GPU runs: World.AntiAliasing).)
        _menu.Add(new MenuItem
        {
            Label = "Anti-aliasing",
            Value = () => World.AntiAliasing.Names[World.AntiAliasing.Mode],
            OnChange = d => s.AntiAliasing = World.AntiAliasing.Next(World.AntiAliasing.Mode, d),
        });
        // (How much smaller than the picture the world's drawn, what Anti-aliasing picked building the rest, over frames:
        // WorldRenderer.WorldSize.)
        _menu.Add(new MenuItem
        {
            Label = "Upscaling",
            Value = () => World.AntiAliasing.Steps[World.AntiAliasing.Step],
            OnChange = d => s.Upscaling = Math.Clamp(World.AntiAliasing.Step + d, 0, World.AntiAliasing.Steps.Length - 1),
            SeparatorAfter = !RailWerkz.Vulkan.FrameGeneration.Any,
        });
        // (A frame made between each two drawn, in a game, by DLSS Frame Generation or FSR frame generation (those this GPU runs);
        // VSync's off while it runs.)
        if (RailWerkz.Vulkan.FrameGeneration.Any)
            _menu.Add(new MenuItem
            {
                Label = "Frame generation",
                Value = () => RailWerkz.Vulkan.FrameGeneration.Names[RailWerkz.Vulkan.FrameGeneration.Running(s.FrameGenerator)],
                OnChange = d => s.FrameGenerator = RailWerkz.Vulkan.FrameGeneration.Next(RailWerkz.Vulkan.FrameGeneration.Running(s.FrameGenerator), d),
                SeparatorAfter = true,
            });

        // The picture's look: the curve that fits it to the screen, its grade, and how bright it's exposed.
        _menu.Add(new MenuItem
        {
            Label = "Tonemapper",
            Value = () => World.Tonemapper.Find(s.Tonemapper).Label.ToUpperInvariant(),
            OnChange = d => s.Tonemapper = Next(World.Tonemapper.All, World.Tonemapper.Find(s.Tonemapper), d).Id,
        });
        _menu.Add(new MenuItem
        {
            Label = "Color grade",
            Value = () => World.ColorGrade.Find(s.ColorGrade).Label.ToUpperInvariant(),
            OnChange = d => s.ColorGrade = Next(World.ColorGrade.All, World.ColorGrade.Find(s.ColorGrade), d).Id,
        });
        _menu.Add(new MenuItem { Label = "Auto exposure", Value = () => s.AutoExposure ? "ON" : "OFF", OnChange = _ => s.AutoExposure = !s.AutoExposure });
        _menu.Add(new MenuItem
        {
            Label = "Exposure",
            Value = () => $"{s.Exposure:0.00}",
            Meter = () => (s.Exposure - 0.1f) / 3.9f,
            OnChange = d => s.Exposure = MathF.Round(Math.Clamp(s.Exposure + d * 0.05f, 0.1f, 4f), 2),
            SeparatorAfter = true,
        });

        // The time of day the world's lit at: its date, its time (a quarter hour a step), or a preset of that day's (worked out where
        // the main menu's scene is: Lighting's own).
        _menu.Add(new MenuItem { Label = "Year", Value = () => s.SkyYear.ToString(), OnChange = d => SetDate(s.SkyYear + d, s.SkyMonth, s.SkyDay) });
        _menu.Add(new MenuItem { Label = "Month", Value = () => MonthName(s.SkyMonth), OnChange = d => SetDate(s.SkyYear, (s.SkyMonth + d + 11) % 12 + 1, s.SkyDay) });
        _menu.Add(new MenuItem { Label = "Day", Value = () => s.SkyDay.ToString(), OnChange = d => SetDate(s.SkyYear, s.SkyMonth, s.SkyDay + d) });
        _menu.Add(new MenuItem
        {
            Label = "Time",
            Value = () => Clock(s.SkyHour),
            Meter = () => s.SkyHour / 24f,
            OnChange = d => s.SkyHour = ((MathF.Round(s.SkyHour * 4f) + d) / 4f % 24f + 24f) % 24f,
        });
        _menu.Add(new MenuItem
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

    public override void Update(float dt)
    {
        _menu.Update();
        base.Update(dt);
    }

    /// The rows in a panel down the middle, no wider than they read well.
    protected override void DrawPage(ImDrawListPtr draw, float2 min, float2 max)
    {
        var width = MathF.Min(max.X - min.X, RailWerkz.UI.Style.S(1000f));
        var left = (min.X + max.X - width) * 0.5f;
        _menu.Draw(draw, new float2(left, min.Y), new float2(left + width, max.Y));
    }
}
