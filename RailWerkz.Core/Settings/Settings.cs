using System.Text.Json;
using System.Text.Json.Serialization;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace RailWerkz.Core.Settings;

public enum UnitSystem { Imperial, Metric }

/// The alerter on the engine the player drives (Settings.Alerter): none; realistic, its time before it warns shorter the faster the train
/// goes; or simple, the same time at any speed.
public enum AlerterMode { Off, Realistic, Simple }

/// Everything the player chooses and everything the game remembers, saved as JSON in the user's data folder.
/// A kind of lamp's light (Settings.LampLights).
public sealed class LampSetting
{
    public float Kelvin { get; set; }
    /// Its light a metre off down its beam, as the sun's is measured (3.4 on a surface facing it): v2's light poles'.
    public float Power { get; set; }
    public float Range { get; set; }
    public float Inner { get; set; }
    public float Outer { get; set; }

    /// Where the beam ends on its pole's side (degrees off the way it points): a head's shielded behind, so its light doesn't climb
    /// the pole it hangs from.
    public float PoleSide { get; set; } = 65f;

    /// How far its beam's tipped up from straight down, out away from its pole (degrees): a cobra's out over the track, a yard tower's
    /// heads each out from the mast.
    public float Aim { get; set; }
}

/// A locomotive's lamp's light (Settings.LocoLamps): its colour temperature (kelvin), its light a metre off (as LampSetting.Power), how
/// far it reaches (metres), its beam's fade and edge (degrees off its middle), and how far its beam's tipped down (degrees).
public sealed class LocoLamp
{
    public float Kelvin { get; set; }
    public float Power { get; set; }
    public float Range { get; set; }
    public float Inner { get; set; }
    public float Outer { get; set; }
    public float Down { get; set; }
}

/// A kind of locomotive's lamps (Settings.LocoLamps): its headlights', and its ditch lights'.
public sealed class LocoLamps
{
    public LocoLamp Headlight { get; set; } = new() { Kelvin = 4300f, Power = 12000f, Range = 450f, Inner = 3f, Outer = 10f, Down = 2f };
    public LocoLamp Ditch { get; set; } = new() { Kelvin = 4300f, Power = 4000f, Range = 160f, Inner = 6f, Outer = 18f, Down = 3.4f };
}

/// The game-wide physics the player can tune (Settings.Physics; Highball's Tuning: the host's in a joined game), each as the simulation
/// takes it, in SI units, its default the game's own. A vehicle's own numbers are its Vehicle.xml's, not these.
public sealed class PhysicsTuning
{
    /// Closing speeds (m/s) past which a coupling breaks a knuckle instead of coupling, and past which the trains crash instead.
    public double BreakSpeed { get; set; } = 6.71;
    public double CrashSpeed { get; set; } = 8.94;

    /// A knuckle's play (metres).
    public double FreeSlack { get; set; } = 0.0127;

    /// The most of a car's weight its braked wheels hold on dry rail, and how much more grip sand gives an engine's wheels (a factor).
    public double BrakeAdhesion { get; set; } = 0.25;
    public double SandGrip { get; set; } = 1.2;

    /// The wheel temperature (°C) at which brake shoes start to fade.
    public double FadeFrom { get; set; } = 315.0;

    /// Each car's brake pipe leak (the air brake's per-car leak conductance).
    public double PipeLeak { get; set; } = 1.5e-4;

    /// The flange-climb limit (sideways push over downward load), the speed (m/s) past which running off the end of the track
    /// derails, and the speed (m/s) past which a derailed car's thrown off on straight track (sooner off a curve).
    public double NadalLimit { get; set; } = 1.0;
    public double OffEndSpeed { get; set; } = 2.5;
    public double WreckSpeed { get; set; } = 11.2;

    /// An engine's average running time between faults (hours).
    public double FaultHours { get; set; } = 25.0;

    /// A copy, nothing shared.
    public PhysicsTuning Clone() => (PhysicsTuning)MemberwiseClone();
}

public sealed class Settings
{
    // Display
    /// The interface theme (RailWerkz.UI.Theme): a file in Content/UI/Themes or the user folder's Themes.
    public string Theme { get; set; } = "Dispatcher";
    /// The theme EDITOR_V5 is drawn in, its own (picked from its View menu).
    public string EditorTheme { get; set; } = "Slate";
    /// How the game's shown: "Windowed", "Borderless" (a window over the whole monitor it's on) or "Fullscreen" (the monitor taken
    /// over, at its own resolution and refresh rate).
    public string WindowMode { get; set; } = "Windowed";
    /// Fullscreen's monitor (by name; none: the main one), resolution and refresh rate (none: the monitor's own, as the desktop has it).
    public string FullscreenDevice { get; set; } = "";
    public int FullscreenWidth { get; set; }
    public int FullscreenHeight { get; set; }
    public int FullscreenRefresh { get; set; }
    /// The window as it was last left, when not fullscreen or maximized; no width until there's been one.
    public int WindowWidth { get; set; }
    public int WindowHeight { get; set; }
    public int WindowX { get; set; }
    public int WindowY { get; set; }
    public bool WindowMaximized { get; set; }
    /// The dispatcher's name, as TMDS shows it (its User Profile).
    public string DispatcherFirst { get; set; } = "";
    public string DispatcherMiddle { get; set; } = "";
    public string DispatcherLast { get; set; } = "";
    public bool VSync { get; set; } = true;
    public float UiScale { get; set; } = 1f;
    public bool ReduceMotion { get; set; }
    /// Whether other players may work this player's trains in a game: their cars' handbrakes, loads and tags, taking control of them, and
    /// uncoupling them (told to the host).
    public bool LetOthersWork { get; set; }
    /// Whether the AI dispatcher runs the subdivisions no player has, in a game this player's alone in or hosts (Highball's AiDispatcher).
    public bool AiDispatcher { get; set; } = true;
    /// The alerter on the engines this player drives (Highball's Alerter): off, realistic or simple.
    public AlerterMode Alerter { get; set; }

    // Graphics
    public int Quality { get; set; } = 2; // 0 LOW, 1 MEDIUM, 2 HIGH, 3 ULTRA
    public float ViewDistance { get; set; } = 8000f;
    public float FieldOfView { get; set; } = 60f;
    /// How far the sun's shadows reach, metres (400 to 3000; SunShadows).
    public float ShadowDistance { get; set; } = 1500f;
    public string Skybox { get; set; } = "Procedural";
    /// The procedural sky's date and time, as a clock on the route would show them (see SunPosition).
    public int SkyYear { get; set; } = 2026;
    public int SkyMonth { get; set; } = 6;
    public int SkyDay { get; set; } = 21;
    public float SkyHour { get; set; } = 10f;
    /// The region whose clock the time's set on (a time zone's id; the computer's own when empty), for its daylight saving.
    public string SkyRegion { get; set; } = "";
    /// Whether the date and time are the computer's own moment, on the region's clock (World.GameClock), not run on from where they're set.
    public bool SkyMatchComputer { get; set; }
    public float Exposure { get; set; } = 0.62f;

    /// How the night's seen: how far the exposure may open up in the dark (0 to 1; PostProcess.MostOpen), how bright the stars and the
    /// Milky Way are, and the moonlight (1: v2's moon, Sky.MoonStrength).
    public float NightBrightness { get; set; } = 0.75f;
    public float StarBrightness { get; set; } = 1f;
    public float Moonlight { get; set; } = 1f;

    /// The sun's height (degrees) at which lamps switch on as it sets and off as it rises.
    public float LampSwitchDegrees { get; set; } = 3f;

    /// Each kind of lamp (by its light model's name): its colour temperature (kelvin), its light a metre off (LampSetting.Power), how
    /// far it reaches (metres), and its beam's fade and edge (degrees off its middle; past 90 it lights behind it too). v2's light
    /// poles' by default.
    public Dictionary<string, LampSetting> LampLights { get; set; } = new()
    {
        ["light_cobra"] = new LampSetting { Kelvin = 2900f, Power = 220f, Range = 32f, Inner = 35f, Outer = 58f, PoleSide = 65f },
        ["light_platform"] = new LampSetting { Kelvin = 2900f, Power = 45f, Range = 14f, Inner = 42f, Outer = 70f },
        ["light_yard_mast"] = new LampSetting { Kelvin = 2900f, Power = 900f, Range = 70f, Inner = 37f, Outer = 62f, PoleSide = 50f },
        ["light_wood_flood"] = new LampSetting { Kelvin = 3500f, Power = 500f, Range = 45f, Inner = 30f, Outer = 55f, PoleSide = 50f },
        ["light_area"] = new LampSetting { Kelvin = 4000f, Power = 300f, Range = 35f, Inner = 40f, Outer = 68f, PoleSide = 55f },
    };

    /// Each kind of locomotive's lamps (by its vehicle's id), as set in a game (VehicleWindow); a kind not here lit as LocoLamps is
    /// at first.
    public Dictionary<string, LocoLamps> LocoLamps { get; set; } = [];

    /// What the sky's built from that these change, to tell when it's to be built again.
    public int SkyLightingKey() => HashCode.Combine(StarBrightness, Moonlight, LampSwitchDegrees);
    /// Open up as the light falls, the way an eye or a camera does.
    public bool AutoExposure { get; set; } = true;
    public bool SunShadows { get; set; } = true;
    /// The ground's materials' textures, pixels a side: 1024, 2048 or 4096 (the Terrain textures setting's 1K, 2K and 4K).
    public int TerrainTextures { get; set; } = 2048;
    /// The track's (and grade crossings') textures, pixels a side: 1024, 2048 or 4096 (the Track textures setting's 1K, 2K and 4K).
    public int TrackTextures { get; set; } = 2048;
    /// A grade crossing's road and panels' textures, pixels a side: 1024, 2048 or 4096 (the Road textures setting's 1K, 2K and 4K).
    public int RoadTextures { get; set; } = 2048;
    /// The plants' textures, pixels a side: 1024 or 2048 (the Plant textures setting's 1K and 2K).
    public int PlantTextures { get; set; } = 1024;
    /// The road signs' textures, pixels a side: 1024 or 2048 (the Signage textures setting's 1K and 2K).
    public int SignageTextures { get; set; } = 1024;
    /// The rail vehicles' textures, pixels a side: 1024, 2048 or 4096 (the Vehicle textures setting's 1K, 2K and 4K; a texture made no
    /// bigger than it was drawn, its biggest).
    public int VehicleTextures { get; set; } = 2048;
    /// The sun's and moon's maps, pixels wide: 2048 or 8192 (the Solar textures setting's 2K and 8K).
    public int SolarTextures { get; set; } = 2048;
    /// How fine the clouds are: 0 Low, 1 Medium, 2 High, 3 Ultra (the Cloud quality setting).
    public int CloudQuality { get; set; } = 2;
    /// How fine the ambient occlusion is: 0 Off, 1 Low, 2 Medium, 3 High, 4 Ultra (the Ambient occlusion setting).
    public int AmbientOcclusion { get; set; } = 3;
    /// How fine engines' exhaust smoke is: 0 Low, 1 Medium, 2 High, 3 Ultra (the Volumetric exhaust smoke setting).
    public int SmokeQuality { get; set; } = 2;
    /// Whether industries' stacks smoke (the Industry smoke setting).
    public bool IndustrySmoke { get; set; } = true;
    /// How fine and how far off the shimmer of the hot air over engines' stacks is: 0 Low, 1 Medium, 2 High, 3 Ultra (the Volumetric
    /// heat blur setting).
    public int HeatBlurQuality { get; set; } = 2;
    /// How many trees grow: -1 Off (none), 0 Low, 1 Medium, 2 High, 3 Ultra, 4 Insane (the Tree density setting: a quarter, half, three quarters, all
    /// and a quarter more again of what the land calls for).
    public int TreeDensity { get; set; } = 3;
    /// How far off trees are drawn: 0 Low, 1 Medium, 2 High, 3 Ultra (the Tree distance setting: 2, 4, 6 and 8 km, never past the view
    /// distance).
    public int TreeDistance { get; set; } = 0;
    /// How thick the grass grows: -1 Off (none, nor bushes), 0 Low, 1 Medium, 2 High, 3 Ultra, 4 Insane (the Grass density setting: as it always grew, then a
    /// quarter more each step, to twice as thick).
    public int GrassDensity { get; set; } = 0;
    /// How far off grass goes on being drawn on the ground past its blades: 0 Low, 1 Medium, 2 High, 3 Ultra (the Grass distance setting: 300 m, 1 km, 3 km
    /// and the view distance).
    public int GrassDistance { get; set; } = 3;
    /// The sky's clouds, by its preset's id (World.CloudPreset: Clear, FairWeather, Layered, Storm, Cumulus, Stratocumulus, Altocumulus, Nimbostratus, Cumulonimbus, Cirrus).
    public string Clouds { get; set; } = "FairWeather";
    /// How the picture's edges are smoothed (the Anti-aliasing setting): 0 not at all (Off); built up over jittered frames by 1 our
    /// temporal anti-aliasing (TAA), 2 AMD FSR or 3 NVIDIA DLSS; or multisampled, each pixel's edges sampled 4: 2, 5: 4 or 6: 8 times. A
    /// choice the GPU can't run is taken as TAA (World.AntiAliasing.Mode).
    public int AntiAliasing { get; set; } = 1;

    /// How much smaller than the screen the world is drawn, for the Anti-aliasing setting's choice to build up: 0 Native (all of it:
    /// DLAA, FSR's native AA), 1 Quality (two thirds), 2 Balanced, 3 Performance (half) (the Upscaling setting). Taken only where it's built up over frames (TAA, FSR, DLSS).
    public int Upscaling { get; set; }

    /// Whether a frame's made between each two drawn, in a game, and by what: 0 Off, 1 NVIDIA DLSS Frame Generation, 2 AMD FSR frame
    /// generation (the Frame generation setting; VSync off while it runs). A choice the GPU can't run is taken as the other, where that
    /// one runs (RailWerkz.Vulkan.FrameGeneration.Mode).
    public int FrameGenerator { get; set; }

    public bool Bloom { get; set; } = true;
    public bool GodRays { get; set; } = true;

    /// The finished picture's look, by ColorGrade's id.
    public string ColorGrade { get; set; } = "Neutral";

    /// The curve that fits the picture to the screen, by Tonemapper's id. ACES (Narkowicz's fit) is the one it always had.
    public string Tonemapper { get; set; } = "Aces";

    /// How deep the volumetric lighting is: 0 Off, 1 Low, 2 Medium, 3 High, 4 Ultra (the Volumetric lighting setting: fog, haze, sun
    /// shafts and lamp beams in one froxel volume, its cells finer each step).
    public int VolumetricLights { get; set; } = 3;
    /// How many motes, flakes and drops are drawn near the camera: 0 Off, 1 Low, 2 Medium, 3 High, 4 Ultra (the Particles setting).
    public int Particles { get; set; } = 3;
    /// How many lamps cast shadows (the lead unit's headlight and ditch lights, the nearest yard towers): 0 Off, 1 two, 2 four, 3 eight
    /// (the Lamp shadows setting).
    public int LampShadows { get; set; } = 2;
    /// How fine snow and rain look on the ground and on trains, and what trains throw up: 0 Low, 1 Medium, 2 High, 3 Ultra (the Snow and
    /// rain setting).
    public int WeatherQuality { get; set; } = 2;
    /// Whether bright lights facing the camera flare and glare in the air they shine through (the Lens flare setting).
    public bool LensFlare { get; set; } = true;
    /// How lakes and rivers are drawn: 0 Off, 1 Low (flat), 2 Medium (flowing, small waves), 3 High (full waves, reflections) (the Water
    /// setting).
    public int WaterQuality { get; set; } = 3;

    // Ride and physics (General's Ride rows).
    /// Whether the cars' bodies ride on their springs as they're drawn: bounce, pitch, roll, sway and their trucks' hunting (the Car motion
    /// setting; off, they ride stiff on the track).
    public bool CarMotion { get; set; } = true;
    /// How strongly the cab view's seat and head move with the cab (0, off: the cab's camera fixed; to 2), and how far the head holds the
    /// horizon against the cab's roll and pitch (0 not at all to 1 fully) (the Cab motion and Head stabilisation settings).
    public float CabMotion { get; set; } = 1f;
    public float HeadStabilisation { get; set; } = 0.7f;
    /// Whether the cab control under the pointer shows a card saying what it is, and whether it's outlined (the Control hints and Control
    /// silhouettes settings).
    public bool ControlHints { get; set; } = true;
    public bool ControlSilhouettes { get; set; } = true;
    /// How readily trains derail and couplers break, and how violent a wreck is: 0 Gentle, 1 Realistic (the Wrecks setting). Hosting, it's
    /// the host's.
    public int Wrecks { get; set; } = 1;
    /// How long an engine's computer takes to boot: 0 Arcade (a tenth of its own time), 1 Realistic (its own: Vehicle.xml Electrical Boot)
    /// (the Computer boot setting). Hosting, it's the host's (a joined game's own only scales how its boot is shown, to match).
    public int ComputerBoot { get; set; }
    /// Whether road vehicles drive the roads near the camera and the trains, stopping at crossings (the Road traffic setting).
    public bool RoadTraffic { get; set; } = true;

    /// The game-wide physics as tuned (PhysicsTuning: its defaults the game's own). Hosting, it's the host's.
    public PhysicsTuning Physics { get; set; } = new();

    // Weather (Time & Weather, in a game or the editor). Hosting or alone, it's this game's weather; joined, the host's is shown.
    /// Fixed (as set here) or Evolving (drifting from what's set here, fronts coming through).
    public string WeatherMode { get; set; } = "Fixed";
    /// The air's temperature (°C), how humid it is (0 to 1), the wind (m/s, the way it blows from in degrees clockwise from north, and how
    /// gusty: 0 steady to 1), what's falling (None, Rain, Snow, Sleet, FreezingRain) and how hard (0 to 1), fog (0 to 1), and how deep
    /// snow's lying when the game starts (metres).
    public float Temperature { get; set; } = 15f;
    public float Humidity { get; set; } = 0.6f;
    public float WindSpeed { get; set; } = 3f;
    public float WindDirection { get; set; } = 270f;
    public float Gustiness { get; set; } = 0.3f;
    public string Precipitation { get; set; } = "None";
    public float PrecipitationRate { get; set; } = 0.5f;
    public float Fog { get; set; }
    public float SnowCover { get; set; }

    // Audio
    public float MasterVolume { get; set; } = 0.8f;
    public float MusicVolume { get; set; } = 0.55f;
    public float EffectsVolume { get; set; } = 0.9f;
    public float VoiceVolume { get; set; } = 1f;

    // Simulation
    public UnitSystem Units { get; set; } = UnitSystem.Imperial;

    /// The keys of each bind the player's changed (by its id: Highball's Bindings), each as its words ("Ctrl+Z"); an empty list,
    /// unbound. A bind not here has its own defaults.
    public Dictionary<string, string[]> Keybinds { get; set; } = [];

    /// The route editor's tool options as last left (name to value: EditorScreen.ToolOptions), read back when it opens.
    public Dictionary<string, string> EditorTools { get; set; } = [];

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    private static string FilePath => Path.Combine(ContentPath.UserData, "Settings.json");

    public static Settings Current { get; private set; } = new();

    /// A copy of these settings, nothing shared with them.
    public Settings Clone() => JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(this, Options), Options)!;

    /// Every setting taken from others (copied: nothing shared with them).
    public void CopyFrom(Settings other)
    {
        var copy = other.Clone();
        foreach (var property in typeof(Settings).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            if (property.CanWrite)
                property.SetValue(this, property.GetValue(copy));
    }

    /// Whether every setting's the same as others'.
    public bool SameAs(Settings other) => JsonSerializer.Serialize(this, Options) == JsonSerializer.Serialize(other, Options);

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var text = File.ReadAllText(FilePath);
                Current = JsonSerializer.Deserialize<Settings>(text, Options) ?? new Settings();
                // (A kind of lamp added since these were saved has its defaults: the saved list takes the whole list's place.)
                foreach (var (model, lamp) in new Settings().LampLights)
                    Current.LampLights.TryAdd(model, lamp);
            }
        }
        catch (Exception e)
        {
            Log.Warn($"Settings unreadable, starting fresh: {e.Message}");
            Current = new Settings();
        }
    }

    public static void Save()
    {
        try
        {
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, Options));
        }
        catch (Exception e)
        {
            Log.Warn($"Could not save settings: {e.Message}");
        }
    }
}
