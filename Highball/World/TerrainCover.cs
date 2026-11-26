using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The land cover's splats on the GPU, for terrain.frag (set 3): the tiles' splats (TerrainSource.TileData.Splat) in one storage
/// buffer of slots, a slot a tile, and a window of Window by Window tiles round the camera saying which slot each tile's is in
/// (counting from 1; 0: none), after the tile it's centred on. The window moves with the camera when it's strayed a quarter of the
/// way to its edge, so any route, however wide, has its cover where the camera is. The shader reads the four cells round a pixel and blends them, so the ground's colour and textures are as
/// sharp as the cells at any level of detail, and the terrain's vertices carry only where they are and which way they face.
///
/// Kept up as tiles stream: a tile whose splat's come takes a free slot and only that slot's copied up; a tile let go gives its slot
/// back (once the frames drawing from it are done). When every slot's taken the buffer's doubled, what's in it copied across on the
/// GPU. The copies are recorded into the frame before it's drawn.
public sealed unsafe class TerrainCover : IDisposable
{
    /// How many tiles the window is a side, the tile it's centred on in the middle: 256 tiles, 524 km.
    public const int Window = 256;

    /// The window's two words before its tiles: the tile it's centred on (relative to the source's origin).
    private const int Header = 2;

    private const int SlotWords = TerrainSource.SplatCells * TerrainSource.SplatCells * 2;
    private const long SlotBytes = SlotWords * 4L;

    private static VkDescriptorSetLayout _setLayout;
    private BufferEx _window, _cells;
    private VkDescriptorPool _pool;
    private int _capacity;
    private int _version = -1;
    private readonly uint[] _windowWords = new uint[Header + Window * Window];
    private Tile _centre;
    private readonly Dictionary<Tile, (int Slot, uint[] Splat)> _slots = [];
    private readonly Stack<int> _free = new();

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

    /// Once a frame, before the world's drawn (outside any render pass): the window moved with the camera (the tile it's over,
    /// relative to the source's origin) if it's strayed, and the slots brought in line with the tiles' splats.
    public void Update(CommandBuffer cmd, TerrainSource source, Tile camera)
    {
        var windowChanged = false;
        if (_window.IsNull())
        {
            Create(256);
            (_centre, windowChanged) = (camera, true);
        }

        if (Math.Max(Math.Abs(camera.I - _centre.I), Math.Abs(camera.J - _centre.J)) > Window / 4)
        {
            // (Centred again: every tile's place in the window worked out again.)
            _centre = camera;
            Array.Clear(_windowWords);
            foreach (var (id, (slot, _)) in _slots)
                if (InWindow(id) is { } at)
                    _windowWords[at] = (uint)slot + 1;
            windowChanged = true;
            _version = -1;
        }

        if (source.TilesVersion == _version && !windowChanged)
            return;
        _version = source.TilesVersion;
        (_windowWords[0], _windowWords[1]) = ((uint)_centre.I, (uint)_centre.J);

        // (Tiles let go, gone out of the window, or whose splat's been worked out again: their slots given back, once the frames
        // reading them are done.)
        var held = source.TilesHeld;
        foreach (var (id, (slot, splat)) in _slots.ToList())
        {
            if (held.TryGetValue(id, out var tile) && tile.Splat == splat && InWindow(id) is not null)
                continue;
            _slots.Remove(id);
            Gpu.Defer(() => _free.Push(slot));
            if (InWindow(id) is { } at)
                _windowWords[at] = 0;
            windowChanged = true;
        }

        // (Tiles whose splat's come: a slot each, and only that slot copied up.)
        var written = false;
        foreach (var (id, tile) in held)
        {
            if (tile.Splat is not { } splat || _slots.ContainsKey(id) || InWindow(id) is not { } at)
                continue;
            if (_free.Count == 0)
                Grow(cmd, _capacity * 2);
            var slot = _free.Pop();
            _slots[id] = (slot, splat);
            _windowWords[at] = (uint)slot + 1;
            Copy(cmd, MemoryMarshal.AsBytes(splat.AsSpan()), _cells, slot * SlotBytes);
            written = windowChanged = true;
        }

        if (windowChanged)
        {
            Copy(cmd, MemoryMarshal.AsBytes(_windowWords.AsSpan()), _window, 0);
            written = true;
        }

        if (written)
        {
            var barrier = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit };
            cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.FragmentShaderBit, VkDependencyFlags.None, [barrier], [], []);
        }
    }

    private int? InWindow(Tile id)
    {
        var (wx, wy) = (id.I - _centre.I + Window / 2, id.J - _centre.J + Window / 2);
        return wx < 0 || wy < 0 || wx >= Window || wy >= Window ? null : Header + wy * Window + wx;
    }

    private static void Copy(CommandBuffer cmd, ReadOnlySpan<byte> data, BufferEx into, long offset)
    {
        var staging = Buffers.Staging(data, "terrain.cover.staging");
        cmd.CopyBuffer(staging.VkBuffer, into.VkBuffer, [new VkBufferCopy { SrcOffset = new ByteSize64(0), DstOffset = new ByteSize64((ulong)offset), Size = new ByteSize64((ulong)data.Length) }]);
        Gpu.Defer(staging.Dispose);
    }

    /// The buffers made, capacity slots, and the set pointing at them.
    private void Create(int capacity)
    {
        const VkBufferUsageFlags usage = VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.TransferDstBit | VkBufferUsageFlags.TransferSrcBit;
        _window = Buffers.Create((Header + Window * Window) * 4L, usage, MemoryPreference.PreferGpu, "terrain.cover.tiles");
        _cells = Buffers.Create(capacity * SlotBytes, usage, MemoryPreference.PreferGpu, "terrain.cover.cells");
        _capacity = capacity;
        for (var slot = capacity - 1; slot >= 0; slot--)
            _free.Push(slot);
        Gpu.Submit(cmd => cmd.FillBuffer(_window.VkBuffer, ByteSize.Zero, ByteSize.Of((Header + Window * Window) * 4L), 0));
        Point();
    }

    /// The slots doubled: a buffer twice the size, what's in the old one copied across on the GPU, the old let go once the frames using
    /// it are done.
    private void Grow(CommandBuffer cmd, int capacity)
    {
        const VkBufferUsageFlags usage = VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.TransferDstBit | VkBufferUsageFlags.TransferSrcBit;
        var grown = Buffers.Create(capacity * SlotBytes, usage, MemoryPreference.PreferGpu, "terrain.cover.cells");
        var barrier = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.TransferReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [barrier], [], []);
        cmd.CopyBuffer(_cells.VkBuffer, grown.VkBuffer, [new VkBufferCopy { SrcOffset = new ByteSize64(0), DstOffset = new ByteSize64(0), Size = new ByteSize64((ulong)(_capacity * SlotBytes)) }]);
        var old = _cells;
        Gpu.Defer(old.Dispose);
        _cells = grown;
        for (var slot = capacity - 1; slot >= _capacity; slot--)
            _free.Push(slot);
        _capacity = capacity;
        Point();
    }

    /// A new set pointing at the buffers (the old one let go once the frames using it are done).
    private void Point()
    {
        var oldPool = _pool;
        if (!oldPool.IsNull())
            Gpu.Defer(() => Gpu.Device.DestroyDescriptorPool(oldPool, Gpu.Device.VkAllocator));
        var size = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 2 };
        var pool = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 1, PoolSizes = &size };
        _pool = Gpu.Device.CreateDescriptorPool(in pool, Gpu.Device.VkAllocator);
        var layout = SetLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        Set = sets[0];
        var tilesInfo = new VkDescriptorBufferInfo { Buffer = _window.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of((Header + Window * Window) * 4L) };
        var cellsInfo = new VkDescriptorBufferInfo { Buffer = _cells.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(_capacity * SlotBytes) };
        Gpu.Device.UpdateDescriptorSets([
            new VkWriteDescriptorSet { DstSet = Set, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &tilesInfo },
            new VkWriteDescriptorSet { DstSet = Set, DstBinding = 1, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &cellsInfo },
        ], []);
    }

    public void Bind(CommandBuffer cmd, VkPipelineLayout layout) =>
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, layout, 3, [Set], []);

    public void Dispose()
    {
        var (window, cells, pool) = (_window, _cells, _pool);
        if (!pool.IsNull())
            Gpu.Defer(() => Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator));
        if (!window.IsNull())
            Gpu.Defer(window.Dispose);
        if (!cells.IsNull())
            Gpu.Defer(cells.Dispose);
        (_window, _cells, _pool, Set) = (default, default, default, default);
    }
}
