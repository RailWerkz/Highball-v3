using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Core.Time;
using RailWerkz.Vulkan;

namespace Highball.World;

/// Draws the world: the terrain, then the sky, into an HDR target (Render, before the present pass), then maps that onto the screen
/// with a filmic curve (Composite, inside the present pass, under the interface). The ground's lit by the sun and the sky
/// (lighting.glsl), with the sun's cascaded shadows and the far land's horizon map (SunShadows, TerrainHorizon), and the picture goes
/// through temporal anti-aliasing, bloom, exposure and god rays (PostProcess), as v2's. What v2 drew besides (track, models, plants,
/// lamps, clouds, weather, smoke) comes back with them.
public sealed class WorldRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct TerrainPush
    {
        public float4x4 ViewProjection;
        public float4 Offset;
        public float4 Camera;
        public float4 Sun;
        /// The camera's x and z wrapped to TexturePeriod, worked out in doubles: what ground textures are laid from.
        public float4 TexOrigin;
    }

    /// A vehicle part's push (vehicle.vert): the frame's, its place and turn, its lenses' glow in the camera's and the sun's spare w,
    /// where it was last frame from where it is now and how it was turned then, its number, and the snow on its vehicle.
    [StructLayout(LayoutKind.Sequential)]
    private struct VehiclePush
    {
        public float4x4 ViewProjection;
        public float4 Offset;
        public float4 Camera;
        public float4 Sun;
        public float4 Turn;
        public float4 Moved;
        public float4 Before;
        public float4 Number;
        public float4 Snow;
    }

    /// How far texture coordinates run before they wrap. The camera's own position is a float in the shaders (Camera.Wrapped), which
    /// can move in steps of most of a centimetre; textures laid from it would step with it. Laid from the camera's place
    /// within this period instead (exact to half a millimetre), they glide. It's a whole number of every ground texture's repeat
    /// (terrain.frag: 4, 6, 9, 12 and 7 m) and of terrain.frag's larger, turned layer of each (5 x Second x its repeat, from the 3-4-5
    /// Turn), so the wrap leaves no seam in them. Change a repeat or Second and this must change too.
    public const double TexturePeriod = 6804.0;

    private static float4 TexOriginOf(Camera camera)
    {
        static double Wrap(double v) => v - Math.Floor(v / TexturePeriod) * TexturePeriod;
        return new float4((float)Wrap(camera.X), 0f, (float)Wrap(camera.Z), 0f);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SkyPush
    {
        public float4 Right;
        public float4 Up;
        public float4 Forward;
        public float4 Sun;
        public float4 Camera;
    }

    private const VkShaderStageFlags Stages = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit;

    private readonly RenderTarget _target = new();
    private readonly VkPipelineLayout _layout;
    private readonly VkPipelineLayout _terrainLayout;
    private readonly GroundTextures _ground = new();
    private readonly SunShadows _shadows = new();
    private readonly PostProcess _post = new();
    private readonly MotionVectors _motion = new();
    private readonly TerrainHorizon _horizon = new();
    private readonly TerrainCover _cover = new();
    /// Deep snow's own surface over the ground round the camera (its field worked out before the shadows, its surface drawn before the
    /// ground).
    private readonly SnowField _snow = new();

    /// The tiles' aerial photos (the editor's reference: shown while Imagery.Shown).
    public TerrainImagery Imagery { get; } = new();

    /// The heatmap drawn over the ground (TerrainCover.Overlay).
    public GroundOverlay Overlay { get => _cover.Overlay; set => _cover.Overlay = value; }
    private readonly TrackGuides _guides = new(), _roadGuides = new("RoadGuides.bin"), _utilityGuides = new(UtilityTile.GuidesFileName);
    private readonly MaterialTextures _materials = new();
    private VkPipelineLayout _trackLayout;

    /// Textured models' (the signals and their bridges: model.frag): each part's texture at set 0, the sky, shadows and lamps as the
    /// track's, and the material library at set 4 (a building's normals, occlusion and roughness).
    private readonly VkPipelineLayout _modelLayout;

    /// The rail vehicles' (vehicle.frag, vehicle_glass.frag): each material's three maps at set 0, the sky, shadows and lamps as the
    /// models', the motion image they write how they've moved into at set 4, and the picture's measured exposure at set 5 (a cab's
    /// screens keep their own brightness whatever it is) (its push 160 bytes, past Vulkan's least of 128: every desktop GPU takes 256).
    private readonly VkPipelineLayout _vehicleLayout;
    private readonly TextureBinding _exposure;

    /// The vegetation's: its plants with their five maps at set 0 (plant_maps.glsl), its trees' impostors with their two atlases, the
    /// sky, shadows and lamps as the models'; and the plants into the sun's shadows (their maps only, for their cut-outs).
    private readonly Vegetation _vegetation = new();

    /// How many kinds of plant are still loading (Vegetation.Loading).
    public int PlantsLoading => _vegetation.Loading;

    /// How many painted tiles' ground is still being packed (TerrainCover.Packing).
    public int PaintPacking => _cover.Packing;

    /// The sky's clouds: their shadow mapped before the world, marched and laid over it after.
    private readonly Clouds _clouds = new();

    /// The engines' exhaust: put out from their stacks as they're drawn, then its smoke and heat marched and laid over the world after
    /// the clouds.
    private readonly Exhaust _exhaust = new();
    private readonly StackSmoke _stackSmoke = new();
    private readonly TrainLeaves _leaves = new();
    private readonly RailEffects _railEffects = new();
    private readonly Smoke _smoke = new();

    /// The ambient occlusion: worked out from the world's depth once it's drawn, read by the next frame's world (through the shadows'
    /// set), with the camera it was worked out with (and whether there is any: none the first frame, or with it off).
    private readonly Gtao _gtao = new();

    /// The light in the air: fog, haze, dust and what's falling, lit by the sun and the lamps (Volumetric lighting).
    private readonly Atmospherics _air = new();

    /// What drifts in the air round the camera: motes, snowflakes, raindrops.
    private readonly Particles _particles = new();
    private readonly Flare _flare = new();
    private readonly LampBeams _beams = new();
    private readonly FarLights _farLights = new();
    private readonly Water _water = new();

    /// The lakes and rivers (for the editor to have a tile's made again once its water's fetched).
    public Water Water => _water;
    private (float4x4 ViewProjection, (double X, double Y, double Z) Camera, bool Made) _occlusionFrom;
    private readonly VkPipelineLayout _plantLayout, _impostorLayout, _plantShadowLayout;
    private readonly VkPipeline _plantShadows, _rockShadows;
    private VkPipeline _plants, _impostors, _blades, _rocks, _plantMotion, _impostorMotion;
    private VkPipeline _guide, _track, _ties, _turnedTrack, _turnedTies, _stones, _objects, _paintedObjects, _cables, _fence, _fencePipes, _fenceFittings, _models, _turnedModels, _vehicleDepth, _vehicles, _vehicleGlass, _buildingGlass, _terrainWire, _trackWire, _tiesWire;

    /// The track's meshes, kept by whoever lays it (the editor), drawn after the ground.
    public TrackMeshes Track { get; } = new();

    /// The vehicle selected (VehiclePose.Key: drawn outlined, VehicleOutline), if there is one.
    public long? SelectedVehicle { get; set; }

    /// The coupling selected: its two coupler heads (each a vehicle's key and which of its own ends), drawn outlined as a vehicle is.
    public (long Vehicle, bool Rear)[]? SelectedCoupling { get; set; }

    /// Where a train being placed would go: its first vehicle, drawn as a see-through silhouette in place of the selected vehicle's
    /// outline (VehicleMeshes.Ghost), green where the whole train fits there and red where it doesn't; none while nothing's placed.
    public (VehiclePose Pose, bool Fits)? Ghost { get; set; }

    /// The ghost's colours (linear): fits, and doesn't.
    private static readonly float4 GhostFits = new(0.05f, 0.72f, 0.3f, 1f), GhostDoesnt = new(1f, 0.1f, 0.11f, 1f);

    /// The wreck selected: its cars (VehiclePose.Key), and down the middle of the track it's tore up, places every metre or so (the
    /// route's metres, the way the track runs there, and whether a new stretch starts there), drawn outlined in red; none if none is.
    public (IReadOnlyList<long> Vehicles, IReadOnlyList<((double X, double Y, double Z) At, (double X, double Y, double Z) Way, bool Starts)> Torn)? SelectedWreck { get; set; }

    /// The wreck's outline's colour (linear), and how wide the torn track's drawn (metres: about a tie's length).
    private static readonly float4 WreckRed = new(1f, 0.06f, 0.04f, 1f);
    private const float TornWidth = 2.6f;

    /// Inside the cab ridden in this frame (VehicleMeshes.Inside), kept clear of what's in the air; none outside the cab view.
    private CabInside? _cabInside;

    /// The torn track's strip, written each frame it's outlined (one buffer for each frame in flight).
    private readonly BufferEx[] _torn = new BufferEx[Gpu.FramesInFlight];
    private readonly long[] _tornRoom = new long[Gpu.FramesInFlight];
    private int _tornSlot;
    private TrackVertex[] _tornVertices = [];

    private readonly VehicleOutline _vehicleOutline = new();

    /// The turnouts' moving parts, and the junction whose stand the pointer's over (drawn outlined), if there is one.
    public SwitchMeshes Switches { get; } = new();
    public int? HoveredSwitch { get; set; }

    /// Whether a signal's outlined (the one the pointer's over: Signals.Outline).
    public bool HoveredSignal { get; set; }

    /// The outline's colour (linear) and how far it swells round what it outlines (metres).

    /// The route's lights and poles, drawn with the track; their lamps light what's drawn (LocalLights).
    public ObjectMeshes Objects { get; } = new();
    public SignalMeshes Signals { get; } = new();
    public CrossingMeshes Crossings { get; } = new();

    /// Where trains have cleared the snow off the track round the camera (SweptMap): what it reads set by the game.
    public SweptMap Swept { get; } = new();
    public SignMeshes Signage { get; } = new();
    public BuildingMeshes Buildings { get; }

    /// The drawbridges' and turntables' moving parts.
    public MovingBridgeMeshes MovingBridges { get; } = new();

    /// The derails on the track.
    public DerailMeshes Derails { get; } = new();

    /// The men at work signs on it.
    public WorkSignMeshes WorkSigns { get; } = new();
    public VehicleMeshes Vehicles { get; }

    /// The parts the vehicles placed, the props with options and the road traffic are drawn from.
    public PartModels Parts { get; } = new();

    /// What's coming off the wrecked cars this frame (their fires, leaks, dust and blasts: Wrecks), set by whoever's showing them.
    public List<WreckPlume> Plumes { get; } = [];

    /// A fire's light: how far it reaches (metres), how bright a metre away at full blaze, a blast's flash, and its colour (kelvin).
    private const float FireReach = 60f, FirePower = 3000f, BlastPower = 40000f, FireKelvin = 1800f;

    /// The player's flashlight (F): how bright, as a share of FlashPower (0, off).
    public float Flashlight { get; set; }

    /// The flashlight's beam: its colour (kelvin), its light a metre away at full, how far it reaches (metres), where its beam starts to
    /// fade and where it ends (degrees off its middle).
    private const float FlashKelvin = 5600f, FlashPower = 300f, FlashReach = 60f, FlashInner = 10f, FlashOuter = 24f;

    /// The flashlight's lamp: a spotlight as a headlight is, at the eye, shining where the camera looks (its beam's middle the screen's,
    /// however near what it lights: held off the eye, it lit beside the middle up close); lit day and night, cutting its beam as headlights
    /// do, never glaring (it's at the eye).
    private IEnumerable<Lamp> FlashLamps(Camera camera)
    {
        if (Flashlight <= 0f)
            yield break;
        static float Cosine(float degrees) => MathF.Cos(degrees * MathF.PI / 180f);
        yield return new Lamp(camera.X, camera.Y, camera.Z, camera.Forward, FlashReach, LocalLights.ColourOf(FlashKelvin) * (FlashPower * Flashlight),
            Cosine(FlashInner), Cosine(FlashOuter), Cosine(FlashOuter), default, Own: true, Glares: false);
    }

    /// Each burning wreck's light, flickering, low over it; a blast's flash. Lit day and night. Never glaring (Flare): its place is
    /// inside the car, where a glare would show through the body; the fire's flames and smoke are the plume's to draw.
    private IEnumerable<Lamp> FireLamps(Tile origin)
    {
        var (ox, oz) = (origin.I * Tiles.Size, -origin.J * Tiles.Size);
        var t = (float)(Time.Now % 10000.0);
        foreach (var p in Plumes)
        {
            if (p.Fire <= 0.01f && p.Blast <= 0.01f)
                continue;
            var phase = p.Key * 1.7f;
            var flicker = 0.75f + 0.15f * MathF.Sin(t * 9.3f + phase) + 0.1f * MathF.Sin(t * 23.7f + phase * 2.3f);
            var power = FirePower * p.Fire * flicker + BlastPower * p.Blast * p.Blast;
            var y = p.At.Y + p.Up.Y * 3.0;
            yield return new Lamp(p.At.X - ox + p.Up.X * 3.0, y, p.At.Z - oz + p.Up.Z * 3.0, new float3(0f, 1f, 0f), FireReach * (1f + p.Blast),
                LocalLights.ColourOf(FireKelvin) * power, -1f, -1f, -1f, default, Own: true, Glares: false);
        }
    }
    public RoadMeshes Roads { get; } = new();

    /// Asphalt's broken edges near the camera, and the gravel against them.
    private readonly RoadLips _lips = new();

    /// The route's roads, for the snow field to plow (SnowField: roads are kept clear, the snow banked beside them).
    public RoadNetwork? SnowRoads { get; set; }
    public BridgeMeshes Bridges { get; } = new();
    public WallMeshes Walls { get; } = new();
    public FenceMeshes Fences { get; } = new();

    /// The bridges laid by outline, and their decks' surfaces.
    public WallMeshes DeckMeshes { get; } = new();
    public DeckTops DeckTops { get; } = new();
    private readonly LocalLights _lights = new();

    /// How many lamps lit the last frame.
    public int LampsLit => _lights.Lit;

    /// The last frame's draws and triangles: into the sun's shadows, and in the camera's view.
    public (long Draws, long Triangles) ShadowDrawn { get; private set; }
    public (long Draws, long Triangles) ViewDrawn { get; private set; }

    /// Which of what's drawn has its triangles' edges drawn over it too (the editor's wireframe).
    public bool WireTerrain { get; set; }
    public bool WireTrack { get; set; }
    private VkPipeline _sky;
    private VkPipeline _terrain;
    private VkPipeline _deck;
    private VkSampleCountFlags _pipelineSamples;

    /// Unit vector towards the sun.
    public float3 Sun => Sky.SunDirection;

    /// The sky and the light it gives.
    public Sky Sky { get; } = new(RailWerkz.Core.Settings.Settings.Current.Skybox);

    /// The track guides, for snapping to.
    public TrackGuides Guides => _guides;
    public TrackGuides RoadGuides => _roadGuides;

    /// OpenStreetMap's power and telephone lines, poles and lamps, drawn on the ground to place poles by (UtilityTile).
    public TrackGuides UtilityGuides => _utilityGuides;
    public float Exposure { get => _post.Exposure; set => _post.Exposure = value; }
    public bool MeasureExposure { get => _post.MeasureExposure; set => _post.MeasureExposure = value; }
    public bool Shadows { get => _shadows.Enabled; set => _shadows.Enabled = value; }

    public WorldRenderer()
    {
        Buildings = new BuildingMeshes(Parts);
        Objects.WiresOf = Buildings.WiresOf;
        Vehicles = new VehicleMeshes(Parts);
        _layout = Pipelines.Layout(128, TextureBinding.SetLayout, Sky.SetLayout, SunShadows.SetLayout);
        _terrainLayout = Pipelines.Layout(128, TextureBinding.SetLayoutFor(GroundTextures.Count), Sky.SetLayout, SunShadows.SetLayout, TerrainCover.SetLayout,
            LocalLights.SetLayout, TerrainImagery.SetLayout);
        _trackLayout = Pipelines.Layout(128, MaterialTextures.SetLayout, Sky.SetLayout, SunShadows.SetLayout, LocalLights.SetLayout);
        _modelLayout = Pipelines.Layout(128, ModelMaps.SetLayout, Sky.SetLayout, SunShadows.SetLayout, LocalLights.SetLayout, MaterialTextures.SetLayout,
            TextureBinding.SetLayout);
        _vehicleLayout = Pipelines.Layout(Marshal.SizeOf<VehiclePush>(), TextureBinding.SetLayoutFor(3), Sky.SetLayout, SunShadows.SetLayout, LocalLights.SetLayout,
            MotionVectors.SetLayout, TextureBinding.SetLayout);
        _exposure = new TextureBinding((_post.Measured.Sampler, _post.Measured.View, VkImageLayout.General));
        // (Set 5 the motion the blades and the plants' motion pass write: MotionVectors.)
        _plantLayout = Pipelines.Layout(128, TextureBinding.SetLayoutFor(4), Sky.SetLayout, SunShadows.SetLayout, LocalLights.SetLayout, PlantWind.SetLayout,
            MotionVectors.SetLayout);
        _impostorLayout = Pipelines.Layout(128, TextureBinding.SetLayoutFor(4), Sky.SetLayout, SunShadows.SetLayout, LocalLights.SetLayout, PlantWind.SetLayout,
            MotionVectors.SetLayout);
        // (Sets 1 to 3 unused by the shadows' shaders, there so the wind's at set 4 in both.)
        _plantShadowLayout = Pipelines.Layout(128, TextureBinding.SetLayoutFor(4), Sky.SetLayout, SunShadows.SetLayout, LocalLights.SetLayout, PlantWind.SetLayout);
        using (var plantVert = Shader.Load("plant.vert"))
        using (var rockVert = Shader.Load("rock.vert"))
        using (var shadowFrag = Shader.Load("shadow_plant.frag"))
        {
            VkPipeline Casting(Shader vertex) => Pipelines.Create(new PipelineDesc
            {
                Vertex = vertex, Fragment = shadowFrag, Layout = _plantShadowLayout, Attributes = PlantVertex.Layout, Stride = Marshal.SizeOf<PlantVertex>(),
                InstanceAttributes = PlantInstance.Layout, InstanceStride = Marshal.SizeOf<PlantInstance>(), Cull = VkCullModeFlags.None, DepthOnly = true,
                DepthBiasConstant = -60f, DepthBiasSlope = -1.75f,
            });
            (_plantShadows, _rockShadows) = (Casting(plantVert), Casting(rockVert));
        }

        _shadows.ModelsVersion = () => HashCode.Combine(Signals.Version, Crossings.Version, Signage.Version, Bridges.Version, Buildings.Version, Walls.Version, DeckMeshes.Version, Fences.Version);
        // (What casts into the sun's and the lamps' shadows, drawn round the frame's camera: Render sets it.)
        _shadows.Plants = (shadowCmd, light, reach, cascade) => _vegetation.DrawShadows(shadowCmd, _frameCamera!, light, reach, cascade, _plantShadows, _rockShadows, _plantShadowLayout);
        _shadows.Models = (shadowCmd, inCascade, push) =>
        {
            var (camera, origin) = (_frameCamera!, _frameTerrain!.Source.Origin);
            Signals.DrawCasters(shadowCmd, origin, camera.X, camera.Y, camera.Z, inCascade, push);
            Crossings.DrawCasters(shadowCmd, origin, camera.X, camera.Y, camera.Z, inCascade, push);
            Signage.DrawCasters(shadowCmd, origin, camera.X, camera.Y, camera.Z, inCascade, push);
            Buildings.DrawCasters(shadowCmd, origin, camera.X, camera.Y, camera.Z, inCascade, push);
            Bridges.DrawCasters(shadowCmd, origin, camera.X, camera.Y, camera.Z, inCascade, push);
            Walls.DrawCasters(shadowCmd, origin, camera.X, camera.Y, camera.Z, inCascade, push);
            Fences.DrawCasters(shadowCmd, origin, camera.X, camera.Y, camera.Z, inCascade, push);
            DeckMeshes.DrawCasters(shadowCmd, origin, camera.X, camera.Y, camera.Z, inCascade, push);
        };
        _shadows.ModelCopies = (shadowCmd, inCascade, push) =>
            Buildings.DrawCopyCasters(shadowCmd, _frameTerrain!.Source.Origin, _frameCamera!.X, _frameCamera.Y, _frameCamera.Z, inCascade, push);
        _shadows.TrackBeds = (snowCmd, within, push) =>
            Track.DrawCasters(snowCmd, _frameTerrain!.Source.Origin, _frameCamera!.X, _frameCamera.Y, _frameCamera.Z, within, push);
        _shadows.TrackVersion = () => HashCode.Combine(Track.Version, MovingBridges.TrackVersion, Buildings.Loose.Version);
        _shadows.LooseParts = (shadowCmd, within, push) =>
            Buildings.Loose.Draw(shadowCmd, _frameTerrain!.Source.Origin, _frameCamera!.X, _frameCamera.Y, _frameCamera.Z, within, push);
        _shadows.BridgeTrack = (shadowCmd, ties, within, push) =>
            MovingBridges.DrawTrackCasters(shadowCmd, ties ? Track : null, _frameTerrain!.Source.Origin, _frameCamera!.X, _frameCamera.Y, _frameCamera.Z, within, push);
        _shadows.Rails = (shadowCmd, inCascade, push) =>
            Track.DrawCasters(shadowCmd, _frameTerrain!.Source.Origin, _frameCamera!.X, _frameCamera.Y, _frameCamera.Z, inCascade, push);
        _shadows.GatherTies = (shadowCmd, centre, reach) =>
            Track.GatherTies(shadowCmd, _frameTerrain!.Source.Origin, _frameCamera!.X, _frameCamera.Y, _frameCamera.Z, centre, reach);
        _shadows.Ties = (shadowCmd, push) => Track.DrawGathered(shadowCmd, push);
        _shadows.Stones = (shadowCmd, push) => Track.DrawStones(shadowCmd, push);
        _shadows.MovingModels = (shadowCmd, inCascade, push) =>
            Crossings.DrawSwinging(shadowCmd, _frameTerrain!.Source.Origin, _frameCamera!.X, _frameCamera.Y, _frameCamera.Z, inCascade, push);
        _shadows.Vehicles = (shadowCmd, inCascade, push) =>
        {
            Vehicles.DrawCasters(shadowCmd, _frameTerrain!.Source.Origin, _frameCamera!.X, _frameCamera.Y, _frameCamera.Z, inCascade, push);
            MovingBridges.DrawCasters(shadowCmd, _frameTerrain!.Source.Origin, _frameCamera!.X, _frameCamera.Y, _frameCamera.Z, inCascade, push);
            Derails.DrawCasters(shadowCmd, _frameTerrain!.Source.Origin, _frameCamera!.X, _frameCamera.Y, _frameCamera.Z, inCascade, push);
            WorkSigns.DrawCasters(shadowCmd, _frameTerrain!.Source.Origin, _frameCamera!.X, _frameCamera.Y, _frameCamera.Z, inCascade, push);
            Fences.DrawLeafCasters(shadowCmd, _frameTerrain!.Source.Origin, _frameCamera!.X, _frameCamera.Y, _frameCamera.Z, inCascade, push);
        };
        _shadows.CabCasters = (shadowCmd, push) =>
            Vehicles.DrawCabCasters(shadowCmd, _frameTerrain!.Source.Origin, _frameCamera!.X, _frameCamera.Y, _frameCamera.Z, push);
        _shadows.Snow = (shadowCmd, light) => _snow.DrawCasters(shadowCmd, _frameCamera!, light, _shadows);
        _shadows.UseSnowField(_snow.Field);
        CreateWorldPipelines();
    }

    /// The pipelines that draw into the target, which are made for its samples per pixel.
    private void CreateWorldPipelines()
    {
        _pipelineSamples = RenderTarget.Samples;
        using var fullscreen = Shader.Load("fullscreen.vert");
        using var sky = Shader.Load("sky.frag");
        using var terrainVert = Shader.Load("terrain.vert");
        using var terrainFrag = Shader.Load("terrain.frag");
        using var deckVert = Shader.Load("terrain_deck.vert");
        using var deckFrag = Shader.Load("terrain_deck.frag");
        using var guideVert = Shader.Load("guide.vert");
        using var guideFrag = Shader.Load("guide.frag");
        using var trackVert = Shader.Load("track.vert");
        using var trackFrag = Shader.Load("track.frag");
        using var tieVert = Shader.Load("tie.vert");
        using var cableVert = Shader.Load("cable.vert");
        using var wireFrag = Shader.Load("wire.frag");

        // Drawn after what's solid, at the far plane against its depth: only where nothing else is, so it isn't worked out for
        // pixels the ground covers.
        _sky = Pipelines.Create(new PipelineDesc { Vertex = fullscreen, Fragment = sky, Layout = _layout, Cull = VkCullModeFlags.None, DepthTest = true, DepthWrite = false });
        _terrain = Pipelines.Create(new PipelineDesc
        {
            Vertex = terrainVert, Fragment = terrainFrag, Layout = _terrainLayout, DepthNearer = true, Attributes = TerrainVertex.Layout, Stride = Marshal.SizeOf<TerrainVertex>(),
        });
        _deck = Pipelines.Create(new PipelineDesc
        {
            Vertex = deckVert, Fragment = deckFrag, Layout = _terrainLayout, DepthNearer = true, Attributes = DeckVertex.Layout, Stride = Marshal.SizeOf<DeckVertex>(),
        });
        // Painted over the ground, seen from either side, hiding nothing drawn after.
        _guide = Pipelines.Create(new PipelineDesc
        {
            Vertex = guideVert, Fragment = guideFrag, Layout = _terrainLayout, Attributes = GuideVertex.Layout, Stride = Marshal.SizeOf<GuideVertex>(),
            Cull = VkCullModeFlags.None, DepthWrite = false,
        });
        _track = Pipelines.Create(new PipelineDesc
        {
            Vertex = trackVert, Fragment = trackFrag, Layout = _trackLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
        });
        // The edges over what's drawn, pulled toward the camera a little so they aren't lost in its own surface.
        _terrainWire = Pipelines.Create(new PipelineDesc
        {
            Vertex = terrainVert, Fragment = wireFrag, Layout = _terrainLayout, Attributes = TerrainVertex.Layout, Stride = Marshal.SizeOf<TerrainVertex>(),
            Cull = VkCullModeFlags.None, DepthWrite = false, Wireframe = true, DepthBiasConstant = 4f, DepthBiasSlope = 2f,
        });
        _trackWire = Pipelines.Create(new PipelineDesc
        {
            Vertex = trackVert, Fragment = wireFrag, Layout = _trackLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
            Cull = VkCullModeFlags.None, DepthWrite = false, Wireframe = true, DepthBiasConstant = 4f, DepthBiasSlope = 2f,
        });
        // The ties: one model drawn for each tie, its place and turn from its instance.
        _ties = Pipelines.Create(new PipelineDesc
        {
            Vertex = tieVert, Fragment = trackFrag, Layout = _trackLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
            InstanceAttributes = TieInstance.Layout, InstanceStride = Marshal.SizeOf<TieInstance>(),
        });
        // The moving bridges' track: the same, turned with the part that carries it.
        using (var railsTurned = Shader.Load("track_turned.vert"))
            _turnedTrack = Pipelines.Create(new PipelineDesc
            {
                Vertex = railsTurned, Fragment = trackFrag, Layout = _trackLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
            });
        using (var tieTurned = Shader.Load("tie_turned.vert"))
            _turnedTies = Pipelines.Create(new PipelineDesc
            {
                Vertex = tieTurned, Fragment = trackFrag, Layout = _trackLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
                InstanceAttributes = TieInstance.Layout, InstanceStride = Marshal.SizeOf<TieInstance>(),
            });
        // The loose stones round the ties near the camera, each tie its instance.
        using var stoneVert = Shader.Load("stone.vert");
        _stones = Pipelines.Create(new PipelineDesc
        {
            Vertex = stoneVert, Fragment = trackFrag, Layout = _trackLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
            InstanceAttributes = TieInstance.Layout, InstanceStride = Marshal.SizeOf<TieInstance>(),
        });
        // The lights and poles: copies as the ties are, seen from both sides (a model's faces needn't all wind one way).
        _objects = Pipelines.Create(new PipelineDesc
        {
            Vertex = tieVert, Fragment = trackFrag, Layout = _trackLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
            InstanceAttributes = TieInstance.Layout, InstanceStride = Marshal.SizeOf<TieInstance>(), Cull = VkCullModeFlags.None,
        });
        // Textured models built whole (the signals and their bridges), seen from both sides (a model's faces needn't all wind one way).
        using var modelFrag = Shader.Load("model.frag");
        _models = Pipelines.Create(new PipelineDesc
        {
            Vertex = trackVert, Fragment = modelFrag, Layout = _modelLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
            Cull = VkCullModeFlags.None,
        });
        // The bridges' moving parts: each turned where it is (model_turned.vert), shaded as they are.
        using var turnedVert = Shader.Load("model_turned.vert");
        _turnedModels = Pipelines.Create(new PipelineDesc
        {
            Vertex = turnedVert, Fragment = modelFrag, Layout = _modelLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
            Cull = VkCullModeFlags.None,
        });
        // The painted lights and poles: copies as the ties are (tie.vert), shaded as the textured models are.
        _paintedObjects = Pipelines.Create(new PipelineDesc
        {
            Vertex = tieVert, Fragment = modelFrag, Layout = _modelLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
            InstanceAttributes = TieInstance.Layout, InstanceStride = Marshal.SizeOf<TieInstance>(), Cull = VkCullModeFlags.None,
        });
        // The rail vehicles' parts, each turned where it is (vehicle.vert): their depth first, then lit with their materials' maps over
        // it (writing no depth: only what's nearest drawn, so only what's seen writes its motion); and their glass, seen through, over
        // what's behind it (blended, writing no depth).
        using var vehicleVert = Shader.Load("vehicle.vert");
        using var vehicleDepthFrag = Shader.Load("vehicle_depth.frag");
        using var vehicleFrag = Shader.Load("vehicle.frag");
        using var glassFrag = Shader.Load("vehicle_glass.frag");
        _vehicleDepth = Pipelines.Create(new PipelineDesc
        {
            Vertex = vehicleVert, Fragment = vehicleDepthFrag, Layout = _vehicleLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
            Cull = VkCullModeFlags.None, NoColor = true,
        });
        _vehicles = Pipelines.Create(new PipelineDesc
        {
            Vertex = vehicleVert, Fragment = vehicleFrag, Layout = _vehicleLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
            Cull = VkCullModeFlags.None, DepthWrite = false,
        });
        _vehicleGlass = Pipelines.Create(new PipelineDesc
        {
            Vertex = vehicleVert, Fragment = glassFrag, Layout = _vehicleLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
            Cull = VkCullModeFlags.None, DepthWrite = false, Blend = true,
        });
        // The buildings' glass, the same, where it stands.
        _buildingGlass = Pipelines.Create(new PipelineDesc
        {
            Vertex = trackVert, Fragment = glassFrag, Layout = _vehicleLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
            Cull = VkCullModeFlags.None, DepthWrite = false, Blend = true,
        });
        // The plants: each level of each drawn once for each of its instances, seen from both sides (leaves and blades are cards).
        using var plantVert = Shader.Load("plant.vert");
        using var plantFrag = Shader.Load("plant.frag");
        _plants = Pipelines.Create(new PipelineDesc
        {
            Vertex = plantVert, Fragment = plantFrag, Layout = _plantLayout, Attributes = PlantVertex.Layout, Stride = Marshal.SizeOf<PlantVertex>(),
            InstanceAttributes = PlantInstance.Layout, InstanceStride = Marshal.SizeOf<PlantInstance>(), Cull = VkCullModeFlags.None,
        });
        // The rocks among them (Vegetation.Rocks.cs).
        using (var rockVert = Shader.Load("rock.vert"))
        using (var rockFrag = Shader.Load("rock.frag"))
            _rocks = Pipelines.Create(new PipelineDesc
            {
                Vertex = rockVert, Fragment = rockFrag, Layout = _plantLayout, Attributes = PlantVertex.Layout, Stride = Marshal.SizeOf<PlantVertex>(),
                InstanceAttributes = PlantInstance.Layout, InstanceStride = Marshal.SizeOf<PlantInstance>(), Cull = VkCullModeFlags.None,
            });
        // The grass's blades (Vegetation.Blades.cs): strips made in their shader, solid, seen from both sides.
        using (var bladeVert = Shader.Load("grass_blade.vert"))
        using (var bladeFrag = Shader.Load("grass_blade.frag"))
            _blades = Pipelines.Create(new PipelineDesc
            {
                Vertex = bladeVert, Fragment = bladeFrag, Layout = _plantLayout, Attributes = BladeVertex.Layout, Stride = Marshal.SizeOf<BladeVertex>(),
                InstanceAttributes = BladeInstance.Layout, InstanceStride = Marshal.SizeOf<BladeInstance>(), Cull = VkCullModeFlags.None,
            });
        using var impostorVert = Shader.Load("impostor.vert");
        using var impostorFrag = Shader.Load("impostor.frag");
        _impostors = Pipelines.Create(new PipelineDesc
        {
            Vertex = impostorVert, Fragment = impostorFrag, Layout = _impostorLayout, Attributes = PlantVertex.Layout, Stride = Marshal.SizeOf<PlantVertex>(),
            InstanceAttributes = PlantInstance.Layout, InstanceStride = Marshal.SizeOf<PlantInstance>(), Cull = VkCullModeFlags.None,
        });
        // The plants' motion pass (Vegetation.Draw): drawn again after them, testing against the depth they wrote and writing none, nor
        // any colour, only how the wind moved what's seen of them (plant_motion.frag).
        using (var motionFrag = Shader.Load("plant_motion.frag"))
        {
            _plantMotion = Pipelines.Create(new PipelineDesc
            {
                Vertex = plantVert, Fragment = motionFrag, Layout = _plantLayout, Attributes = PlantVertex.Layout, Stride = Marshal.SizeOf<PlantVertex>(),
                InstanceAttributes = PlantInstance.Layout, InstanceStride = Marshal.SizeOf<PlantInstance>(), Cull = VkCullModeFlags.None, DepthWrite = false,
                NoColor = true,
            });
            _impostorMotion = Pipelines.Create(new PipelineDesc
            {
                Vertex = impostorVert, Fragment = motionFrag, Layout = _impostorLayout, Attributes = PlantVertex.Layout, Stride = Marshal.SizeOf<PlantVertex>(),
                InstanceAttributes = PlantInstance.Layout, InstanceStride = Marshal.SizeOf<PlantInstance>(), Cull = VkCullModeFlags.None, DepthWrite = false,
                NoColor = true,
            });
        }
        // The wires between poles: ribbons turned to the eye (either side may face it), a far one faded to what of its pixel it covers, drawn
        // last, over all behind them (the water and the clouds too: one sample a pixel, over the resolved picture), writing no depth.
        _cables = Pipelines.Create(new PipelineDesc
        {
            Vertex = cableVert, Fragment = trackFrag, Layout = _trackLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
            Cull = VkCullModeFlags.None, Blend = true, DepthWrite = false, SingleSample = true,
        });
        // The chain link fences: their pipes near by, round; and their far pipes and mesh, blended over the world as the wires are.
        using var fenceVert = Shader.Load("fence.vert");
        using var fenceFrag = Shader.Load("fence.frag");
        using var fencePipeFrag = Shader.Load("fence_pipe.frag");
        _fencePipes = Pipelines.Create(new PipelineDesc
        {
            Vertex = fenceVert, Fragment = fencePipeFrag, Layout = _vehicleLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
            Cull = VkCullModeFlags.None,
        });
        using var fenceFittingVert = Shader.Load("fence_fitting.vert");
        _fenceFittings = Pipelines.Create(new PipelineDesc
        {
            Vertex = fenceFittingVert, Fragment = fencePipeFrag, Layout = _vehicleLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
            InstanceAttributes = FenceCopy.Layout, InstanceStride = Marshal.SizeOf<FenceCopy>(), Cull = VkCullModeFlags.None,
        });
        _fence = Pipelines.Create(new PipelineDesc
        {
            Vertex = fenceVert, Fragment = fenceFrag, Layout = _vehicleLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
            Cull = VkCullModeFlags.None, Blend = true, DepthWrite = false, SingleSample = true,
        });
        _tiesWire = Pipelines.Create(new PipelineDesc
        {
            Vertex = tieVert, Fragment = wireFrag, Layout = _trackLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
            InstanceAttributes = TieInstance.Layout, InstanceStride = Marshal.SizeOf<TieInstance>(),
            Cull = VkCullModeFlags.None, DepthWrite = false, Wireframe = true, DepthBiasConstant = 4f, DepthBiasSlope = 2f,
        });
        _snow.CreatePipeline(_modelLayout);
    }

    /// What pushes a vehicle part (VehiclePush), over the frame's push.
    private Action<PartPush> VehiclePart(CommandBuffer cmd, TerrainPush frame) => part =>
    {
        var push = new VehiclePush
        {
            ViewProjection = frame.ViewProjection, Offset = part.Offset, Camera = new float4(frame.Camera.X, frame.Camera.Y, frame.Camera.Z, part.Glow.X),
            Sun = new float4(frame.Sun.X, frame.Sun.Y, frame.Sun.Z, part.Glow.Y), Turn = new float4(part.Turn.X, part.Turn.Y, part.Turn.Z, part.Turn.W),
            Moved = new float4(part.Moved, 0f), Before = new float4(part.Before.X, part.Before.Y, part.Before.Z, part.Before.W),
            Number = new float4(part.Number, part.Screen, part.Glyph), Snow = part.Snow,
        };
        cmd.PushConstants(_vehicleLayout, Stages, ByteSize.Zero, push);
    };

    private void DestroyWorldPipelines()
    {
        Pipelines.Destroy(_sky, default);
        Pipelines.Destroy(_terrain, default);
        Pipelines.Destroy(_deck, default);
        Pipelines.Destroy(_guide, default);
        Pipelines.Destroy(_track, default);
        Pipelines.Destroy(_terrainWire, default);
        Pipelines.Destroy(_trackWire, default);
        Pipelines.Destroy(_ties, default);
        Pipelines.Destroy(_turnedTrack, default);
        Pipelines.Destroy(_turnedTies, default);
        Pipelines.Destroy(_stones, default);
        Pipelines.Destroy(_objects, default);
        Pipelines.Destroy(_paintedObjects, default);
        Pipelines.Destroy(_cables, default);
        Pipelines.Destroy(_fence, default);
        Pipelines.Destroy(_fencePipes, default);
        Pipelines.Destroy(_fenceFittings, default);
        Pipelines.Destroy(_models, default);
        Pipelines.Destroy(_turnedModels, default);
        Pipelines.Destroy(_vehicleDepth, default);
        Pipelines.Destroy(_vehicles, default);
        Pipelines.Destroy(_vehicleGlass, default);
        Pipelines.Destroy(_buildingGlass, default);
        Pipelines.Destroy(_plants, default);
        Pipelines.Destroy(_blades, default);
        Pipelines.Destroy(_rocks, default);
        Pipelines.Destroy(_impostors, default);
        Pipelines.Destroy(_plantMotion, default);
        Pipelines.Destroy(_impostorMotion, default);
        Pipelines.Destroy(_tiesWire, default);
        _snow.DestroyPipeline();
    }

    private TerrainSource? _groundLightSource;
    private double _groundLightX;
    private double _groundLightZ;
    private float _groundLightSnow;

    /// The size the world's drawn at for a picture this size: the Upscaling setting's share of it, for what the Anti-aliasing setting
    /// picks to build the full-size picture from it (all of it with that Off).
    public static int2 WorldSize(int2 output)
    {
        var share = AntiAliasing.Share;
        return new int2(Math.Max(1, (int)MathF.Round(output.X * share)), Math.Max(1, (int)MathF.Round(output.Y * share)));
    }

    /// The picture's size as last taken; the size asked for, and since when it's been asked for unchanged. A size that's changing (a panel
    /// dragged, the window resized) is taken once it's held for SettleSeconds: everything sized to the picture is made again then (each
    /// time waiting for the GPU, DLSS and FSR starting afresh), and till then the picture as it's sized is stretched to fit (Composite).
    private int2 _settled, _asked;

    /// The camera and terrain of the frame being recorded, for what draws into the shadows (set at the top of Render).
    private Camera? _frameCamera;
    private Terrain? _frameTerrain;
    private long _askedSince;
    private bool _anySettled;
    private const double SettleSeconds = 0.25;

    private int2 Settled(int2 output)
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (output.X != _asked.X || output.Y != _asked.Y)
            (_asked, _askedSince) = (output, now);
        if (!_anySettled || System.Diagnostics.Stopwatch.GetElapsedTime(_askedSince, now).TotalSeconds >= SettleSeconds)
            (_settled, _anySettled) = (_asked, true);
        return _settled;
    }

    /// Records the world into the HDR target, at WorldSize(output), and the finished picture at output (once it's settled: Settled).
    /// Outside any render pass. guides: the tiles' OpenStreetMap track drawn on the ground (TrackGuides).
    public void Render(CommandBuffer cmd, int2 output, Camera camera, Terrain terrain, bool guides, bool roadGuides = false, bool utilityGuides = false)
    {
        Vehicles.PixelAngle = 2f * MathF.Tan(camera.FieldOfView * 0.5f) / Math.Max(1, output.Y);
        Objects.PixelAngle = Vehicles.PixelAngle;
        Parts.PixelAngle = Vehicles.PixelAngle;
        Track.TieNear = Math.Clamp(TrackMeshes.PlatesReach * camera.Zoom, TrackMeshes.PlatesReach, TrackMeshes.TieReach);
        Track.FasteningsNear = Math.Clamp(TrackMeshes.FasteningsReach * camera.Zoom, TrackMeshes.FasteningsReach, TrackMeshes.FasteningsMost);
        output = Settled(output);
        (_frameCamera, _frameTerrain) = (camera, terrain);
        AntiAliasing.Apply();
        var size = WorldSize(output);
        if (_pipelineSamples != RenderTarget.Samples)
        {
            DestroyWorldPipelines();
            CreateWorldPipelines();
        }

        _target.Resize(size);
        _post.Jitter(camera, size, output);
        var aspect = size.X / (float)size.Y;
        var (wrappedX, wrappedZ) = camera.Wrapped;
        var camPos = new float4((float)wrappedX, (float)camera.Y, (float)wrappedZ, 0f);
        var sun = new float4(Sun, 0f);

        terrain.Source.SetRoadCuts(Roads.Cuts);
        UpdateGroundLight(terrain.Source, camera);
        Sky.UseSolarTextures(RailWerkz.Core.Settings.Settings.Current.SolarTextures);
        _horizon.Update(terrain.Source, terrain.Source.GroundVersion, camera.X, camera.Z);
        var cloudSpan = GpuTimers.Begin(cmd, "Cloud shadows");
        _clouds.Prepare(cmd, camera, aspect, terrain.Source, Sky);
        GpuTimers.End(cmd, cloudSpan);
        _shadows.UseCloudShadow(_clouds.ShadowMap, _clouds.ShadowArea);
        _post.SunVeil = _clouds.SunVeil;
        _shadows.UseHorizon(_horizon);
        // (The plants round the camera kept, and those in view (and near) gathered for drawing and for the shadows: copies, so before
        // anything's drawn.)
        var span = GpuTimers.Begin(cmd, "Vegetation culling");
        // (The trains near the camera stirring the air: the plants they push, the leaves they lift.)
        var wakes = Vehicles.Wakes(terrain.Source.Origin, camera.X, camera.Z);
        _vegetation.Update(cmd, terrain.Source, camera, aspect, size.Y, Sun, wakes);
        _water.Update(terrain.Source, camera, Time.RealDelta);
        GpuTimers.End(cmd, span);

        var (draws, triangles) = (DrawCounts.Draws, DrawCounts.Triangles);
        span = GpuTimers.Begin(cmd, "Shadows");
        Vehicles.Update();
        Vehicles.HangHoses(terrain.Source.Origin, camera.X, camera.Z, Time.RealDelta);
        Crossings.Update(terrain.Source.Origin, camera.X, camera.Z);
        var (lipsX, lipsZ) = terrain.Source.ToRoute(camera.X, camera.Z);
        _lips.Update(terrain.Source, lipsX, lipsZ, Roads.Lips, Crossings.Lips);
        _exhaust.Update(Vehicles.Stacks(), Vehicles.Sprays(), Vehicles.Dusts(terrain.Source.Origin, camera.X, camera.Z), Plumes, Time.RealDelta);
        var (stackX, stackZ) = terrain.Source.ToRoute(camera.X, camera.Z);
        _stackSmoke.Update(RailWerkz.Core.Settings.Settings.Current.IndustrySmoke ? Buildings.Chimneys(stackX, stackZ) : [], Sim.Weather.Now.Wind, Time.RealDelta);
        Vehicles.Snowfall(Time.RealDelta);
        _leaves.Update(wakes, terrain.Source, terrain.Source.Origin, camera.X, camera.Z, Time.RealDelta);
        _railEffects.Update(Vehicles.Contacts(terrain.Source.Origin, camera.X, camera.Z), Time.RealDelta);
        var (seen, from, made) = _occlusionFrom;
        _shadows.UseOcclusion(_gtao.Image, seen, new float3((float)(camera.X - from.X), (float)(camera.Y - from.Y), (float)(camera.Z - from.Z)),
            made && Gtao.Enabled);
        // (What the weather's doing, for every surface: the snow lying, the wet, what's falling, the wind.)
        var weather = Highball.Sim.Weather.Now;
        var (windX, windZ) = weather.Wind;
        _shadows.Weather = new float4(weather.SnowDepth, weather.Wetness, weather.Raining ? weather.Rate : 0f, (float)(Time.Now % 3600.0));
        _shadows.Wind = new float4((float)windX, weather.Temperature, (float)windZ, weather.Snowing ? weather.Rate : 0f);
        _shadows.Screen = size;
        _air.Prepare();
        _shadows.UseAir(_air.Volume, _air.Area);
        var (fogPerMetre, fallingPerMetre) = Atmospherics.Extinction(weather);
        var groundUnder = terrain.Source.HeightAt(camera.X, camera.Z);
        // (Past the light in the air, or all the way with it off: the fog as thick as it is where the camera is, thinner over it.)
        var aboveFog = Math.Max(camera.Y - groundUnder - weather.FogHeight, 0.0);
        Sky.SetWeatherAir(cmd, fogPerMetre * (float)Math.Exp(-aboveFog / 60.0) + fallingPerMetre, _air.Volume is null ? 0f : Atmospherics.Far);
        var (sweptCells, sweptArea) = Swept.Update(terrain.Source, camera, Time.Now, Crossings);
        _shadows.UseSwept(cmd, sweptCells, sweptArea);
        // (The land cover's slots brought up to date: copies, so before the frame's drawing starts, and before the snow reads them.)
        var copies = GpuTimers.Begin(cmd, "Land cover copies");
        _cover.Update(cmd, terrain.Source, Tiles.Under(camera.X, camera.Z), camera.WrapTiles);
        Imagery.Update(cmd, terrain.Source, Tiles.Under(camera.X, camera.Z), camera.WrapTiles);
        GpuTimers.End(cmd, copies);
        _snow.Update(cmd, camera, terrain, _shadows, _cover, Swept, sweptCells is not null, Time.Now, SnowRoads, Crossings);
        // (Inside the cab ridden in: its own map of the sun's shadows drawn with the cascades, and what's in the air kept out of it.)
        _cabInside = Vehicles.Inside(terrain.Source.Origin, camera.X, camera.Y, camera.Z);
        _shadows.Cab = _cabInside;
        Buildings.Rooms(terrain.Source.Origin, camera.X, camera.Y, camera.Z, ref _shadows.Rooms, _shadows.Indoors, LocalLights.Indoors(Sky));
        MovingBridges.Settle();
        Track.GatherStones(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z);
        _shadows.Render(cmd, camera, aspect, Sun, terrain);
        GpuTimers.End(cmd, span);
        ShadowDrawn = (DrawCounts.Draws - draws, DrawCounts.Triangles - triangles);
        (draws, triangles) = (DrawCounts.Draws, DrawCounts.Triangles);

        // (The lamps in view sorted and banded, and which reach each cell of the screen worked out: before the frame's drawing starts.)
        span = GpuTimers.Begin(cmd, "Lights");
        _farLights.Begin(camera, aspect, Sky, terrain.ViewLimit);
        _lights.Upload(cmd, camera, size, aspect, Sky,
            Objects.Lamps(terrain.Source.Origin).Concat(Signals.Lamps(terrain.Source.Origin)).Concat(Vehicles.Lamps(terrain.Source.Origin))
                .Concat(Buildings.Lamps(terrain.Source.Origin)).Concat(FireLamps(terrain.Source.Origin)).Concat(FlashLamps(camera))
                .Concat(Crossings.Lamps(terrain.Source.Origin, camera.X, camera.Z)), in _shadows.Rooms, _farLights);
        _farLights.Upload(cmd);
        _shadows.RenderLamps(cmd, camera, _lights.Shadowed);
        GpuTimers.End(cmd, span);

        // (The light in the air, from this frame's sun shadows and lamps: before the world, which takes it at every pixel.)
        span = GpuTimers.Begin(cmd, "Light in the air");
        _air.GroundUnder(groundUnder);
        var (day, _) = Highball.Sim.Weather.Calendar();
        var summer = Math.Clamp(1f - MathF.Abs(day - 200) / 90f, 0f, 1f);
        _air.Run(cmd, camera, aspect, Sky, _shadows, _lights, weather, 0.25f + 0.35f * summer);
        GpuTimers.End(cmd, span);

        // (The exhaust's capsules sorted to the screen's tiles and copied up: before the frame's drawing starts.)
        _smoke.Upload(cmd, camera, aspect, _target, _clouds, terrain.Source.Origin, _exhaust.Segments, _stackSmoke, Sky, _cabInside);
        _particles.UploadChunks(cmd, camera, terrain.Source.Origin, _exhaust.Chunks, _leaves.Leaves, _railEffects.Sparks, _railEffects.Grains);

        _motion.BeginFrame(cmd, _target);
        _target.Begin(cmd, new float4(0f, 0f, 0f, 1f));

        // (The ground's drawn once its textures are ready: moments the first time they're compressed, at once after.)
        _ground.Update();
        if (_ground.Binding is { } ground)
        {
            var view = camera.View(aspect);
            var push = new TerrainPush { ViewProjection = camera.JitteredViewProjection(aspect), Camera = camPos, Sun = sun, TexOrigin = TexOriginOf(camera) };
            // (How far the grass's blades reach, for the ground's shade under them: terrain.frag.)
            push.TexOrigin.Y = _vegetation.BladesReach;

            // (Deep snow's surface first: the ground it buries is then mostly passed over by the depth test.)
            span = GpuTimers.Begin(cmd, "Snow");
            _snow.Draw(cmd, camera, aspect, Sun, _modelLayout, () =>
            {
                Sky.Bind(cmd, _modelLayout);
                _shadows.Bind(cmd, _modelLayout);
                _lights.Bind(cmd, _modelLayout, 3);
            });
            GpuTimers.End(cmd, span);

            void Push(float3 offset)
            {
                push.Offset = new float4(offset, Track.FasteningsNear);
                cmd.PushConstants(_trackLayout, Stages, ByteSize.Zero, push);
            }

            void BindForTrains()
            {
                Sky.Bind(cmd, _vehicleLayout);
                _shadows.Bind(cmd, _vehicleLayout);
                _lights.Bind(cmd, _vehicleLayout, 3);
                _motion.Bind(cmd, _vehicleLayout, 4);
                _exposure.Bind(cmd, _vehicleLayout, 5);
            }

            // (The track, once its textures are ready: the sky and shadows bound for it as for the ground.)
            _materials.Update();
            Signage.Update();
            if (_materials.Ready)
            {
                // (The trains' depth, before all they hide; their colour comes after the ground, so a train behind a hill never writes its
                // motion where the hill's seen.)
                span = GpuTimers.Begin(cmd, "Trains' depth");
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _vehicleDepth);
                BindForTrains();
                Vehicles.Draw(cmd, _vehicleLayout, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, VehiclePart(cmd, push));
                GpuTimers.End(cmd, span);
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _track);
                _materials.Bind(cmd, _trackLayout);
                Sky.Bind(cmd, _trackLayout);
                _shadows.Bind(cmd, _trackLayout);
                _lights.Bind(cmd, _trackLayout, 3);
                span = GpuTimers.Begin(cmd, "Ballast and rails");
                Track.Draw(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, Push);
                Switches.Draw(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, Push);
                Buildings.DrawTrack(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, Push);
                // (The moving bridges' track: each part's turn where the ballast's texture is laid from, as Turned below.)
                var onBridge = push;
                void PushTurned(float3 offset, System.Numerics.Quaternion turn)
                {
                    var way = turn.W < 0f ? -1f : 1f;
                    (onBridge.Offset, onBridge.TexOrigin) = (new float4(offset, Track.FasteningsNear), new float4(turn.X * way, turn.Y * way, turn.Z * way, 0f));
                    cmd.PushConstants(_trackLayout, Stages, ByteSize.Zero, onBridge);
                }

                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _turnedTrack);
                MovingBridges.DrawRails(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, PushTurned);
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _track);
                GpuTimers.End(cmd, span);
                span = GpuTimers.Begin(cmd, "Grade crossings");
                // (A pixel, as an angle: their paint's never thinner, track.vert.)
                push.Camera.W = 2f * MathF.Tan(camera.FieldOfView * 0.5f) / size.Y;
                Crossings.DrawGround(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, Push);
                Roads.Draw(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, Push);
                push.Camera.W = camPos.W;
                _lips.Draw(cmd, terrain.Source, camera.X, camera.Y, camera.Z, view, Push);
                Bridges.Draw(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, Push);
                Walls.Draw(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, Push);
                DeckMeshes.Draw(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, Push);
                GpuTimers.End(cmd, span);
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _ties);
                span = GpuTimers.Begin(cmd, "Ties");
                Track.DrawTies(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, Push);
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _turnedTies);
                MovingBridges.DrawTies(cmd, Track, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, PushTurned);
                GpuTimers.End(cmd, span);
                span = GpuTimers.Begin(cmd, "Loose ballast");
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _stones);
                Track.DrawStones(cmd, Push);
                GpuTimers.End(cmd, span);
                span = GpuTimers.Begin(cmd, "Lights, poles and signals");
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _objects);
                Objects.Draw(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, Push);
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _models);
                Sky.Bind(cmd, _modelLayout);
                _shadows.Bind(cmd, _modelLayout);
                _lights.Bind(cmd, _modelLayout, 3);
                _materials.Bind(cmd, _modelLayout, 4);
                _exposure.Bind(cmd, _modelLayout, 5);
                Signals.Draw(cmd, _modelLayout, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, (offset, flash) =>
                {
                    push.Offset = new float4(offset, 0f);
                    push.TexOrigin.W = flash;
                    cmd.PushConstants(_modelLayout, Stages, ByteSize.Zero, push);
                });
                Crossings.Draw(cmd, _modelLayout, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, (offset, lamps) =>
                {
                    push.Offset = new float4(offset, 0f);
                    push.TexOrigin.W = lamps;
                    cmd.PushConstants(_modelLayout, Stages, ByteSize.Zero, push);
                });
                push.TexOrigin.W = 0f;
                Switches.DrawStands(cmd, _modelLayout, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, offset =>
                {
                    push.Offset = new float4(offset, 0f);
                    cmd.PushConstants(_modelLayout, Stages, ByteSize.Zero, push);
                });
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _paintedObjects);
                Objects.DrawPainted(cmd, _modelLayout, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, offset =>
                {
                    push.Offset = new float4(offset, 0f);
                    cmd.PushConstants(_modelLayout, Stages, ByteSize.Zero, push);
                });
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _fencePipes);
                BindForTrains();
                var pipes = push;
                pipes.Camera.W = Fences.PixelAngle = 2f * MathF.Tan(camera.FieldOfView * 0.5f) / size.Y; // (fence.glsl: a pixel, as an angle)
                Action<float3, float4> pushFence = (offset, look) =>
                {
                    (pipes.Offset, pipes.TexOrigin) = (new float4(offset, 0f), look);
                    cmd.PushConstants(_vehicleLayout, Stages, ByteSize.Zero, pipes);
                };
                Fences.DrawRound(cmd, _vehicleLayout, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, pushFence);
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _fenceFittings);
                Fences.DrawFittings(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, pushFence);
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _models);
                Sky.Bind(cmd, _modelLayout);
                _shadows.Bind(cmd, _modelLayout);
                _lights.Bind(cmd, _modelLayout, 3);
                _materials.Bind(cmd, _modelLayout, 4);
                _exposure.Bind(cmd, _modelLayout, 5);
                GpuTimers.End(cmd, span);
                span = GpuTimers.Begin(cmd, "Signs and buildings");
                Signage.Draw(cmd, _modelLayout, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, offset =>
                {
                    push.Offset = new float4(offset, 0f);
                    cmd.PushConstants(_modelLayout, Stages, ByteSize.Zero, push);
                });
                // (How far through their blink towers' red lights are, for their glass: kept under a half, that no lens's mask is read in it.)
                push.TexOrigin.W = TowerBlink.Cycle * 0.49f;
                Buildings.Draw(cmd, _modelLayout, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, offset =>
                {
                    push.Offset = new float4(offset, 0f);
                    cmd.PushConstants(_modelLayout, Stages, ByteSize.Zero, push);
                });
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _paintedObjects);
                Buildings.DrawCopies(cmd, _modelLayout, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, offset =>
                {
                    push.Offset = new float4(offset, 0f);
                    cmd.PushConstants(_modelLayout, Stages, ByteSize.Zero, push);
                });
                push.TexOrigin.W = 0f;
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _turnedModels);
                var level = push.TexOrigin;
                MovingBridges.Draw(cmd, _modelLayout, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, Turned);
                Derails.Draw(cmd, _modelLayout, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, Turned);
                WorkSigns.Draw(cmd, _modelLayout, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, Turned);
                Fences.DrawSigns(cmd, _modelLayout, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, Turned);
                void Turned(float3 offset, System.Numerics.Quaternion turn)
                {
                    // (The turn's x, y and z where the ground's textures are laid from, which model.frag doesn't read; its w found from them: never below zero.)
                    var way = turn.W < 0f ? -1f : 1f;
                    (push.Offset, push.TexOrigin) = (new float4(offset, 0f), new float4(turn.X * way, turn.Y * way, turn.Z * way, 0f));
                    cmd.PushConstants(_modelLayout, Stages, ByteSize.Zero, push);
                }

                push.TexOrigin = level;
                GpuTimers.End(cmd, span);
            }

            // (The ground after what stands on it: its shading's most of what the world costs, and none's spent where the track, a train or a
            // building hides it.)
            Sky.Bind(cmd, _terrainLayout);
            _shadows.Bind(cmd, _terrainLayout);
            ground.Bind(cmd, _terrainLayout);
            _cover.Bind(cmd, _terrainLayout);
            Imagery.Bind(cmd, _terrainLayout);
            _lights.Bind(cmd, _terrainLayout, 4);
            span = GpuTimers.Begin(cmd, "Terrain");
            // (The decks laid by outline, as ground: the same textures and light bound.)
            if (DeckTops.Any)
            {
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _deck);
                DeckTops.Draw(cmd, camera.X, camera.Y, camera.Z, view, offset =>
                {
                    push.Offset = new float4(offset, 0f);
                    cmd.PushConstants(_terrainLayout, Stages, ByteSize.Zero, push);
                });
            }

            cmd.BindPipeline(VkPipelineBindPoint.Graphics, _terrain);
            // (How far grass is drawn on the ground: grass_far.glsl.)
            push.TexOrigin.W = Vegetation.GrassReach;
            // (And the day of the year, for how far its grass has turned.)
            push.Camera.W = Sim.Weather.Calendar().Item1;
            terrain.Draw(cmd, camera.X, camera.Y, camera.Z, view, offset =>
            {
                push.Offset = new float4(offset, 0f);
                cmd.PushConstants(_terrainLayout, Stages, ByteSize.Zero, push);
            });
            (push.TexOrigin.W, push.Camera.W) = (0f, camPos.W);
            GpuTimers.End(cmd, span);

            if (WireTerrain)
            {
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _terrainWire);
                terrain.Draw(cmd, camera.X, camera.Y, camera.Z, view, offset =>
                {
                    push.Offset = new float4(offset, 0f);
                    cmd.PushConstants(_terrainLayout, Stages, ByteSize.Zero, push);
                });
            }

            if (_materials.Ready)
            {
                span = GpuTimers.Begin(cmd, "Trains");
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _vehicles);
                BindForTrains();
                Vehicles.Draw(cmd, _vehicleLayout, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, VehiclePart(cmd, push));
                GpuTimers.End(cmd, span);
                if (WireTrack)
                {
                    // (The track's own sets bound again: the trains' (another layout) are bound over them now.)
                    cmd.BindPipeline(VkPipelineBindPoint.Graphics, _trackWire);
                    _materials.Bind(cmd, _trackLayout);
                    Sky.Bind(cmd, _trackLayout);
                    _shadows.Bind(cmd, _trackLayout);
                    _lights.Bind(cmd, _trackLayout, 3);
                    Track.Draw(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, Push);
                    cmd.BindPipeline(VkPipelineBindPoint.Graphics, _tiesWire);
                    Track.DrawTies(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, view, Push);
                }
            }

            // (The plants, with the sky, shadows and lamps bound for each of their layouts.)
            span = GpuTimers.Begin(cmd, "Vegetation");
            _vegetation.Draw(cmd, camera, camera.JitteredViewProjection(aspect), Sun, _plants, _plantLayout, _impostors, _impostorLayout, _blades, _rocks,
                _plantMotion, _impostorMotion, layout =>
            {
                Sky.Bind(cmd, layout);
                _shadows.Bind(cmd, layout);
                _lights.Bind(cmd, layout, 3);
                _motion.Bind(cmd, layout, 5);
            });
            GpuTimers.End(cmd, span);

            if (guides || roadGuides || utilityGuides)
            {
                // (The ground's own bound back for the guides drawn over it.)
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _terrain);
                Sky.Bind(cmd, _terrainLayout);
                _shadows.Bind(cmd, _terrainLayout);
                ground.Bind(cmd, _terrainLayout);
                _cover.Bind(cmd, _terrainLayout);
                Imagery.Bind(cmd, _terrainLayout);
                _lights.Bind(cmd, _terrainLayout, 4);
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _guide);
                span = GpuTimers.Begin(cmd, "Guides");
                foreach (var (layer, shown) in (ReadOnlySpan<(TrackGuides, bool)>)[(_roadGuides, roadGuides), (_guides, guides), (_utilityGuides, utilityGuides)])
                {
                    if (!shown)
                        continue;
                    layer.Update(terrain.Source);
                    layer.Draw(cmd, camera.X, camera.Y, camera.Z, view, offset =>
                    {
                        push.Offset = new float4(offset, 0f);
                        cmd.PushConstants(_terrainLayout, Stages, ByteSize.Zero, push);
                    });
                }

                GpuTimers.End(cmd, span);
            }
        }

        var tanY = MathF.Tan(camera.FieldOfView * 0.5f);
        var sky = new SkyPush
        {
            Right = new float4(camera.Right * (tanY * aspect), 0f),
            Up = new float4(camera.Up * tanY, 0f),
            Forward = new float4(camera.Forward, 0f),
            Sun = sun,
            Camera = camPos,
        };
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _sky);
        Sky.Bind(cmd, _layout);
        _shadows.Bind(cmd, _layout);
        cmd.PushConstants(_layout, Stages, ByteSize.Zero, sky);
        span = GpuTimers.Begin(cmd, "Sky");
        cmd.Draw(3, 1, 0, 0);
        GpuTimers.End(cmd, span);

        // (The buildings' glass and the vehicles' last of all, over everything behind it, the sky too.)
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _buildingGlass);
        Sky.Bind(cmd, _vehicleLayout);
        _shadows.Bind(cmd, _vehicleLayout);
        _lights.Bind(cmd, _vehicleLayout, 3);
        _motion.Bind(cmd, _vehicleLayout, 4);
        _exposure.Bind(cmd, _vehicleLayout, 5);
        var glass = new TerrainPush { ViewProjection = camera.JitteredViewProjection(aspect), Camera = camPos, Sun = sun };
        Buildings.DrawGlass(cmd, _vehicleLayout, terrain.Source.Origin, camera.X, camera.Y, camera.Z, camera.View(aspect), offset =>
        {
            glass.Offset = new float4(offset, 0f);
            cmd.PushConstants(_vehicleLayout, Stages, ByteSize.Zero, glass);
        });
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _vehicleGlass);
        Vehicles.Draw(cmd, _vehicleLayout, terrain.Source.Origin, camera.X, camera.Y, camera.Z, camera.View(aspect), VehiclePart(cmd, glass), glass: true);

        _target.End(cmd);
        ViewDrawn = (DrawCounts.Draws - draws, DrawCounts.Triangles - triangles);

        // (Lakes and rivers, straight over the world: their waves worked out and the picture and depth copied for them, then drawn, their
        // surface written into the world's depth, so the clouds, the exhaust and the plows' powder, and what's in the air, all drawn
        // after, stop at the water rather than going on to the bottom under it, and aren't drawn over by it.)
        _water.Prepare(cmd, _target, camera, aspect);
        if (_water.Prepared)
        {
            span = GpuTimers.Begin(cmd, "Water");
            _target.BeginBlendDepth(cmd);
            _water.Draw(cmd, _target, camera, aspect, Sun, Sky, _shadows, _lights);
            _target.End(cmd);
            GpuTimers.End(cmd, span);
        }

        // (The clouds marched against the world's depth, then laid over its picture.)
        span = GpuTimers.Begin(cmd, "Clouds");
        _clouds.March(cmd, camera, aspect, _target);
        if (_clouds.Active)
        {
            _target.BeginBlend(cmd);
            _clouds.Composite(cmd, camera, aspect, Sky, _shadows);
            _target.EndOverlay(cmd);
        }

        GpuTimers.End(cmd, span);

        // (The wires between poles after the sky, the water and the clouds, against the world's depth, writing none: a far one, faded to
        // what of its pixel it covers, is then over what's really behind it. Drawn before, the clouds (marched against the depth, which
        // a wire doesn't write) were laid over them, and the water too.)
        if (_ground.Binding is not null && _materials.Ready)
        {
            _target.BeginBlendDepth(cmd);
            var wires = new TerrainPush { ViewProjection = camera.JitteredViewProjection(aspect), Camera = camPos, Sun = sun, TexOrigin = TexOriginOf(camera) };
            wires.Camera.W = 2f * tanY / size.Y; // (cable.vert: a pixel, as an angle)
            cmd.BindPipeline(VkPipelineBindPoint.Graphics, _cables);
            _materials.Bind(cmd, _trackLayout);
            Sky.Bind(cmd, _trackLayout);
            _shadows.Bind(cmd, _trackLayout);
            _lights.Bind(cmd, _trackLayout, 3);
            span = GpuTimers.Begin(cmd, "Wires");
            Objects.DrawWires(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, camera.View(aspect), offset =>
            {
                wires.Offset = new float4(offset, 0f);
                cmd.PushConstants(_trackLayout, Stages, ByteSize.Zero, wires);
            });
            GpuTimers.End(cmd, span);
            // (The fences' mesh with them, for the same reasons.)
            span = GpuTimers.Begin(cmd, "Fences");
            cmd.BindPipeline(VkPipelineBindPoint.Graphics, _fence);
            Sky.Bind(cmd, _vehicleLayout);
            _shadows.Bind(cmd, _vehicleLayout);
            _lights.Bind(cmd, _vehicleLayout, 3);
            _motion.Bind(cmd, _vehicleLayout, 4);
            Fences.DrawThin(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, camera.View(aspect), (offset, look) =>
            {
                (wires.Offset, wires.TexOrigin) = (new float4(offset, 0f), look);
                cmd.PushConstants(_vehicleLayout, Stages, ByteSize.Zero, wires);
            });
            GpuTimers.End(cmd, span);
            _target.End(cmd);
        }

        // (The exhaust marched against the world's depth, the hot air's bending and the smoke worked out over the picture, then laid on.)
        if (_smoke.Any)
        {
            span = GpuTimers.Begin(cmd, "Exhaust");
            _smoke.March(cmd, _motion.Reactive!);
            _target.BeginBlend(cmd);
            _smoke.Composite(cmd, size);
            _target.EndOverlay(cmd);
            GpuTimers.End(cmd, span);
        }

        // (Motes, snow and rain over it all, against the world's depth.)
        span = GpuTimers.Begin(cmd, "Particles");
        _flare.Look(cmd, _target, camera, aspect, size, _lights);
        _target.BeginBlend(cmd);
        // (The headlights' beams in the air, each pixel's own, over all that's under them.)
        _beams.Draw(cmd, _target, camera, aspect, Sky, _shadows, _lights, _air);
        _particles.Draw(cmd, _target, camera, aspect, Sky, _shadows, _lights, weather, _smoke, _cabInside, Time.RealDelta);
        // (Lamps too far off for their models to show them.)
        _farLights.Draw(cmd, _target, camera, aspect, size, Sky, _shadows, _exposure);
        // (Bright lamps shining at the camera, glaring through the air.)
        _flare.Draw(cmd, camera, aspect, size, Sky, _shadows);
        _target.EndOverlay(cmd);
        GpuTimers.End(cmd, span);

        span = GpuTimers.Begin(cmd, "Ambient occlusion");
        _motion.Record(cmd);
        var (was, stood, ran) = _occlusionFrom;
        _occlusionFrom = (camera.JitteredViewProjection(aspect), (camera.X, camera.Y, camera.Z), _gtao.Run(cmd, _target, camera, aspect, _motion.Image!, was,
            new float3((float)(camera.X - stood.X), (float)(camera.Y - stood.Y), (float)(camera.Z - stood.Z)), ran));
        GpuTimers.End(cmd, span);

        _post.Draw(cmd, _target, output, _motion, camera, aspect, Sky);
        Vehicles.Ghost = Ghost?.Pose;
        _vehicleOutline.Look = Ghost is { } ghost ? (ghost.Fits ? GhostFits : GhostDoesnt, true) : (VehicleOutline.White, false);
        var outlined = Ghost is not null ? VehicleMeshes.GhostKey : SelectedVehicle;
        if (Ghost is null && (HoveredSwitch is not null || HoveredSignal || MovingBridges.Hovered is not null || Derails.Hovered is not null || WorkSigns.Hovered is not null || Fences.Hovered is not null))
        {
            // (A switch stand, a derail, a men at work sign, a gate, a control point's signal or a turntable's bridge under the pointer: filled in the accent colour, as a cab's control is.)
            _vehicleOutline.Look = (AccentLinear(), true);
            _vehicleOutline.Record(cmd, output, RailWerkz.UI.Style.S(1f), camera, true, push => HoveredSwitch is { } hovered
                ? Switches.DrawSilhouette(cmd, hovered, terrain.Source.Origin, camera.X, camera.Y, camera.Z, push)
                : Derails.Hovered is not null ? Derails.DrawSilhouette(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, push)
                : WorkSigns.Hovered is not null ? WorkSigns.DrawSilhouette(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, push)
                : Fences.Hovered is not null ? Fences.DrawSilhouette(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, push)
                : HoveredSignal ? Signals.DrawSilhouette(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, push)
                : MovingBridges.DrawSilhouette(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, push));
        }
        else if (Ghost is null && outlined is null && SelectedCoupling is null && SelectedWreck is { } wreck)
        {
            _vehicleOutline.Look = (WreckRed, false);
            _vehicleOutline.Record(cmd, output, RailWerkz.UI.Style.S(1f), camera, true, push => DrawWreck(cmd, wreck, terrain.Source.Origin, camera, push));
        }
        else if (Ghost is null && Vehicles.HoveredControl is not null)
        {
            // (A control in the cab under the pointer: filled in the accent colour.)
            _vehicleOutline.Look = (AccentLinear(), true);
            _vehicleOutline.Record(cmd, output, RailWerkz.UI.Style.S(1f), camera, true,
                push => Vehicles.DrawControl(cmd, terrain.Source.Origin, camera.X, camera.Y, camera.Z, push));
        }
        else if (Ghost is null && outlined is null && SelectedCoupling is { } heads)
            _vehicleOutline.Record(cmd, output, RailWerkz.UI.Style.S(1f), camera, true,
                push => Vehicles.DrawCouplers(cmd, heads, terrain.Source.Origin, camera.X, camera.Y, camera.Z, push));
        else
            _vehicleOutline.Record(cmd, output, RailWerkz.UI.Style.S(1f), camera, outlined is not null,
                push => Vehicles.DrawSilhouette(cmd, outlined ?? 0, terrain.Source.Origin, camera.X, camera.Y, camera.Z, push));
    }

    /// The interface's accent colour (RailWerkz.UI.Style.Accent, sRGB) made linear.
    private static float4 AccentLinear()
    {
        var accent = RailWerkz.UI.Style.Accent;
        return new float4(RailWerkz.UI.Rgba.ToLinear(accent.R), RailWerkz.UI.Rgba.ToLinear(accent.G), RailWerkz.UI.Rgba.ToLinear(accent.B), 1f);
    }

    /// The selected wreck's cars and its torn track's strip into the outline's mask (as VehicleMeshes.DrawSilhouette draws a vehicle):
    /// where they lie from the camera, least and most.
    private (float3 Min, float3 Max)? DrawWreck(CommandBuffer cmd,
        (IReadOnlyList<long> Vehicles, IReadOnlyList<((double X, double Y, double Z) At, (double X, double Y, double Z) Way, bool Starts)> Torn) wreck,
        Tile origin, Camera camera, Action<float4, System.Numerics.Quaternion> push)
    {
        (float3 Min, float3 Max)? bounds = null;
        void Take((float3 Min, float3 Max)? more)
        {
            if (more is var (lo, hi))
                bounds = bounds is var (min, max) ? (float3.Min(min, lo), float3.Max(max, hi)) : (lo, hi);
        }

        foreach (var key in wreck.Vehicles)
            Take(Vehicles.DrawSilhouette(cmd, key, origin, camera.X, camera.Y, camera.Z, push));

        // (The torn track: a flat strip a tie's length across, just over the rail tops, two triangles between each place and the next.)
        var torn = wreck.Torn;
        if (torn.Count < 2)
            return bounds;
        var room = (torn.Count - 1) * 6;
        if (_tornVertices.Length < room)
            _tornVertices = new TrackVertex[room * 2];
        var count = 0;
        float3 Corner((double X, double Y, double Z) at, (double X, double Y, double Z) way, float side)
        {
            var across = new float3((float)-way.Z, 0f, (float)way.X);
            var length = MathF.Max(MathF.Sqrt(across.X * across.X + across.Z * across.Z), 1e-6f);
            return new float3((float)(at.X - origin.I * Tiles.Size - camera.X), (float)(at.Y + 0.05 - camera.Y), (float)(at.Z + origin.J * Tiles.Size - camera.Z))
                + across * (side * TornWidth * 0.5f / length);
        }

        for (var k = 1; k < torn.Count; k++)
        {
            if (torn[k].Starts)
                continue;
            var (a, b) = (torn[k - 1], torn[k]);
            var (al, ar, bl, br) = (Corner(a.At, a.Way, -1f), Corner(a.At, a.Way, 1f), Corner(b.At, b.Way, -1f), Corner(b.At, b.Way, 1f));
            foreach (var p in (ReadOnlySpan<float3>)[al, ar, br, al, br, bl])
                _tornVertices[count++] = new TrackVertex(p, new float3(0f, 1f, 0f), default, default);
            Take((float3.Min(float3.Min(al, ar), float3.Min(bl, br)), float3.Max(float3.Max(al, ar), float3.Max(bl, br))));
        }

        if (count == 0)
            return bounds;
        var slot = _tornSlot;
        _tornSlot = (_tornSlot + 1) % _torn.Length;
        var bytes = count * Marshal.SizeOf<TrackVertex>();
        if (_tornRoom[slot] < bytes)
        {
            if (_tornRoom[slot] > 0)
            {
                var old = _torn[slot];
                Gpu.Defer(() => old.Dispose());
            }
            _tornRoom[slot] = Math.Max(bytes * 2L, 4096L);
            _torn[slot] = Buffers.Create(_tornRoom[slot], VkBufferUsageFlags.VertexBufferBit, MemoryPreference.PreferCpu, "outline.torn");
        }

        var buffer = _torn[slot];
        using (var mapped = buffer.Map())
            MemoryMarshal.AsBytes(_tornVertices.AsSpan(0, count)).CopyTo(mapped.AsSpan());
        push(new float4(0f, 0f, 0f, 1f), System.Numerics.Quaternion.Identity);
        cmd.BindVertexBuffer(0, buffer.VkBuffer, ByteSize.Zero);
        cmd.Draw(count, 1, 0, 0);
        return bounds;
    }

    /// The land cover's colour round the camera, for what lights things from beneath: whitened as far as snow lies over it (snow's
    /// as white as weather.glsl's, and a few centimetres of it, SnowWhitens, whiten the ground as they do there). It changes slowly, so
    /// only every so often as the camera moves, or as the snow lying changes.
    private void UpdateGroundLight(TerrainSource source, Camera camera)
    {
        const double Step = 64.0;
        const double Across = 150.0;
        const float SnowWhitens = 0.04f;
        var snowAlbedo = new float3(0.85f, 0.87f, 0.9f);
        var snow = Math.Clamp(Highball.Sim.Weather.Now.SnowDepth / SnowWhitens, 0f, 1f);
        var dx = camera.X - _groundLightX;
        var dz = camera.Z - _groundLightZ;
        if (ReferenceEquals(source, _groundLightSource) && dx * dx + dz * dz < Step * Step && MathF.Abs(snow - _groundLightSnow) < 0.02f)
            return;

        var sum = default(float3);
        var samples = 0;
        for (var z = -1; z <= 1; z++)
        {
            for (var x = -1; x <= 1; x++)
            {
                var gx = (int)Math.Round((camera.X + x * Across) / source.Spacing);
                var gz = (int)Math.Round((camera.Z + z * Across) / source.Spacing);
                var cover = source.Ground(gx, gz);
                if (cover.X + cover.Y + cover.Z <= 0f)
                    continue;

                sum += new float3(cover.X, cover.Y, cover.Z);
                samples++;
            }
        }

        // Nothing's known here yet: ask again next frame.
        if (samples == 0)
            return;

        (_groundLightSource, _groundLightX, _groundLightZ, _groundLightSnow) = (source, camera.X, camera.Z, snow);
        var ground = sum / samples;
        Sky.SetGroundColor(ground + (snowAlbedo - ground) * snow);
    }

    /// Draws the finished world into a rectangle of the screen (pixels), the selected vehicle's outline over it. Inside the present pass,
    /// before the interface.
    public void Composite(CommandBuffer cmd, int2 at, int2 size)
    {
        _post.Composite(cmd, at, size);
        _vehicleOutline.Composite(cmd, at, size, RailWerkz.UI.Style.S(1f));
    }

    /// The same into a picture so big (WorldPicture), with no outline: inside a pass like the present pass.
    public void CompositePlain(CommandBuffer cmd, int2 size) => _post.Composite(cmd, new int2(0, 0), size);

    public void Dispose()
    {
        _target.Dispose();
        DestroyWorldPipelines();
        Pipelines.Destroy(default, _terrainLayout);
        Pipelines.Destroy(default, _trackLayout);
        Pipelines.Destroy(default, _modelLayout);
        Pipelines.Destroy(default, _vehicleLayout);
        Pipelines.Destroy(default, _plantLayout);
        Pipelines.Destroy(default, _impostorLayout);
        Pipelines.Destroy(_rockShadows, default);
        Pipelines.Destroy(_plantShadows, _plantShadowLayout);
        _vegetation.Dispose();
        _clouds.Dispose();
        _smoke.Dispose();
        _air.Dispose();
        _particles.Dispose();
        _flare.Dispose();
        _beams.Dispose();
        _farLights.Dispose();
        _water.Dispose();
        _gtao.Dispose();
        _snow.Dispose();
        Track.Dispose();
        Switches.Dispose();
        Objects.Dispose();
        Signals.Dispose();
        Crossings.Dispose();
        Signage.Dispose();
        Buildings.Dispose();
        MovingBridges.Dispose();
        Derails.Dispose();
        WorkSigns.Dispose();
        Vehicles.Dispose();
        Parts.Dispose();
        Roads.Dispose();
        _lips.Dispose();
        Bridges.Dispose();
        Walls.Dispose();
        Fences.Dispose();
        DeckMeshes.Dispose();
        DeckTops.Dispose();
        _lights.Dispose();
        _materials.Dispose();
        _ground.Dispose();
        _shadows.Dispose();
        _exposure.Dispose();
        _post.Dispose();
        _vehicleOutline.Dispose();
        for (var k = 0; k < _torn.Length; k++)
            if (_tornRoom[k] > 0)
            {
                var buffer = _torn[k];
                Gpu.Defer(() => buffer.Dispose());
            }
        _motion.Dispose();
        _horizon.Dispose();
        _cover.Dispose();
        Imagery.Dispose();
        _guides.Dispose();
        _roadGuides.Dispose();
        _utilityGuides.Dispose();
        Pipelines.Destroy(default, _layout);
        Sky.Dispose();
    }
}
