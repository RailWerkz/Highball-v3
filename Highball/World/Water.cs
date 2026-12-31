using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Highball.Sim;
using RailWerkz.Vulkan;

namespace Highball.World;

/// Lakes and rivers (water.vert, water.frag): surfaces at their levels, drawn over the world's picture with waves, the sky's reflection,
/// what's under them showing through as deep as they are, rain's rings, and ice once the weather's been freezing long enough.
///
/// Where the water is and its level: WaterSurface, worked out per tile from it and the tiles round it, in the background, only for tiles
/// within Reach of the camera, and let go beyond it: nothing kept for the rest of the map. Where the ground rises over the level at the
/// shore, the ground hides the water (its depth, read as it's drawn), so the shoreline follows the ground, finer than the cells.
/// Off with Water quality Off. Low: a few Gerstner waves, the sky reflected. Medium: KSA's FFT waves (WaterWaves, 128 texels a side), the
/// world reflected. High: the FFT at 256, reflections marched further. Before it's drawn (Prepare) the picture's copied, for what's under
/// it (seen bent through it) and what it reflects, and the waves worked out: nothing of it kept for the rest of the map.
public sealed unsafe class Water : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public float4x4 ViewProjection;
        public float4 Offset, Camera, Sun, Look;
    }

    /// How many tiles each way from the camera's have their water made, and beyond how many it's let go.
    private const int Reach = 2, LetGo = 3;

    /// How many Gerstner waves each Water quality draws (Off first: Medium and High have the FFT's instead), the FFT's texels a side,
    /// and how many steps the reflected rays march.
    private static readonly float[] WaveCounts = [0f, 6f, 0f, 0f];
    private static readonly int[] WaveTexels = [0, 0, 128, 256];
    private static readonly int[] ReflectionSteps = [0, 0, 16, 32];


    [StructLayout(LayoutKind.Sequential)]
    private struct Uniforms
    {
        public float4 Right, Up, Waves, Cascades;
    }

    private const VkShaderStageFlags Stages = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit;

    private sealed class TileWater
    {
        public Task<float[]>? Building;
        public BufferEx? Vertices;
        public int Count;
        public int DrawableFrom;

        /// What it was, drawn until the new one's copied up.
        public (BufferEx Vertices, int Count)? Last;

        /// Which of the tiles round it were in as it was last made (a bit each): made again when more are.
        public int With;

        /// The water of it or of a tile round it has been fetched again: to be made again.
        public bool Stale;

        /// What's drawn of it on a frame: its triangles once they're copied up, till then what it was.
        public (BufferEx Vertices, int Count)? Drawn(int frame) => Vertices is { } own && frame >= DrawableFrom ? (own, Count) : Last;
    }

    private readonly Dictionary<Tile, TileWater> _tiles = [];
    private readonly System.Collections.Concurrent.ConcurrentQueue<Tile> _forgotten = new();

    /// A tile of the route whose water's been fetched again (its Water.bin written): made again when it's next near.
    public void Forget(Tile routeTile) => _forgotten.Enqueue(routeTile);
    private readonly WaterWaves _waves = new();
    private readonly BufferEx _uniforms;
    private readonly VkDescriptorSetLayout _copySetLayout;
    private readonly VkPipelineLayout _copyLayout;
    private readonly VkPipeline _copy;
    private VkDescriptorSet _copySet;
    private StorageImage? _picture, _bed;
    private bool _prepared;
    private int _wavesFor = -1;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;
    private VkDescriptorPool _pool;
    private VkDescriptorSet _set;
    private int _builtFor = -1, _frame;
    /// How frozen over it is (0 open to 1 ice), from the weather's ice (WeatherState.Ice: the host's, so every player sees the same).
    private double _frozen;

    public Water()
    {
        // (0 the world's depth, 1 the picture copied, 2 and 3 the waves' slopes and shading (a cascade each), 4 the uniforms.)
        var bindings = stackalloc VkDescriptorSetLayoutBinding[5];
        const VkDescriptorType sampled = VkDescriptorType.CombinedImageSampler;
        bindings[0] = new VkDescriptorSetLayoutBinding { Binding = 0, DescriptorType = sampled, DescriptorCount = 1, StageFlags = VkShaderStageFlags.FragmentBit };
        bindings[1] = new VkDescriptorSetLayoutBinding { Binding = 1, DescriptorType = sampled, DescriptorCount = 1, StageFlags = VkShaderStageFlags.FragmentBit };
        bindings[2] = new VkDescriptorSetLayoutBinding { Binding = 2, DescriptorType = sampled, DescriptorCount = WaterWaves.Cascades, StageFlags = VkShaderStageFlags.FragmentBit };
        bindings[3] = new VkDescriptorSetLayoutBinding { Binding = 3, DescriptorType = sampled, DescriptorCount = WaterWaves.Cascades, StageFlags = VkShaderStageFlags.FragmentBit };
        bindings[4] = new VkDescriptorSetLayoutBinding { Binding = 4, DescriptorType = VkDescriptorType.UniformBuffer, DescriptorCount = 1, StageFlags = VkShaderStageFlags.FragmentBit };
        var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 5, Bindings = bindings };
        _setLayout = Gpu.Device.CreateDescriptorSetLayout(in info, Gpu.Device.VkAllocator);
        _uniforms = Buffers.Create(sizeof(Uniforms), VkBufferUsageFlags.UniformBufferBit | VkBufferUsageFlags.TransferDstBit, MemoryPreference.PreferGpu, "water.uniforms");

        // (The copy's: 0 the picture, 1 its copy, 2 the world's depth, 3 its copy, what's under the water.)
        var copyBindings = stackalloc VkDescriptorSetLayoutBinding[4];
        copyBindings[0] = new VkDescriptorSetLayoutBinding { Binding = 0, DescriptorType = sampled, DescriptorCount = 1, StageFlags = VkShaderStageFlags.ComputeBit };
        copyBindings[1] = new VkDescriptorSetLayoutBinding { Binding = 1, DescriptorType = VkDescriptorType.StorageImage, DescriptorCount = 1, StageFlags = VkShaderStageFlags.ComputeBit };
        copyBindings[2] = new VkDescriptorSetLayoutBinding { Binding = 2, DescriptorType = sampled, DescriptorCount = 1, StageFlags = VkShaderStageFlags.ComputeBit };
        copyBindings[3] = new VkDescriptorSetLayoutBinding { Binding = 3, DescriptorType = VkDescriptorType.StorageImage, DescriptorCount = 1, StageFlags = VkShaderStageFlags.ComputeBit };
        var copyInfo = new VkDescriptorSetLayoutCreateInfo { BindingCount = 4, Bindings = copyBindings };
        _copySetLayout = Gpu.Device.CreateDescriptorSetLayout(in copyInfo, Gpu.Device.VkAllocator);
        _copyLayout = Pipelines.Layout(0, _copySetLayout);
        using (var copy = Shader.Load("water_copy.comp"))
            _copy = Pipelines.CreateCompute(copy, _copyLayout);
        _layout = Pipelines.Layout(sizeof(Push), _setLayout, Sky.SetLayout, SunShadows.SetLayout, LocalLights.SetLayout);
        using var vert = Shader.Load("water.vert");
        using var frag = Shader.Load("water.frag");
        _pipeline = Pipelines.Create(new PipelineDesc
        {
            Vertex = vert, Fragment = frag, Layout = _layout, Attributes = [new VertexAttribute(0, 4, 0)], Stride = 16, Cull = VkCullModeFlags.None,
            // (Its surface written into the world's depth, so what's drawn after it, the smoke, the plows' powder and chunks, the
            // clouds, stops at it rather than going on down to what's under it.)
            DepthTest = true, DepthWrite = true, Blend = true, SingleSample = true,
        });
    }

    /// Once a frame (dt seconds on): the water made for tiles come within Reach of the camera, what's been made copied up, tiles gone
    /// past LetGo let go; and how frozen it is, from the weather.
    public void Update(TerrainSource source, Camera camera, float dt)
    {
        _frame++;
        _frozen = Sim.Weather.Now.Ice >= Sim.WeatherState.IceShows ? 1.0 : 0.0;

        if (RailWerkz.Core.Settings.Settings.Current.WaterQuality <= 0)
        {
            Clear();
            return;
        }

        var (wx, wz) = (camera.X, camera.Z);
        var centre = new Tile((int)Math.Floor(wx / Tiles.Size), -(int)Math.Floor(wz / Tiles.Size) - 1);
        // (Tiles whose water's been fetched again: they and those round them, worked out from it too, made again, drawn as they were
        // till then.)
        while (_forgotten.TryDequeue(out var routeTile))
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                    if (_tiles.TryGetValue(new Tile(routeTile.I - source.Origin.I + di, routeTile.J - source.Origin.J + dj), out var stale))
                        stale.Stale = true;

        // (Removing while going through is allowed: it doesn't disturb the walk.)
        foreach (var (id, tile) in _tiles)
            if (Math.Abs(id.I - centre.I) > LetGo || Math.Abs(id.J - centre.J) > LetGo)
            {
                Drop(tile);
                _tiles.Remove(id);
            }

        for (var dj = -Reach; dj <= Reach; dj++)
            for (var di = -Reach; di <= Reach; di++)
            {
                var id = new Tile(centre.I + di, centre.J + dj);
                if (!source.TilesHeld.TryGetValue(id, out var own) || own.Cover is null)
                    continue;
                _tiles.TryGetValue(id, out var tile);
                if (tile?.Building is not null)
                    continue;
                var with = 0;
                for (var k = 0; k < 9; k++)
                    if (source.TilesHeld.TryGetValue(Round(id, k), out var near) && near.Cover is not null)
                        with |= 1 << k;
                if (tile is not null && !tile.Stale && (with & ~tile.With) == 0)
                    continue;
                // (Not while any round it are still being read in.)
                var (x0, z0) = (id.I * source.Quads, (-id.J - 1) * source.Quads);
                if (!source.CoarseReady(x0 - 1, z0 - 1, x0 + source.Quads + 1, z0 + source.Quads + 1))
                    continue;

                if (tile is null)
                    _tiles[id] = tile = new TileWater();
                (tile.With, tile.Stale) = (with, false);
                var round = new (Tile Route, byte[] Cover, float[] Coarse)?[9];
                for (var k = 0; k < 9; k++)
                    if ((with & 1 << k) != 0 && source.TilesHeld[Round(id, k)] is { Cover: { } cover } held)
                        round[k] = (source.Route(held.Id), cover, held.Coarse);
                var side = source.CoarseSamples;
                tile.Building = Task.Run(() => WaterSurface.Build(
                    [.. round.Select(r => r is { } t ? new WaterSurface.Source(WaterTile.Of(t.Route), t.Cover, t.Coarse, side) : null)]));
            }

        foreach (var tile in _tiles.Values)
            if (tile.Last is { } last && (tile.Vertices is null || _frame >= tile.DrawableFrom))
            {
                Gpu.Defer(last.Vertices.Dispose);
                tile.Last = null;
            }

        foreach (var tile in _tiles.Values)
            if (tile.Building is { IsCompleted: true } built)
            {
                tile.Building = null;
                if (!built.IsCompletedSuccessfully)
                    continue;
                // (What it was is drawn until this is copied up, so it doesn't blink.)
                if (tile.Last is { } older)
                    Gpu.Defer(older.Vertices.Dispose);
                (tile.Last, tile.Vertices) = (tile.Vertices is { } drawn ? (drawn, tile.Count) : null, null);
                if (built.Result.Length > 0)
                {
                    tile.Vertices = Buffers.UploadLater(MemoryMarshal.AsBytes(built.Result.AsSpan()), VkBufferUsageFlags.VertexBufferBit, "water.tile");
                    (tile.Count, tile.DrawableFrom) = (built.Result.Length / 4, _frame + 1);
                }
            }
    }

    /// The picture's copy and the sets binding it, the world's depth and the waves: made again when the target is, or the waves'
    /// images are.
    private void Build(RenderTarget target)
    {
        if (_builtFor == target.Version && _wavesFor == _waves.Version)
            return;
        (_builtFor, _wavesFor) = (target.Version, _waves.Version);
        var old = _pool;
        if (!old.IsNull())
            Gpu.Defer(() => Gpu.Device.DestroyDescriptorPool(old, Gpu.Device.VkAllocator));
        _picture?.Dispose();
        _picture = new StorageImage(Math.Max(1, target.Size.X), Math.Max(1, target.Size.Y), 1, VkFormat.R16G16B16A16SFloat, false, false, "water.picture");
        _bed?.Dispose();
        _bed = new StorageImage(Math.Max(1, target.Size.X), Math.Max(1, target.Size.Y), 1, VkFormat.R32SFloat, false, false, "water.bed");

        var sizes = stackalloc VkDescriptorPoolSize[3];
        sizes[0] = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 4 + 2 * WaterWaves.Cascades };
        sizes[1] = new VkDescriptorPoolSize { Type = VkDescriptorType.UniformBuffer, DescriptorCount = 1 };
        sizes[2] = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 2 };
        var pool = new VkDescriptorPoolCreateInfo { MaxSets = 2, PoolSizeCount = 3, PoolSizes = sizes };
        _pool = Gpu.Device.CreateDescriptorPool(in pool, Gpu.Device.VkAllocator);
        var layouts = stackalloc VkDescriptorSetLayout[2];
        (layouts[0], layouts[1]) = (_setLayout, _copySetLayout);
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 2, SetLayouts = layouts };
        var sets = new VkDescriptorSet[2];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        (_set, _copySet) = (sets[0], sets[1]);

        // (What's under the water: the world's depth as copied before the water's surface is written into it.)
        var depth = new VkDescriptorImageInfo { Sampler = target.DepthSampler, ImageView = _bed.View, ImageLayout = VkImageLayout.General };
        var worldDepth = new VkDescriptorImageInfo { Sampler = target.DepthSampler, ImageView = target.DepthView, ImageLayout = VkImageLayout.DepthStencilReadOnlyOptimal };
        var bedInto = new VkDescriptorImageInfo { ImageView = _bed.View, ImageLayout = VkImageLayout.General };
        var copied = new VkDescriptorImageInfo { Sampler = _picture.Sampler, ImageView = _picture.View, ImageLayout = VkImageLayout.General };
        var waves = stackalloc VkDescriptorImageInfo[2 * WaterWaves.Cascades];
        for (var c = 0; c < WaterWaves.Cascades; c++)
        {
            waves[c] = new VkDescriptorImageInfo { Sampler = _waves.Slopes[c].Sampler, ImageView = _waves.Slopes[c].View, ImageLayout = VkImageLayout.General };
            waves[WaterWaves.Cascades + c] = new VkDescriptorImageInfo { Sampler = _waves.Shading[c].Sampler, ImageView = _waves.Shading[c].View, ImageLayout = VkImageLayout.General };
        }

        var uniforms = new VkDescriptorBufferInfo { Buffer = _uniforms.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(sizeof(Uniforms)) };
        var scene = new VkDescriptorImageInfo { Sampler = target.Sampler, ImageView = target.ColorView, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var into = new VkDescriptorImageInfo { ImageView = _picture.View, ImageLayout = VkImageLayout.General };
        const VkDescriptorType sampled = VkDescriptorType.CombinedImageSampler;
        Gpu.Device.UpdateDescriptorSets(
        [
            new VkWriteDescriptorSet { DstSet = _set, DstBinding = 0, DescriptorCount = 1, DescriptorType = sampled, ImageInfo = &depth },
            new VkWriteDescriptorSet { DstSet = _set, DstBinding = 1, DescriptorCount = 1, DescriptorType = sampled, ImageInfo = &copied },
            new VkWriteDescriptorSet { DstSet = _set, DstBinding = 2, DescriptorCount = WaterWaves.Cascades, DescriptorType = sampled, ImageInfo = waves },
            new VkWriteDescriptorSet { DstSet = _set, DstBinding = 3, DescriptorCount = WaterWaves.Cascades, DescriptorType = sampled, ImageInfo = waves + WaterWaves.Cascades },
            new VkWriteDescriptorSet { DstSet = _set, DstBinding = 4, DescriptorCount = 1, DescriptorType = VkDescriptorType.UniformBuffer, BufferInfo = &uniforms },
            new VkWriteDescriptorSet { DstSet = _copySet, DstBinding = 0, DescriptorCount = 1, DescriptorType = sampled, ImageInfo = &scene },
            new VkWriteDescriptorSet { DstSet = _copySet, DstBinding = 1, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageImage, ImageInfo = &into },
            new VkWriteDescriptorSet { DstSet = _copySet, DstBinding = 2, DescriptorCount = 1, DescriptorType = sampled, ImageInfo = &worldDepth },
            new VkWriteDescriptorSet { DstSet = _copySet, DstBinding = 3, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageImage, ImageInfo = &bedInto },
        ], []);
    }

    /// Before the water's drawn (outside any render pass, the world's picture and what's laid over it finished and readable): the
    /// waves worked out (Medium, High), the camera's rays for its shader, and the picture copied for it to read. Nothing if there's no
    /// water to draw.
    public void Prepare(CommandBuffer cmd, RenderTarget target, Camera camera, float aspect)
    {
        var quality = Math.Clamp(RailWerkz.Core.Settings.Settings.Current.WaterQuality, 0, WaveTexels.Length - 1);
        _prepared = quality > 0 && _tiles.Values.Any(t => t.Drawn(_frame) is not null);
        if (!_prepared)
            return;
        // (The waves' images are made even on Low, where they're not run: the shader's sets point at them whatever its quality.)
        _waves.Ensure(Math.Max(WaveTexels[quality], 128));
        Build(target);
        var fft = WaveTexels[quality] > 0;
        var (windX, windZ) = Sim.Weather.Now.Wind;
        if (fft && _frozen < 0.5)
            _waves.Run(cmd, RailWerkz.Core.Time.Time.Now, windX, windZ);

        var tanY = MathF.Tan(camera.FieldOfView * 0.5f);
        var values = new Uniforms
        {
            Right = new float4(camera.Right * (tanY * aspect), 0f),
            Up = new float4(camera.Up * tanY, 0f),
            Waves = new float4(fft ? 1f : 0f, _waves.Size, 0f, ReflectionSteps[quality]),
            Cascades = new float4(WaterWaves.Sizes[0], WaterWaves.Sizes[1], WaterWaves.Sizes[2], 0f),
        };
        var read = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.UniformReadBit | VkAccessFlags.ShaderReadBit, DstAccessMask = VkAccessFlags.TransferWriteBit | VkAccessFlags.ShaderWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.FragmentShaderBit, VkPipelineStageFlags.TransferBit | VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [read], [], []);
        cmd.UpdateBuffer(_uniforms.VkBuffer, ByteSize.Zero, MemoryMarshal.AsBytes(new ReadOnlySpan<Uniforms>(in values)));

        cmd.BindPipeline(VkPipelineBindPoint.Compute, _copy);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, _copyLayout, 0, [_copySet], []);
        cmd.Dispatch((target.Size.X + 7) / 8, (target.Size.Y + 7) / 8, 1);
        var done = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit | VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.UniformReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.FragmentShaderBit, VkDependencyFlags.None, [done], [], []);
    }

    /// Whether Prepare found water to draw this frame.
    public bool Prepared => _prepared;

    /// Draws the water near the camera over the picture (inside the target's blend pass with its depth, BeginBlendDepth: its surface
    /// written into the depth, what's under it read from the copy Prepare made), the sky, shadows and lamps bound for it.
    public void Draw(CommandBuffer cmd, RenderTarget target, Camera camera, float aspect, float3 sun, Sky sky, SunShadows shadows, LocalLights lights)
    {
        var quality = Math.Clamp(RailWerkz.Core.Settings.Settings.Current.WaterQuality, 0, WaveCounts.Length - 1);
        if (!_prepared)
            return;
        _prepared = false;
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 0, [_set], []);
        sky.Bind(cmd, _layout);
        shadows.Bind(cmd, _layout);
        lights.Bind(cmd, _layout, 3);
        var (windX, windZ) = Sim.Weather.Now.Wind;
        var viewProjection = camera.JitteredViewProjection(aspect);
        foreach (var (id, tile) in _tiles)
        {
            if (tile.Drawn(_frame) is not var (vertices, count))
                continue;
            var (x0, z0) = (id.I * Tiles.Size, (-id.J - 1) * Tiles.Size);
            var push = new Push
            {
                ViewProjection = viewProjection,
                Offset = new float4((float)(x0 - camera.X), (float)-camera.Y, (float)(z0 - camera.Z), 0f),
                Camera = new float4((float)camera.Wrapped.X, (float)camera.Y, (float)camera.Wrapped.Z, (float)(RailWerkz.Core.Time.Time.Now % 3600.0)),
                Sun = new float4(sun, camera.Near),
                Look = new float4((float)windX, WaveCounts[quality], (float)windZ, (float)_frozen),
            };
            cmd.BindVertexBuffer(0, vertices.VkBuffer, ByteSize.Zero);
            cmd.PushConstants(_layout, Stages, ByteSize.Zero, push);
            cmd.Draw(count, 1, 0, 0);
        }
    }

    /// The tile a place in the nine round one is (WaterSurface.Build's order: rows north to south, west to east).
    private static Tile Round(Tile id, int k) => new(id.I + k % 3 - 1, id.J + 1 - k / 3);

    private static void Drop(TileWater tile)
    {
        if (tile.Vertices is { } vertices)
            Gpu.Defer(vertices.Dispose);
        if (tile.Last is { } last)
            Gpu.Defer(last.Vertices.Dispose);
        (tile.Vertices, tile.Last) = (null, null);
    }

    private void Clear()
    {
        foreach (var tile in _tiles.Values)
            Drop(tile);
        _tiles.Clear();
    }

    public void Dispose()
    {
        Clear();
        _waves.Dispose();
        _picture?.Dispose();
        _bed?.Dispose();
        var (pool, layout, setLayout, copyLayout, copySetLayout, uniforms) = (_pool, _layout, _setLayout, _copyLayout, _copySetLayout, _uniforms);
        Pipelines.Destroy(_pipeline, default);
        Pipelines.Destroy(_copy, default);
        Gpu.Defer(() =>
        {
            if (!pool.IsNull())
                Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyPipelineLayout(layout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(setLayout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyPipelineLayout(copyLayout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(copySetLayout, Gpu.Device.VkAllocator);
            uniforms.Dispose();
        });
    }
}
