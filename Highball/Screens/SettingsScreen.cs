using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// Settings: its tabs stacked down the left (General, Display, Graphics, Audio, Keybinds), the open one's rows in a panel beside them under
/// their headings (Tab and Shift+Tab, or a click, change tab). Changes are made to a draft: Apply puts them all into effect at once (the
/// ground's textures got ready in the background and swapped in, the window put as Display has it) and saves them; Revert takes the draft
/// back to what's in effect; leaving drops what wasn't applied.
public sealed class SettingsScreen : MenuScreen
{
    /// The settings as they're being changed, not yet in effect.
    private readonly Settings _draft = Settings.Current.Clone();

    /// The tabs down the left (each its own list of rows), and the one open.
    private readonly (string Name, Menu Menu)[] _tabs;
    private int _tab;

    protected override string Title => "Settings";

    public SettingsScreen()
    {
        var s = _draft;
        var (general, display, graphics, audio) = (new Menu(), new Menu(), new Menu(), new Menu());
        _tabs = [("General", general), ("Display", display), ("Graphics", graphics), ("Audio", audio), ("Keybinds", new Menu())];

        general.Add(new MenuItem
        {
            Label = "Units",
            Value = () => s.Units == UnitSystem.Imperial ? "IMPERIAL" : "METRIC",
            OnChange = _ => s.Units = s.Units == UnitSystem.Imperial ? UnitSystem.Metric : UnitSystem.Imperial,
        });
        general.Add(new MenuItem
        {
            Label = "Interface scale",
            Value = () => $"{s.UiScale * 100f:0}%",
            Meter = () => (s.UiScale - MinScale) / (MaxScale - MinScale),
            OnChange = d => s.UiScale = MathF.Round(Math.Clamp(s.UiScale + d * 0.05f, MinScale, MaxScale), 2),
        });
        general.Add(new MenuItem
        {
            Label = "Accent colour",
            Value = () => Accents[FindAccent(s.Accent)].Name.ToUpperInvariant(),
            OnChange = d =>
            {
                var accents = Accents;
                s.Accent = accents[(FindAccent(s.Accent) + d + accents.Length) % accents.Length].Name;
            },
        });
        general.Add(new MenuItem
        {
            Label = "Reduce motion",
            Value = () => s.ReduceMotion ? "ON" : "OFF",
            OnChange = _ => s.ReduceMotion = !s.ReduceMotion,
        });
        general.Add(new MenuItem
        {
            Label = "Others may work my trains",
            Value = () => s.LetOthersWork ? "ON" : "OFF",
            OnChange = _ => s.LetOthersWork = !s.LetOthersWork,
        });
        general.Add(new MenuItem
        {
            Label = "Alerter",
            Value = () => s.Alerter.ToString().ToUpperInvariant(),
            OnChange = d => s.Alerter = (AlerterMode)(((int)s.Alerter + d + 3) % 3),
        });

        // (The window: windowed, over the whole monitor it's on, or taking a monitor over at a resolution and refresh rate of its own
        // (Display); the monitor, resolution and refresh rate only for fullscreen.)
        Func<bool> fullscreen = () => Display.Mode(s) == 2;
        display.Add(new MenuItem
        {
            Label = "Window mode",
            Value = () => Display.Modes[Display.Mode(s)].ToUpperInvariant(),
            OnChange = d => s.WindowMode = Display.Modes[(Display.Mode(s) + d + Display.Modes.Length) % Display.Modes.Length],
        });
        display.Add(new MenuItem
        {
            Label = "Fullscreen device",
            Value = () => (Display.Device(s).Name ?? "").ToUpperInvariant(),
            Enabled = fullscreen,
            OnChange = d =>
            {
                var monitors = Display.Monitors();
                var at = Array.FindIndex(monitors, m => m.Name == Display.Device(s).Name);
                s.FullscreenDevice = monitors[(Math.Max(at, 0) + d + monitors.Length) % monitors.Length].Name ?? "";
                (s.FullscreenWidth, s.FullscreenHeight, s.FullscreenRefresh) = (0, 0, 0);
            },
        });
        display.Add(new MenuItem
        {
            Label = "Fullscreen resolution",
            Value = () => Display.Resolution(Display.Device(s), s) is var (w, h) ? $"{w} X {h}" : "",
            Enabled = fullscreen,
            OnChange = d =>
            {
                var device = Display.Device(s);
                var all = Display.Resolutions(device);
                var at = Array.IndexOf(all, Display.Resolution(device, s));
                (s.FullscreenWidth, s.FullscreenHeight) = all[Math.Clamp(at - d, 0, all.Length - 1)];
            },
        });
        display.Add(new MenuItem
        {
            Label = "Refresh rate",
            Value = () => $"{Display.Rate(Display.Device(s), Display.Resolution(Display.Device(s), s), s)} HZ",
            Enabled = fullscreen,
            OnChange = d =>
            {
                var device = Display.Device(s);
                var resolution = Display.Resolution(device, s);
                var rates = Display.Rates(device, resolution);
                if (rates.Length > 0)
                    s.FullscreenRefresh = rates[Math.Clamp(Array.IndexOf(rates, Display.Rate(device, resolution, s)) - d, 0, rates.Length - 1)];
            },
        });
        display.Add(new MenuItem { Label = "VSync", Value = () => s.VSync ? "ON" : "OFF", OnChange = _ => s.VSync = !s.VSync });

        graphics.Add(new MenuItem { Label = "Quality", Heading = true });
        graphics.Add(new MenuItem
        {
            Label = "View distance",
            Value = () => Distance(s, s.ViewDistance),
            Meter = () => (s.ViewDistance - MetersPerMile) / (MaxViewDistance - MetersPerMile),
            OnChange = d => s.ViewDistance = StepDistance(s, s.ViewDistance, d),
        });
        graphics.Add(new MenuItem
        {
            Label = "Terrain textures",
            Value = () => World.GroundTextures.SizeName(Sizes[Index(s.TerrainTextures)]),
            OnChange = d => s.TerrainTextures = Sizes[Math.Clamp(Index(s.TerrainTextures) + d, 0, Sizes.Length - 1)],
        });
        graphics.Add(new MenuItem
        {
            Label = "Track textures",
            Value = () => World.GroundTextures.SizeName(Sizes[Index(s.TrackTextures)]),
            OnChange = d => s.TrackTextures = Sizes[Math.Clamp(Index(s.TrackTextures) + d, 0, Sizes.Length - 1)],
        });
        graphics.Add(new MenuItem
        {
            Label = "Road textures",
            Value = () => World.GroundTextures.SizeName(Sizes[Index(s.RoadTextures)]),
            OnChange = d => s.RoadTextures = Sizes[Math.Clamp(Index(s.RoadTextures) + d, 0, Sizes.Length - 1)],
        });
        graphics.Add(new MenuItem
        {
            Label = "Plant textures",
            Value = () => World.GroundTextures.SizeName(PlantSizes[PlantIndex(s.PlantTextures)]),
            OnChange = d => s.PlantTextures = PlantSizes[Math.Clamp(PlantIndex(s.PlantTextures) + d, 0, PlantSizes.Length - 1)],
        });
        graphics.Add(new MenuItem
        {
            Label = "Signage textures",
            Value = () => World.GroundTextures.SizeName(SignSizes[SignIndex(s.SignageTextures)]),
            OnChange = d => s.SignageTextures = SignSizes[Math.Clamp(SignIndex(s.SignageTextures) + d, 0, SignSizes.Length - 1)],
        });
        graphics.Add(new MenuItem
        {
            Label = "Vehicle textures",
            Value = () => World.GroundTextures.SizeName(Sizes[Index(s.VehicleTextures)]),
            OnChange = d => s.VehicleTextures = Sizes[Math.Clamp(Index(s.VehicleTextures) + d, 0, Sizes.Length - 1)],
        });
        graphics.Add(new MenuItem
        {
            Label = "Tree density",
            Value = () => DensityLevels[Math.Clamp(s.TreeDensity, 0, DensityLevels.Length - 1)],
            OnChange = d => s.TreeDensity = Math.Clamp(s.TreeDensity + d, 0, DensityLevels.Length - 1),
        });
        graphics.Add(new MenuItem
        {
            Label = "Tree distance",
            Value = () => $"{DistanceLevels[Math.Clamp(s.TreeDistance, 0, DistanceLevels.Length - 1)]} · {Distance(s, MathF.Min(World.Vegetation.TreeDistanceOf(s.TreeDistance), s.ViewDistance))}",
            OnChange = d => s.TreeDistance = Math.Clamp(s.TreeDistance + d, 0, DistanceLevels.Length - 1),
        });
        graphics.Add(new MenuItem
        {
            Label = "Grass density",
            Value = () => DensityLevels[Math.Clamp(s.GrassDensity, 0, DensityLevels.Length - 1)],
            OnChange = d => s.GrassDensity = Math.Clamp(s.GrassDensity + d, 0, DensityLevels.Length - 1),
        });
        graphics.Add(new MenuItem { Label = "Effects", Heading = true });
        graphics.Add(new MenuItem
        {
            Label = "Cloud quality",
            Value = () => CloudLevels[Math.Clamp(s.CloudQuality, 0, CloudLevels.Length - 1)],
            OnChange = d => s.CloudQuality = Math.Clamp(s.CloudQuality + d, 0, CloudLevels.Length - 1),
        });
        graphics.Add(new MenuItem
        {
            Label = "Ambient occlusion",
            Value = () => OcclusionLevels[Math.Clamp(s.AmbientOcclusion, 0, OcclusionLevels.Length - 1)],
            OnChange = d => s.AmbientOcclusion = Math.Clamp(s.AmbientOcclusion + d, 0, OcclusionLevels.Length - 1),
        });
        graphics.Add(new MenuItem
        {
            Label = "Volumetric heat blur",
            Value = () => CloudLevels[Math.Clamp(s.HeatBlurQuality, 0, CloudLevels.Length - 1)],
            OnChange = d => s.HeatBlurQuality = Math.Clamp(s.HeatBlurQuality + d, 0, CloudLevels.Length - 1),
        });
        graphics.Add(new MenuItem
        {
            Label = "Volumetric exhaust smoke",
            Value = () => CloudLevels[Math.Clamp(s.SmokeQuality, 0, CloudLevels.Length - 1)],
            OnChange = d => s.SmokeQuality = Math.Clamp(s.SmokeQuality + d, 0, CloudLevels.Length - 1),
        });
        graphics.Add(new MenuItem
        {
            Label = "Solar textures",
            Value = () => World.GroundTextures.SizeName(SolarSizes[SolarIndex(s.SolarTextures)]),
            OnChange = d => s.SolarTextures = SolarSizes[Math.Clamp(SolarIndex(s.SolarTextures) + d, 0, SolarSizes.Length - 1)],
        });
        // (Anti-aliasing: multisampled, each pixel's edges sampled 2, 4 or 8 times (the most the GPU can under it: RenderTarget.Samples),
        // or over frames, by ours, FSR or DLSS (those this GPU runs: World.AntiAliasing).)
        graphics.Add(new MenuItem { Label = "Anti-aliasing", Heading = true });
        graphics.Add(new MenuItem
        {
            Label = "Anti-aliasing",
            Value = () => World.AntiAliasing.Names[AntiAliasing(s)],
            OnChange = d => s.AntiAliasing = World.AntiAliasing.Next(AntiAliasing(s), d),
        });
        // (How much smaller than the picture the world's drawn, what Anti-aliasing picked building the rest, over frames:
        // WorldRenderer.WorldSize.)
        graphics.Add(new MenuItem
        {
            Label = "Upscaling",
            Value = () => World.AntiAliasing.Steps[Upscaling(s)],
            OnChange = d => s.Upscaling = Math.Clamp(Upscaling(s) + d, 0, World.AntiAliasing.Steps.Length - 1),
        });
        // (A frame made between each two drawn, in a game, by DLSS Frame Generation or FSR frame generation (those this GPU runs);
        // VSync's off while it runs.)
        if (RailWerkz.Vulkan.FrameGeneration.Any)
            graphics.Add(new MenuItem
            {
                Label = "Frame generation",
                Value = () => RailWerkz.Vulkan.FrameGeneration.Names[RailWerkz.Vulkan.FrameGeneration.Running(s.FrameGenerator)],
                OnChange = d => s.FrameGenerator = RailWerkz.Vulkan.FrameGeneration.Next(RailWerkz.Vulkan.FrameGeneration.Running(s.FrameGenerator), d),
            });

        // The picture's look: the curve that fits it to the screen, its grade, and how bright it's exposed.
        graphics.Add(new MenuItem { Label = "Picture", Heading = true });
        graphics.Add(new MenuItem
        {
            Label = "Tonemapper",
            Value = () => World.Tonemapper.Find(s.Tonemapper).Label.ToUpperInvariant(),
            OnChange = d => s.Tonemapper = Next(World.Tonemapper.All, World.Tonemapper.Find(s.Tonemapper), d).Id,
        });
        graphics.Add(new MenuItem
        {
            Label = "Color grade",
            Value = () => World.ColorGrade.Find(s.ColorGrade).Label.ToUpperInvariant(),
            OnChange = d => s.ColorGrade = Next(World.ColorGrade.All, World.ColorGrade.Find(s.ColorGrade), d).Id,
        });
        graphics.Add(new MenuItem { Label = "Auto exposure", Value = () => s.AutoExposure ? "ON" : "OFF", OnChange = _ => s.AutoExposure = !s.AutoExposure });
        graphics.Add(new MenuItem
        {
            Label = "Exposure",
            Value = () => $"{s.Exposure:0.00}",
            Meter = () => (s.Exposure - 0.1f) / 3.9f,
            OnChange = d => s.Exposure = MathF.Round(Math.Clamp(s.Exposure + d * 0.05f, 0.1f, 4f), 2),
        });

        // The time of day the world's lit at: its date, its time (a quarter hour a step), or a preset of that day's (worked out where
        // the main menu's scene is: Lighting's own).
        graphics.Add(new MenuItem { Label = "Time of day", Heading = true });
        graphics.Add(new MenuItem { Label = "Year", Value = () => s.SkyYear.ToString(), OnChange = d => SetDate(s.SkyYear + d, s.SkyMonth, s.SkyDay) });
        graphics.Add(new MenuItem { Label = "Month", Value = () => World.LocalTime.MonthName(s.SkyMonth).ToUpperInvariant(), OnChange = d => SetDate(s.SkyYear, (s.SkyMonth + d + 11) % 12 + 1, s.SkyDay) });
        graphics.Add(new MenuItem { Label = "Day", Value = () => s.SkyDay.ToString(), OnChange = d => SetDate(s.SkyYear, s.SkyMonth, s.SkyDay + d) });
        graphics.Add(new MenuItem
        {
            Label = "Time",
            Value = () => World.LocalTime.Clock(s.SkyHour),
            Meter = () => s.SkyHour / 24f,
            OnChange = d => s.SkyHour = ((MathF.Round(s.SkyHour * 4f) + d) / 4f % 24f + 24f) % 24f,
        });
        graphics.Add(new MenuItem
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

        audio.Add(Volume("Master", () => s.MasterVolume, v => s.MasterVolume = v));
        audio.Add(Volume("Music", () => s.MusicVolume, v => s.MusicVolume = v));
        audio.Add(Volume("Effects", () => s.EffectsVolume, v => s.EffectsVolume = v));
        audio.Add(Volume("Voice", () => s.VoiceVolume, v => s.VoiceVolume = v));
        foreach (var (_, menu) in _tabs)
            menu.Open();
    }

    /// A volume's slider: 0 to 100%, a twentieth a step.
    private static MenuItem Volume(string label, Func<float> get, Action<float> set) => new()
    {
        Label = label,
        Value = () => $"{get() * 100f:0}%",
        Meter = get,
        OnChange = d => set(MathF.Round(Math.Clamp(get() + d * 0.05f, 0f, 1f) * 20f) / 20f),
    };

    /// The interface scale's range.
    private const float MinScale = 0.75f, MaxScale = 1.5f;

    /// The preset last picked.
    private string _preset = World.Lighting.Presets[1];

    /// A date set in the draft, its day kept within its month.
    private void SetDate(int year, int month, int day)
    {
        var s = _draft;
        (s.SkyYear, s.SkyMonth) = (Math.Clamp(year, 1900, 2100), month);
        s.SkyDay = Math.Clamp(day, 1, DateTime.DaysInMonth(s.SkyYear, s.SkyMonth));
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
    /// Anti-aliasing as the draft has it (TAA where its choice can't run here), and its upscaling step.
    private static int AntiAliasing(Settings s) => World.AntiAliasing.Offered(s.AntiAliasing) ? s.AntiAliasing : World.AntiAliasing.Taa;
    private static int Upscaling(Settings s) => Math.Clamp(s.Upscaling, 0, World.AntiAliasing.Steps.Length - 1);

    /// A distance in whole miles or kilometres, as the draft's Units has it.
    private static string Distance(Settings s, float meters) =>
        s.Units == UnitSystem.Imperial ? $"{meters / MetersPerMile:0} MI" : $"{meters / 1000f:0} KM";

    /// As far as the view can reach: 25 miles.
    private const float MaxViewDistance = 25f * MetersPerMile;

    /// The next whole mile (1 to 25) or kilometre (2 to 40) up or down.
    private static float StepDistance(Settings s, float meters, int direction) => s.Units == UnitSystem.Imperial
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
    private static readonly string[] DistanceLevels = ["LOW", "MEDIUM", "HIGH", "ULTRA"];
    private static int SolarIndex(int size) => Array.IndexOf(SolarSizes, size) is var i and >= 0 ? i : 0;

    protected override string? Primary => "Apply";
    protected override bool PrimaryEnabled => !_draft.SameAs(Settings.Current);
    protected override string? Secondary => "Revert";
    protected override bool SecondaryEnabled => PrimaryEnabled;

    /// The draft put into effect and saved.
    protected override void OnPrimary()
    {
        Settings.Current.CopyFrom(_draft);
        Game.Instance.ApplyTheme();
        Settings.Save();
    }

    /// The draft taken back to what's in effect.
    protected override void OnSecondary() => _draft.CopyFrom(Settings.Current);

    public override void Update(float dt)
    {
        if (Keyboard.Pressed(ImGuiKey.Tab, true))
            Pick(_tab + (ImGui.GetIO().KeyShift ? -1 : 1));
        _tabs[_tab].Menu.Update();
        base.Update(dt);
    }

    private void Pick(int tab)
    {
        _tab = (tab + _tabs.Length) % _tabs.Length;
        Sfx.Toggle();
    }

    /// The tabs stacked down the left, as wide as the way back under them; the open tab's rows in a panel beside them, no wider than
    /// they read well.
    protected override void DrawPage(ImDrawListPtr draw, float2 min, float2 max)
    {
        var (tabWidth, tabHeight, gap) = (S(260f), S(44f), S(6f));
        for (var i = 0; i < _tabs.Length; i++)
        {
            var top = min.Y + i * (tabHeight + gap);
            var (tabMin, tabMax) = (new float2(min.X, top), new float2(min.X + tabWidth, top + tabHeight));
            var hovered = Frame.Over(tabMin, tabMax);
            Frame.Panel(draw, tabMin, tabMax);
            if (i == _tab)
                Frame.Lit(draw, tabMin, tabMax);
            else if (hovered)
                Frame.Hovered(draw, tabMin, tabMax);
            var text = Frame.CapsSize(Frame.TextSize, _tabs[i].Name);
            Frame.Caps(draw, Frame.TextSize, new float2(tabMin.X + S(16f), (tabMin.Y + tabMax.Y - text.Y) * 0.5f),
                i == _tab || hovered ? Rgba.White : Frame.Words, _tabs[i].Name);
            if (hovered)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                if (Keyboard.Clicked() && i != _tab)
                    Pick(i);
            }
        }

        var left = min.X + tabWidth + S(24f);
        var width = MathF.Min(max.X - left, S(1000f));
        _tabs[_tab].Menu.Draw(draw, new float2(left, min.Y), new float2(left + width, max.Y));
    }
}
