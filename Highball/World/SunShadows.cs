using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Highball.App;
using RailWerkz.Core.Utils;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The sun's shadows: four cascades of depth drawn from the sun, each wider and coarser than the last, which shadows.glsl
/// reads through set 2. Everything is relative to the camera, like the rest of the world. Each cascade is a sphere round its
/// slice of the view, so its size doesn't change as the camera turns, and it moves in whole texels, so edges don't crawl.
public sealed unsafe class SunShadows : IDisposable
{
    public const int Cascades = 4;

    /// How far each cascade reaches along the view, in metres. Past the last there are no shadows. The last is the Shadow
    /// distance setting (1500 by default) and the third scales with it; the first two stay put, so shadows close by stay as sharp.
    private static readonly float[] Reach = [15f, 60f, 250f, 1500f];

    public const float MinDistance = 400f;
    public const float MaxDistance = 3000f;

    private static void SetReach()
    {
        var far = Math.Clamp(RailWerkz.Core.Settings.Settings.Current.ShadowDistance, MinDistance, MaxDistance);
        (Reach[2], Reach[3]) = (MathF.Max(120f, 250f * far / 1500f), far);
    }

    /// The track's own cascade, a fifth layer after the four: only the thin parts of the track (rails, ties, plates, switch
    /// blades), out to TrackReach, so their shadows on the ballast carry on past the second cascade without the others drawing
    /// them coarser or blurring everything else. The ballast and ground aren't in it, so nothing reading it shadows itself.
    public const float TrackReach = 120f;
    private const int TrackLayer = Cascades;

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
        public float4x4 Track;
        public float4 Splits;
        public float4 Forward; // w: 1 when there are shadows to read
        public float4 Texels;  // each cascade's texel, in metres
        public float4 Horizon; // xy: the horizon map's middle relative to the camera; z: 1 / its width; w: 1 when there is one
        public float4 Lights;
        public float4 Weather;
        public float4 TrackShadow; // x: the track cascade's texel, in metres; y: how far it reaches (0: none)
        public float4 Clouds;      // the clouds' shadow map: xy its middle relative to the camera; z: one over its width; w: 1 when there is one
        public float4x4 OcclusionViewProjection; // the camera as it was when the ambient occlusion was worked out (Gtao)
        public float4 Occlusion;   // x: 1 when there's ambient occlusion to read; y: how much of it's taken
        public float4 OcclusionMoved; // how far the camera's moved since then
    }

    /// The ambient occlusion to read (Gtao.Image, worked out last frame), the camera it was worked out with, how far the camera's moved
    /// since, and whether it's to be read: set each frame before Render (UseOcclusion).
    private StorageImage? _occlusion;
    private float4x4 _occlusionViewProjection;
    private float3 _occlusionMoved;
    private bool _occlusionOn;
    private readonly Texture2D _noOcclusion = Texture2D.Solid(new byte4(255, 255, 255, 255));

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

    /// What of those moves (grade crossings' gates' arms): drawn with what moves, every frame, with the models' casters' pipeline bound,
    /// pushing each tile's offset.
    public Action<CommandBuffer, Func<float3, float, bool>, Action<float3>>? MovingModels;

    /// The rail vehicles' casters: drawn with what moves, every frame, each part pushing its offset (and how far it's squashed
    /// upright, its w) and its turn (VehicleMeshes); and whether any could shade a cascade (a cached one's then drawn every frame while
    /// one does, not every other: else a moving train's shadow there would only move every other frame, flickering between the two).
    public Action<CommandBuffer, Func<float3, float, bool>, Action<float4, System.Numerics.Quaternion>>? Vehicles;
    public Func<Func<float3, float, bool>, bool>? VehiclesIn;

    /// The plants' casters: draws them into a cascade (its matrix, and how far out it reaches), with their own pipeline. Drawn with what
    /// moves, every frame, not into the kept layers (they come and go as their cells grow).
    public Action<CommandBuffer, float4x4, float>? Plants;
    private readonly VkPipeline _models, _vehicles;

    private static VkDescriptorSetLayout _setLayout;

    private ShadowMap _map = new(Quality.ShadowSize, Cascades + 1 + StillSlots);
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
    private readonly float4x4[] _matrices = new float4x4[Cascades];

    /// The cascades from this one on are cached: drawn every other frame (taking turns), and in between read as they were
    /// drawn, through their matrix moved to where the camera's gone. Far off, nothing moves enough in a frame to show it,
    /// and they're half the casters. The near ones, what's seen up close, are drawn every frame.
    private const int CachedFrom = 2;

    /// How far a cached cascade's centre may lag where it would be drawn now, as a share of its radius, before it's drawn
    /// again whatever the turn. Cached cascades are drawn this much wider, so the view they're read for stays inside them.
    private const float CacheDrift = 0.05f;

    /// What each cascade was last drawn with: its centre in the world, its radius, the sun, the shadow map it went into
    /// (and whether casters were drawn at all): a cached one is redrawn when any of these no longer holds.
    private readonly (double X, double Y, double Z)[] _drawnCentre = new (double, double, double)[Cascades];
    private readonly float[] _drawnRadius = new float[Cascades];
    private readonly float3[] _drawnSun = new float3[Cascades];
    private readonly ShadowMap?[] _drawnInto = new ShadowMap?[Cascades];
    private readonly bool[] _drawnActive = new bool[Cascades];
    private readonly float[] _drawnTexel = new float[Cascades];
    private long _frame;

    public bool Enabled { get; set; } = true;

    /// The layout of the shadows' set: their uniforms, the depth array, the horizon map's two images, the clouds' shadow and the ambient
    /// occlusion.
    public static VkDescriptorSetLayout SetLayout
    {
        get
        {
            if (!_setLayout.IsNull())
                return _setLayout;

            var bindings = stackalloc VkDescriptorSetLayoutBinding[6];
            bindings[0] = new VkDescriptorSetLayoutBinding { Binding = 0, DescriptorType = VkDescriptorType.UniformBuffer, DescriptorCount = 1, StageFlags = VkShaderStageFlags.FragmentBit };
            for (var i = 1; i < 6; i++)
                bindings[i] = new VkDescriptorSetLayoutBinding { Binding = i, DescriptorType = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = VkShaderStageFlags.FragmentBit };
            var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 6, Bindings = bindings };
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

        MakeSet(_noHorizon, _noHorizon);

        _layout = Pipelines.Layout(128);
        using var terrainVert = Shader.Load("shadow_terrain.vert");
        VertexAttribute[] position = [new(0, 3, 0)];
        _terrain = Pipelines.Create(new PipelineDesc
        {
            Vertex = terrainVert, Layout = _layout, Attributes = position, Stride = Marshal.SizeOf<TerrainVertex>(), Cull = VkCullModeFlags.None, DepthOnly = true,
            DepthBiasConstant = -60f, DepthBiasSlope = -1.75f,
        });
        _models = Pipelines.Create(new PipelineDesc
        {
            Vertex = terrainVert, Layout = _layout, Attributes = position, Stride = Marshal.SizeOf<TrackVertex>(), Cull = VkCullModeFlags.None, DepthOnly = true,
            DepthBiasConstant = -60f, DepthBiasSlope = -1.75f,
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

        var sizes = stackalloc VkDescriptorPoolSize[2];
        sizes[0] = new VkDescriptorPoolSize { Type = VkDescriptorType.UniformBuffer, DescriptorCount = 1 };
        sizes[1] = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 5 };
        var pool = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 2, PoolSizes = sizes };
        _pool = Gpu.Device.CreateDescriptorPool(in pool, Gpu.Device.VkAllocator);

        var layout = SetLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        _set = sets[0];

        var buffer = new VkDescriptorBufferInfo { Buffer = _uniforms.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(sizeof(Uniforms)) };
        var image = new VkDescriptorImageInfo { Sampler = _map.Sampler, ImageView = _map.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var image0 = new VkDescriptorImageInfo { Sampler = horizon0.Sampler, ImageView = horizon0.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var image1 = new VkDescriptorImageInfo { Sampler = horizon1.Sampler, ImageView = horizon1.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var clouds = _cloudShadow is { } cloudShadow
            ? new VkDescriptorImageInfo { Sampler = cloudShadow.Sampler, ImageView = cloudShadow.View, ImageLayout = VkImageLayout.General }
            : new VkDescriptorImageInfo { Sampler = _noHorizon.Sampler, ImageView = _noHorizon.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var occlusion = _occlusion is { } ao
            ? new VkDescriptorImageInfo { Sampler = ao.Sampler, ImageView = ao.View, ImageLayout = VkImageLayout.General }
            : new VkDescriptorImageInfo { Sampler = _noOcclusion.Sampler, ImageView = _noOcclusion.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        VkWriteDescriptorSet[] writes =
        [
            new() { DstSet = _set, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.UniformBuffer, BufferInfo = &buffer },
            new() { DstSet = _set, DstBinding = 1, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &image },
            new() { DstSet = _set, DstBinding = 2, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &image0 },
            new() { DstSet = _set, DstBinding = 3, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &image1 },
            new() { DstSet = _set, DstBinding = 4, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &clouds },
            new() { DstSet = _set, DstBinding = 5, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &occlusion },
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

    /// Draws the cascades and updates what shadows.glsl reads. Outside any render pass, before the world.
    public void Render(CommandBuffer cmd, Camera camera, float aspect, float3 sun, Terrain? terrain)
    {
        SetReach();
        // The Quality setting's changed: the old map's freed once the frames using it are done.
        if (_map.Size != Quality.ShadowSize)
        {
            var old = _map;
            _map = new ShadowMap(Quality.ShadowSize, Cascades + 1 + StillSlots);
            Gpu.Defer(old.Dispose);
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

        var right = MathEx.Normalize(MathEx.Cross(MathF.Abs(sun.Y) > 0.99f ? new float3(1f, 0f, 0f) : new float3(0f, 1f, 0f), sun));
        var up = MathEx.Cross(sun, right);
        var near = camera.Near;
        var texels = new float[Cascades];

        // Planned first, every layer's place and what it draws; then the layers drawn.
        _frame++;
        _draws.Clear();
        for (var c = 0; c < Cascades; c++)
        {
            var cascade = c;
            var far = Reach[c];
            var (centre, radius) = Slice(camera, aspect, near, far);
            near = far;
            var cached = c >= CachedFrom;
            if (!cached && active)
            {
                var (matrix, splitTexel, draw) = PlanSplit(camera, c, c, centre, radius, far, right, up, sun, terrain);
                (_matrices[c], texels[c]) = (matrix, splitTexel);
                _draws.Add(draw);
                _drawnInto[c] = null;
                continue;
            }

            if (cached)
                radius *= 1f + CacheDrift;
            var texel = radius * 2f / _map.Size;

            // In whole texels of the world, not of the camera, so the map's grid stays put as the camera moves.
            centre += right * Snap(centre, right, camera, texel) + up * Snap(centre, up, camera, texel);

            if (cached && !Redraw(c, camera, centre, radius, sun, active) && VehiclesIn?.Invoke(Within(centre, radius, right, up, sun)) != true)
            {
                // As it was drawn: the same place in the world, relative to where the camera is now.
                var (x, y, z) = _drawnCentre[c];
                var then = new float3((float)(x - camera.X), (float)(y - camera.Y), (float)(z - camera.Z));
                _matrices[c] = Matrix(then, right, up, sun, _drawnRadius[c]);
                texels[c] = _drawnTexel[c];
                continue;
            }

            texels[c] = texel;
            var light = _matrices[c] = Matrix(centre, right, up, sun, radius);
            _drawnCentre[c] = (camera.X + centre.X, camera.Y + centre.Y, camera.Z + centre.Z);
            _drawnRadius[c] = radius;
            _drawnSun[c] = sun;
            _drawnInto[c] = _map;
            _drawnActive[c] = active;
            _drawnTexel[c] = texel;

            var low = LowestGround(terrain, camera, centre, radius);
            _draws.Add(cmd =>
            {
                _map.BeginLayer(cmd, cascade);
                if (active)
                    DrawCasters(cmd, camera, centre, right, up, sun, radius, far, terrain, light);
                _map.EndLayer(cmd);
            });
        }

        // The track's cascade: the view out to TrackReach, with the thin parts of the track alone.
        {
            var (centre, radius) = Slice(camera, aspect, camera.Near, TrackReach);
            {
                var texel = radius * 2f / _map.Size;
                centre += right * Snap(centre, right, camera, texel) + up * Snap(centre, up, camera, texel);
                uniforms.Track = Matrix(centre, right, up, sun, radius);
                uniforms.TrackShadow = new float4(texel, 0f, 0f, 0f);
                _draws.Add(cmd =>
                {
                    _map.BeginLayer(cmd, TrackLayer);
                    _map.EndLayer(cmd);
                });
            }
        }

        _map.BeginFrame(cmd);
        foreach (var draw in _draws)
            draw(cmd);
        _map.EndFrame(cmd);

        (uniforms.Cascade0, uniforms.Cascade1, uniforms.Cascade2, uniforms.Cascade3) = (_matrices[0], _matrices[1], _matrices[2], _matrices[3]);
        uniforms.Texels = new float4(texels[0], texels[1], texels[2], texels[3]);

        // Inline in the command stream, so a frame still in flight keeps the values it was recorded with.
        uniforms.Clouds = _cloudShadow is null ? default : _cloudArea;
        (uniforms.OcclusionViewProjection, uniforms.Occlusion, uniforms.OcclusionMoved) =
            (_occlusionViewProjection, new float4(_occlusionOn ? 1f : 0f, OcclusionStrength, 0f, 0f), new float4(_occlusionMoved, 0f));
        cmd.UpdateBuffer(_uniforms.VkBuffer, ByteSize.Zero, MemoryMarshal.AsBytes(new ReadOnlySpan<Uniforms>(in uniforms)));
        var barrier = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.UniformReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.FragmentShaderBit, VkDependencyFlags.None, [barrier], [], []);
    }

    /// The lowest ground under a cascade's sphere (relative to the camera's height), less ReceiverMargin: nothing it shades lies
    /// lower. Measured at every sample of the ground's grid under it, where that's
    /// at most ReceiverSamples across; the ground's bilinear between its samples, so its lowest is at one of them. Wider, from the
    /// tiles' own ranges, which can only be lower. Without terrain, negative infinity (casters reach as far as ShadowSlack says).
    private static float LowestGround(Terrain? terrain, Camera camera, float3 centre, float radius)
    {
        if (terrain is null)
            return float.NegativeInfinity;
        var source = terrain.Source;
        var spacing = source.Spacing;
        var (x, z) = (camera.X + centre.X, camera.Z + centre.Z);
        var across = (int)Math.Ceiling(2.0 * radius / spacing) + 2;
        if (across <= ReceiverSamples)
        {
            var (sx, sz) = ((int)Math.Floor((x - radius) / spacing), (int)Math.Floor((z - radius) / spacing));
            var lowest = float.MaxValue;
            for (var j = 0; j < across; j++)
            {
                for (var i = 0; i < across; i++)
                {
                    var (px, pz) = ((sx + i) * (double)spacing, (sz + j) * (double)spacing);
                    lowest = MathF.Min(lowest, source.HeightAt(px, pz));
                }
            }

            return (float)(lowest - camera.Y) - ReceiverMargin;
        }

        var gx0 = (int)Math.Floor((x - radius) / spacing);
        var gz0 = (int)Math.Floor((z - radius) / spacing);
        var gx1 = (int)Math.Ceiling((x + radius) / spacing) + 1;
        var gz1 = (int)Math.Ceiling((z + radius) / spacing) + 1;
        var (min, max) = source.HeightRange(gx0, gz0, gx1, gz1);
        if (min >= max && min == 0f)
            return float.NegativeInfinity; // no tiles there: no knowing
        return (float)(min - camera.Y) - ReceiverMargin;
    }

    /// Whether a cached cascade has to be drawn this frame: on its turn, or whenever what it holds no longer fits (the sun's
    /// moved, the view's left the room it was drawn with, the map's new, shadows came or went).
    private bool Redraw(int c, Camera camera, float3 centre, float radius, float3 sun, bool active)
    {
        if (_drawnInto[c] != _map || _drawnActive[c] != active || MathEx.Dot(_drawnSun[c], sun) < 0.99999f)
            return true;
        var (x, y, z) = _drawnCentre[c];
        var (dx, dy, dz) = (camera.X + centre.X - x, camera.Y + centre.Y - y, camera.Z + centre.Z - z);
        var drift = Math.Sqrt(dx * dx + dy * dy + dz * dz) + Math.Abs(radius - _drawnRadius[c]);
        if (drift > _drawnRadius[c] * CacheDrift)
            return true;
        // Taking turns, so no frame pays for both.
        return (_frame + c) % 2 == 0;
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
    /// the range and 0 at the other, with the row-vector convention of the rest of the game's matrices.
    private static float4x4 Matrix(float3 centre, float3 right, float3 up, float3 sun, float radius)
    {
        var depth = TowardsSun + radius;
        float[] m =
        [
            right.X / radius, up.X / radius, sun.X / depth, 0f,
            right.Y / radius, up.Y / radius, sun.Y / depth, 0f,
            right.Z / radius, up.Z / radius, sun.Z / depth, 0f,
            -MathEx.Dot(centre, right) / radius, -MathEx.Dot(centre, up) / radius, (radius - MathEx.Dot(centre, sun)) / depth, 1f,
        ];
        return new float4x4(m);
    }

    /// How far below a caster's foot its shadow is followed (ground lower than it: a cutting, a bank), and the tallest anything
    /// but the ground stands (a yard mast): a caster's sphere may be as wide as a patch of trees, but its shadow only reaches as
    /// far as its height throws it. (The terrain's own shadows aren't culled this way: a ridge can shade a valley kilometres off.)
    private const float ShadowSlack = 20f;

    /// How far under the lowest ground sampled anything a cascade shades might still lie: between samples, the detail the track's
    /// cells carve (a ditch) and what's drawn just over the ground's own surface.
    private const float ReceiverMargin = 3f;

    /// The most samples across a cascade the lowest ground is measured from; wider ones take the tiles' own ranges.
    private const int ReceiverSamples = 33;

    private void DrawCasters(CommandBuffer cmd, Camera camera, float3 centre, float3 right, float3 up, float3 sun, float radius, float seenTo, Terrain? terrain,
        float4x4 light, CasterSet set = CasterSet.All)
    {
        // Could something this size at this place shade anything in the cascade? Anywhere towards the sun can.
        var InCascade = Within(centre, radius, right, up, sun);

        // (The ground and the signals cast shadows yet: the track, the other models and plants come back with them.)
        if (terrain is not null && set != CasterSet.Moving)
        {
            cmd.BindPipeline(VkPipelineBindPoint.Graphics, _terrain);
            terrain.DrawCasters(cmd, camera.X, camera.Y, camera.Z, InCascade, offset =>
            {
                var push = new TerrainPush { Light = light, Offset = new float4(offset, 0f) };
                cmd.PushConstants(_layout, Stages, ByteSize.Zero, push);
            });
        }

        if (Plants is { } plants && set != CasterSet.Still)
            plants(cmd, light, seenTo);

        if (Models is { } models && set != CasterSet.Moving)
        {
            cmd.BindPipeline(VkPipelineBindPoint.Graphics, _models);
            models(cmd, InCascade, offset =>
            {
                var push = new TerrainPush { Light = light, Offset = new float4(offset, 0f) };
                cmd.PushConstants(_layout, Stages, ByteSize.Zero, push);
            });
        }

        if (MovingModels is { } moving && set != CasterSet.Still)
        {
            cmd.BindPipeline(VkPipelineBindPoint.Graphics, _models);
            moving(cmd, InCascade, offset =>
            {
                var push = new TerrainPush { Light = light, Offset = new float4(offset, 0f) };
                cmd.PushConstants(_layout, Stages, ByteSize.Zero, push);
            });
        }

        if (Vehicles is { } vehicles && set != CasterSet.Still)
        {
            cmd.BindPipeline(VkPipelineBindPoint.Graphics, _vehicles);
            vehicles(cmd, InCascade, (offset, turn) =>
            {
                var push = new VehiclePush { Light = light, Offset = offset, Turn = new float4(turn.X, turn.Y, turn.Z, turn.W) };
                cmd.PushConstants(_layout, Stages, ByteSize.Zero, push);
            });
        }
    }

    /// Which casters a draw takes: everything; only what stands still (the ground, the track, standing stock and objects), into a
    /// cascade's cached layer; or only what moves (plants in the wind, rolling stock, switch blades, crossing arms), over a copy of it.
    private enum CasterSet { All, Still, Moving }


    /// The near cascades and the track's are drawn in two parts. What stands still goes into a layer of its own (after the five
    /// read ones), drawn StillMargin wider than the view needs, and kept while the view stays inside it, the sun doesn't move and
    /// what stands still there doesn't change; each frame it's copied into the cascade and what moves is drawn over it. Standing
    /// still (or riding slowly), most frames draw just what moves.
    private const int StillSlots = 3;
    private const float StillMargin = 0.12f;

    private sealed class StillCache
    {
        public (double X, double Y, double Z) Centre;
        public float Radius;
        public float Texel;
        public float Low;
        public float3 Sun;
        public ShadowMap? Map;
        public int Signature;
    }

    private readonly StillCache[] _still = [new(), new(), new()];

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

    /// Plans a near cascade (or the track's) in its two parts (StillCache): returns the matrix and texel it's read with, and what
    /// draws it (the still layer if that's due, then the copy and what moves).
    private (float4x4 Matrix, float Texel, Action<CommandBuffer> Draw) PlanSplit(Camera camera, int slot, int layer, float3 centre, float radius, float seenTo,
        float3 right, float3 up, float3 sun, Terrain? terrain)
    {
        var cache = _still[slot];
        var fits = false;
        var drawn = default(float3);
        if (cache.Map == _map && MathEx.Dot(cache.Sun, sun) >= 0.99999f)
        {
            var (x, y, z) = cache.Centre;
            drawn = new float3((float)(x - camera.X), (float)(y - camera.Y), (float)(z - camera.Z));
            fits = MathEx.Length(centre - drawn) + radius <= cache.Radius
                && HashCode.Combine(StillSignature(camera, drawn, cache.Radius, right, up, sun, terrain), ModelsVersion?.Invoke() ?? 0) == cache.Signature;
        }

        Action<CommandBuffer>? still = null;
        if (!fits)
        {
            var wide = radius * (1f + StillMargin);
            var texel = wide * 2f / _map.Size;
            drawn = centre + right * Snap(centre, right, camera, texel) + up * Snap(centre, up, camera, texel);
            var stillCentre = drawn;
            var stillLight = Matrix(drawn, right, up, sun, wide);
            var stillLow = LowestGround(terrain, camera, drawn, wide);
            still = cmd =>
            {
                _map.BeginLayer(cmd, Cascades + 1 + slot);
                DrawCasters(cmd, camera, stillCentre, right, up, sun, wide, seenTo, terrain, stillLight, CasterSet.Still);
                _map.EndLayer(cmd);
            };

            cache.Centre = (camera.X + drawn.X, camera.Y + drawn.Y, camera.Z + drawn.Z);
            cache.Radius = wide;
            cache.Texel = texel;
            cache.Low = stillLow;
            cache.Sun = sun;
            cache.Map = _map;
            cache.Signature = HashCode.Combine(StillSignature(camera, drawn, wide, right, up, sun, terrain), ModelsVersion?.Invoke() ?? 0);
        }

        var (at, size, low) = (drawn, cache.Radius, cache.Low);
        var matrix = Matrix(at, right, up, sun, size);
        return (matrix, cache.Texel, cmd =>
        {
            still?.Invoke(cmd);
            _map.CopyLayer(cmd, Cascades + 1 + slot, layer);
            _map.BeginLayer(cmd, layer, keep: true);
            DrawCasters(cmd, camera, at, right, up, sun, size, seenTo, null, matrix, CasterSet.Moving);
            _map.EndLayer(cmd);
        });
    }

    private readonly List<Action<CommandBuffer>> _draws = [];

    public void Dispose()
    {
        _map.Dispose();
        _noHorizon.Dispose();
        _noOcclusion.Dispose();
        var (uniforms, pool, layout) = (_uniforms, _pool, _layout);
        Pipelines.Destroy(_terrain, default);
        Pipelines.Destroy(_models, default);
        Pipelines.Destroy(_vehicles, default);
        Gpu.Defer(() =>
        {
            uniforms.Dispose();
            Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyPipelineLayout(layout, Gpu.Device.VkAllocator);
        });
    }
}
