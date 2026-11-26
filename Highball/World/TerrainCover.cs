using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The land cover's splats on the GPU, for terrain.frag (set 3): every tile's splat (TerrainSource.TileData.Splat) in one storage buffer,
/// a layer each, and a window of Window by Window tiles round the source's origin saying which layer each tile's is (0: none). The
/// shader reads the four cells round a pixel and blends them, so the ground's colour and textures are as sharp as the cells at any level
/// of detail, and the terrain's vertices carry only where they are and which way they face. Made again whenever the tiles change.
public sealed unsafe class TerrainCover : IDisposable
{
    /// How many tiles the window is a side, the origin's in the middle: 256 tiles, 524 km.
    public const int Window = 256;

    private static VkDescriptorSetLayout _setLayout;
    private BufferEx _tiles, _cells;
    private VkDescriptorPool _pool;
    private int _version = -1;

    public VkDescriptorSet Set { get; private set; }

    public static VkDescriptorSetLayout SetLayout
    {
        get
        {
            if (!_setLayout.IsNull())
                return _setLayout;
            var bindings = stackalloc VkDescriptorSetLayoutBinding[2];
            for (var i = 0; i < 2; i++)
                bindings[i] = new VkDescriptorSetLayoutBinding { Binding = i, DescriptorType = VkDescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = VkShaderStageFlags.FragmentBit };
            var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 2, Bindings = bindings };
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

    /// Once a frame, before drawing: made again if the tiles have changed since.
    public void Update(TerrainSource source)
    {
        if (source.Version == _version && !Set.IsNull())
            return;
        _version = source.Version;

        var window = new uint[Window * Window];
        var splats = new List<uint[]>();
        foreach (var (id, tile) in source.TilesHeld)
        {
            var (wx, wy) = (id.I + Window / 2, id.J + Window / 2);
            if (wx < 0 || wy < 0 || wx >= Window || wy >= Window || tile.Splat is not { } splat)
                continue;
            splats.Add(splat);
            window[wy * Window + wx] = (uint)splats.Count;
        }

        var each = TerrainSource.SplatCells * TerrainSource.SplatCells * 2;
        var cells = new uint[Math.Max(1, splats.Count) * each];
        for (var k = 0; k < splats.Count; k++)
            splats[k].CopyTo(cells, k * each);

        Release();
        var usage = VkBufferUsageFlags.StorageBufferBit;
        _tiles = Buffers.Upload(System.Runtime.InteropServices.MemoryMarshal.AsBytes(window.AsSpan()), usage, "terrain.cover.tiles");
        _cells = Buffers.Upload(System.Runtime.InteropServices.MemoryMarshal.AsBytes(cells.AsSpan()), usage, "terrain.cover.cells");

        var size = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 2 };
        var pool = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 1, PoolSizes = &size };
        _pool = Gpu.Device.CreateDescriptorPool(in pool, Gpu.Device.VkAllocator);
        var layout = SetLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        Set = sets[0];
        var tilesInfo = new VkDescriptorBufferInfo { Buffer = _tiles.VkBuffer, Offset = Brutal.ByteSize.Zero, Range = Brutal.ByteSize.Of(window.Length * 4L) };
        var cellsInfo = new VkDescriptorBufferInfo { Buffer = _cells.VkBuffer, Offset = Brutal.ByteSize.Zero, Range = Brutal.ByteSize.Of(cells.Length * 4L) };
        Gpu.Device.UpdateDescriptorSets([
            new VkWriteDescriptorSet { DstSet = Set, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &tilesInfo },
            new VkWriteDescriptorSet { DstSet = Set, DstBinding = 1, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &cellsInfo },
        ], []);
    }

    public void Bind(CommandBuffer cmd, VkPipelineLayout layout) =>
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, layout, 3, [Set], []);

    /// The buffers and set let go once the frames using them are done.
    private void Release()
    {
        var (tiles, cells, pool) = (_tiles, _cells, _pool);
        if (!pool.IsNull())
            Gpu.Defer(() => Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator));
        if (!tiles.IsNull())
            Gpu.Defer(tiles.Dispose);
        if (!cells.IsNull())
            Gpu.Defer(cells.Dispose);
        (_tiles, _cells, _pool, Set) = (default, default, default, default);
    }

    public void Dispose() => Release();
}
