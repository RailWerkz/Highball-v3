using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Highball.App;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.Core.Utils;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The sun's shadows: four cascades of depth drawn from the sun, each wider and coarser than the last, which shadows.glsl
/// reads through set 2. Everything is relative to the camera, like the rest of the world. Each cascade is a sphere round its
/// slice of the view, so its size doesn't change as the camera turns, and it moves in whole texels, so edges don't crawl. Each is
/// drawn in two parts: what stays put into its own layer, kept and drawn again only when it has to be; and what moves into a layer of
/// its own four on, cleared and drawn each frame, shadows.glsl taking the darker of the two where anything moving's in it (PlanNear,
/// PlanFar).
public sealed unsafe class SunShadows : IDisposable
{
    public const int Cascades = 4;

    /// How far each cascade reaches along the view, in metres. Past the last there are no shadows. The last is the Shadow
    /// distance setting (1500 by default) and the third scales with it; the first two stay put, so shadows close by stay as sharp.
    private static readonly float[] Reach = [90f, 180f, 300f, 1500f];

    public const float MinDistance = 400f;
    public const float MaxDistance = 3000f;

    private static void SetReach()
    {
        var far = Math.Clamp(RailWerkz.Core.Settings.Settings.Current.ShadowDistance, MinDistance, MaxDistance);
        (Reach[2], Reach[3]) = (MathF.Max(120f, 250f * far / 1500f), far);
    }

    /// How much of the ambient occlusion the world takes (1 all of it).
    private const float OcclusionStrength = 1f;

    /// How far towards the sun casters are looked for, so a far ridge can still shade the camera's valley.
    private const float TowardsSun = 5000f;

    [StructLayout(LayoutKind.Sequential)]
    private struct Uniforms
    {
        public float4x4 Cascade0;
        public float4x4 Cascade1;
        public float4x4 Cascade2;
        public float4x4 Cascade3;
        public float4 Splits;
        public float4 Forward; // w: 1 when there are shadows to read
        public float4 Texels;  // each cascade's texel, in metres
        public float4 Horizon; // xy: the horizon map's middle relative to the camera; z: 1 / its width; w: 1 when there is one
        public float4 Clouds;      // the clouds' shadow map: xy its middle relative to the camera; z: one over its width; w: 1 when there is one
        public float4x4 OcclusionViewProjection; // the camera as it was when the ambient occlusion was worked out (Gtao)
        public float4 Occlusion;   // x: 1 when there's ambient occlusion to read; y: how much of it's taken
        public float4 OcclusionMoved; // how far the camera's moved since then
        public float4 Moving;      // each cascade's: 1 where anything moving was drawn into its moving layer
        public float4x4 TopDown;   // the map looking straight down on what's round the camera (what's open to the sky)
        public float4 TopDownArea; // x: 1 when there is one; y: its texel (metres)
        public float4 Weather;     // x: snow lying (metres); y: the ground's wetness; z: how hard rain's falling (0 to 1); w: seconds, wrapped
        public float4 Wind;        // x, z: the wind (m/s, east and south); y: the air's temperature (°C); w: how hard snow's falling (0 to 1)
        public float4 Air;         // the light in the air (Atmospherics): x its near, y its far (metres), z its slices; w 1 when there is any
        public float4 Screen;      // the world's picture: its width and height in pixels, and one over each
        public float4 Swept;       // the swept map (Swept): x, z its north-west corner relative to the camera; y: metres a cell; w: cells a side (0: none)
        public float4 Lamps;       // x: how many lamps have shadows (LampShadow)
        public float4x4 Lamp0, Lamp1, Lamp2, Lamp3, Lamp4, Lamp5, Lamp6, Lamp7;
        public float4 SnowArea;    // the snow field (SnowField): x, z its north-west corner relative to the camera; y metres a texel; w texels a side (0: none)
        public float4 SnowLevel;   // x: the height its tops are measured from, relative to the camera; y: how far out its surface is drawn
        public float4x4 CabLight;  // the cab ridden in's own map (RenderCab)
        public float4 CabCentre;   // inside the cab ridden in, widened by CabMargin: its middle relative to the camera; w 1 when there's one
        public float4 CabTurn;     // its turn (x, y, z, w)
        public float4 CabHalf;     // xyz: half its size; w: the cab's map's texel (metres)
        public IndoorRooms Rooms;  // the buildings' rooms round the camera
        public float4x4 TrackLight0, TrackLight1, TrackLight2; // the track's own fine maps, each wider (RenderTrack)
        public float4 TrackCentre0, TrackCentre1, TrackCentre2; // each's middle relative to the camera; w: its texel (metres), 0 when there's none
    }

    /// The light in the buildings' rooms, worked out ahead (indoor.glsl).
    public IndoorLight Indoors { get; } = new();

    /// The buildings' rooms nearest the camera, which the sun's only let into by their ways (BuildingMeshes.Rooms): set before Render.
    public IndoorRooms Rooms;

    /// What the weather looks like this frame, for every surface (weather.glsl): set before Render.
    public float4 Weather, Wind;

    /// Where the snow field lies this frame (SnowField: Uniforms.SnowArea and SnowLevel's form; none: no field): set before Render.
    public float4 SnowArea, SnowLevel;

    /// Deep snow's surface (SnowField.Field), read by everything through binding 12; empty till there's a field.
    private StorageImage? _snowField;
    private readonly StorageImage _noSnowField = new(1, 1, 1, VkFormat.R32G32B32A32SFloat, false, false, "shadows.nosnow");

    /// The snow field to read from now on.
    public void UseSnowField(StorageImage field)
    {
        if (ReferenceEquals(field, _snowField))
            return;
        _snowField = field;
        MakeSet(_horizon0!, _horizon1!);
    }

    /// Deep snow's surface into the near cascades' moving layers (SnowField.DrawCasters: with the cascade's matrix; its own pipeline):
    /// drawn every frame, as it changes when trains plow.
    public Action<CommandBuffer, float4x4>? Snow;

    /// The light in the air to read (Atmospherics: none, there's none), and its depths; set before Render.
    private StorageImage? _air;
    private float4 _airArea;
    private readonly StorageImage _noAir = new(2, 2, 2, VkFormat.R16G16B16A16SFloat, false, false, "shadows.noair");

    /// The world's picture's size (pixels), for the light in the air's place on it.
    public int2 Screen;

    /// The light in the air to read from now on (none: there's none), and its near, far and slices.
    public void UseAir(StorageImage? volume, float4 area)
    {
        _airArea = volume is null ? default : area;
        if (ReferenceEquals(volume, _air))
            return;
        _air = volume;
        MakeSet(_horizon0!, _horizon1!);
    }

    /// The swept map: for each cell of a square round the camera, how cleared of snow the track there is (0 to 255), copied up when it
    /// changes (Swept).
    public const int SweptCells = 512;
    private readonly BufferEx _swept = Buffers.Create(SweptCells * SweptCells, VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.TransferDstBit,
        MemoryPreference.PreferGpu, "shadows.swept");
    private float4 _sweptArea;

    /// The swept map's cells copied up (outside any render pass, before Render), and where they lie (Uniforms.Swept); null: unchanged,
    /// only where it lies.
    public void UseSwept(CommandBuffer cmd, byte[]? cells, float4 area)
    {
        _sweptArea = area;
        if (cells is null)
            return;
        var reading = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderReadBit, DstAccessMask = VkAccessFlags.TransferWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.VertexShaderBit,
            VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [reading], [], []);
        for (var offset = 0; offset < cells.Length; offset += 65536)
            cmd.UpdateBuffer(_swept.VkBuffer, ByteSize.Of(offset), cells.AsSpan(offset, Math.Min(65536, cells.Length - offset)));
        var written = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.VertexShaderBit,
            VkDependencyFlags.None, [written], [], []);
    }

    /// The map looking straight down on the casters round the camera (TopDownRadius each way), drawn again every TopDownEvery frames or
    /// once the camera's strayed a tenth of it from where it was drawn: what's under a bridge, a tree, a platform's canopy or a train
    /// keeps dry and clear of snow.
    private readonly ShadowMap _topDown = new(1024, 1);
    private const float TopDownRadius = 160f;
    private const int TopDownEvery = 6;
    private (double X, double Y, double Z)? _topDownCentre;
    private long _topDownFrame;

    /// The lamps whose beams are cut by what's in them (LampShadow), one layer each: those LocalLights picks (Shadowed), their matrices.
    public const int MostLampShadows = 8;
    private readonly ShadowMap _lampMap = new(1024, MostLampShadows);
    private readonly float4x4[] _lampMatrices = new float4x4[MostLampShadows];
    private bool _lampsReady;

    /// What each lamp's layer was last drawn with: the lamp's place in the world, the way it points, its beam's edge and reach, the
    /// models' version, and whether anything that moves (crossing arms, trains) was in its beam. It's kept, and not drawn again, while
    /// the same lamp's in it, the models are the same and nothing that moves is in its beam or was.
    private struct LampLayer
    {
        public bool Held;
        public (double X, double Y, double Z) Place;
        public float3 Facing;
        public float Edge, Range;
        public int Models;
        public bool Moving;
    }

    private readonly LampLayer[] _lampLayers = new LampLayer[MostLampShadows];

    /// Inside the cab ridden in (VehicleMeshes.Inside: none outside the cab view): set before Render. It has a map of its own, drawn
    /// each frame with only that cab in it (CabCasters), fitted round its box: the cascades' texels are a hand wide there, and lifted off
    /// a surface by one or more, a lookup under the cab's thin roof landed in the open cab, and the sun lit what it can't reach.
    public CabInside? Cab;

    /// The cab ridden in's casters, its glass left out (the sun comes in through its windows, their frames shading): drawn with the
    /// vehicles' casters' pipeline bound, each part pushing its offset (and how far it's squashed upright, its w) and its turn.
    public Action<CommandBuffer, Action<float4, System.Numerics.Quaternion>>? CabCasters;

    private ShadowMap _cabMap = new(Quality.ShadowSize, 1);

    /// How far round the cab's box (metres) its map's read (its walls, roof and floor lie about its edges), and how far towards the sun
    /// past its box what's drawn into it reaches (the rest of its engine, up-sun of it).
    private const float CabMargin = 0.5f, CabTowards = 30f;

    /// How far (metres, each way) a lamp may be from where its layer was drawn and the layer still be kept.
    private const double LampStill = 1e-3;

    /// Whether something this size at this place (relative to the camera) could stand in a lamp's beam: within its reach and its cone
    /// (as wide as the thing is). One, pointed at each lamp in turn, its tests made once. Probe passes nothing, noting in Seen whether Test
    /// would have.
    private sealed class Beam
    {
        public float3 Place, Facing;
        public float Reach, Cone;
        public bool Seen;
        public readonly Func<float3, float, bool> Test, Probe;

        public Beam()
        {
            Test = Holds;
            Probe = (relative, size) =>
            {
                Seen |= Holds(relative, size);
                return false;
            };
        }

        private bool Holds(float3 relative, float size)
        {
            var d = relative - Place;
            var length = MathEx.Length(d);
            if (length - size > Reach)
                return false;
            if (length <= size)
                return true;
            var angle = MathF.Acos(Math.Clamp(MathEx.Dot(d, Facing) / length, -1f, 1f));
            return angle - MathF.Asin(Math.Min(size / length, 1f)) <= Cone;
        }
    }

    private readonly Beam _beam = new();

    /// The ambient occlusion to read (Gtao.Image, worked out last frame), the camera it was worked out with, how far the camera's moved
    /// since, and whether it's to be read: set each frame before Render (UseOcclusion).
    private StorageImage? _occlusion;
    private float4x4 _occlusionViewProjection;
    private float3 _occlusionMoved;
    private bool _occlusionOn;
    private readonly Texture2D _noOcclusion = Texture2D.Solid(new byte4(255, 255, 255, 255));

    /// The snow's own normal and height maps (Content/Materials/Library/Special/Snow: KSA's snow), compressed (and cached) in the background when
    /// the game starts, read by every surface snow lies on (snow.glsl); flat until they're ready, bound the frame after they're made (their
    /// upload's at the top of the next frame).
    private (Texture2D Normal, Texture2D Height)? _snowMaps;
    private readonly Texture2D _flatNormal = Texture2D.Solid(new byte4(128, 128, 255, 255));
    private readonly Texture2D _flatHeight = Texture2D.Solid(new byte4(128, 128, 128, 255));
    private readonly Task<((byte[] Data, (int Offset, int Width, int Height)[] Levels) Normal, (byte[] Data, (int Offset, int Width, int Height)[] Levels) Height)>
        _snowLoading = Task.Run(LoadSnowMaps);
    private long _snowBindFrame = -1;

    private static string SnowCache(string map) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Highball", "TextureCache", "Weather", $"Snow_{map}.bc");

    private static ((byte[], (int, int, int)[]) Normal, (byte[], (int, int, int)[]) Height) LoadSnowMaps()
    {
        using var working = Workers.Pool("Snow textures").Begin();
        string Source(string map) => ContentPath.Get(Path.Combine("Materials", "Library", "Special", "Snow", $"Snow_{map}.png"));
        return (GroundTextures.Cached(Source("Normal"), SnowCache("Normal"), 0, BlockCompress.Kind.Normal),
            GroundTextures.Cached(Source("Displacement"), SnowCache("Displacement"), 0, BlockCompress.Kind.OneChannel));
    }

    /// Once a frame: the snow's maps made once they're loaded, and bound the frame after.
    private void TakeSnowMaps()
    {
        if (_snowMaps is not null)
        {
            if (_snowBindFrame >= 0 && _frame >= _snowBindFrame)
            {
                _snowBindFrame = -1;
                MakeSet(_horizon0!, _horizon1!);
            }

            return;
        }

        if (!_snowLoading.IsCompleted)
            return;
        if (!_snowLoading.IsCompletedSuccessfully)
        {
            Log.Warn($"Snow textures: {_snowLoading.Exception?.GetBaseException().Message}");
            _snowMaps = (_flatNormal, _flatHeight);
            return;
        }

        var ((normal, normalLevels), (height, heightLevels)) = _snowLoading.Result;
        _snowMaps = (Texture2D.FromBlockLevels("snow.normal", VkFormat.Bc5UNormBlock, normalLevels[0].Width, normalLevels[0].Height, normal, normalLevels),
            Texture2D.FromBlockLevels("snow.height", VkFormat.Bc4UNormBlock, heightLevels[0].Width, heightLevels[0].Height, height, heightLevels));
        _snowBindFrame = _frame + 1;
    }

    /// The ambient occlusion for this frame's world to read (none: nothing to read), the camera it was worked out with, how far the
    /// camera's moved since, and whether to read it. Before Render.
    public void UseOcclusion(StorageImage? map, float4x4 viewProjection, float3 moved, bool on)
    {
        (_occlusionViewProjection, _occlusionMoved, _occlusionOn) = (viewProjection, moved, on && map is not null);
        if (map is null || ReferenceEquals(map, _occlusion))
            return;
        _occlusion = map;
        MakeSet(_horizon0!, _horizon1!);
    }

    /// The clouds' shadow on the ground (Clouds), and where it lies (shadows.glsl's clouds): set once there are clouds.
    private StorageImage? _cloudShadow;
    private float4 _cloudArea;

    /// The clouds' shadow map to read from now on, and where it lies this frame.
    public void UseCloudShadow(StorageImage map, float4 area)
    {
        _cloudArea = area;
        if (map == _cloudShadow)
            return;
        _cloudShadow = map;
        MakeSet(_horizon0!, _horizon1!);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TerrainPush
    {
        public float4x4 Light;
        public float4 Offset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VehiclePush
    {
        public float4x4 Light;
        public float4 Offset;
        public float4 Turn;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ModelPush
    {
        public float4x4 Light;
    }

    private const VkShaderStageFlags Stages = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit;

    /// What else casts shadows (the signals and their bridges): draws its casters that could shade a cascade (whether one could, by its
    /// place relative to the camera and its size), with the models' casters' pipeline bound, pushing each tile's offset; and a number
    /// that changes when they do (for the kept layers of what stands still).
    public Action<CommandBuffer, Func<float3, float, bool>, Action<float3>>? Models;
    public Func<int>? ModelsVersion;

    /// Those of them drawn as copies (the vehicles placed and the props with options: PlacedParts), with the copies' casters' pipeline bound,
    /// pushing each tile's offset; changed as Models is.
    public Action<CommandBuffer, Func<float3, float, bool>, Action<float3>>? ModelCopies;

    /// The track's ballast drawn into the snow field's ground (RenderSnowMaps), so the snow lies on the beds rather than rising up through
    /// them (push each tile's corner); and how often the track's changed.
    public Action<CommandBuffer, Func<float3, float, bool>, Action<float3>>? TrackBeds;
    public Func<int>? TrackVersion;

    /// The track's rails into the near cascades' kept layers and the fine map, a tile's mesh at a time (its ballast left out: shadow_rails.vert).
    public Action<CommandBuffer, Func<float3, float, bool>, Action<float3>>? Rails;

    /// The ties, timbers and plates near the camera into the track's fine map: gathered and copied up first (outside any render pass; how
    /// near what they are of), then drawn, pushing each tile's offset.
    public Action<CommandBuffer, float3, float>? GatherTies;
    public Action<CommandBuffer, Action<float3>>? Ties;

    /// The moving bridges' track into the fine maps, that of those not moving: their rails, or their ties and plates (each its own pipeline;
    /// pushing each part's place and turn).
    public Action<CommandBuffer, bool, Func<float3, float, bool>, Action<float4, System.Numerics.Quaternion>>? BridgeTrack;

    /// The loose track parts lying about (LooseParts), as low as the track is, into the fine maps too: pushing each one's tile's offset.
    public Action<CommandBuffer, Func<float3, float, bool>, Action<float3>>? LooseParts;

    /// The loose stones on the ballast into it too (shadow_stone.vert), gathered already (TrackMeshes.GatherStones).
    public Action<CommandBuffer, Action<float3>>? Stones;

    /// The track's own fine maps, three rings of them, each wider and coarser than the last: how far round its middle the first reaches,
    /// how far ahead of the camera that is, and the steps it moves in (metres: between them it's kept as it was drawn). Ties and plates
    /// stand 2 to 4 cm tall, as small as a cascade's texel; the first ring's is under a centimetre. The others have the rails only, which
    /// stand tall enough to show further off: the last as wide as leaves a rail about two of its texels (TrackWidest at most), the middle
    /// one between; how far ahead they are and their steps wider as they are, so they're seldom drawn.
    private const float TrackRadius = 10f, TrackAhead = 6f, TrackStep = 1f, TrackWidest = 150f, TrackTexel = 0.1f;
    private const int TrackRings = 3;
    private static int TrackMapSize => Quality.ShadowSize * 3 / 4;
    private ShadowMap _trackMap = new(TrackMapSize, TrackRings);
    private bool _trackReady;
    private readonly ((double X, double Y, double Z) Step, float3 Sun, int Version, (double X, double Y, double Z) Centre)?[] _trackDrawn =
        new ((double X, double Y, double Z) Step, float3 Sun, int Version, (double X, double Y, double Z) Centre)?[TrackRings];
    private readonly VkPipeline _rails, _ties, _turnedTies, _stones;

    /// The track near the camera drawn into its fine maps, each if it's moved a step, the sun's moved or the track's changed (one of the
    /// wide ones a frame, but for one not drawn yet: the other read as it was till then); the matrix each is read with from where the
    /// camera is now, and its middle and texel.
    private void RenderTrack(CommandBuffer cmd, Camera camera, float3 right, float3 up, float3 sun, bool active, Terrain? terrain, ref Uniforms uniforms)
    {
        if (!active || terrain is null || Rails is null || GatherTies is null || Ties is null)
        {
            // (Cleared once, so they can be read.)
            if (!_trackReady)
            {
                _trackMap.BeginFrame(cmd);
                for (var ring = 0; ring < TrackRings; ring++)
                {
                    _trackMap.BeginLayer(cmd, ring);
                    _trackMap.EndLayer(cmd);
                }

                _trackMap.EndFrame(cmd);
                _trackReady = true;
            }

            Array.Clear(_trackDrawn);
            (uniforms.TrackCentre0, uniforms.TrackCentre1, uniforms.TrackCentre2) = (default, default, default);
            return;
        }

        // (On the ground ahead of the camera; high over it, on a bridge or flying, a little under the camera.)
        var over = camera.Y - terrain.Source.HeightAt(camera.X, camera.Z);
        var level = camera.Y - (over is >= 0.0 and <= 12.0 ? over : 3.0);
        var flat = MathF.Max(MathF.Sqrt(camera.Forward.X * camera.Forward.X + camera.Forward.Z * camera.Forward.Z), 1e-3f);
        var version = TrackVersion?.Invoke() ?? 0;
        var widest = Math.Clamp(TrackTexel * 0.5f * _trackMap.Size, TrackRadius * 2f, TrackWidest);
        var (begun, wide) = (false, false);
        (float4x4 Light, float4 Centre) Ring(int ring, ref bool wide)
        {
            var radius = ring == 0 ? TrackRadius : ring == 1 ? MathF.Sqrt(TrackRadius * widest) : widest;
            var (ahead, stride) = (TrackAhead * radius / TrackRadius, TrackStep * radius / TrackRadius);
            double Stepped(double v) => Math.Round(v / stride) * stride;
            var step = (Stepped(camera.X + camera.Forward.X / flat * ahead), Stepped(level), Stepped(camera.Z + camera.Forward.Z / flat * ahead));
            var texel = radius * 2f / _trackMap.Size;
            if (_trackDrawn[ring] is not { } had || (had.Step != step || had.Version != version || !Same(had.Sun, sun)) && (ring == 0 || !wide))
            {
                wide |= ring > 0;
                var centre = new float3((float)(step.Item1 - camera.X), (float)(step.Item2 - camera.Y), (float)(step.Item3 - camera.Z));
                centre += right * Snap(centre, right, camera, texel) + up * Snap(centre, up, camera, texel);
                var light = Matrix(centre, right, up, sun, radius, radius);
                if (ring == 0)
                    GatherTies(cmd, centre, radius + 2f);
                if (!begun)
                    _trackMap.BeginFrame(cmd);
                begun = true;
                _trackMap.BeginLayer(cmd, ring);
                void Push(float3 offset) => cmd.PushConstants(_layout, Stages, ByteSize.Zero, new TerrainPush { Light = light, Offset = new float4(offset, 0f) });
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _rails);
                var within = Within(centre, radius, right, up, sun);
                Rails(cmd, within, Push);
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _models);
                LooseParts?.Invoke(cmd, within, Push);
                void PushTurned(float4 offset, System.Numerics.Quaternion turn) =>
                    cmd.PushConstants(_layout, Stages, ByteSize.Zero, new VehiclePush { Light = light, Offset = offset, Turn = new float4(turn.X, turn.Y, turn.Z, turn.W) });
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _vehicles);
                BridgeTrack?.Invoke(cmd, false, within, PushTurned);
                if (ring == 0)
                {
                    cmd.BindPipeline(VkPipelineBindPoint.Graphics, _ties);
                    Ties(cmd, Push);
                    cmd.BindPipeline(VkPipelineBindPoint.Graphics, _turnedTies);
                    BridgeTrack?.Invoke(cmd, true, within, PushTurned);
                    cmd.BindPipeline(VkPipelineBindPoint.Graphics, _stones);
                    Stones?.Invoke(cmd, Push);
                }

                _trackMap.EndLayer(cmd);
                _trackDrawn[ring] = (step, sun, version, (camera.X + centre.X, camera.Y + centre.Y, camera.Z + centre.Z));
            }

            // (As it was drawn: by the sun it was drawn by.)
            var ((_, _, _), by, _, (x, y, z)) = _trackDrawn[ring]!.Value;
            var at = new float3((float)(x - camera.X), (float)(y - camera.Y), (float)(z - camera.Z));
            var (r, u) = Same(by, sun) ? (right, up) : Across(by);
            return (Matrix(at, r, u, by, radius, radius), new float4(at, texel));
        }

        // (The widest first when it's further behind its turn: they take turns when both are due, as the sun moves.)
        var first = _trackTurn ? 2 : 1;
        var a = Ring(first, ref wide);
        var b = Ring(3 - first, ref wide);
        if (wide)
            _trackTurn = !_trackTurn;
        var ((light1, centre1), (light2, centre2)) = first == 1 ? (a, b) : (b, a);
        (uniforms.TrackLight1, uniforms.TrackCentre1, uniforms.TrackLight2, uniforms.TrackCentre2) = (light1, centre1, light2, centre2);
        (uniforms.TrackLight0, uniforms.TrackCentre0) = Ring(0, ref wide);
        if (begun)
            _trackMap.EndFrame(cmd);
        _trackReady = true;
    }

    /// The two ways across a map drawn from the sun.
    private static (float3 Right, float3 Up) Across(float3 sun)
    {
        var right = MathEx.Normalize(MathEx.Cross(MathF.Abs(sun.Y) > 0.99f ? new float3(1f, 0f, 0f) : new float3(0f, 1f, 0f), sun));
        return (right, MathEx.Cross(sun, right));
    }

    /// Whether it's the widest ring's turn to be drawn first.
    private bool _trackTurn;

    /// What of those moves (grade crossings' gates' arms): drawn with what moves, every frame, with the models' casters' pipeline bound,
    /// pushing each tile's offset.
    public Action<CommandBuffer, Func<float3, float, bool>, Action<float3>>? MovingModels;

    /// The rail vehicles' casters: drawn with what moves, every frame, each part pushing its offset (and how far it's squashed
    /// upright, its w) and its turn (VehicleMeshes).
    public Action<CommandBuffer, Func<float3, float, bool>, Action<float4, System.Numerics.Quaternion>>? Vehicles;

    /// The plants' casters: draws them into a cascade (its matrix, how far along the view it reaches, and which it is: what casts into
    /// each is theirs to say), with their own pipeline. Into the near cascades with what moves, every frame (they sway, and come and go
    /// as their cells grow); into the far ones' kept layers, with what stays put (drawn again every other frame).
    public Action<CommandBuffer, float4x4, float, int>? Plants;
    private readonly VkPipeline _models, _copies, _vehicles;

    private static VkDescriptorSetLayout _setLayout;

    private ShadowMap _map = new(Quality.ShadowSize, Cascades * 2);
    private Texture2D? _horizon0;
    private Texture2D? _horizon1;
    private readonly BufferEx _uniforms;
    private VkDescriptorPool _pool;
    private VkDescriptorSet _set;
    private readonly Texture2D _noHorizon = Texture2D.Solid(new byte4(0, 0, 0, 0));
    private TerrainHorizon? _horizon;
    private int _horizonVersion;
    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _terrain;
    /// The ground drawn into the snow field's maps (RenderSnowMaps): with no bias, as its depth is read back as the ground's height.
    private readonly VkPipeline _ground, _groundBeds;
    private readonly float4x4[] _matrices = new float4x4[Cascades];

    /// The sun the shadows are drawn with, moved on only once the real one's gone ShadowSunStep (its cosine: a tenth of a degree) from
    /// it. Drawn with a sun that turned every frame, the map's grid turned with it and leaves, finer than its texels, fell in different
    /// texels each frame, so their own shadows on them shimmered; and a kept layer drawn with one sun and read with the next slid, then
    /// snapped back when it was drawn again. A tenth of a degree moves a 20 m tree's shadow under 4 cm.
    private float3 _shadowSun;
    private const float ShadowSunStep = 0.9999985f;

    private static bool Same(float3 a, float3 b) => a.X == b.X && a.Y == b.Y && a.Z == b.Z;

    /// The cascades from this one on are far: their kept layers (their plants in them) drawn again every other frame (taking turns),
    /// and in between read as they were drawn, through their matrix moved to where the camera's gone. Far off, nothing moves enough in
    /// a frame to show it, and they're half the casters. What moves (trains, crossing arms) is drawn into their moving layers every frame.
    public const int CachedFrom = 2;

    /// How far a cached cascade's centre may lag where it would be drawn now, as a share of its radius, before it's drawn
    /// again whatever the turn. Cached cascades are drawn this much wider, so the view they're read for stays inside them.
    private const float CacheDrift = 0.05f;

    /// How many frames a far cascade's kept layer is read for between its turns to be drawn again (the plants streaming in and out,
    /// their sway), the far cascades' turns spread apart so no frame draws both.
    private const int KeptTurn = 8;

    /// What each far cascade's kept layer was last drawn with: its centre in the world, its radius, the sun, the shadow map it went
    /// into (none: drawn again next), its texel: it's drawn again when any of these no longer holds.
    private readonly (double X, double Y, double Z)[] _drawnCentre = new (double, double, double)[Cascades];
    private readonly float[] _drawnRadius = new float[Cascades];
    private readonly float3[] _drawnSun = new float3[Cascades];
    private readonly ShadowMap?[] _drawnInto = new ShadowMap?[Cascades];
    private readonly float[] _drawnTexel = new float[Cascades];
    private long _frame;

    public bool Enabled { get; set; } = true;

    /// The layout of the shadows' set: their uniforms, the depth array, the horizon map's two images, the clouds' shadow, the ambient
    /// occlusion, the map looking down, the lamps' shadows, the light in the air, the swept map, the snow's normal and height maps, the
    /// snow field, the depth array's depths themselves, the cab ridden in's map, the light in the buildings' rooms, and the track's own fine maps.
    public static VkDescriptorSetLayout SetLayout
    {
        get
        {
            if (!_setLayout.IsNull())
                return _setLayout;

            // (Read by what's drawn, the particles' vertices, and the light in the air's compute passes.)
            const VkShaderStageFlags stages = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit | VkShaderStageFlags.ComputeBit;
            var bindings = stackalloc VkDescriptorSetLayoutBinding[17];
            bindings[0] = new VkDescriptorSetLayoutBinding { Binding = 0, DescriptorType = VkDescriptorType.UniformBuffer, DescriptorCount = 1, StageFlags = stages };
            for (var i = 1; i < 9; i++)
                bindings[i] = new VkDescriptorSetLayoutBinding { Binding = i, DescriptorType = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = stages };
            bindings[9] = new VkDescriptorSetLayoutBinding { Binding = 9, DescriptorType = VkDescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = stages };
            for (var i = 10; i < 15; i++)
                bindings[i] = new VkDescriptorSetLayoutBinding { Binding = i, DescriptorType = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = stages };
            bindings[15] = bindings[9] with { Binding = 15 };
            bindings[16] = bindings[14] with { Binding = 16 };
            var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 17, Bindings = bindings };
            _setLayout = Gpu.Device.CreateDescriptorSetLayout(in info, Gpu.Device.VkAllocator);
            return _setLayout;
        }
    }

    public static void Shutdown()
    {
        if (_setLayout.IsNull())
            return;
        Gpu.Device.DestroyDescriptorSetLayout(_setLayout, Gpu.Device.VkAllocator);
        _setLayout = default;
    }

    public SunShadows()
    {
        _uniforms = Buffers.Create(sizeof(Uniforms), VkBufferUsageFlags.UniformBufferBit | VkBufferUsageFlags.TransferDstBit, MemoryPreference.PreferGpu, "shadows.uniforms");

        // (No light in the air: nothing scattered in, everything seen through.)
        var (noAir, noSnow) = (_noAir.VkImage, _noSnowField.VkImage);
        Gpu.Submit(cmd =>
        {
            var clear = new VkClearColorValue();
            clear.Float32 = new float4(0f, 0f, 0f, 1f);
            var range = Subresources.Full(VkImageAspectFlags.ColorBit);
            cmd.ClearColorImage(noAir, VkImageLayout.General, &clear, [range]);
            clear.Float32 = new float4(0f, 0f, 0f, 0f);
            cmd.ClearColorImage(noSnow, VkImageLayout.General, &clear, [range]);
        });
        MakeSet(_noHorizon, _noHorizon);

        _layout = Pipelines.Layout(128);
        using var terrainVert = Shader.Load("shadow_terrain.vert");
        VertexAttribute[] position = [new(0, 3, 0)];
        _terrain = Pipelines.Create(new PipelineDesc
        {
            Vertex = terrainVert, Layout = _layout, Attributes = position, Stride = Marshal.SizeOf<TerrainVertex>(), Cull = VkCullModeFlags.None, DepthOnly = true,
            DepthBiasConstant = -60f, DepthBiasSlope = -1.75f,
        });
        _ground = Pipelines.Create(new PipelineDesc
        {
            Vertex = terrainVert, Layout = _layout, Attributes = position, Stride = Marshal.SizeOf<TerrainVertex>(), Cull = VkCullModeFlags.None, DepthOnly = true,
        });
        using (var bedsVert = Shader.Load("snow_beds.vert"))
            _groundBeds = Pipelines.Create(new PipelineDesc
            {
                Vertex = bedsVert, Layout = _layout, Attributes = [new(0, 3, 0), new(3, 2, 32)], Stride = Marshal.SizeOf<TrackVertex>(),
                Cull = VkCullModeFlags.None, DepthOnly = true,
            });
        _models = Pipelines.Create(new PipelineDesc
        {
            Vertex = terrainVert, Layout = _layout, Attributes = position, Stride = Marshal.SizeOf<TrackVertex>(), Cull = VkCullModeFlags.None, DepthOnly = true,
            DepthBiasConstant = -60f, DepthBiasSlope = -1.75f,
        });
        using (var copiesVert = Shader.Load("shadow_copies.vert"))
            _copies = Pipelines.Create(new PipelineDesc
            {
                Vertex = copiesVert, Layout = _layout, Attributes = position, Stride = Marshal.SizeOf<TrackVertex>(),
                InstanceAttributes = [new(4, 4, 0), new(5, 2, 16)], InstanceStride = Marshal.SizeOf<TieInstance>(), Cull = VkCullModeFlags.None, DepthOnly = true,
                DepthBiasConstant = -60f, DepthBiasSlope = -1.75f,
            });
        using (var railsVert = Shader.Load("shadow_rails.vert"))
            _rails = Pipelines.Create(new PipelineDesc
            {
                Vertex = railsVert, Layout = _layout, Attributes = [new(0, 3, 0), new(3, 2, 32)], Stride = Marshal.SizeOf<TrackVertex>(),
                Cull = VkCullModeFlags.None, DepthOnly = true, DepthBiasConstant = -60f, DepthBiasSlope = -1.75f,
            });
        using (var tieVert = Shader.Load("shadow_tie.vert"))
            _ties = Pipelines.Create(new PipelineDesc
            {
                Vertex = tieVert, Layout = _layout, Attributes = [new(0, 3, 0), new(3, 2, 32)], Stride = Marshal.SizeOf<TrackVertex>(),
                InstanceAttributes = [new(4, 4, 0), new(5, 2, 16), new(6, 2, 24), new(9, 1, 44), new(10, 1, 48)], InstanceStride = Marshal.SizeOf<TieInstance>(), Cull = VkCullModeFlags.None,
                DepthOnly = true, DepthBiasConstant = -60f, DepthBiasSlope = -1.75f,
            });
        using (var turnedVert = Shader.Load("shadow_tie_turned.vert"))
            _turnedTies = Pipelines.Create(new PipelineDesc
            {
                Vertex = turnedVert, Layout = _layout, Attributes = [new(0, 3, 0), new(3, 2, 32)], Stride = Marshal.SizeOf<TrackVertex>(),
                InstanceAttributes = [new(4, 4, 0), new(5, 2, 16), new(6, 2, 24), new(8, 1, 40), new(9, 1, 44)], InstanceStride = Marshal.SizeOf<TieInstance>(), Cull = VkCullModeFlags.None,
                DepthOnly = true, DepthBiasConstant = -60f, DepthBiasSlope = -1.75f,
            });
        using (var stoneVert = Shader.Load("shadow_stone.vert"))
            _stones = Pipelines.Create(new PipelineDesc
            {
                Vertex = stoneVert, Layout = _layout, Attributes = [new(0, 3, 0), new(2, 2, 24)], Stride = Marshal.SizeOf<TrackVertex>(),
                InstanceAttributes = [new(4, 4, 0), new(5, 2, 16), new(6, 2, 24), new(8, 1, 40), new(9, 1, 44), new(10, 1, 48), new(11, 2, 52)], InstanceStride = Marshal.SizeOf<TieInstance>(),
                Cull = VkCullModeFlags.None, DepthOnly = true, DepthBiasConstant = -60f, DepthBiasSlope = -1.75f,
            });
        using var vehicleVert = Shader.Load("shadow_vehicle.vert");
        _vehicles = Pipelines.Create(new PipelineDesc
        {
            Vertex = vehicleVert, Layout = _layout, Attributes = position, Stride = Marshal.SizeOf<TrackVertex>(), Cull = VkCullModeFlags.None, DepthOnly = true,
            DepthBiasConstant = -60f, DepthBiasSlope = -1.75f,
        });
    }

    /// A set of its own for each horizon map, since the last may still be in use by a frame in flight.
    private void MakeSet(Texture2D horizon0, Texture2D horizon1)
    {
        (_horizon0, _horizon1) = (horizon0, horizon1);
        var old = _pool;
        if (!old.IsNull())
            Gpu.Defer(() => Gpu.Device.DestroyDescriptorPool(old, Gpu.Device.VkAllocator));

        var sizes = stackalloc VkDescriptorPoolSize[3];
        sizes[0] = new VkDescriptorPoolSize { Type = VkDescriptorType.UniformBuffer, DescriptorCount = 1 };
        sizes[1] = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 14 };
        sizes[2] = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 2 };
        var pool = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 3, PoolSizes = sizes };
        _pool = Gpu.Device.CreateDescriptorPool(in pool, Gpu.Device.VkAllocator);

        var layout = SetLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        _set = sets[0];

        var buffer = new VkDescriptorBufferInfo { Buffer = _uniforms.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(sizeof(Uniforms)) };
        var image = new VkDescriptorImageInfo { Sampler = _map.Sampler, ImageView = _map.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var depths = image with { Sampler = _map.DepthSampler };
        var image0 = new VkDescriptorImageInfo { Sampler = horizon0.Sampler, ImageView = horizon0.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var image1 = new VkDescriptorImageInfo { Sampler = horizon1.Sampler, ImageView = horizon1.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var clouds = _cloudShadow is { } cloudShadow
            ? new VkDescriptorImageInfo { Sampler = cloudShadow.Sampler, ImageView = cloudShadow.View, ImageLayout = VkImageLayout.General }
            : new VkDescriptorImageInfo { Sampler = _noHorizon.Sampler, ImageView = _noHorizon.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var occlusion = _occlusion is { } ao
            ? new VkDescriptorImageInfo { Sampler = ao.Sampler, ImageView = ao.View, ImageLayout = VkImageLayout.General }
            : new VkDescriptorImageInfo { Sampler = _noOcclusion.Sampler, ImageView = _noOcclusion.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var topDown = new VkDescriptorImageInfo { Sampler = _topDown.Sampler, ImageView = _topDown.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var lamps = new VkDescriptorImageInfo { Sampler = _lampMap.Sampler, ImageView = _lampMap.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var airImage = _air ?? _noAir;
        var air = new VkDescriptorImageInfo { Sampler = airImage.Sampler, ImageView = airImage.View, ImageLayout = VkImageLayout.General };
        var swept = new VkDescriptorBufferInfo { Buffer = _swept.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(SweptCells * SweptCells) };
        var (normalMap, heightMap) = _snowMaps ?? (_flatNormal, _flatHeight);
        var snowNormal = new VkDescriptorImageInfo { Sampler = normalMap.Sampler, ImageView = normalMap.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var snowHeight = new VkDescriptorImageInfo { Sampler = heightMap.Sampler, ImageView = heightMap.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var fieldImage = _snowField ?? _noSnowField;
        var snowField = new VkDescriptorImageInfo { Sampler = fieldImage.Sampler, ImageView = fieldImage.View, ImageLayout = VkImageLayout.General };
        var cab = new VkDescriptorImageInfo { Sampler = _cabMap.Sampler, ImageView = _cabMap.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var track = new VkDescriptorImageInfo { Sampler = _trackMap.Sampler, ImageView = _trackMap.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var indoors = new VkDescriptorBufferInfo { Buffer = Indoors.Buffer.VkBuffer, Offset = ByteSize.Zero, Range = IndoorLight.Bytes };
        VkWriteDescriptorSet[] writes =
        [
            new() { DstSet = _set, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.UniformBuffer, BufferInfo = &buffer },
            new() { DstSet = _set, DstBinding = 1, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &image },
            new() { DstSet = _set, DstBinding = 2, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &image0 },
            new() { DstSet = _set, DstBinding = 3, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &image1 },
            new() { DstSet = _set, DstBinding = 4, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &clouds },
            new() { DstSet = _set, DstBinding = 5, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &occlusion },
            new() { DstSet = _set, DstBinding = 6, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &topDown },
            new() { DstSet = _set, DstBinding = 7, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &lamps },
            new() { DstSet = _set, DstBinding = 8, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &air },
            new() { DstSet = _set, DstBinding = 9, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &swept },
            new() { DstSet = _set, DstBinding = 10, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &snowNormal },
            new() { DstSet = _set, DstBinding = 11, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &snowHeight },
            new() { DstSet = _set, DstBinding = 12, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &snowField },
            new() { DstSet = _set, DstBinding = 13, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &depths },
            new() { DstSet = _set, DstBinding = 14, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &cab },
            new() { DstSet = _set, DstBinding = 15, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &indoors },
            new() { DstSet = _set, DstBinding = 16, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &track },
        ];
        Gpu.Device.UpdateDescriptorSets(writes, []);
    }

    /// The map of the land's rise to read from now on, once it has one.
    public void UseHorizon(TerrainHorizon horizon)
    {
        _horizon = horizon;
        if (horizon.Version == _horizonVersion || horizon.Sectors0 is not { } a || horizon.Sectors1 is not { } b)
            return;

        _horizonVersion = horizon.Version;
        MakeSet(a, b);
    }

    public void Bind(CommandBuffer cmd, VkPipelineLayout layout) =>
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, layout, 2, [_set], []);

    /// Bound for a compute pass with a layout (at set 2, as shadows.glsl has it).
    public void BindCompute(CommandBuffer cmd, VkPipelineLayout layout) =>
        cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, layout, 2, [_set], []);

    /// Draws the cascades and updates what shadows.glsl reads. Outside any render pass, before the world.
    public void Render(CommandBuffer cmd, Camera camera, float aspect, float3 sun, Terrain? terrain)
    {
        SetReach();
        // (Drawn with the sun as it was at its last step: see ShadowSunStep.)
        if (MathEx.Dot(_shadowSun, sun) < ShadowSunStep)
            _shadowSun = sun;
        sun = _shadowSun;
        // The Terrain and shadows setting's changed: the old map's freed once the frames using it are done.
        if (_map.Size != Quality.ShadowSize)
        {
            var old = _map;
            _map = new ShadowMap(Quality.ShadowSize, Cascades * 2);
            Gpu.Defer(old.Dispose);
            var oldCab = _cabMap;
            (_cabMap, _cabReady) = (new ShadowMap(Quality.ShadowSize, 1), false);
            Gpu.Defer(oldCab.Dispose);
            var oldTrack = _trackMap;
            (_trackMap, _trackReady) = (new ShadowMap(TrackMapSize, TrackRings), false);
            Array.Clear(_trackDrawn);
            Gpu.Defer(oldTrack.Dispose);
            MakeSet(_horizon0!, _horizon1!);
        }

        // A sun on the horizon has no sensible shadows, and one under it gives no light to shade.
        var active = Enabled && sun.Y > 0.02f;
        var uniforms = new Uniforms
        {
            Splits = new float4(Reach[0], Reach[1], Reach[2], Reach[3]),
            Forward = new float4(camera.Forward, active ? 1f : 0f),
            Horizon = _horizon is { Sectors0: not null } horizon && Enabled
                ? new float4((float)(horizon.CentreX - camera.X), (float)(horizon.CentreZ - camera.Z), 1f / TerrainHorizon.Width, 1f)
                : default,
        };

        var (right, up) = Across(sun);
        var near = camera.Near;
        var texels = new float[Cascades];

        // Planned first, every layer's place and what it draws; then the layers drawn.
        _frame++;
        TakeSnowMaps();
        _draws.Clear();
        for (var c = 0; c < Cascades; c++)
        {
            var far = Reach[c];
            var (centre, radius) = Slice(camera, aspect, near, far);
            near = far;
            if (active)
            {
                (_matrices[c], texels[c], var draw) = c < CachedFrom
                    ? PlanNear(camera, c, centre, radius, far, right, up, sun, terrain)
                    : PlanFar(camera, c, centre, radius, far, right, up, sun, terrain);
                _draws.Add(draw);
                continue;
            }

            // (No shadows: nothing read, and what stays put drawn again once there are.)
            var texel = radius * 2f / _map.Size;
            centre += right * Snap(centre, right, camera, texel) + up * Snap(centre, up, camera, texel);
            (_matrices[c], texels[c], _moving[c]) = (Matrix(centre, right, up, sun, radius), texel, false);
            if (c < CachedFrom)
                _still[c].Map = null;
            else
                _drawnInto[c] = null;
        }

        _map.BeginFrame(cmd);
        foreach (var draw in _draws)
            draw(cmd);
        _map.EndFrame(cmd);

        (uniforms.CabLight, uniforms.CabCentre, uniforms.CabTurn, uniforms.CabHalf) = RenderCab(cmd, camera, right, up, sun, active);
        RenderTrack(cmd, camera, right, up, sun, active, terrain, ref uniforms);
        (uniforms.TopDown, uniforms.TopDownArea) = RenderTopDown(cmd, camera, terrain);
        (uniforms.Weather, uniforms.Wind, uniforms.Air) = (Weather, Wind, _airArea);
        uniforms.Screen = new float4(Screen.X, Screen.Y, 1f / Math.Max(Screen.X, 1), 1f / Math.Max(Screen.Y, 1));
        uniforms.Swept = _sweptArea;
        (uniforms.SnowArea, uniforms.SnowLevel) = (SnowArea, SnowLevel);
        uniforms.Rooms = Rooms;
        Indoors.Upload(cmd);

        (uniforms.Cascade0, uniforms.Cascade1, uniforms.Cascade2, uniforms.Cascade3) = (_matrices[0], _matrices[1], _matrices[2], _matrices[3]);
        uniforms.Texels = new float4(texels[0], texels[1], texels[2], texels[3]);
        uniforms.Moving = new float4(_moving[0] ? 1f : 0f, _moving[1] ? 1f : 0f, _moving[2] ? 1f : 0f, _moving[3] ? 1f : 0f);

        // Inline in the command stream, so a frame still in flight keeps the values it was recorded with.
        uniforms.Clouds = _cloudShadow is null ? default : _cloudArea;
        (uniforms.OcclusionViewProjection, uniforms.Occlusion, uniforms.OcclusionMoved) =
            (_occlusionViewProjection, new float4(_occlusionOn ? 1f : 0f, OcclusionStrength, 0f, 0f), new float4(_occlusionMoved, 0f));
        cmd.UpdateBuffer(_uniforms.VkBuffer, ByteSize.Zero, MemoryMarshal.AsBytes(new ReadOnlySpan<Uniforms>(in uniforms)));
        var barrier = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.UniformReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.FragmentShaderBit, VkDependencyFlags.None, [barrier], [], []);
    }

    /// Whether the cab's map has been drawn into at all (till it has, it's cleared once, so it can be read).
    private bool _cabReady;

    /// The cab ridden in's map drawn, if there's a cab and shadows: seen from the sun, round the sphere about its box (CabMargin wider),
    /// so its texel stays the same however the cab's turned, and in whole texels of the world, so its edges don't crawl as it moves;
    /// what's in it the cab's parts, its glass left out, as far as CabTowards towards the sun. Its matrix, and the box it's read in
    /// (shadows.glsl's cabCentre, cabTurn and cabHalf): none, read nowhere.
    private (float4x4 Light, float4 Centre, float4 Turn, float4 Half) RenderCab(CommandBuffer cmd, Camera camera, float3 right, float3 up, float3 sun, bool active)
    {
        var draw = active && Cab is not null && CabCasters is not null;
        if (!draw && _cabReady)
            return default;

        _cabMap.BeginFrame(cmd);
        _cabMap.BeginLayer(cmd, 0);
        _cabReady = true;
        if (!draw)
        {
            _cabMap.EndLayer(cmd);
            _cabMap.EndFrame(cmd);
            return default;
        }

        var cab = Cab!.Value;
        var half = cab.Half + new float3(CabMargin, CabMargin, CabMargin);
        var radius = MathEx.Length(half);
        var texel = radius * 2f / _cabMap.Size;
        var centre = cab.Centre;
        centre += right * Snap(centre, right, camera, texel) + up * Snap(centre, up, camera, texel);
        var light = Matrix(centre, right, up, sun, radius, CabTowards);
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _vehicles);
        CabCasters!(cmd, (offset, turn) =>
        {
            var push = new VehiclePush { Light = light, Offset = offset, Turn = new float4(turn.X, turn.Y, turn.Z, turn.W) };
            cmd.PushConstants(_layout, Stages, ByteSize.Zero, push);
        });
        _cabMap.EndLayer(cmd);
        _cabMap.EndFrame(cmd);
        return (light, new float4(cab.Centre, 1f), new float4(cab.Turn.X, cab.Turn.Y, cab.Turn.Z, cab.Turn.W), new float4(half, texel));
    }

    /// The map looking down drawn again if it's due (TopDownEvery frames on, or the camera's strayed from it, across or up and down), and
    /// the matrix it's read with from where the camera is now, and its area (on, texel).
    private (float4x4 Matrix, float4 Area) RenderTopDown(CommandBuffer cmd, Camera camera, Terrain? terrain)
    {
        var (right, up, down) = (new float3(1f, 0f, 0f), new float3(0f, 0f, -1f), new float3(0f, 1f, 0f));
        var texel = TopDownRadius * 2f / _topDown.Size;
        _topDownFrame++;
        // (Its floor reaches TopDownRadius under its level, so its level's kept a little over the ground under the camera, not at the
        // camera: flown high, the ground would be under its floor and all of it read as covered.)
        var level = terrain is null ? camera.Y : Math.Min(camera.Y, terrain.Source.HeightAt(camera.X, camera.Z) + TopDownRadius * 0.4);
        var stray = _topDownCentre is var (x0, y0, z0)
            ? Math.Max(Math.Max(Math.Abs(camera.X - x0), Math.Abs(camera.Z - z0)), Math.Abs(level - y0)) : double.MaxValue;
        if (stray > TopDownRadius * 0.1 || _topDownFrame % TopDownEvery == 0)
        {
            // (In whole texels of the world, so its grid stays put as the camera moves.)
            var centre = new float3(0f, (float)(level - camera.Y), 0f);
            centre += right * Snap(centre, right, camera, texel) + up * Snap(centre, up, camera, texel);
            var light = TopDownMatrix(centre, TopDownRadius);
            _topDownCentre = (camera.X + centre.X, level, camera.Z + centre.Z);
            _topDown.BeginFrame(cmd);
            _topDown.BeginLayer(cmd, 0);
            DrawCasters(cmd, camera, 1, centre, right, up, down, TopDownRadius, TopDownRadius, null, light,
                Casters.Models | Casters.MovingModels | Casters.Plants | Casters.Trains);
            _topDown.EndLayer(cmd);
            _topDown.EndFrame(cmd);
        }

        var (x, y, z) = _topDownCentre!.Value;
        var at = new float3((float)(x - camera.X), (float)(y - camera.Y), (float)(z - camera.Z));
        return (TopDownMatrix(at, TopDownRadius), new float4(1f, texel, 0f, 0f));
    }

    /// The lamps LocalLights picked to cut their beams (Shadowed: where each is relative to the camera, the way it points, its beam's
    /// edge (cosine) and its reach) drawn into their layers, what's round each that could stand in its beam (models, crossing arms,
    /// trains) seen from it; their matrices put in the uniforms. Outside any render pass, after Render.
    public void RenderLamps(CommandBuffer cmd, Camera camera, IReadOnlyList<(float3 Place, float3 Facing, float Edge, float Range)> lamps)
    {
        var count = Math.Min(lamps.Count, MostLampShadows);
        var begun = !_lampsReady;
        if (begun)
        {
            _lampsReady = true;
            _lampMap.BeginFrame(cmd);
        }

        var models = count > 0 ? ModelsVersion?.Invoke() ?? 0 : 0;
        for (var k = 0; k < count; k++)
        {
            var (place, facing, edge, range) = lamps[k];
            (_beam.Place, _beam.Facing, _beam.Reach, _beam.Cone) = (place, facing, range, MathF.Acos(Math.Clamp(edge, -1f, 1f)));
            var world = (camera.X + place.X, camera.Y + place.Y, camera.Z + place.Z);
            var moving = MovingIn(cmd, _beam);
            ref var held = ref _lampLayers[k];
            if (held.Held && !moving && !held.Moving && held.Models == models && held.Edge == edge && held.Range == range
                && held.Facing.X == facing.X && held.Facing.Y == facing.Y && held.Facing.Z == facing.Z
                && Math.Max(Math.Max(Math.Abs(held.Place.X - world.Item1), Math.Abs(held.Place.Y - world.Item2)), Math.Abs(held.Place.Z - world.Item3)) <= LampStill)
            {
                // (As it was drawn: the same place in the world, relative to where the camera is now.)
                var at = new float3((float)(held.Place.X - camera.X), (float)(held.Place.Y - camera.Y), (float)(held.Place.Z - camera.Z));
                _lampMatrices[k] = LampMatrix(at, held.Facing, held.Edge);
                continue;
            }

            if (!begun)
            {
                begun = true;
                _lampMap.BeginFrame(cmd);
            }

            var light = LampMatrix(place, facing, edge);
            _lampMatrices[k] = light;
            _lampMap.BeginLayer(cmd, k);
            DrawCasters(cmd, camera, _beam.Test, light, Casters.Models | Casters.MovingModels | Casters.Trains);
            _lampMap.EndLayer(cmd);
            held = new LampLayer { Held = true, Place = world, Facing = facing, Edge = edge, Range = range, Models = models, Moving = moving };
        }

        if (begun)
            _lampMap.EndFrame(cmd);

        // (Inline in the command stream after the rest of the uniforms, as they are.)
        var lampsAt = (int)Marshal.OffsetOf<Uniforms>(nameof(Uniforms.Lamps));
        var block = new LampBlock
        {
            Count = new float4(count, 0f, 0f, 0f),
            L0 = _lampMatrices[0], L1 = _lampMatrices[1], L2 = _lampMatrices[2], L3 = _lampMatrices[3],
            L4 = _lampMatrices[4], L5 = _lampMatrices[5], L6 = _lampMatrices[6], L7 = _lampMatrices[7],
        };
        var reading = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.UniformReadBit, DstAccessMask = VkAccessFlags.TransferWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None,
            [reading], [], []);
        cmd.UpdateBuffer(_uniforms.VkBuffer, ByteSize.Of(lampsAt), MemoryMarshal.AsBytes(new ReadOnlySpan<LampBlock>(in block)));
        var barrier = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.UniformReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.VertexShaderBit,
            VkDependencyFlags.None, [barrier], [], []);
    }

    /// Whether anything that moves (crossing arms, trains) is where a beam could take it: their draws asked through its probe, drawing nothing.
    private bool MovingIn(CommandBuffer cmd, Beam beam)
    {
        beam.Seen = false;
        MovingModels?.Invoke(cmd, beam.Probe, static _ => { });
        if (!beam.Seen)
            Vehicles?.Invoke(cmd, beam.Probe, static (_, _) => { });
        return beam.Seen;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LampBlock
    {
        public float4 Count;
        public float4x4 L0, L1, L2, L3, L4, L5, L6, L7;
    }

    /// A lamp's view (relative to the camera) to its layer's clip space: a perspective as wide as its beam, depth reversed and reaching
    /// to infinity from half a metre ahead of it (so its own engine's nose, behind it, casts nothing), the row-vector convention of the
    /// game's matrices.
    private static float4x4 LampMatrix(float3 place, float3 facing, float edge)
    {
        const float Near = 0.5f;
        var side = MathEx.Normalize(MathEx.Cross(MathF.Abs(facing.Y) > 0.99f ? new float3(1f, 0f, 0f) : new float3(0f, 1f, 0f), facing));
        var up = MathEx.Cross(facing, side);
        var t = MathF.Tan(Math.Clamp(MathF.Acos(Math.Clamp(edge, -1f, 1f)), 0.05f, 1.45f)) * 1.05f;
        return new float4x4(
            side.X / t, up.X / t, 0f, facing.X,
            side.Y / t, up.Y / t, 0f, facing.Y,
            side.Z / t, up.Z / t, 0f, facing.Z,
            -MathEx.Dot(place, side) / t, -MathEx.Dot(place, up) / t, Near, -MathEx.Dot(place, facing));
    }

    /// Whether a far cascade's kept layer has to be drawn this frame: on its turn, or whenever what it holds no longer fits (the sun's
    /// moved, the view's left the room it was drawn with, the map's new, shadows came back).
    private bool Redraw(int c, Camera camera, float3 centre, float radius, float3 sun)
    {
        if (_drawnInto[c] != _map || !Same(_drawnSun[c], sun))
            return true;
        var (x, y, z) = _drawnCentre[c];
        var (dx, dy, dz) = (camera.X + centre.X - x, camera.Y + centre.Y - y, camera.Z + centre.Z - z);
        var drift = Math.Sqrt(dx * dx + dy * dy + dz * dz) + Math.Abs(radius - _drawnRadius[c]);
        if (drift > _drawnRadius[c] * CacheDrift)
            return true;
        // Taking turns, so no frame pays for both.
        return (_frame + (c - CachedFrom) * KeptTurn / (Cascades - CachedFrom)) % KeptTurn == 0;
    }

    /// Whether something this size at this place (relative to the camera) could shade anything in a cascade (its centre and radius):
    /// within it across the sun, or anywhere towards the sun from it.
    private static Func<float3, float, bool> Within(float3 centre, float radius, float3 right, float3 up, float3 sun) => (relative, size) =>
    {
        var d = relative - centre;
        return MathF.Abs(MathEx.Dot(d, right)) <= radius + size && MathF.Abs(MathEx.Dot(d, up)) <= radius + size && MathEx.Dot(d, sun) >= -radius - size;
    };

    /// The sphere round the part of the view between two distances, relative to the camera.
    private static (float3 Centre, float Radius) Slice(Camera camera, float aspect, float near, float far)
    {
        var tanY = MathF.Tan(camera.FieldOfView * 0.5f);
        // k: the squared distance of a slice's corner from the view's axis, per metre along it, squared.
        var k = tanY * tanY * (1f + aspect * aspect);
        // The centre on the axis that's equally far from the near and far corners, kept within the slice.
        var along = Math.Min(far, (far + near) * 0.5f * (1f + k));
        var radius = MathF.Sqrt((far - along) * (far - along) + far * far * k);
        return (camera.Forward * along, radius);
    }

    /// How far to move along an axis to land on a whole texel of the world.
    private static float Snap(float3 relative, float3 axis, Camera camera, float texel)
    {
        var at = (double)MathEx.Dot(relative, axis) + camera.X * axis.X + camera.Y * axis.Y + camera.Z * axis.Z;
        return (float)(Math.Round(at / texel) * texel - at);
    }

    /// World metres (relative to the camera) to the cascade's clip space: x and y across it, depth 1 at the sun's end of
    /// the range (towards metres towards the sun from its centre) and 0 at the other (radius away from it), with the row-vector convention
    /// of the rest of the game's matrices.
    private static float4x4 Matrix(float3 centre, float3 right, float3 up, float3 sun, float radius, float towards = TowardsSun)
    {
        var depth = towards + radius;
        return new float4x4(
            right.X / radius, up.X / radius, sun.X / depth, 0f,
            right.Y / radius, up.Y / radius, sun.Y / depth, 0f,
            right.Z / radius, up.Z / radius, sun.Z / depth, 0f,
            -MathEx.Dot(centre, right) / radius, -MathEx.Dot(centre, up) / radius, (radius - MathEx.Dot(centre, sun)) / depth, 1f);
    }

    /// Whether anything was drawn into each cascade's moving layer this frame (else shadows.glsl leaves it unread).
    private readonly bool[] _moving = new bool[Cascades];

    /// Draws casters into one of a cascade's layers, those of them asked for. Whether anything was drawn (plants taken as drawn).
    private bool DrawCasters(CommandBuffer cmd, Camera camera, int cascade, float3 centre, float3 right, float3 up, float3 sun, float radius,
        float seenTo, Terrain? terrain, float4x4 light, Casters casters)
    {
        // Could something this size at this place shade anything in the cascade? Anywhere towards the sun can.
        var InCascade = Within(centre, radius, right, up, sun);
        var drew = false;
        if (Plants is { } plants && casters.HasFlag(Casters.Plants))
        {
            plants(cmd, light, seenTo, cascade);
            drew = true;
        }

        return DrawCasters(cmd, camera, InCascade, light, casters & ~Casters.Plants, terrain) || drew;
    }

    /// Draws casters, those of them asked for that a test passes (their place relative to the camera, and size), into what's being drawn
    /// with a matrix (plants not among them). Whether anything was.
    private bool DrawCasters(CommandBuffer cmd, Camera camera, Func<float3, float, bool> InCascade, float4x4 light, Casters casters, Terrain? terrain = null)
    {
        var drew = false;

        if (terrain is not null && casters.HasFlag(Casters.Ground))
        {
            cmd.BindPipeline(VkPipelineBindPoint.Graphics, _terrain);
            terrain.DrawCasters(cmd, camera.X, camera.Y, camera.Z, InCascade, offset =>
            {
                var push = new TerrainPush { Light = light, Offset = new float4(offset, 0f) };
                cmd.PushConstants(_layout, Stages, ByteSize.Zero, push);
                drew = true;
            });
        }

        void DrawModels(Action<CommandBuffer, Func<float3, float, bool>, Action<float3>>? draw, Casters kind, VkPipeline pipeline)
        {
            if (draw is null || !casters.HasFlag(kind))
                return;
            cmd.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);
            draw(cmd, InCascade, offset =>
            {
                var push = new TerrainPush { Light = light, Offset = new float4(offset, 0f) };
                cmd.PushConstants(_layout, Stages, ByteSize.Zero, push);
                drew = true;
            });
        }

        DrawModels(Models, Casters.Models, _models);
        DrawModels(ModelCopies, Casters.Models, _copies);
        DrawModels(MovingModels, Casters.MovingModels, _models);
        DrawModels(Rails, Casters.Rails, _rails);

        if (Vehicles is { } vehicles && casters.HasFlag(Casters.Trains))
        {
            cmd.BindPipeline(VkPipelineBindPoint.Graphics, _vehicles);
            vehicles(cmd, InCascade, (offset, turn) =>
            {
                var push = new VehiclePush { Light = light, Offset = offset, Turn = new float4(turn.X, turn.Y, turn.Z, turn.W) };
                cmd.PushConstants(_layout, Stages, ByteSize.Zero, push);
                drew = true;
            });
        }

        if (Snow is { } snow && casters.HasFlag(Casters.Snow))
        {
            snow(cmd, light);
            drew = true;
        }

        return drew;
    }

    /// The kinds of casters a draw takes: the ground, the models that stand still (signals and their bridges, signs, buildings, the
    /// crossings' still parts), plants, the models that move (crossing arms), trains, deep snow's surface,
    /// the track's rails.
    [Flags]
    private enum Casters { Ground = 1, Models = 2, Plants = 4, MovingModels = 8, Trains = 16, Snow = 32, Rails = 64 }

    /// The snow field's maps (SnowField), into a map of two layers: the ground (layer 0) and the models that stand still over it (layer 1),
    /// seen from straight above over a square radius each way of a centre (relative to the camera), through TopDownMatrix. Outside any
    /// render pass.
    public void RenderSnowMaps(CommandBuffer cmd, Camera camera, Terrain terrain, ShadowMap map, float3 centre, float radius)
    {
        var (right, up, down) = (new float3(1f, 0f, 0f), new float3(0f, 0f, -1f), new float3(0f, 1f, 0f));
        var light = TopDownMatrix(centre, radius);
        var within = Within(centre, radius, right, up, down);
        map.BeginFrame(cmd);
        map.BeginLayer(cmd, 0);
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _ground);
        terrain.DrawCasters(cmd, camera.X, camera.Y, camera.Z, within, offset =>
        {
            var push = new TerrainPush { Light = light, Offset = new float4(offset, 0f) };
            cmd.PushConstants(_layout, Stages, ByteSize.Zero, push);
        });
        if (TrackBeds is { } beds)
        {
            cmd.BindPipeline(VkPipelineBindPoint.Graphics, _groundBeds);
            beds(cmd, within, offset =>
            {
                var push = new TerrainPush { Light = light, Offset = new float4(offset, 0f) };
                cmd.PushConstants(_layout, Stages, ByteSize.Zero, push);
            });
        }
        map.EndLayer(cmd);
        map.BeginLayer(cmd, 1);
        DrawCasters(cmd, camera, within, light, Casters.Models);
        map.EndLayer(cmd);
        map.EndFrame(cmd);
    }

    /// How far above a top-down map's centre its depth reaches (metres): TowardsSun.
    public const float TopDownAbove = TowardsSun;

    /// A map looking straight down over a square radius each way of a centre (relative to the camera), as the map looking down's: its
    /// depth 1 TopDownAbove over the centre to 0 radius under it, x east and y north across it.
    public static float4x4 TopDownMatrix(float3 centre, float radius) =>
        Matrix(centre, new float3(1f, 0f, 0f), new float3(0f, 0f, -1f), new float3(0f, 1f, 0f), radius);

    /// A near cascade's kept layer holds the ground and the models that stand still, drawn StillMargin wider than the view needs, and
    /// is kept while the view stays inside it, the sun doesn't move and what stands still there doesn't change; plants, crossing arms
    /// and trains are drawn into its moving layer every frame. Standing still (or riding slowly), most frames draw just those.
    private const float StillMargin = 0.12f;

    private sealed class StillCache
    {
        public (double X, double Y, double Z) Centre;
        public float Radius;
        public float Texel;
        public float3 Sun;
        public ShadowMap? Map;
        public int Signature;
    }

    private readonly StillCache[] _still = [new(), new()];

    /// What stands still in a cascade's sphere (relative to the camera), as one number (see StillCache).
    private static int StillSignature(Camera camera, float3 centre, float radius, float3 right, float3 up, float3 sun, Terrain? terrain)
    {
        bool InCascade(float3 relative, float size)
        {
            var d = relative - centre;
            return MathF.Abs(MathEx.Dot(d, right)) <= radius + size && MathF.Abs(MathEx.Dot(d, up)) <= radius + size && MathEx.Dot(d, sun) >= -radius - size;
        }

        return terrain?.CasterSignature(camera.X, camera.Y, camera.Z, InCascade) ?? 0;
    }

    /// Plans a near cascade in its two parts (StillCache): returns the matrix and texel it's read with, and what draws it (what stays
    /// put if that's due, then what moves).
    private (float4x4 Matrix, float Texel, Action<CommandBuffer> Draw) PlanNear(Camera camera, int c, float3 centre, float radius, float seenTo,
        float3 right, float3 up, float3 sun, Terrain? terrain)
    {
        var cache = _still[c];
        var fits = false;
        var drawn = default(float3);
        if (cache.Map == _map && Same(cache.Sun, sun))
        {
            var (x, y, z) = cache.Centre;
            drawn = new float3((float)(x - camera.X), (float)(y - camera.Y), (float)(z - camera.Z));
            fits = MathEx.Length(centre - drawn) + radius <= cache.Radius
                && HashCode.Combine(StillSignature(camera, drawn, cache.Radius, right, up, sun, terrain), ModelsVersion?.Invoke() ?? 0, TrackVersion?.Invoke() ?? 0) == cache.Signature;
        }

        Action<CommandBuffer>? still = null;
        if (!fits)
        {
            var wide = radius * (1f + StillMargin);
            var texel = wide * 2f / _map.Size;
            drawn = centre + right * Snap(centre, right, camera, texel) + up * Snap(centre, up, camera, texel);
            var stillCentre = drawn;
            var stillLight = Matrix(drawn, right, up, sun, wide);
            still = cmd =>
            {
                _map.BeginLayer(cmd, c);
                DrawCasters(cmd, camera, c, stillCentre, right, up, sun, wide, seenTo, terrain, stillLight, Casters.Ground | Casters.Models | Casters.Rails);
                _map.EndLayer(cmd);
            };

            cache.Centre = (camera.X + drawn.X, camera.Y + drawn.Y, camera.Z + drawn.Z);
            cache.Radius = wide;
            cache.Texel = texel;
            cache.Sun = sun;
            cache.Map = _map;
            cache.Signature = HashCode.Combine(StillSignature(camera, drawn, wide, right, up, sun, terrain), ModelsVersion?.Invoke() ?? 0, TrackVersion?.Invoke() ?? 0);
        }

        var (at, size) = (drawn, cache.Radius);
        var matrix = Matrix(at, right, up, sun, size);
        return (matrix, cache.Texel, cmd =>
        {
            still?.Invoke(cmd);
            _map.BeginLayer(cmd, Cascades + c);
            _moving[c] = DrawCasters(cmd, camera, c, at, right, up, sun, size, seenTo, null, matrix,
                Casters.Plants | Casters.MovingModels | Casters.Trains | Casters.Snow);
            _map.EndLayer(cmd);
        });
    }

    /// Plans a far cascade in its two parts: its kept layer (the ground, the models that stand still and the plants) drawn again when
    /// Redraw says, CacheDrift wider than the view needs, else read where it was drawn; each frame crossing arms and trains drawn into its
    /// moving layer. Returns the matrix and texel it's read with, and what draws it.
    private (float4x4 Matrix, float Texel, Action<CommandBuffer> Draw) PlanFar(Camera camera, int c, float3 centre, float radius, float seenTo,
        float3 right, float3 up, float3 sun, Terrain? terrain)
    {
        radius *= 1f + CacheDrift;
        var texel = radius * 2f / _map.Size;
        // (In whole texels of the world, not of the camera, so the map's grid stays put as the camera moves.)
        centre += right * Snap(centre, right, camera, texel) + up * Snap(centre, up, camera, texel);
        Action<CommandBuffer>? kept = null;
        if (Redraw(c, camera, centre, radius, sun))
        {
            (_drawnCentre[c], _drawnRadius[c], _drawnSun[c], _drawnInto[c], _drawnTexel[c]) =
                ((camera.X + centre.X, camera.Y + centre.Y, camera.Z + centre.Z), radius, sun, _map, texel);
            var (keptCentre, keptRadius) = (centre, radius);
            var keptLight = Matrix(centre, right, up, sun, radius);
            kept = cmd =>
            {
                _map.BeginLayer(cmd, c);
                DrawCasters(cmd, camera, c, keptCentre, right, up, sun, keptRadius, seenTo, terrain, keptLight,
                    Casters.Ground | Casters.Models | Casters.Plants);
                _map.EndLayer(cmd);
            };
        }

        // (As it was drawn: the same place in the world, relative to where the camera is now.)
        var (x, y, z) = _drawnCentre[c];
        var at = new float3((float)(x - camera.X), (float)(y - camera.Y), (float)(z - camera.Z));
        var size = _drawnRadius[c];
        var matrix = Matrix(at, right, up, sun, size);
        return (matrix, _drawnTexel[c], cmd =>
        {
            kept?.Invoke(cmd);
            _map.BeginLayer(cmd, Cascades + c);
            _moving[c] = DrawCasters(cmd, camera, c, at, right, up, sun, size, seenTo, null, matrix, Casters.MovingModels | Casters.Trains);
            _map.EndLayer(cmd);
        });
    }

    private readonly List<Action<CommandBuffer>> _draws = [];

    public void Dispose()
    {
        _map.Dispose();
        _topDown.Dispose();
        _lampMap.Dispose();
        _cabMap.Dispose();
        _trackMap.Dispose();
        _noAir.Dispose();
        _noSnowField.Dispose();
        Indoors.Dispose();
        var swept = _swept;
        Gpu.Defer(swept.Dispose);
        _noHorizon.Dispose();
        _noOcclusion.Dispose();
        if (_snowMaps is var (snowNormal, snowHeight) && !ReferenceEquals(snowNormal, _flatNormal))
        {
            snowNormal.Dispose();
            snowHeight.Dispose();
        }

        _flatNormal.Dispose();
        _flatHeight.Dispose();
        var (uniforms, pool, layout) = (_uniforms, _pool, _layout);
        Pipelines.Destroy(_terrain, default);
        Pipelines.Destroy(_ground, default);
        Pipelines.Destroy(_groundBeds, default);
        Pipelines.Destroy(_models, default);
        Pipelines.Destroy(_copies, default);
        Pipelines.Destroy(_vehicles, default);
        Gpu.Defer(() =>
        {
            uniforms.Dispose();
            Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyPipelineLayout(layout, Gpu.Device.VkAllocator);
        });
    }
}
