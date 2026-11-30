using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Core.Time;
using RailWerkz.Vulkan;

namespace Highball.World;

/// Engines' exhaust drawn (Exhaust's plumes): their smoke, and the shimmer of the hot air over their stacks, both marched through as a
/// volume against the world's depth (smoke_march.comp), at a share of the screen's size the finer of the Volumetric exhaust smoke and
/// Volumetric heat blur settings picks, and on the higher settings one pixel of each 2 x 2 block a frame. Each frame the plumes'
/// capsules are sorted into tiles of the screen, so a pixel only looks at those its tile's crossed by. What's marched is settled with
/// last frame's, found where it was (smoke_resolve.comp), as the clouds are: the march's noise averages out, the blocks fill in. Then,
/// at the full size, over just the patch of the picture the exhaust may cover, what's behind the hot air is read from where it bends it
/// and the smoke laid over that (smoke_apply.comp), and that put back over the picture (smoke_composite.frag), before temporal
/// anti-aliasing. The cost is the exhaust on screen only, wherever on the map it is.
public sealed unsafe class Smoke : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Uniforms
    {
        public float4 Right;    // right * tan(half fov x)
        public float4 Up;       // up * tan(half fov y)
        public float4 Forward;  // w: the near distance
        public float4 Sun;
        public float4 SunColor;
        public float4 SkyTop;
        public float4 SkyLow;
        public float4 Noise;    // xyz: the camera's place in the noise (wrapped); w: noise tiles per metre
        public float4 Info;     // segments, tiles across, tiles down, seconds
        public float4 Quality;  // steps, 1 where the heat bends the light, 1 where its stirring has its finer ripple, picture pixels a side per march pixel
        public float4 Jitter;   // xy: the world's jitter (clip space); zw: the picture's size
        public float4 Rect;     // the picture's pixels the exhaust may cover: x, y, width, height
        public float4 Frame;    // x: frames drawn; y: the march's block (n x n pixels, one marched a frame); z: 1 where last frame's can be used
        public float4x4 PreviousViewProjection;
        public float4 Moved;    // how far the camera's moved since last frame
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuSegment
    {
        public float4 A;    // one end relative to the camera; its radius
        public float4 B;    // the other
        public float4 Look; // density, soot, age, billow
        public float4 Heat; // x: how hot
    }

    /// The quality levels, Low to Ultra: the smoke's (the Volumetric exhaust smoke setting's: the picture's pixels a side for each marched
    /// one, the most steps through it, and the march's block: 1 every pixel a frame, 2 one of each 2 x 2), and the heat's (the Volumetric heat blur setting's: the pixels a side, how far off it shows,
    /// and whether its stirring has its finer ripple). The march goes at the finer of the two.
    private static readonly (int Scale, int Steps, int Block)[] SmokeLevels = [(4, 16, 1), (2, 24, 2), (2, 32, 2), (1, 40, 2)];
    private static readonly (int Scale, float Reach, bool Ripple)[] HeatLevels = [(4, 150f, false), (2, 300f, true), (2, 600f, true), (1, 600f, true)];

    public const int MaxSegments = Exhaust.MaxPuffs;
    private const int TilesX = 48;
    private const int TilesY = 27;

    /// The most capsules one tile lists: the thickest, so where old, spread-out, faint smoke crowds a tile, the dense fresh plume is
    /// never what's left out.
    private const int PerTile = 256;
    private const int MaxIndices = TilesX * TilesY * PerTile;

    /// The noise's tile, in metres; the camera's place in it wraps at a whole number of them so it stays precise.
    private const double NoiseTile = 2.5;
    private const double NoiseWrap = NoiseTile * 100.0;

    /// How far off smoke's drawn (metres).
    private const float SmokeReach = 3000f;

    private readonly VkDescriptorSetLayout _marchSetLayout, _resolveSetLayout, _applySetLayout, _compositeSetLayout;
    private readonly VkPipelineLayout _marchLayout, _resolveLayout, _applyLayout, _compositeLayout;
    private readonly VkPipeline _march, _resolve, _apply, _composite;
    private readonly BufferEx _uniforms, _segments, _tiles, _indices;
    private readonly GpuSegment[] _gpu = new GpuSegment[MaxSegments];
    private readonly uint[] _tileRanges = new uint[TilesX * TilesY * 2];
    private readonly uint[] _list = new uint[MaxIndices];
    private readonly List<int>[] _binned = [.. Enumerable.Range(0, TilesX * TilesY).Select(_ => new List<int>())];
    private readonly float[] _thickness = new float[MaxSegments];
    private readonly (int X0, int Y0, int X1, int Y1)[] _covers = new (int, int, int, int)[MaxSegments];
    private readonly int[] _thickest = new int[MaxSegments];
    private readonly Comparer<int> _thickerFirst;
    /// What the march writes (its marched pixels'), the settled picture and its smoke's distance (this frame's and last's, taking turns),
    /// how far ahead the world is and how far the heat bends at each of its pixels, and what the apply pass makes at the full size.
    private StorageImage? _fresh, _freshBend, _along, _bend, _picture;
    private readonly StorageImage?[] _settled = new StorageImage?[2], _distance = new StorageImage?[2];
    private VkDescriptorPool _pool;
    private VkDescriptorSet _marchSet, _compositeSet;
    private readonly VkDescriptorSet[] _resolveSets = new VkDescriptorSet[2], _applySets = new VkDescriptorSet[2];
    private (int Version, int Scale) _built = (-1, -1);

    /// The reactive image the apply passes mark (MotionVectors.Reactive), as their sets have it: written again when it's a new one.
    private StorageImage? _reactiveOf;
    private int _count, _frame, _current;

    /// Where the camera was and how it looked last frame, and whether the exhaust was drawn then (else there's nothing to take from it).
    private float4x4 _previousViewProjection;
    private (double X, double Y, double Z) _previousCamera;
    private bool _drawnLast;

    /// The picture's pixels the exhaust may cover this frame (x, y, width, height).
    private (int X, int Y, int Width, int Height) _rect;

    public Smoke()
    {
        _thickerFirst = Comparer<int>.Create((p, q) => _thickness[q].CompareTo(_thickness[p]));
        const VkDescriptorType storage = VkDescriptorType.StorageBuffer, image = VkDescriptorType.StorageImage, sampled = VkDescriptorType.CombinedImageSampler,
            uniform = VkDescriptorType.UniformBuffer;
        _marchSetLayout = SetLayout(VkShaderStageFlags.ComputeBit, uniform, storage, storage, storage, image, image, sampled, sampled);
        _resolveSetLayout = SetLayout(VkShaderStageFlags.ComputeBit, uniform, image, image, sampled, sampled, sampled, image, image, image, image);
        _applySetLayout = SetLayout(VkShaderStageFlags.ComputeBit, uniform, sampled, sampled, sampled, sampled, sampled, image, image);
        _compositeSetLayout = SetLayout(VkShaderStageFlags.FragmentBit, sampled);
        _marchLayout = Pipelines.Layout(0, _marchSetLayout);
        _resolveLayout = Pipelines.Layout(0, _resolveSetLayout);
        _applyLayout = Pipelines.Layout(0, _applySetLayout);
        _compositeLayout = Pipelines.Layout(0, _compositeSetLayout);
        using (var march = Shader.Load("smoke_march.comp"))
            _march = Pipelines.CreateCompute(march, _marchLayout);
        using (var resolve = Shader.Load("smoke_resolve.comp"))
            _resolve = Pipelines.CreateCompute(resolve, _resolveLayout);
        using (var apply = Shader.Load("smoke_apply.comp"))
            _apply = Pipelines.CreateCompute(apply, _applyLayout);
        using var vertex = Shader.Load("fullscreen.vert");
        using var fragment = Shader.Load("smoke_composite.frag");
        _composite = Pipelines.Create(new PipelineDesc
        {
            Vertex = vertex, Fragment = fragment, Layout = _compositeLayout, Cull = VkCullModeFlags.None, DepthTest = false, DepthWrite = false, Blend = true,
            SingleSample = true, DepthFormat = VkFormat.Undefined,
        });
        var transfer = VkBufferUsageFlags.TransferDstBit;
        _uniforms = Buffers.Create(sizeof(Uniforms), VkBufferUsageFlags.UniformBufferBit | transfer, MemoryPreference.PreferGpu, "smoke.uniforms");
        _segments = Buffers.Create(MaxSegments * sizeof(GpuSegment), VkBufferUsageFlags.StorageBufferBit | transfer, MemoryPreference.PreferGpu, "smoke.segments");
        _tiles = Buffers.Create(_tileRanges.Length * sizeof(uint), VkBufferUsageFlags.StorageBufferBit | transfer, MemoryPreference.PreferGpu, "smoke.tiles");
        _indices = Buffers.Create(MaxIndices * sizeof(uint), VkBufferUsageFlags.StorageBufferBit | transfer, MemoryPreference.PreferGpu, "smoke.indices");
    }

    private static VkDescriptorSetLayout SetLayout(VkShaderStageFlags stage, params VkDescriptorType[] types)
    {
        var bindings = stackalloc VkDescriptorSetLayoutBinding[types.Length];
        for (var i = 0; i < types.Length; i++)
            bindings[i] = new VkDescriptorSetLayoutBinding { Binding = i, DescriptorType = types[i], DescriptorCount = 1, StageFlags = stage };
        var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = types.Length, Bindings = bindings };
        return Gpu.Device.CreateDescriptorSetLayout(in info, Gpu.Device.VkAllocator);
    }

    private VkDescriptorSet Allocate(VkDescriptorSetLayout layout)
    {
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        return sets[0];
    }

    private static (int Scale, int Steps, int Block) Smoky => SmokeLevels[Math.Clamp(RailWerkz.Core.Settings.Settings.Current.SmokeQuality, 0, SmokeLevels.Length - 1)];
    private static (int Scale, float Reach, bool Ripple) Hot => HeatLevels[Math.Clamp(RailWerkz.Core.Settings.Settings.Current.HeatBlurQuality, 0, HeatLevels.Length - 1)];
    private static int Scale => Math.Min(Smoky.Scale, Hot.Scale);

    /// The images the march, the settling and the apply pass write, and the sets that bind them, made again when the picture's size or the
    /// march's scale changes. Whether they were (so there's no last frame to take from).
    private bool Build(RenderTarget target, Clouds clouds)
    {
        var scale = Scale;
        if (_built == (target.Version, scale) && _fresh is not null)
            return false;

        _built = (target.Version, scale);
        var oldPool = _pool;
        if (!oldPool.IsNull())
            Gpu.Defer(() => Gpu.Device.DestroyDescriptorPool(oldPool, Gpu.Device.VkAllocator));
        Release();

        var (w, h) = (Math.Max(1, target.Size.X / scale), Math.Max(1, target.Size.Y / scale));
        StorageImage Make(VkFormat format, string name) => new(w, h, 1, format, false, false, name);
        _fresh = Make(VkFormat.R16G16B16A16SFloat, "smoke.fresh");
        _freshBend = Make(VkFormat.R16G16B16A16SFloat, "smoke.fresh.bend");
        _along = Make(VkFormat.R32SFloat, "smoke.along");
        _bend = Make(VkFormat.R16G16B16A16SFloat, "smoke.bend");
        for (var k = 0; k < 2; k++)
        {
            _settled[k] = Make(VkFormat.R16G16B16A16SFloat, "smoke.settled");
            _distance[k] = Make(VkFormat.R32SFloat, "smoke.distance");
        }

        _picture = new StorageImage(Math.Max(1, target.Size.X), Math.Max(1, target.Size.Y), 1, VkFormat.R16G16B16A16SFloat, false, false, "smoke.picture");

        var sizes = stackalloc VkDescriptorPoolSize[4];
        sizes[0] = new VkDescriptorPoolSize { Type = VkDescriptorType.UniformBuffer, DescriptorCount = 5 };
        sizes[1] = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 3 };
        sizes[2] = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 18 };
        sizes[3] = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 19 };
        var pool = new VkDescriptorPoolCreateInfo { MaxSets = 6, PoolSizeCount = 4, PoolSizes = sizes };
        _pool = Gpu.Device.CreateDescriptorPool(in pool, Gpu.Device.VkAllocator);
        (_marchSet, _compositeSet) = (Allocate(_marchSetLayout), Allocate(_compositeSetLayout));
        for (var k = 0; k < 2; k++)
            (_resolveSets[k], _applySets[k]) = (Allocate(_resolveSetLayout), Allocate(_applySetLayout));

        var uniforms = new VkDescriptorBufferInfo { Buffer = _uniforms.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(sizeof(Uniforms)) };
        var segments = new VkDescriptorBufferInfo { Buffer = _segments.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(MaxSegments * sizeof(GpuSegment)) };
        var tiles = new VkDescriptorBufferInfo { Buffer = _tiles.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(_tileRanges.Length * sizeof(uint)) };
        var indices = new VkDescriptorBufferInfo { Buffer = _indices.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(MaxIndices * sizeof(uint)) };
        var depth = new VkDescriptorImageInfo { Sampler = target.DepthSampler, ImageView = target.DepthView, ImageLayout = VkImageLayout.DepthStencilReadOnlyOptimal };
        var scene = new VkDescriptorImageInfo { Sampler = target.Sampler, ImageView = target.ColorView, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var noise = new VkDescriptorImageInfo { Sampler = clouds.Noise.Sampler, ImageView = clouds.Noise.View, ImageLayout = VkImageLayout.General };
        Write(_marchSet, 0, &uniforms);
        Write(_marchSet, 1, &segments, VkDescriptorType.StorageBuffer);
        Write(_marchSet, 2, &tiles, VkDescriptorType.StorageBuffer);
        Write(_marchSet, 3, &indices, VkDescriptorType.StorageBuffer);
        Write(_marchSet, 4, Written(_fresh));
        Write(_marchSet, 5, Written(_freshBend));
        Write(_marchSet, 6, depth);
        Write(_marchSet, 7, noise);
        for (var k = 0; k < 2; k++)
        {
            // (Settling k reads what settling 1 - k wrote, last frame; the apply pass after it, what it wrote.)
            var (set, apply) = (_resolveSets[k], _applySets[k]);
            Write(set, 0, &uniforms);
            Write(set, 1, Written(_fresh));
            Write(set, 2, Written(_freshBend));
            Write(set, 3, Read(_settled[1 - k]!));
            Write(set, 4, Read(_distance[1 - k]!));
            Write(set, 5, depth);
            Write(set, 6, Written(_settled[k]!));
            Write(set, 7, Written(_distance[k]!));
            Write(set, 8, Written(_along));
            Write(set, 9, Written(_bend));
            Write(apply, 0, &uniforms);
            Write(apply, 1, Read(_settled[k]!));
            Write(apply, 2, Read(_along));
            Write(apply, 3, Read(_bend));
            Write(apply, 4, depth);
            Write(apply, 5, scene);
            Write(apply, 6, Written(_picture));
            _reactiveOf = null;
        }

        Write(_compositeSet, 0, Read(_picture));
        return true;
    }

    private static VkDescriptorImageInfo Written(StorageImage image) => new() { ImageView = image.View, ImageLayout = VkImageLayout.General };
    private static VkDescriptorImageInfo Read(StorageImage image) => new() { Sampler = image.Sampler, ImageView = image.View, ImageLayout = VkImageLayout.General };

    /// One binding of a set: an image (a storage image where it has no sampler, else sampled), or a buffer.
    private static void Write(VkDescriptorSet set, int binding, VkDescriptorImageInfo image)
    {
        var type = image.Sampler.IsNull() ? VkDescriptorType.StorageImage : VkDescriptorType.CombinedImageSampler;
        Gpu.Device.UpdateDescriptorSets([new VkWriteDescriptorSet { DstSet = set, DstBinding = binding, DescriptorCount = 1, DescriptorType = type, ImageInfo = &image }], []);
    }

    private static void Write(VkDescriptorSet set, int binding, VkDescriptorBufferInfo* buffer, VkDescriptorType type = VkDescriptorType.UniformBuffer) =>
        Gpu.Device.UpdateDescriptorSets([new VkWriteDescriptorSet { DstSet = set, DstBinding = binding, DescriptorCount = 1, DescriptorType = type, BufferInfo = buffer }], []);

    private void Release()
    {
        foreach (var image in (ReadOnlySpan<StorageImage?>)[_fresh, _freshBend, _along, _bend, _picture, _settled[0], _settled[1], _distance[0], _distance[1]])
            image?.Dispose();
    }

    /// Sorts this frame's capsules into the screen's tiles (those in front, near enough and thick or hot enough to show), thickest first
    /// in every tile, and writes them, with where the camera is, for the march; and the patch of the picture they may cover. The plumes
    /// are in the route's metres, the camera's from the terrain's origin tile. Outside any render pass, before the world's drawn (its
    /// target sized for this frame).
    public void Upload(CommandBuffer cmd, Camera camera, float aspect, RenderTarget target, Clouds clouds, Tile origin, IReadOnlyList<SmokeSegment> segments, Sky sky)
    {
        // (Where the camera was last frame, and whether there's a last frame to take from: the exhaust drawn then, into these images.)
        var (previousViewProjection, previousCamera, drawnLast) = (_previousViewProjection, _previousCamera, _drawnLast);
        (_previousViewProjection, _previousCamera, _drawnLast) = (camera.ViewProjection(aspect), (camera.X, camera.Y, camera.Z), false);
        var size = target.Size;
        var (right, up, forward) = (camera.Right, camera.Up, camera.Forward);
        var tanY = MathF.Tan(camera.FieldOfView * 0.5f);
        var tanX = tanY * aspect;
        var (smoky, hot) = (Smoky, Hot);
        var (ox, oz) = (origin.I * (double)Tiles.Size, -origin.J * (double)Tiles.Size);
        foreach (var list in _binned)
            list.Clear();

        _count = 0;
        var (tx0, ty0, tx1, ty1) = (TilesX, TilesY, -1, -1);
        for (var i = 0; i < segments.Count && _count < MaxSegments; i++)
        {
            var s = segments[i];
            var a = new float3((float)(s.AX - ox - camera.X), (float)(s.AY - camera.Y), (float)(s.AZ - oz - camera.Z));
            var b = new float3((float)(s.BX - ox - camera.X), (float)(s.BY - camera.Y), (float)(s.BZ - oz - camera.Z));
            var centre = (a + b) * 0.5f;
            var half = b - a;
            var reach = 0.5f * MathF.Sqrt(Dot(half, half)) + MathF.Max(s.RadiusA, s.RadiusB);
            var ahead = Dot(centre, forward);
            var distance = MathF.Sqrt(Dot(centre, centre));
            var heat = distance < hot.Reach ? s.Heat : 0f;
            if (ahead + reach < camera.Near || distance > SmokeReach || s.Density * MathF.Max(s.RadiusA, s.RadiusB) < 0.004f && heat < 0.01f)
                continue;

            // The tiles its bounding ball covers (all, with the camera in it or right by it), and a tile more each way, so nothing's
            // clipped along a tile's edge.
            int x0 = 0, x1 = TilesX - 1, y0 = 0, y1 = TilesY - 1;
            if (ahead - reach > camera.Near * 2f)
            {
                // (Generous: a ball off to the side of the view is drawn stretched, wider than its outline at the middle.)
                var spread = reach / MathF.Sqrt(MathF.Max(ahead * ahead - reach * reach, 1e-4f)) * 1.6f;
                var (sx, sy) = (Dot(centre, right) / (ahead * tanX), Dot(centre, up) / (ahead * tanY));
                var (rx, ry) = (spread / tanX, spread / tanY);
                if (sx + rx < -1f || sx - rx > 1f || sy + ry < -1f || sy - ry > 1f)
                    continue;
                x0 = Math.Clamp((int)MathF.Floor((sx - rx + 1f) * 0.5f * TilesX) - 1, 0, TilesX - 1);
                x1 = Math.Clamp((int)MathF.Floor((sx + rx + 1f) * 0.5f * TilesX) + 1, 0, TilesX - 1);
                y0 = Math.Clamp((int)MathF.Floor((1f - (sy + ry)) * 0.5f * TilesY) - 1, 0, TilesY - 1);
                y1 = Math.Clamp((int)MathF.Floor((1f - (sy - ry)) * 0.5f * TilesY) + 1, 0, TilesY - 1);
            }

            var index = _count++;
            _thickness[index] = (s.Density + heat * 0.05f) * MathF.Max(s.RadiusA, s.RadiusB);
            _gpu[index] = new GpuSegment
            {
                A = new float4(a, s.RadiusA),
                B = new float4(b, s.RadiusB),
                Look = new float4(s.Density, s.Soot, s.Age, s.Billow),
                Heat = new float4(heat, 0f, 0f, 0f),
            };
            _covers[index] = (x0, y0, x1, y1);
            (tx0, ty0, tx1, ty1) = (Math.Min(tx0, x0), Math.Min(ty0, y0), Math.Max(tx1, x1), Math.Max(ty1, y1));
        }

        if (_count == 0)
            return;
        var usable = !Build(target, clouds) && drawnLast;
        _drawnLast = true;

        // (Into the tiles thickest first, so each tile's list is too: the march keeps the first it can, a tile the first PerTile.)
        for (var k = 0; k < _count; k++)
            _thickest[k] = k;
        Array.Sort(_thickest, 0, _count, _thickerFirst);
        for (var k = 0; k < _count; k++)
        {
            var index = _thickest[k];
            var (x0, y0, x1, y1) = _covers[index];
            for (var y = y0; y <= y1; y++)
                for (var x = x0; x <= x1; x++)
                    _binned[y * TilesX + x].Add(index);
        }

        var used = 0;
        for (var t = 0; t < _binned.Length; t++)
        {
            var list = _binned[t];
            var n = Math.Min(list.Count, PerTile);
            for (var k = 0; k < n; k++)
                _list[used + k] = (uint)list[k];
            _tileRanges[t * 2] = (uint)used;
            _tileRanges[t * 2 + 1] = (uint)n;
            used += n;
        }

        // (The patch: the tiles used, in the picture's pixels.)
        var (px0, py0) = (tx0 * size.X / TilesX, ty0 * size.Y / TilesY);
        var (px1, py1) = ((tx1 + 1) * size.X / TilesX, (ty1 + 1) * size.Y / TilesY);
        _rect = (px0, py0, Math.Max(px1 - px0, 1), Math.Max(py1 - py0, 1));

        static float Wrap(double v) => (float)((v - Math.Floor(v / NoiseWrap) * NoiseWrap) / NoiseTile);
        var uniforms = new Uniforms
        {
            Right = new float4(right * tanX, 0f),
            Up = new float4(up * tanY, 0f),
            Forward = new float4(forward, camera.Near),
            Sun = new float4(sky.SunDirection, 0f),
            SunColor = new float4(sky.SunColor, 0f),
            SkyTop = new float4(sky.Zenith, 0f),
            SkyLow = new float4(sky.Horizon, 0f),
            Noise = new float4(Wrap(camera.X + ox), Wrap(camera.Y), Wrap(camera.Z + oz), (float)(1.0 / NoiseTile)),
            Info = new float4(_count, TilesX, TilesY, (float)(Time.Now % 1000.0)),
            Quality = new float4(smoky.Steps, 1f, hot.Ripple ? 1f : 0f, Scale),
            Jitter = new float4(camera.Jitter.X, camera.Jitter.Y, size.X, size.Y),
            Rect = new float4(_rect.X, _rect.Y, _rect.Width, _rect.Height),
            Frame = new float4(_frame++ % 4096, smoky.Block, usable ? 1f : 0f, 0f),
            PreviousViewProjection = previousViewProjection,
            Moved = new float4((float)(camera.X - previousCamera.X), (float)(camera.Y - previousCamera.Y), (float)(camera.Z - previousCamera.Z), 0f),
        };
        cmd.UpdateBuffer(_uniforms.VkBuffer, ByteSize.Zero, MemoryMarshal.AsBytes(new ReadOnlySpan<Uniforms>(in uniforms)));
        Write(cmd, _segments, MemoryMarshal.AsBytes(_gpu.AsSpan(0, _count)));
        Write(cmd, _tiles, MemoryMarshal.AsBytes(_tileRanges.AsSpan()));
        Write(cmd, _indices, MemoryMarshal.AsBytes(_list.AsSpan(0, Math.Max(used, 1))));
        var written = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.UniformReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [written], [], []);
    }

    /// A buffer update carries 64 KB at most: more goes in several.
    private static void Write(CommandBuffer cmd, BufferEx buffer, ReadOnlySpan<byte> bytes)
    {
        for (var start = 0; start < bytes.Length; start += 65536)
            cmd.UpdateBuffer(buffer.VkBuffer, ByteSize.Of(start), bytes.Slice(start, Math.Min(65536, bytes.Length - start)));
    }

    /// Whether there's exhaust to draw this frame.
    public bool Any => _count > 0;

    /// Marches the exhaust, settles it with last frame's, and works out the patch of the picture it covers, marking it in the reactive
    /// image (its history not to be trusted). Outside any render pass, the world (and what's laid over it before, the clouds) finished
    /// and readable.
    public void March(CommandBuffer cmd, StorageImage reactive)
    {
        if (_count == 0)
            return;

        // (A new reactive image only comes with the target made again, the GPU waited on: its sets written to it now.)
        if (!ReferenceEquals(reactive, _reactiveOf))
        {
            foreach (var apply in _applySets)
                Write(apply, 7, Written(reactive));
            _reactiveOf = reactive;
        }

        // (The world's picture and depth written, and last frame's apply and composite done reading what's about to be written over.)
        var before = new VkMemoryBarrier
        {
            SrcAccessMask = VkAccessFlags.ColorAttachmentWriteBit | VkAccessFlags.DepthStencilAttachmentWriteBit | VkAccessFlags.ShaderReadBit,
            DstAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit,
        };
        cmd.PipelineBarrier(VkPipelineStageFlags.ColorAttachmentOutputBit | VkPipelineStageFlags.LateFragmentTestsBit | VkPipelineStageFlags.FragmentShaderBit
            | VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [before], [], []);
        var (w, h, n) = (_fresh!.Width, _fresh.Height, Smoky.Block);
        var done = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit };
        cmd.BindPipeline(VkPipelineBindPoint.Compute, _march);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, _marchLayout, 0, [_marchSet], []);
        cmd.Dispatch(((w + n - 1) / n + 7) / 8, ((h + n - 1) / n + 7) / 8, 1);
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [done], [], []);
        cmd.BindPipeline(VkPipelineBindPoint.Compute, _resolve);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, _resolveLayout, 0, [_resolveSets[_current]], []);
        cmd.Dispatch((w + 7) / 8, (h + 7) / 8, 1);
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [done], [], []);
        cmd.BindPipeline(VkPipelineBindPoint.Compute, _apply);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, _applyLayout, 0, [_applySets[_current]], []);
        cmd.Dispatch((_rect.Width + 7) / 8, (_rect.Height + 7) / 8, 1);
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.FragmentShaderBit, VkDependencyFlags.None, [done], [], []);
        // (Next frame settles over what this one did.)
        _current = 1 - _current;
    }

    /// Puts what the apply pass made over the picture, over its patch alone. Inside a pass drawing over the world's resolved picture
    /// (RenderTarget.BeginBlend); the whole target's viewport and scissor left set after.
    public void Composite(CommandBuffer cmd, int2 size)
    {
        if (_count == 0 || _picture is null)
            return;

        cmd.SetScissor(0, [new VkRect2D { Offset = new VkOffset2D { X = _rect.X, Y = _rect.Y }, Extent = new VkExtent2D { Width = _rect.Width, Height = _rect.Height } }]);
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _composite);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, _compositeLayout, 0, [_compositeSet], []);
        cmd.Draw(3, 1, 0, 0);
        Pipelines.SetViewport(cmd, size);
    }

    private static float Dot(float3 a, float3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    public void Dispose()
    {
        var pool = _pool;
        Release();
        var (marchLayout, resolveLayout, applyLayout, compositeLayout) = (_marchLayout, _resolveLayout, _applyLayout, _compositeLayout);
        var (marchSetLayout, resolveSetLayout, applySetLayout, compositeSetLayout) = (_marchSetLayout, _resolveSetLayout, _applySetLayout, _compositeSetLayout);
        Pipelines.Destroy(_march, default);
        Pipelines.Destroy(_resolve, default);
        Pipelines.Destroy(_apply, default);
        Pipelines.Destroy(_composite, default);
        var (uniforms, segments, tiles, indices) = (_uniforms, _segments, _tiles, _indices);
        Gpu.Defer(() =>
        {
            uniforms.Dispose();
            segments.Dispose();
            tiles.Dispose();
            indices.Dispose();
            if (!pool.IsNull())
                Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyPipelineLayout(marchLayout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyPipelineLayout(resolveLayout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyPipelineLayout(applyLayout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyPipelineLayout(compositeLayout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(marchSetLayout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(resolveSetLayout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(applySetLayout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(compositeSetLayout, Gpu.Device.VkAllocator);
        });
    }
}
