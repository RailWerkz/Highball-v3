using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Highball.Sim;
using RailWerkz.Vulkan;

namespace Highball.World;

/// What drifts in the air round the camera (particles.vert, particles.frag): dust motes (pollen in summer) always, as many as the Particles
/// setting says, nearly invisible till they drift into a beam; and while it's falling, snowflakes (fluttering, streaming past at speed),
/// raindrops (streaks) or both for sleet, as many as Snow and rain says and the weather's rate. None is made or kept: each is placed by
/// its number in a box round the camera that wraps as it moves, carried by the weather's wind and falling at its own pace. Drawn over the
/// world's picture after it's drawn, each a soft capsule against its depth; its cost is the particles', whatever the map. And the chunks of
/// snow the plows fling (Exhaust.Chunks), each a lumpy ball of snow where it is, copied up each frame (UploadChunks); and after them the
/// leaves the trains lift (TrainLeaves), each a leaf tumbling where it is, or lying flat; and then the sparks and sand at locomotives'
/// wheels (RailEffects), each two vectors (where it is, and where it was a frame ago: drawn streaked between), a spark glowing.
public sealed unsafe class Particles : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public float4x4 ViewProjection;
        public float4 Origin, Motion, Look, Eye, Forward, Smoke, CabCentre, CabTurn, CabHalf;
    }

    /// How many motes each Particles level draws (Off first), and how many flakes or drops each Snow and rain level draws at the hardest.
    private static readonly int[] Motes = [0, 1500, 3000, 6000, 12000];
    private static readonly int[] Falling = [8000, 16000, 30000, 50000];

    private const VkShaderStageFlags Stages = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit;

    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;
    private VkDescriptorPool _pool;
    private VkDescriptorSet _set;
    private int _builtFor = -1;
    private StorageImage? _overFor;
    /// What's read for the exhaust before there's ever been any (Smoke.Over): never looked at, its patch none.
    private readonly StorageImage _noSmoke = new(1, 1, 1, VkFormat.R16G16SFloat, false, false, "particles.nosmoke");
    private readonly BufferEx _chunks;
    private readonly float4[] _chunkData = new float4[Carried];
    private int _chunkCount, _leafCount, _sparkCount, _grainCount;

    /// The most chunks, leaves, sparks and grains together (the last two two vectors each).
    private const int Carried = Exhaust.MaxChunks + TrainLeaves.MostLeaves + 2 * (RailEffects.MostSparks + RailEffects.MostGrains);
    private (double X, double Y, double Z)? _lastCamera;
    private float3 _eyeVelocity;

    public Particles()
    {
        var bindings = stackalloc VkDescriptorSetLayoutBinding[3];
        bindings[0] = new VkDescriptorSetLayoutBinding { Binding = 0, DescriptorType = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = VkShaderStageFlags.FragmentBit };
        bindings[1] = new VkDescriptorSetLayoutBinding { Binding = 1, DescriptorType = VkDescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = VkShaderStageFlags.VertexBit };
        bindings[2] = new VkDescriptorSetLayoutBinding { Binding = 2, DescriptorType = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = VkShaderStageFlags.FragmentBit };
        var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 3, Bindings = bindings };
        _setLayout = Gpu.Device.CreateDescriptorSetLayout(in info, Gpu.Device.VkAllocator);
        _layout = Pipelines.Layout(sizeof(Push), _setLayout, Sky.SetLayout, SunShadows.SetLayout, LocalLights.SetLayout);
        _chunks = Buffers.Create(Carried * sizeof(float4), VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.TransferDstBit, MemoryPreference.PreferGpu,
            "particles.chunks");
        using var vert = Shader.Load("particles.vert");
        using var frag = Shader.Load("particles.frag");
        _pipeline = Pipelines.Create(new PipelineDesc
        {
            Vertex = vert, Fragment = frag, Layout = _layout, Cull = VkCullModeFlags.None, DepthTest = false, DepthWrite = false, Blend = true,
            SingleSample = true, DepthFormat = VkFormat.Undefined,
        });
    }

    /// The set binding the world's depth and the exhaust over it: made again when the target is, or the exhaust's image.
    private void Build(RenderTarget target, StorageImage over)
    {
        if (_builtFor == target.Version && ReferenceEquals(_overFor, over))
            return;
        (_builtFor, _overFor) = (target.Version, over);
        var old = _pool;
        if (!old.IsNull())
            Gpu.Defer(() => Gpu.Device.DestroyDescriptorPool(old, Gpu.Device.VkAllocator));
        var sizes = stackalloc VkDescriptorPoolSize[2];
        sizes[0] = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 2 };
        sizes[1] = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 1 };
        var pool = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 2, PoolSizes = sizes };
        _pool = Gpu.Device.CreateDescriptorPool(in pool, Gpu.Device.VkAllocator);
        var layout = _setLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        _set = sets[0];
        var depth = new VkDescriptorImageInfo { Sampler = target.DepthSampler, ImageView = target.DepthView, ImageLayout = VkImageLayout.DepthStencilReadOnlyOptimal };
        var smoke = new VkDescriptorImageInfo { Sampler = over.Sampler, ImageView = over.View, ImageLayout = VkImageLayout.General };
        var chunks = new VkDescriptorBufferInfo { Buffer = _chunks.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(Carried * sizeof(float4)) };
        Gpu.Device.UpdateDescriptorSets(
        [
            new VkWriteDescriptorSet { DstSet = _set, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &depth },
            new VkWriteDescriptorSet { DstSet = _set, DstBinding = 1, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &chunks },
            new VkWriteDescriptorSet { DstSet = _set, DstBinding = 2, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &smoke },
        ], []);
    }

    /// How a chunk's fading is carried in its number (particles.vert): as many of these as sixteenths of it are gone.
    private const int FadeStep = 4096;

    /// The plows' chunks of thrown snow copied up for this frame (the route's metres, its origin tile given), each where it is relative to
    /// the camera, and its number and how big together (the number whole, with how faded in FadeSteps over it; the radius, always under
    /// a metre, its fraction). Outside any render pass, before Draw.
    public void UploadChunks(CommandBuffer cmd, Camera camera, Tile origin, IReadOnlyList<SnowChunk> chunks, IReadOnlyList<SnowChunk> leaves,
        IReadOnlyList<(SnowChunk Now, (double X, double Y, double Z) Was)> sparks, IReadOnlyList<(SnowChunk Now, (double X, double Y, double Z) Was)> grains)
    {
        _chunkCount = Math.Min(chunks.Count, Exhaust.MaxChunks);
        _leafCount = Math.Min(leaves.Count, TrainLeaves.MostLeaves);
        _sparkCount = Math.Min(sparks.Count, RailEffects.MostSparks);
        _grainCount = Math.Min(grains.Count, RailEffects.MostGrains);
        var all = _chunkCount + _leafCount + 2 * (_sparkCount + _grainCount);
        if (all == 0)
            return;
        var (ox, oz) = (origin.I * (double)Tiles.Size, -origin.J * (double)Tiles.Size);
        float4 Packed(SnowChunk c)
        {
            var faded = (int)MathF.Round((1f - Math.Clamp(c.Shows, 0f, 1f)) * 15f);
            return new float4((float)(c.X - ox - camera.X), (float)(c.Y - camera.Y), (float)(c.Z - oz - camera.Z),
                c.Seed + FadeStep * faded + Math.Min(c.Radius, 0.999f));
        }

        var at = 0;
        for (var i = 0; i < _chunkCount; i++)
            _chunkData[at++] = Packed(chunks[i]);
        for (var i = 0; i < _leafCount; i++)
            _chunkData[at++] = Packed(leaves[i]);
        foreach (var (list, count) in new[] { (sparks, _sparkCount), (grains, _grainCount) })
            for (var i = 0; i < count; i++)
            {
                var (now, was) = list[i];
                _chunkData[at++] = Packed(now);
                _chunkData[at++] = new float4((float)(was.X - ox - camera.X), (float)(was.Y - camera.Y), (float)(was.Z - oz - camera.Z), 0f);
            }

        var bytes = MemoryMarshal.AsBytes(_chunkData.AsSpan(0, all));
        for (var start = 0; start < bytes.Length; start += 65536)
            cmd.UpdateBuffer(_chunks.VkBuffer, ByteSize.Of(start), bytes.Slice(start, Math.Min(65536, bytes.Length - start)));
        var written = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.VertexShaderBit, VkDependencyFlags.None, [written], [], []);
    }

    /// Draws them over the picture (inside the target's blend pass, BeginBlend: its depth readable), the sky, shadows and lamps bound for
    /// them, each behind the exhaust laid over it before (smoke) dimmed by it, none inside the cab ridden in (cab); dt the frame's length
    /// (seconds), for how fast the camera's going (their streaks).
    public void Draw(CommandBuffer cmd, RenderTarget target, Camera camera, float aspect, Sky sky, SunShadows shadows, LocalLights lights, WeatherState weather,
        Smoke smoke, CabInside? cab, float dt)
    {
        var s = RailWerkz.Core.Settings.Settings.Current;
        if (_lastCamera is var (lx, ly, lz) && dt > 1e-4f)
        {
            var moved = new float3((float)(camera.X - lx), (float)(camera.Y - ly), (float)(camera.Z - lz)) * (1f / dt);
            // (A jump, the camera moved somewhere new, isn't speed.)
            _eyeVelocity = moved.X * moved.X + moved.Y * moved.Y + moved.Z * moved.Z > 200f * 200f ? default : _eyeVelocity + (moved - _eyeVelocity) * MathF.Min(dt * 8f, 1f);
        }

        _lastCamera = (camera.X, camera.Y, camera.Z);
        var motes = Motes[Math.Clamp(s.Particles, 0, Motes.Length - 1)];
        var falling = weather.Falling == Precipitation.None || s.Particles <= 0 ? 0
            : (int)(Falling[Math.Clamp(s.WeatherQuality, 0, Falling.Length - 1)] * Math.Clamp(weather.Rate, 0.1f, 1f));
        if (motes == 0 && falling == 0 && _chunkCount == 0 && _leafCount == 0 && _sparkCount == 0 && _grainCount == 0)
            return;

        Build(target, smoke.Over ?? _noSmoke);
        var smokeRect = smoke.Over is null ? default : smoke.OverRect;
        var (cabCentre, cabTurn, cabHalf) = cab?.Packed ?? default;
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 0, [_set], []);
        sky.Bind(cmd, _layout);
        shadows.Bind(cmd, _layout);
        lights.Bind(cmd, _layout, 3);
        var (windX, windZ) = weather.Wind;
        var wind = new float3((float)windX, 0f, (float)windZ);
        var clock = (float)(RailWerkz.Core.Time.Time.Now % 3600.0);
        void Kind(int count, float kind, float box, float3 drift, float radius, float streak, float flutter, int first = 0)
        {
            if (count <= 0)
                return;
            static float Wrap(double v, float box) => (float)(v - Math.Floor(v / box) * box);
            var push = new Push
            {
                ViewProjection = camera.JitteredViewProjection(aspect),
                Origin = new float4(Wrap(camera.X, box), Wrap(camera.Y, box), Wrap(camera.Z, box), box),
                Motion = new float4(drift, clock),
                Look = new float4(kind, radius, streak, flutter),
                Eye = new float4(_eyeVelocity, camera.Near),
                Forward = new float4(camera.Forward, 0f),
                Smoke = smokeRect,
                CabCentre = cabCentre,
                CabTurn = cabTurn,
                CabHalf = cabHalf,
            };
            cmd.PushConstants(_layout, Stages, ByteSize.Zero, push);
            cmd.Draw(6, count, 0, first);
        }

        // (Motes drift on the breeze, barely falling; pollen in summer's the same, more of it. Specks under a millimetre (drawn a pixel
        // big, as much fainter: particles.vert), not streaked as the eye goes by: streaked, they read as rain.)
        Kind(motes, 0f, 24f, wind * 0.6f + new float3(0f, -0.03f, 0f), 0.0006f, 0f, 0.25f);
        if (falling > 0)
        {
            if (weather.Snowing)
                Kind(weather.Falling == Precipitation.Sleet ? falling / 2 : falling, 1f, 36f, wind + new float3(0f, -1.1f, 0f), 0.008f, 1f / 90f, 0.35f);
            if (weather.Raining)
                Kind(weather.Falling == Precipitation.Sleet ? falling / 2 : falling, 2f, 30f, wind + new float3(0f, -7.5f, 0f), 0.0035f, 1f / 45f, 0f);
        }

        // (The chunks: each where it is (radius its own), streaked as the eye moves past them.)
        Kind(_chunkCount, 3f, 1f, default, 0f, 1f / 120f, 0f);
        // (The leaves after them, each where it is; its radius's place the leaf season (0 to 1), for their colours.)
        Kind(_leafCount, 4f, 1f, default, Highball.Sim.Weather.LeafSeason(Highball.Sim.Weather.Calendar().Day), 1f / 120f, 0f, _chunkCount);
        // (The sparks and grains, each two vectors from where they start (flutter's place): streaked along their own travel.)
        var pairs = _chunkCount + _leafCount;
        Kind(_sparkCount, 5f, 1f, default, 0f, 0f, pairs);
        Kind(_grainCount, 6f, 1f, default, 0f, 0f, pairs + 2 * _sparkCount);
    }

    public void Dispose()
    {
        var (pool, layout, setLayout) = (_pool, _layout, _setLayout);
        Pipelines.Destroy(_pipeline, default);
        var chunks = _chunks;
        Gpu.Defer(chunks.Dispose);
        var noSmoke = _noSmoke;
        Gpu.Defer(noSmoke.Dispose);
        Gpu.Defer(() =>
        {
            if (!pool.IsNull())
                Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyPipelineLayout(layout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(setLayout, Gpu.Device.VkAllocator);
        });
    }
}
