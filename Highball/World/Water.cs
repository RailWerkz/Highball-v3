using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Highball.Sim;
using RailWerkz.Vulkan;

namespace Highball.World;

/// Lakes and rivers (water.vert, water.frag): where each tile's land cover says there's water (WorldCover's class 80, its 8 m cells),
/// flat surfaces at their levels, drawn over the world's picture with waves, the sky's reflection, what's under them showing through as
/// deep as they are, rain's rings, and ice once the weather's been freezing long enough.
///
/// Each connected stretch of water is cut into pieces a block (BlockCells) a side, each at its own level: about the lowest of the ground
/// under it, a little over (the ground's heights over water are the water's own, near enough), so a river steps down along its flow
/// block by block; a lake (its pieces all near one level) lies flat at its highest piece's; where the ground rises over the level at the shore, the ground hides the water (its depth, read
/// as it's drawn), so the shoreline follows the ground, finer than the cells. Worked out per tile, in the background, only for tiles
/// within Reach of the camera, and let go beyond it: nothing kept for the rest of the map, and a tile's water is its own work alone.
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

    /// The water class in the land cover, a cover cell's size (metres), and how many cells a side each piece with its own level is.
    private const byte WaterClass = 80;
    private const double CellSize = Tiles.Size / TerrainSource.CoverCells;
    private const int BlockCells = 32;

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
        // (Removing while going through is allowed: it doesn't disturb the walk.)
        // (Tiles whose water's been fetched again: made again.)
        while (_forgotten.TryDequeue(out var routeTile))
            if (_tiles.Remove(new Tile(routeTile.I - source.Origin.I, routeTile.J - source.Origin.J), out var stale))
                Drop(stale);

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
                if (_tiles.ContainsKey(id) || !source.TilesHeld.TryGetValue(id, out var data) || data.Cover is not { } cover)
                    continue;
                var (coarse, routeTile, coarseSide) = (data.Coarse, source.Route(id), source.CoarseSamples);
                _tiles[id] = new TileWater
                {
                    Building = Task.Run(() => WaterTile.Of(routeTile) is { } osm
                        ? BuildOsm(osm, cover, coarse, coarseSide)
                        : Array.IndexOf(cover, WaterClass) < 0 ? [] : Build(cover, coarse, coarseSide)),
                };
            }

        foreach (var tile in _tiles.Values)
            if (tile.Building is { IsCompleted: true } built)
            {
                tile.Building = null;
                if (built.IsCompletedSuccessfully && built.Result.Length > 0)
                {
                    tile.Vertices = Buffers.UploadLater(MemoryMarshal.AsBytes(built.Result.AsSpan()), VkBufferUsageFlags.VertexBufferBit, "water.tile");
                    (tile.Count, tile.DrawableFrom) = (built.Result.Length / 4, _frame + 1);
                }
            }
    }

    /// A tile's water as triangles (x, y, z, and how far in from its edge, each, from its north-west corner): its water cells found, joined
    /// into stretches, each block of a stretch given its level, spread out over the low ground round it to the bank, each row's runs of
    /// cells at one level made two triangles; and a skirt
    /// round them a few cells out, fading to nothing, so its edge isn't the cells' squares (where the ground rises it hides it first).
    private static float[] Build(byte[] cover, float[] coarse, int coarseSide)
    {
        var side = TerrainSource.CoverCells;
        var stretch = new int[side * side];
        var count = 0;
        var queue = new Queue<int>();
        for (var start = 0; start < stretch.Length; start++)
        {
            if (cover[start] != WaterClass || stretch[start] != 0)
                continue;
            stretch[start] = ++count;
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var at = queue.Dequeue();
                var (x, z) = (at % side, at / side);
                foreach (var (dx, dz) in (ReadOnlySpan<(int, int)>)[(1, 0), (-1, 0), (0, 1), (0, -1)])
                {
                    var (nx, nz) = (x + dx, z + dz);
                    if (nx < 0 || nz < 0 || nx >= side || nz >= side)
                        continue;
                    var next = nz * side + nx;
                    if (cover[next] == WaterClass && stretch[next] == 0)
                    {
                        stretch[next] = count;
                        queue.Enqueue(next);
                    }
                }
            }
        }

        // (Each cell's ground: the mean of its corners, the coarse heights falling on the cover's cells.)
        var step = (coarseSide - 1) / side;
        float Ground(int x, int z)
        {
            float At(int cx, int cz) => coarse[Math.Min(cz * step, coarseSide - 1) * coarseSide + Math.Min(cx * step, coarseSide - 1)];
            return (At(x, z) + At(x + 1, z) + At(x, z + 1) + At(x + 1, z + 1)) * 0.25f;
        }

        // (Each piece's level: the lowest third of the ground under it, a little over.)
        var heights = new Dictionary<(int Stretch, int Block), List<float>>();
        for (var z = 0; z < side; z++)
            for (var x = 0; x < side; x++)
                if (stretch[z * side + x] is var s and > 0)
                {
                    var key = (s, z / BlockCells * (side / BlockCells) + x / BlockCells);
                    if (!heights.TryGetValue(key, out var list))
                        heights[key] = list = [];
                    list.Add(Ground(x, z));
                }

        var levels = heights.ToDictionary(kv => kv.Key, kv =>
        {
            kv.Value.Sort();
            return kv.Value[kv.Value.Count / 3] + 0.3f;
        });

        // (A stretch whose pieces all lie within LakeSpan of each other is a lake: one level, its highest piece's, so the ground under it,
        // never quite flat in the heights, doesn't come through it along its pieces' edges. One falling further is a river, stepping.)
        const float LakeSpan = 1.5f;
        foreach (var lake in levels.GroupBy(kv => kv.Key.Stretch).Where(g => g.Max(kv => kv.Value) - g.Min(kv => kv.Value) < LakeSpan).ToList())
        {
            var top = lake.Max(kv => kv.Value);
            foreach (var (key, _) in lake)
                levels[key] = top;
        }

        // (Each water cell's level; then the water spread out from the cover's cells over the ground round them that's still under it
        // (up to Spread cells), so it meets the bank where the ground rises over it and the ground hides its edge, not the cells'
        // squares. A cell it spreads to takes the level of the water it came from.)
        const int Spread = 6;
        var level = new float[side * side];
        var spreadFor = new int[side * side];
        Array.Fill(level, float.NaN);
        for (var z = 0; z < side; z++)
            for (var x = 0; x < side; x++)
                if (stretch[z * side + x] is var s and > 0)
                {
                    level[z * side + x] = levels[(s, z / BlockCells * (side / BlockCells) + x / BlockCells)];
                    queue.Enqueue(z * side + x);
                }
        while (queue.Count > 0)
        {
            var at = queue.Dequeue();
            if (spreadFor[at] >= Spread)
                continue;
            var (x, z) = (at % side, at / side);
            foreach (var (dx, dz) in (ReadOnlySpan<(int, int)>)[(1, 0), (-1, 0), (0, 1), (0, -1)])
            {
                var (nx, nz) = (x + dx, z + dz);
                if (nx < 0 || nz < 0 || nx >= side || nz >= side)
                    continue;
                var next = nz * side + nx;
                if (stretch[next] != 0 || Ground(nx, nz) > level[at] - 0.05f)
                    continue;
                (stretch[next], level[next], spreadFor[next]) = (stretch[at], level[at], spreadFor[at] + 1);
                queue.Enqueue(next);
            }
        }
        // (Every vertex's weight, how far it is from the nearest water cell's middle (Euclidean, in cells): 1 within half a cell, none
        // past Skirt cells; and for each cell that isn't water but is that near, the water cell nearest it, whose level its skirt takes.)
        const int Skirt = 3;
        var weight = new float[(side + 1) * (side + 1)];
        var nearest = new int[side * side];
        Array.Fill(nearest, -1);
        var nearestDistance = new float[side * side];
        for (var z = 0; z < side; z++)
            for (var x = 0; x < side; x++)
            {
                var at = z * side + x;
                if (stretch[at] == 0)
                    continue;
                for (var dz = -Skirt; dz <= Skirt + 1; dz++)
                    for (var dx = -Skirt; dx <= Skirt + 1; dx++)
                    {
                        var (vx, vz) = (x + dx, z + dz);
                        if (vx < 0 || vz < 0 || vx > side || vz > side)
                            continue;
                        var d = MathF.Sqrt((vx - x - 0.5f) * (vx - x - 0.5f) + (vz - z - 0.5f) * (vz - z - 0.5f));
                        var w = Math.Clamp(1f - (d - 0.75f) / (Skirt - 0.75f), 0f, 1f);
                        ref var held = ref weight[vz * (side + 1) + vx];
                        held = Math.Max(held, w);
                        if (vx >= side || vz >= side || stretch[vz * side + vx] != 0 || (dx == 0 && dz == 0))
                            continue;
                        var cell = vz * side + vx;
                        var dc = (vx - x) * (vx - x) + (vz - z) * (vz - z);
                        if (dc <= Skirt * Skirt && (nearest[cell] < 0 || dc < nearestDistance[cell]))
                            (nearest[cell], nearestDistance[cell]) = (at, dc);
                    }
            }

        var vertices = new List<float>();
        void Corner(int x, int z, float level) => vertices.AddRange([(float)(x * CellSize), level, (float)(z * CellSize), weight[z * (side + 1) + x]]);
        for (var z = 0; z < side; z++)
        {
            var x = 0;
            while (x < side)
            {
                var s = stretch[z * side + x];
                if (s == 0)
                {
                    // (A skirt cell: fading out from the water nearest it, at its level.)
                    if (nearest[z * side + x] is var from and >= 0)
                    {
                        var level0 = level[from];
                        Corner(x, z, level0); Corner(x + 1, z, level0); Corner(x + 1, z + 1, level0);
                        Corner(x, z, level0); Corner(x + 1, z + 1, level0); Corner(x, z + 1, level0);
                    }

                    x++;
                    continue;
                }

                // (A run of water cells at one level: wholly in, its corners all within half a cell of water.)
                var at = level[z * side + x];
                var end = x + 1;
                while (end < side && stretch[z * side + end] == s && level[z * side + end] == at)
                    end++;
                var (x0, x1, z0, z1) = ((float)(x * CellSize), (float)(end * CellSize), (float)(z * CellSize), (float)((z + 1) * CellSize));
                vertices.AddRange([x0, at, z0, 1f, x1, at, z0, 1f, x1, at, z1, 1f, x0, at, z0, 1f, x1, at, z1, 1f, x0, at, z1, 1f]);
                x = end;
            }
        }

        return [.. vertices];
    }

    /// A tile's water from OpenStreetMap (WaterTile) as triangles, as Build's: its levels over 4 m cells (with a margin round the tile, so
    /// what's at its edges is as the tile next door works it out), the sea where the land cover's water lies at sea level, spread out
    /// over the low ground round it to the bank, each vertex the mean of the cells' levels round it, so a river slopes smoothly down;
    /// runs of cells all at one level (a lake) made two triangles; and the skirt round it, fading to nothing.
    private static float[] BuildOsm(WaterTile osm, byte[] cover, float[] coarse, int coarseSide)
    {
        const int Cells = 512, Margin = 32, Spread = 4, Skirt = 4;
        const float NarrowSkirt = 1.75f;
        const float Sea = 0.2f;
        var size = (float)(Tiles.Size / Cells);
        var wide = Cells + 2 * Margin;
        var levels = osm.Levels(Cells, Margin, 0.55f, out var narrow);
        var coverSide = TerrainSource.CoverCells;
        float Ground(int x, int z)
        {
            var (fx, fz) = ((x + 0.5f) * size * (coarseSide - 1) / (float)Tiles.Size, (z + 0.5f) * size * (coarseSide - 1) / (float)Tiles.Size);
            var (ix, iz) = (Math.Min((int)fx, coarseSide - 2), Math.Min((int)fz, coarseSide - 2));
            var (tx, tz) = (fx - ix, fz - iz);
            var at = iz * coarseSide + ix;
            var top = coarse[at] + (coarse[at + 1] - coarse[at]) * tx;
            var bottom = coarse[at + coarseSide] + (coarse[at + coarseSide + 1] - coarse[at + coarseSide]) * tx;
            return top + (bottom - top) * tz;
        }
        ref float Level(int x, int z) => ref levels[(z + Margin) * wide + x + Margin];
        bool Wet(int x, int z) => !float.IsNaN(levels[(z + Margin) * wide + x + Margin]);

        ref bool Narrow(int x, int z) => ref narrow[(z + Margin) * wide + x + Margin];

        // (The sea: the land cover's water at sea level, where OSM's none.)
        for (var z = 0; z < Cells; z++)
            for (var x = 0; x < Cells; x++)
                if (!Wet(x, z) && cover[z * coverSide / Cells * coverSide + x * coverSide / Cells] == WaterClass && Ground(x, z) <= Sea + 0.3f)
                    Level(x, z) = Sea;

        // (Spread over the ground round it that's still under it, so it meets the bank where the ground rises over it.)
        var spreadFor = new int[Cells * Cells];
        var queue = new Queue<int>();
        for (var z = 0; z < Cells; z++)
            for (var x = 0; x < Cells; x++)
                if (Wet(x, z))
                {
                    // (A narrow waterway spreads a cell at most, not over the flat ground beside it.)
                    if (Narrow(x, z))
                        spreadFor[z * Cells + x] = Spread - 1;
                    queue.Enqueue(z * Cells + x);
                }
        if (queue.Count == 0)
            return [];
        while (queue.Count > 0)
        {
            var at = queue.Dequeue();
            if (spreadFor[at] >= Spread)
                continue;
            var (x, z) = (at % Cells, at / Cells);
            foreach (var (dx, dz) in (ReadOnlySpan<(int, int)>)[(1, 0), (-1, 0), (0, 1), (0, -1)])
            {
                var (nx, nz) = (x + dx, z + dz);
                if (nx < 0 || nz < 0 || nx >= Cells || nz >= Cells || Wet(nx, nz) || Ground(nx, nz) > Level(x, z) - 0.05f)
                    continue;
                Level(nx, nz) = Level(x, z);
                Narrow(nx, nz) = Narrow(x, z);
                spreadFor[nz * Cells + nx] = spreadFor[at] + 1;
                queue.Enqueue(nz * Cells + nx);
            }
        }

        // (Each vertex's level: the mean of the wet cells' round it, the margin's too.)
        var corner = new float[(Cells + 1) * (Cells + 1)];
        for (var z = 0; z <= Cells; z++)
            for (var x = 0; x <= Cells; x++)
            {
                var (sum, count) = (0f, 0);
                for (var dz = -1; dz <= 0; dz++)
                    for (var dx = -1; dx <= 0; dx++)
                        if (levels[(z + dz + Margin) * wide + x + dx + Margin] is var l && !float.IsNaN(l))
                            (sum, count) = (sum + l, count + 1);
                corner[z * (Cells + 1) + x] = count > 0 ? sum / count : float.NaN;
            }

        // (Every vertex's weight, how far it is from the nearest wet cell's middle, in cells: 1 within half a cell, none past Skirt, or
        // past NarrowSkirt from a narrow waterway's; and for
        // each dry cell that near, the wet cell nearest it, whose level its skirt takes.)
        var weight = new float[(Cells + 1) * (Cells + 1)];
        var nearest = new int[Cells * Cells];
        Array.Fill(nearest, -1);
        var nearestDistance = new float[Cells * Cells];
        for (var z = 0; z < Cells; z++)
            for (var x = 0; x < Cells; x++)
            {
                if (!Wet(x, z))
                    continue;
                // (A cell wholly inside the water has nothing within the skirt to weigh.)
                if (x > 0 && z > 0 && x < Cells - 1 && z < Cells - 1 && Wet(x - 1, z) && Wet(x + 1, z) && Wet(x, z - 1) && Wet(x, z + 1))
                {
                    weight[z * (Cells + 1) + x] = weight[z * (Cells + 1) + x + 1] = weight[(z + 1) * (Cells + 1) + x] = weight[(z + 1) * (Cells + 1) + x + 1] = 1f;
                    continue;
                }
                var at = z * Cells + x;
                var skirt = Narrow(x, z) ? NarrowSkirt : Skirt;
                for (var dz = -Skirt; dz <= Skirt + 1; dz++)
                    for (var dx = -Skirt; dx <= Skirt + 1; dx++)
                    {
                        var (vx, vz) = (x + dx, z + dz);
                        if (vx < 0 || vz < 0 || vx > Cells || vz > Cells)
                            continue;
                        var d = MathF.Sqrt((vx - x - 0.5f) * (vx - x - 0.5f) + (vz - z - 0.5f) * (vz - z - 0.5f));
                        var w = Math.Clamp(1f - (d - 0.75f) / (skirt - 0.75f), 0f, 1f);
                        ref var held = ref weight[vz * (Cells + 1) + vx];
                        held = Math.Max(held, w);
                        if (vx >= Cells || vz >= Cells || Wet(vx, vz))
                            continue;
                        var cell = vz * Cells + vx;
                        var dc = (vx - x) * (vx - x) + (vz - z) * (vz - z);
                        if (dc <= skirt * skirt && (nearest[cell] < 0 || dc < nearestDistance[cell]))
                            (nearest[cell], nearestDistance[cell]) = (at, dc);
                    }
            }

        var vertices = new List<float>();
        void Corner(int x, int z, float level) => vertices.AddRange([x * size, level, z * size, weight[z * (Cells + 1) + x]]);
        float Flat(int x, int z)
        {
            var a = corner[z * (Cells + 1) + x];
            return corner[z * (Cells + 1) + x + 1] == a && corner[(z + 1) * (Cells + 1) + x] == a && corner[(z + 1) * (Cells + 1) + x + 1] == a ? a : float.NaN;
        }
        for (var z = 0; z < Cells; z++)
        {
            var x = 0;
            while (x < Cells)
            {
                if (!Wet(x, z))
                {
                    // (A skirt cell: fading out from the water nearest it, at its level.)
                    if (nearest[z * Cells + x] is var from and >= 0)
                    {
                        var l = levels[(from / Cells + Margin) * wide + from % Cells + Margin];
                        Corner(x, z, l); Corner(x + 1, z, l); Corner(x + 1, z + 1, l);
                        Corner(x, z, l); Corner(x + 1, z + 1, l); Corner(x, z + 1, l);
                    }
                    x++;
                    continue;
                }

                // (A run of wet cells all flat at one level, weighted wholly in: one quad.)
                var flat = Flat(x, z);
                var end = x + 1;
                if (!float.IsNaN(flat) && weight[z * (Cells + 1) + x] >= 1f && weight[(z + 1) * (Cells + 1) + x] >= 1f)
                    while (end < Cells && Wet(end, z) && Flat(end, z) == flat && weight[z * (Cells + 1) + end + 1] >= 1f && weight[(z + 1) * (Cells + 1) + end + 1] >= 1f)
                        end++;
                else
                    end = x + 1;
                float At(int vx, int vz) => corner[vz * (Cells + 1) + vx];
                if (end == x + 1)
                {
                    Corner(x, z, At(x, z)); Corner(x + 1, z, At(x + 1, z)); Corner(x + 1, z + 1, At(x + 1, z + 1));
                    Corner(x, z, At(x, z)); Corner(x + 1, z + 1, At(x + 1, z + 1)); Corner(x, z + 1, At(x, z + 1));
                }
                else
                {
                    Corner(x, z, flat); Corner(end, z, flat); Corner(end, z + 1, flat);
                    Corner(x, z, flat); Corner(end, z + 1, flat); Corner(x, z + 1, flat);
                }
                x = end;
            }
        }

        return [.. vertices];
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
        _prepared = quality > 0 && _tiles.Values.Any(t => t.Vertices is not null && _frame >= t.DrawableFrom);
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
            if (tile.Vertices is not { } vertices || _frame < tile.DrawableFrom)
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
            cmd.Draw(tile.Count, 1, 0, 0);
        }
    }

    private static void Drop(TileWater tile)
    {
        if (tile.Vertices is { } vertices)
            Gpu.Defer(vertices.Dispose);
        tile.Vertices = null;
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
