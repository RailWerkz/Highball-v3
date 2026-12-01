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
/// slice of the view, so its size doesn't change as the camera turns, and it moves in whole texels, so edges don't crawl. Each is
/// drawn in two parts: what stays put into its own layer, kept and drawn again only when it has to be; and what moves into a layer of
/// its own four on, cleared and drawn each frame, shadows.glsl taking the darker of the two where anything moving's in it (PlanNear,
/// PlanFar).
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
    /// upright, its w) and its turn (VehicleMeshes).
    public Action<CommandBuffer, Func<float3, float, bool>, Action<float4, System.Numerics.Quaternion>>? Vehicles;

    /// The plants' casters: draws them into a cascade (its matrix, how far along the view it reaches, and which it is: what casts into
    /// each is theirs to say), with their own pipeline. Into the near cascades with what moves, every frame (they sway, and come and go
    /// as their cells grow); into the far ones' kept layers, with what stays put (drawn again every other frame).
    public Action<CommandBuffer, float4x4, float, int>? Plants;
    private readonly VkPipeline _models, _vehicles;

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
    private readonly float4x4[] _matrices = new float4x4[Cascades];

    /// The cascades from this one on are far: their kept layers (their plants in them) drawn again every other frame (taking turns),
    /// and in between read as they were drawn, through their matrix moved to where the camera's gone. Far off, nothing moves enough in
    /// a frame to show it, and they're half the casters. What moves (trains, crossing arms) is drawn into their moving layers every frame.
    private const int CachedFrom = 2;

    /// How far a cached cascade's centre may lag where it would be drawn now, as a share of its radius, before it's drawn
    /// again whatever the turn. Cached cascades are drawn this much wider, so the view they're read for stays inside them.
    private const float CacheDrift = 0.05f;

    /// What each far cascade's kept layer was last drawn with: its centre in the world, its radius, the sun, the shadow map it went
    /// into (none: drawn again next), its texel: it's drawn again when any of these no longer holds.
    private readonly (double X, double Y, double Z)[] _drawnCentre = new (double, double, double)[Cascades];
    private readonly float[] _drawnRadius = new float[Cascades];
    private readonly float3[] _drawnSun = new float3[Cascades];
    private readonly ShadowMap?[] _drawnInto = new ShadowMap?[Cascades];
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
            _map = new ShadowMap(Quality.ShadowSize, Cascades * 2);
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

    /// Whether a far cascade's kept layer has to be drawn this frame: on its turn, or whenever what it holds no longer fits (the sun's
    /// moved, the view's left the room it was drawn with, the map's new, shadows came back).
    private bool Redraw(int c, Camera camera, float3 centre, float radius, float3 sun)
    {
        if (_drawnInto[c] != _map || MathEx.Dot(_drawnSun[c], sun) < 0.99999f)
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

    /// Whether anything was drawn into each cascade's moving layer this frame (else shadows.glsl leaves it unread).
    private readonly bool[] _moving = new bool[Cascades];

    /// Draws casters into a cascade's layer (kept: what stays put; else its moving layer), those of them asked for, each kind timed on
    /// the GPU under the layer's name ("Shadow 0 kept", "Shadow 0") and the kind's. Whether anything was drawn (plants taken as drawn).
    private bool DrawCasters(CommandBuffer cmd, Camera camera, int cascade, bool kept, float3 centre, float3 right, float3 up, float3 sun, float radius,
        float seenTo, Terrain? terrain, float4x4 light, Casters casters)
    {
        // Could something this size at this place shade anything in the cascade? Anywhere towards the sun can.
        var InCascade = Within(centre, radius, right, up, sun);
        var timed = kept ? $"Shadow {cascade} kept" : $"Shadow {cascade}";
        var drew = false;

        if (terrain is not null && casters.HasFlag(Casters.Ground))
        {
            var span = GpuTimers.Begin(cmd, $"{timed} ground");
            cmd.BindPipeline(VkPipelineBindPoint.Graphics, _terrain);
            terrain.DrawCasters(cmd, camera.X, camera.Y, camera.Z, InCascade, offset =>
            {
                var push = new TerrainPush { Light = light, Offset = new float4(offset, 0f) };
                cmd.PushConstants(_layout, Stages, ByteSize.Zero, push);
                drew = true;
            });
            GpuTimers.End(cmd, span);
        }

        if (Plants is { } plants && casters.HasFlag(Casters.Plants))
        {
            var span = GpuTimers.Begin(cmd, $"{timed} plants");
            plants(cmd, light, seenTo, cascade);
            GpuTimers.End(cmd, span);
            drew = true;
        }

        if ((casters & (Casters.Models | Casters.MovingModels)) != 0)
        {
            var span = GpuTimers.Begin(cmd, $"{timed} models");
            foreach (var (draw, kind) in new[] { (Models, Casters.Models), (MovingModels, Casters.MovingModels) })
            {
                if (draw is null || !casters.HasFlag(kind))
                    continue;
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, _models);
                draw(cmd, InCascade, offset =>
                {
                    var push = new TerrainPush { Light = light, Offset = new float4(offset, 0f) };
                    cmd.PushConstants(_layout, Stages, ByteSize.Zero, push);
                    drew = true;
                });
            }

            GpuTimers.End(cmd, span);
        }

        if (Vehicles is { } vehicles && casters.HasFlag(Casters.Trains))
        {
            var span = GpuTimers.Begin(cmd, $"{timed} trains");
            cmd.BindPipeline(VkPipelineBindPoint.Graphics, _vehicles);
            vehicles(cmd, InCascade, (offset, turn) =>
            {
                var push = new VehiclePush { Light = light, Offset = offset, Turn = new float4(turn.X, turn.Y, turn.Z, turn.W) };
                cmd.PushConstants(_layout, Stages, ByteSize.Zero, push);
                drew = true;
            });
            GpuTimers.End(cmd, span);
        }

        return drew;
    }

    /// The kinds of casters a draw takes: the ground, the models that stand still (signals and their bridges, signs, buildings, the
    /// crossings' still parts), plants, the models that move (crossing arms), trains.
    [Flags]
    private enum Casters { Ground = 1, Models = 2, Plants = 4, MovingModels = 8, Trains = 16 }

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
            still = cmd =>
            {
                _map.BeginLayer(cmd, c);
                DrawCasters(cmd, camera, c, true, stillCentre, right, up, sun, wide, seenTo, terrain, stillLight, Casters.Ground | Casters.Models);
                _map.EndLayer(cmd);
            };

            cache.Centre = (camera.X + drawn.X, camera.Y + drawn.Y, camera.Z + drawn.Z);
            cache.Radius = wide;
            cache.Texel = texel;
            cache.Sun = sun;
            cache.Map = _map;
            cache.Signature = HashCode.Combine(StillSignature(camera, drawn, wide, right, up, sun, terrain), ModelsVersion?.Invoke() ?? 0);
        }

        var (at, size) = (drawn, cache.Radius);
        var matrix = Matrix(at, right, up, sun, size);
        return (matrix, cache.Texel, cmd =>
        {
            still?.Invoke(cmd);
            _map.BeginLayer(cmd, Cascades + c);
            _moving[c] = DrawCasters(cmd, camera, c, false, at, right, up, sun, size, seenTo, null, matrix,
                Casters.Plants | Casters.MovingModels | Casters.Trains);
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
                DrawCasters(cmd, camera, c, true, keptCentre, right, up, sun, keptRadius, seenTo, terrain, keptLight,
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
            _moving[c] = DrawCasters(cmd, camera, c, false, at, right, up, sun, size, seenTo, null, matrix, Casters.MovingModels | Casters.Trains);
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
