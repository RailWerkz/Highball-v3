using Highball.App;
using RailWerkz.Core.Settings;
using RailWerkz.Vulkan;
using static RailWerkz.UI.Style;

namespace Highball.Options;

/// Every setting the player changes, each described once (Setting), in the order it's shown on its page under its headings. The main
/// menu's Settings and the menu bars draw from this and nothing else.
public static class SettingList
{
    // (The lists the settings are made with: set before All, which reads them as it's made.)
    private static readonly string[] Levels4 = ["Low", "Medium", "High", "Ultra"];
    private static readonly string[] OffLevels = ["Off", "Low", "Medium", "High", "Ultra"];
    private static readonly string[] Densities = ["Off", "Low", "Medium", "High", "Ultra", "Insane"];
    private static readonly string[] AntiAliasingNames = ["Off", "TAA", "FSR", "DLSS", "MSAA 2x", "MSAA 4x", "MSAA 8x"];
    private static readonly string[] WeatherModes = ["Fixed", "Evolving"];
    private static readonly string[] Falling = Enum.GetNames<Sim.Precipitation>();
    private static readonly string[] FallingNames = ["None", "Rain", "Snow", "Sleet", "Freezing rain"];
    private static readonly string[] CompassPoints = ["N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW"];

    public static readonly Setting[] All = [.. General(), .. Display(), .. Graphics(), .. Physics(), .. View(), .. Audio(), .. Weather()];

    /// A page's settings offered in a place, in order.
    public static IEnumerable<Setting> On(Page page, Where where) => All.Where(s => s.Page == page && (s.Where & where) != 0 && s.IsOffered);

    private static IEnumerable<Setting> General()
    {
        yield return new Choice
        {
            Label = "Units", Page = Page.General, Wrap = true,
            Names = _ => ["Imperial", "Metric"],
            Get = s => (int)s.Units,
            Set = (s, v) => s.Units = (UnitSystem)v,
        };
        yield return new Range
        {
            Label = "Interface scale", Page = Page.General, Min = 0.75f, Max = 1.5f, Increment = 0.05f,
            Get = s => s.UiScale,
            Set = (s, v) => s.UiScale = v,
            Words = (_, v) => $"{v * 100f:0}%",
        };
        yield return new Choice
        {
            Label = "Theme", Page = Page.General, Wrap = true,
            Names = _ => [.. RailWerkz.UI.Theme.Names()],
            Get = s => Math.Max(0, RailWerkz.UI.Theme.Names().ToList().FindIndex(n => n.Equals(s.Theme, StringComparison.OrdinalIgnoreCase))),
            Set = (s, v) => s.Theme = RailWerkz.UI.Theme.Names()[v],
            Applied = ApplyTheme,
        };
        yield return new Toggle
        {
            Label = "Reduce motion", Page = Page.General,
            Get = s => s.ReduceMotion,
            Set = (s, v) => s.ReduceMotion = v,
            Applied = ApplyTheme,
        };
        yield return new Toggle
        {
            Label = "Others may work my trains", Page = Page.General, Where = Where.Game | Where.Front,
            Get = s => s.LetOthersWork,
            Set = (s, v) => s.LetOthersWork = v,
        };
        yield return new Toggle
        {
            Label = "AI dispatcher", Page = Page.General, Where = Where.Game | Where.Front,
            Get = s => s.AiDispatcher,
            Set = (s, v) => s.AiDispatcher = v,
        };
    }

    private static IEnumerable<Setting> Display()
    {
        Func<Settings, bool> fullscreen = s => App.Display.Mode(s) == 2;
        yield return new Choice
        {
            Label = "Window mode", Page = Page.Display, Wrap = true, Confirmed = true,
            Names = _ => App.Display.Modes,
            Get = s => App.Display.Mode(s),
            Set = (s, v) => s.WindowMode = App.Display.Modes[v],
        };
        yield return new Choice
        {
            Label = "Fullscreen device", Page = Page.Display, Wrap = true, Confirmed = true, Enabled = fullscreen,
            Names = _ => [.. App.Display.Monitors().Select(m => m.Name ?? "")],
            Get = s => Math.Max(Array.FindIndex(App.Display.Monitors(), m => m.Name == App.Display.Device(s).Name), 0),
            Set = (s, v) =>
            {
                s.FullscreenDevice = App.Display.Monitors()[v].Name ?? "";
                (s.FullscreenWidth, s.FullscreenHeight, s.FullscreenRefresh) = (0, 0, 0);
            },
        };
        // (The resolutions and refresh rates listed smallest first, so stepping right goes up: the monitor lists them largest first.)
        yield return new Choice
        {
            Label = "Fullscreen resolution", Page = Page.Display, Confirmed = true, Enabled = fullscreen,
            Names = s => [.. Resolutions(s).Select(r => $"{r.Width} x {r.Height}")],
            Get = s => Array.IndexOf(Resolutions(s), App.Display.Resolution(App.Display.Device(s), s)),
            Set = (s, v) => (s.FullscreenWidth, s.FullscreenHeight) = Resolutions(s)[v],
        };
        yield return new Choice
        {
            Label = "Refresh rate", Page = Page.Display, Confirmed = true, Enabled = fullscreen,
            Names = s => [.. Rates(s).Select(r => $"{r} Hz")],
            Get = s =>
            {
                var device = App.Display.Device(s);
                return Array.IndexOf(Rates(s), App.Display.Rate(device, App.Display.Resolution(device, s), s));
            },
            Set = (s, v) => s.FullscreenRefresh = Rates(s)[v],
        };
        yield return new Toggle
        {
            Label = "VSync", Page = Page.Display,
            Get = s => s.VSync,
            Set = (s, v) => s.VSync = v,
        };
    }

    private static (int Width, int Height)[] Resolutions(Settings s) => [.. App.Display.Resolutions(App.Display.Device(s)).Reverse()];

    private static int[] Rates(Settings s)
    {
        var device = App.Display.Device(s);
        return [.. App.Display.Rates(device, App.Display.Resolution(device, s)).Reverse()];
    }

    private static IEnumerable<Setting> Graphics()
    {
        const string quality = "Quality", effects = "Effects", weather = "Weather and light", smoothing = "Anti-aliasing", picture = "Picture";
        // (Not one of them, once a setting's been changed since: Custom.)
        yield return new Choice
        {
            Label = "Preset", Page = Page.Graphics, Group = quality,
            Names = _ => GraphicsPresets.Names,
            Get = GraphicsPresets.Of,
            Set = GraphicsPresets.Put,
            Words = (s, name) => GraphicsPresets.Of(s) < 0 ? "Custom" : name,
        };
        yield return new Range
        {
            Label = "View distance", Page = Page.Graphics, Group = quality, Min = MetresPerMile, Max = MostView, Increment = MetresPerMile,
            Get = s => s.ViewDistance,
            Set = (s, v) => s.ViewDistance = v,
            Words = Distance,
            Stepper = (s, v, d) => s.Units == UnitSystem.Imperial
                ? Math.Clamp(MathF.Round(v / MetresPerMile) + d, 1f, 25f) * MetresPerMile
                : Math.Clamp(MathF.Round(v / 1000f) + d, 2f, 40f) * 1000f,
        };
        yield return Level("Terrain and shadows", Page.Graphics, quality, Levels4, s => Math.Clamp(s.Quality, 0, 3), (s, v) => s.Quality = v);
        yield return Sizes("Terrain textures", quality, () => World.GroundTextures.Sizes, s => s.TerrainTextures, (s, v) => s.TerrainTextures = v);
        yield return Sizes("Track textures", quality, () => World.GroundTextures.Sizes, s => s.TrackTextures, (s, v) => s.TrackTextures = v);
        yield return Sizes("Road textures", quality, () => World.GroundTextures.Sizes, s => s.RoadTextures, (s, v) => s.RoadTextures = v);
        yield return Sizes("Plant textures", quality, () => World.Vegetation.TextureSizes, s => s.PlantTextures, (s, v) => s.PlantTextures = v);
        yield return Sizes("Signage textures", quality, () => World.SignMeshes.TextureSizes, s => s.SignageTextures, (s, v) => s.SignageTextures = v);
        yield return Sizes("Vehicle textures", quality, () => World.GroundTextures.Sizes, s => s.VehicleTextures, (s, v) => s.VehicleTextures = v);
        yield return Level("Tree density", Page.Graphics, quality, Densities, s => s.TreeDensity + 1, (s, v) => s.TreeDensity = v - 1);
        yield return new Choice
        {
            Label = "Tree distance", Page = Page.Graphics, Group = quality,
            Names = _ => Levels4,
            Get = s => s.TreeDistance,
            Set = (s, v) => s.TreeDistance = v,
            Words = (s, name) => $"{name} · {Distance(s, MathF.Min(World.Vegetation.TreeDistanceOf(s.TreeDistance), s.ViewDistance))}",
        };
        yield return Level("Grass density", Page.Graphics, quality, Densities, s => s.GrassDensity + 1, (s, v) => s.GrassDensity = v - 1);
        yield return new Choice
        {
            Label = "Grass distance", Page = Page.Graphics, Group = quality,
            Names = _ => Levels4,
            Get = s => s.GrassDistance,
            Set = (s, v) => s.GrassDistance = v,
            Words = (s, name) => $"{name} · {GrassDistance(s)}",
        };

        yield return Level("Cloud quality", Page.Graphics, effects, Levels4, s => s.CloudQuality, (s, v) => s.CloudQuality = v);
        yield return Level("Ambient occlusion", Page.Graphics, effects, OffLevels, s => s.AmbientOcclusion, (s, v) => s.AmbientOcclusion = v);
        yield return Level("Volumetric heat blur", Page.Graphics, effects, Levels4, s => s.HeatBlurQuality, (s, v) => s.HeatBlurQuality = v);
        yield return Level("Volumetric exhaust smoke", Page.Graphics, effects, Levels4, s => s.SmokeQuality, (s, v) => s.SmokeQuality = v);
        yield return new Toggle
        {
            Label = "Industry smoke", Page = Page.Graphics, Group = effects,
            Get = s => s.IndustrySmoke,
            Set = (s, v) => s.IndustrySmoke = v,
        };
        yield return Sizes("Solar textures", effects, () => World.Sky.SolarSizes, s => s.SolarTextures, (s, v) => s.SolarTextures = v);

        yield return Level("Volumetric lighting", Page.Graphics, weather, OffLevels, s => s.VolumetricLights, (s, v) => s.VolumetricLights = v);
        yield return Level("Particles", Page.Graphics, weather, OffLevels, s => s.Particles, (s, v) => s.Particles = v);
        yield return Level("Lamp shadows", Page.Graphics, weather, ["Off", "2 lamps", "4 lamps", "8 lamps"], s => s.LampShadows, (s, v) => s.LampShadows = v);
        yield return Level("Snow and rain", Page.Graphics, weather, Levels4, s => s.WeatherQuality, (s, v) => s.WeatherQuality = v);
        yield return Level("Water", Page.Graphics, weather, ["Off", "Low", "Medium", "High"], s => s.WaterQuality, (s, v) => s.WaterQuality = v);
        yield return new Toggle
        {
            Label = "Lens flare", Page = Page.Graphics, Group = weather,
            Get = s => s.LensFlare,
            Set = (s, v) => s.LensFlare = v,
        };

        // (Anti-aliasing in the order it's offered, the least smoothing to the most built up: those this GPU runs (World.AntiAliasing);
        // a choice it can't run taken as TAA.)
        yield return new Choice
        {
            Label = "Anti-aliasing", Page = Page.Graphics, Group = smoothing,
            Names = _ => [.. World.AntiAliasing.Order.Select(m => AntiAliasingNames[m])],
            Get = s => Array.IndexOf(World.AntiAliasing.Order, World.AntiAliasing.Offered(s.AntiAliasing) ? s.AntiAliasing : World.AntiAliasing.Taa),
            Set = (s, v) => s.AntiAliasing = World.AntiAliasing.Order[v],
            Allowed = (_, at) => World.AntiAliasing.Offered(World.AntiAliasing.Order[at]),
        };
        yield return Level("Upscaling", Page.Graphics, smoothing, ["Native", "Quality", "Balanced", "Performance"],
            s => Math.Clamp(s.Upscaling, 0, World.AntiAliasing.Steps.Length - 1), (s, v) => s.Upscaling = v);
        // (A frame made between each two drawn, in a game, by DLSS Frame Generation or FSR frame generation (those this GPU runs); VSync's
        // off while it runs.)
        yield return new Choice
        {
            Label = "Frame generation", Page = Page.Graphics, Group = smoothing, Where = Where.Game | Where.Front,
            Offered = () => FrameGeneration.Any,
            Names = _ => ["Off", "DLSS", "FSR"],
            Get = s => FrameGeneration.Running(s.FrameGenerator),
            Set = (s, v) => s.FrameGenerator = v,
            Allowed = (_, at) => FrameGeneration.Offered(at),
        };

        yield return new Choice
        {
            Label = "Tonemapper", Page = Page.Graphics, Group = picture, Wrap = true,
            Names = _ => [.. World.Tonemapper.All.Select(t => t.Label)],
            Get = s => Math.Max(World.Tonemapper.All.ToList().FindIndex(t => t.Id == World.Tonemapper.Find(s.Tonemapper).Id), 0),
            Set = (s, v) => s.Tonemapper = World.Tonemapper.All[v].Id,
        };
        yield return new Choice
        {
            Label = "Color grade", Page = Page.Graphics, Group = picture, Wrap = true,
            Names = _ => [.. World.ColorGrade.All.Select(g => g.Label)],
            Get = s => Math.Max(World.ColorGrade.All.ToList().FindIndex(g => g.Id == World.ColorGrade.Find(s.ColorGrade).Id), 0),
            Set = (s, v) => s.ColorGrade = World.ColorGrade.All[v].Id,
        };
        yield return new Toggle
        {
            Label = "Auto exposure", Page = Page.Graphics, Group = picture,
            Get = s => s.AutoExposure,
            Set = (s, v) => s.AutoExposure = v,
        };
        yield return new Range
        {
            Label = "Exposure", Page = Page.Graphics, Group = picture, Min = 0.1f, Max = 4f, Increment = 0.05f,
            Get = s => s.Exposure,
            Set = (s, v) => s.Exposure = v,
            Words = (_, v) => $"{v:0.00}",
        };
    }

    private static IEnumerable<Setting> Physics()
    {
        const string ride = "Ride", world = "World";
        yield return new Choice
        {
            Label = "Alerter", Page = Page.Physics, Wrap = true, Where = Where.Game | Where.Front,
            Names = _ => ["Off", "Realistic", "Simple"],
            Get = s => (int)s.Alerter,
            Set = (s, v) => s.Alerter = (AlerterMode)v,
        };
        yield return new Choice
        {
            Label = "Wrecks", Page = Page.Physics, Hosted = true, Where = Where.Game | Where.Front,
            Names = _ => ["Gentle", "Realistic"],
            Get = s => s.Wrecks,
            Set = (s, v) => s.Wrecks = v,
        };
        yield return Level("Computer boot", Page.Physics, "", ["Arcade", "Realistic"], s => s.ComputerBoot, (s, v) => s.ComputerBoot = v, Where.Game | Where.Front);
        yield return new Toggle
        {
            Label = "Car motion", Page = Page.Physics, Group = ride, Where = Where.Game | Where.Front,
            Get = s => s.CarMotion,
            Set = (s, v) => s.CarMotion = v,
        };
        yield return new Range
        {
            Label = "Cab motion", Page = Page.Physics, Group = ride, Min = 0f, Max = 2f, Increment = 0.1f, Where = Where.Game | Where.Front,
            Get = s => s.CabMotion,
            Set = (s, v) => s.CabMotion = v,
            Words = (_, v) => v <= 0f ? "Off" : $"{v * 100f:0}%",
        };
        yield return new Range
        {
            Label = "Head stabilization", Page = Page.Physics, Group = ride, Min = 0f, Max = 1f, Increment = 0.1f, Where = Where.Game | Where.Front,
            Enabled = s => s.CabMotion > 0f,
            Get = s => s.HeadStabilisation,
            Set = (s, v) => s.HeadStabilisation = v,
            Words = (_, v) => $"{v * 100f:0}%",
        };
        foreach (var tuned in Tuned())
            yield return tuned;
        yield return new Toggle
        {
            Label = "Road traffic", Page = Page.Physics, Group = world, Where = Where.Game | Where.Front,
            Get = s => s.RoadTraffic,
            Set = (s, v) => s.RoadTraffic = v,
        };
    }

    /// The game-wide physics (Settings.Physics: Sim.Tuning), the host's in a joined game; in the units set.
    private static IEnumerable<Setting> Tuned()
    {
        const string couplers = "Couplers", grip = "Grip and brakes", derailing = "Derailment", engines = "Locomotives";
        yield return Tune("Knuckle breaks above", couplers, 2f, 13.5f, 0.2235f, p => p.BreakSpeed, (p, v) => p.BreakSpeed = v, Speed);
        yield return Tune("Trains crash above", couplers, 3f, 18f, 0.2235f, p => p.CrashSpeed, (p, v) => p.CrashSpeed = v, Speed);
        yield return Tune("Knuckle slack", couplers, 0.003175f, 0.0381f, 0.0015875f, p => p.FreeSlack, (p, v) => p.FreeSlack = v,
            (s, v) => s.Units == UnitSystem.Imperial ? $"{v / 0.0254f:0.00} in" : $"{v * 100f:0.0} cm");
        yield return Tune("Braked wheel grip", grip, 0.1f, 0.4f, 0.01f, p => p.BrakeAdhesion, (p, v) => p.BrakeAdhesion = v, (_, v) => $"{v:0.00}");
        yield return Tune("Sand grip", grip, 1f, 1.6f, 0.05f, p => p.SandGrip, (p, v) => p.SandGrip = v, (_, v) => $"×{v:0.00}");
        yield return Tune("Brakes fade from", grip, 200f, 450f, 5f, p => p.FadeFrom, (p, v) => p.FadeFrom = v,
            (s, v) => s.Units == UnitSystem.Imperial ? $"{v * 9f / 5f + 32f:0} °F" : $"{v:0} °C");
        yield return Tune("Brake pipe leak", grip, 0f, 7.5e-4f, 1.5e-5f, p => p.PipeLeak, (p, v) => p.PipeLeak = v, (_, v) => $"×{v / 1.5e-4f:0.0}");
        yield return Tune("Flange climb limit", derailing, 0.6f, 1.5f, 0.05f, p => p.NadalLimit, (p, v) => p.NadalLimit = v, (_, v) => $"{v:0.00}");
        yield return Tune("Off the end above", derailing, 0.5f, 6f, 0.2235f, p => p.OffEndSpeed, (p, v) => p.OffEndSpeed = v, Speed);
        yield return Tune("Cars thrown above", derailing, 5f, 22f, 0.2235f, p => p.WreckSpeed, (p, v) => p.WreckSpeed = v, Speed);
        yield return Tune("Faults every", engines, 1f, 200f, 1f, p => p.FaultHours, (p, v) => p.FaultHours = v, (_, v) => $"{v:0} h");
    }

    /// A tuned figure (Settings.Physics), the host's in a joined game.
    private static Range Tune(string label, string group, float min, float max, float step, Func<PhysicsTuning, double> get,
        Action<PhysicsTuning, double> set, Func<Settings, float, string> words) => new()
    {
        Label = label, Page = Page.Physics, Group = group, Min = min, Max = max, Increment = step, Hosted = true, Where = Where.Game | Where.Front,
        Get = s => (float)get(s.Physics),
        Set = (s, v) => set(s.Physics, v),
        Words = words,
    };

    /// A speed (m/s) in miles or kilometres an hour, as Units is set.
    private static string Speed(Settings s, float v) =>
        s.Units == UnitSystem.Imperial ? $"{v * (float)Units.MphPerMetrePerSecond:0} mph" : $"{v * 3.6f:0} km/h";

    private static IEnumerable<Setting> View()
    {
        yield return new Toggle
        {
            Label = "Control hints", Page = Page.View, Where = Where.Game | Where.Front,
            Get = s => s.ControlHints,
            Set = (s, v) => s.ControlHints = v,
        };
        yield return new Toggle
        {
            Label = "Control silhouettes", Page = Page.View, Where = Where.Game | Where.Front,
            Get = s => s.ControlSilhouettes,
            Set = (s, v) => s.ControlSilhouettes = v,
        };
    }

    private static IEnumerable<Setting> Audio()
    {
        yield return Volume("Master", s => s.MasterVolume, (s, v) => s.MasterVolume = v);
        yield return Volume("Music", s => s.MusicVolume, (s, v) => s.MusicVolume = v);
        yield return Volume("Effects", s => s.EffectsVolume, (s, v) => s.EffectsVolume = v);
        yield return Volume("Voice", s => s.VoiceVolume, (s, v) => s.VoiceVolume = v);
    }

    /// The weather as it's set: fixed as it is, or evolving from it; the air, the wind, the sky, and (fixed) what's falling and the snow
    /// lying, as far as the temperature allows (Sim.Weather.Fits, MostSnowLying: what can't be at it is greyed out, or shown as what it
    /// becomes). Evolving decides what falls and the snow itself. The host's in a joined game. Temperatures, wind speeds and snow depths
    /// in the units set.
    private static IEnumerable<Setting> Weather()
    {
        const string air = "Air", wind = "Wind", sky = "Sky";
        yield return new Choice
        {
            Label = "Mode", Page = Page.Weather, Wrap = true, Hosted = true, Where = Where.Game | Where.Editor,
            Names = _ => WeatherModes,
            Get = s => Math.Max(Array.IndexOf(WeatherModes, s.WeatherMode), 0),
            Set = (s, v) => s.WeatherMode = WeatherModes[v],
        };
        yield return new Range
        {
            Label = "Temperature", Page = Page.Weather, Group = air, Min = -30f, Max = 45f, Increment = 1f, Hosted = true, Where = Where.Game | Where.Editor,
            Get = s => s.Temperature,
            Set = (s, v) => s.Temperature = v,
            Words = (s, v) => s.Units == UnitSystem.Imperial ? $"{v * 9f / 5f + 32f:0} °F" : $"{v:0} °C",
        };
        yield return new Range
        {
            Label = "Humidity", Page = Page.Weather, Group = air, Min = 0.05f, Max = 1f, Increment = 0.05f, Hosted = true, Where = Where.Game | Where.Editor,
            Get = s => s.Humidity,
            Set = (s, v) => s.Humidity = v,
            Words = (_, v) => $"{v * 100f:0}%",
        };
        yield return new Range
        {
            Label = "Wind speed", Page = Page.Weather, Group = wind, Min = 0f, Max = 30f, Increment = 1f, Hosted = true, Where = Where.Game | Where.Editor,
            Get = s => s.WindSpeed,
            Set = (s, v) => s.WindSpeed = v,
            Words = (s, v) => s.Units == UnitSystem.Imperial ? $"{v * (float)Units.MphPerMetrePerSecond:0} mph" : $"{v * 3.6f:0} km/h",
        };
        yield return new Range
        {
            Label = "Wind from", Page = Page.Weather, Group = wind, Min = 0f, Max = 360f, Increment = 22.5f, Wrap = true, Hosted = true,
            Where = Where.Game | Where.Editor,
            Get = s => s.WindDirection,
            Set = (s, v) => s.WindDirection = v,
            Words = (_, v) => $"{CompassPoints[(int)MathF.Round(v / 22.5f) % 16]} · {v:0}°",
        };
        yield return new Range
        {
            Label = "Gusts", Page = Page.Weather, Group = wind, Min = 0f, Max = 1f, Increment = 0.1f, Hosted = true, Where = Where.Game | Where.Editor,
            Get = s => s.Gustiness,
            Set = (s, v) => s.Gustiness = v,
            Words = (_, v) => $"{v * 100f:0}%",
        };
        yield return new Choice
        {
            Label = "Falling", Page = Page.Weather, Group = sky, Wrap = true, Hosted = true, Where = Where.Game | Where.Editor,
            Enabled = Fixed,
            Names = _ => FallingNames,
            Get = s => Math.Max(Array.IndexOf(Falling, s.Precipitation), 0),
            Set = (s, v) => s.Precipitation = Falling[v],
            Allowed = (s, at) => Sim.Weather.Fits((Sim.Precipitation)at, s.Temperature),
            Words = (s, name) => FallingNames[(int)Sim.Weather.Fit(Enum.TryParse<Sim.Precipitation>(s.Precipitation, out var p) ? p : Sim.Precipitation.None, s.Temperature)],
        };
        yield return new Range
        {
            Label = "How hard", Page = Page.Weather, Group = sky, Min = 0.1f, Max = 1f, Increment = 0.1f, Hosted = true, Where = Where.Game | Where.Editor,
            Enabled = s => Fixed(s) && s.Precipitation != "None",
            Get = s => s.PrecipitationRate,
            Set = (s, v) => s.PrecipitationRate = v,
            Words = (_, v) => $"{v * 100f:0}%",
        };
        yield return new Range
        {
            Label = "Fog", Page = Page.Weather, Group = sky, Min = 0f, Max = 1f, Increment = 0.1f, Hosted = true, Where = Where.Game | Where.Editor,
            Get = s => s.Fog,
            Set = (s, v) => s.Fog = v,
            Words = (_, v) => v <= 0f ? "None" : $"{v * 100f:0}%",
        };
        yield return new Range
        {
            Label = "Snow lying", Page = Page.Weather, Group = sky, Min = 0f, Max = 1.5f, Increment = 0.05f, Hosted = true, Where = Where.Game | Where.Editor,
            Enabled = s => Fixed(s) && Sim.Weather.MostSnowLying(s.Temperature) > 0f,
            Get = s => s.SnowCover,
            Set = (s, v) => s.SnowCover = v,
            Words = (s, v) =>
            {
                v = Math.Min(v, Sim.Weather.MostSnowLying(s.Temperature));
                return v <= 0f ? "None" : s.Units == UnitSystem.Imperial ? $"{v / 0.0254f:0} in" : $"{v * 100f:0} cm";
            },
        };
    }

    /// Whether the weather's fixed (what falls and the snow lying set here), not evolving (decided by the weather).
    private static bool Fixed(Settings s) => s.WeatherMode != "Evolving";

    /// A volume: 0 to 100%, a twentieth a step.
    private static Range Volume(string label, Func<Settings, float> get, Action<Settings, float> set) => new()
    {
        Label = label, Page = Page.Audio, Min = 0f, Max = 1f, Increment = 0.05f,
        Get = get,
        Set = set,
        Words = (_, v) => $"{v * 100f:0}%",
    };

    /// One of a list of levels, held as its place in the list, stopping at either end.
    private static Choice Level(string label, Page page, string group, string[] levels, Func<Settings, int> get, Action<Settings, int> set,
        Where where = Where.All) => new()
    {
        Label = label, Page = page, Group = group, Where = where,
        Names = _ => levels,
        Get = get,
        Set = set,
    };

    /// A texture's size (pixels a side) from those it can be: 1K, 2K, 4K…; one that's none of them taken as the nearest offered.
    private static Choice Sizes(string label, string group, Func<int[]> sizes, Func<Settings, int> get, Action<Settings, int> set) => new()
    {
        Label = label, Page = Page.Graphics, Group = group,
        Names = _ => [.. sizes().Select(World.GroundTextures.SizeName)],
        Get = s =>
        {
            var all = sizes();
            var at = Array.IndexOf(all, get(s));
            return at >= 0 ? at : Math.Max(Array.IndexOf(all, 2048), 0);
        },
        Set = (s, v) => set(s, sizes()[v]),
    };

    private static void ApplyTheme() => Game.Instance.ApplyTheme();

    /// How far the Grass distance setting has grass drawn: whole miles or kilometres once it's a few, else to the nearest hundred feet or metres
    /// or tenth of a mile.
    private static string GrassDistance(Settings s)
    {
        var metres = MathF.Min(World.Vegetation.GrassDistanceOf(s.GrassDistance), s.ViewDistance);
        if (metres > 3000f)
            return Distance(s, metres);
        return s.Units != UnitSystem.Imperial ? metres < 1000f ? $"{metres:0} m" : $"{metres / 1000f:0.#} km"
            : metres < 500f ? $"{MathF.Round(metres * 3.28084f / 100f) * 100f:0} ft" : $"{metres / MetresPerMile:0.0} mi";
    }

    /// A distance in whole miles or kilometres, as Units is set.
    private static string Distance(Settings s, float metres) =>
        s.Units == UnitSystem.Imperial ? $"{metres / MetresPerMile:0} mi" : $"{metres / 1000f:0} km";

    /// A name in capitals (an accent's) as it's read: its first letter a capital, the rest small.
    private static string Title(string name) => name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..].ToLowerInvariant();

    private const float MetresPerMile = (float)Units.MetresPerMile;
    private const float MostView = 25f * MetresPerMile;

}
