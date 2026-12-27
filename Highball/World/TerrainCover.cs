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
///
/// A tile painted in the editor (TileEdits) has its paint too, in a second buffer of slots (binding 2), a slot for each square of it with
/// anything in it and one for which those are (PaintSquares): its
/// ground cells (2 m) packed as TileEdits.Pack does, in the background when it's first held (drawn unpainted till then). The window's word for a tile has its splat's slot in its low 16 bits and its
/// paint's table's in its high 16 (each counting from 1). As it's painted only the rows painted are copied up. The buffer grows and shrinks with what's held.
///
/// The editor can lay a heatmap over the ground (Overlay): how thick what grows is, or where the ground's been painted, its vegetation
/// painted or its heights shaped (to see what there is to erase).
public enum GroundOverlay { None, Vegetation, PaintedGround, PaintedVegetation, ShapedHeights }

public sealed unsafe class TerrainCover : IDisposable
{
    /// How many tiles the window is a side, the tile it's centred on in the middle: 256 tiles, 524 km.
    public const int Window = 256;

    /// The window's three words before its tiles: the tile it's centred on (relative to the source's origin, as the shaders take it: Camera.WrapTiles), and the heatmap drawn over
    /// the ground (GroundOverlay).
    private const int Header = 3;

    private const int SlotWords = TerrainSource.SplatCells * TerrainSource.SplatCells * TerrainSource.SplatWords;
    private const long SlotBytes = SlotWords * 4L;
    private const int PaintRowWords = TileEdits.GroundCells * TileEdits.Words;

    private static VkDescriptorSetLayout _setLayout;
    private BufferEx _window, _cells, _paint;
    private VkDescriptorPool _pool;
    private int _capacity, _paintCapacity;
    private int _version = -1, _paintVersion = -1;
    private readonly uint[] _windowWords = new uint[Header + Window * Window];
    private Tile _centre, _wrapped;
    private readonly Dictionary<Tile, (int Slot, uint[] Splat)> _slots = [];
    private readonly Stack<int> _free = new();
    private readonly Dictionary<Tile, (TileEdits Edits, int Version)> _painted = [];
    private readonly PaintSquares _squares = new();

    /// The painted tiles being packed in the background, to be given a slot once they are (each with its edits, and how they were when it
    /// was started: what's painted since is packed again over it), so many at once at most; and the memory they're packed in, to use again.
    private readonly Dictionary<Tile, (TileEdits Edits, int Version, uint[] Cells, Task<PaintSquares.Packed> Work)> _packing = [];
    private readonly Stack<uint[]> _packed = new();
    private static readonly int MostPacking = Math.Clamp(Environment.ProcessorCount / 4, 1, 4);

    /// How many painted tiles are still being packed.
    public int Packing => _packing.Count;

    public VkDescriptorSet Set { get; private set; }

    /// The heatmap drawn over the ground (the editor's, while a brush shows one).
    public GroundOverlay Overlay { get; set; }
    private GroundOverlay _shownOverlay;

    public static VkDescriptorSetLayout SetLayout
    {
        get
        {
            if (!_setLayout.IsNull())
                return _setLayout;
            var bindings = stackalloc VkDescriptorSetLayoutBinding[3];
            for (var i = 0; i < 3; i++)
                bindings[i] = new VkDescriptorSetLayoutBinding { Binding = i, DescriptorType = VkDescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit | VkShaderStageFlags.ComputeBit };
            var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 3, Bindings = bindings };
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
    /// relative to the source's origin) if it's strayed, and the slots brought in line with the tiles' splats. wrapped: the tiles the
    /// shaders' camera's place leaves out (Camera.WrapTiles).
    public void Update(CommandBuffer cmd, TerrainSource source, Tile camera, Tile wrapped)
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
            foreach (var id in _painted.Keys)
                if (InWindow(id) is { } at)
                    _windowWords[at] |= _squares.TableOf(id) << 16;
            windowChanged = true;
            (_version, _paintVersion) = (-1, -1);
        }

        if (wrapped != _wrapped)
            (_wrapped, windowChanged) = (wrapped, true);
        if (Overlay != _shownOverlay)
            (_shownOverlay, windowChanged) = (Overlay, true);
        if (source.TilesVersion == _version && TerrainSource.Edits.PaintVersion == _paintVersion && !windowChanged && _packing.Count == 0)
            return;
        (_version, _paintVersion) = (source.TilesVersion, TerrainSource.Edits.PaintVersion);
        (_windowWords[0], _windowWords[1], _windowWords[2]) = ((uint)(_centre.I - _wrapped.I), (uint)(_centre.J - _wrapped.J), (uint)_shownOverlay);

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
                _windowWords[at] &= 0xFFFF0000u;
            windowChanged = true;
        }

        // (Paint: let go where its tile's gone, out of the window, or has no paint left.)
        foreach (var (id, (edits, _)) in _painted.ToList())
        {
            if (held.TryGetValue(id, out var tile) && tile.Edits == edits && edits.AnyEdits && InWindow(id) is not null)
                continue;
            _painted.Remove(id);
            Gpu.Defer(_squares.Drop(id));
            if (InWindow(id) is { } at)
                _windowWords[at] &= 0xFFFFu;
            windowChanged = true;
        }

        // (Most of the paint's room empty: cut down to what's held, every table's slot another.)
        var written = false;
        if (_squares.Roomy)
        {
            MovePaint(cmd, [.. _squares.Compact().Select(m => new VkBufferCopy
                { SrcOffset = new ByteSize64((ulong)(m.From * PaintSquares.SlotBytes)), DstOffset = new ByteSize64((ulong)(m.To * PaintSquares.SlotBytes)), Size = new ByteSize64((ulong)PaintSquares.SlotBytes) })]);
            FlushPaint(cmd);
            foreach (var id in _painted.Keys)
                if (InWindow(id) is { } at)
                    _windowWords[at] = (_windowWords[at] & 0xFFFFu) | _squares.TableOf(id) << 16;
            written = windowChanged = true;
        }

        // (Tiles whose splat's come: a slot each, and only that slot copied up.)
        foreach (var (id, tile) in held)
        {
            if (tile.Splat is not { } splat || _slots.ContainsKey(id) || InWindow(id) is not { } at)
                continue;
            if (_free.Count == 0)
                Grow(cmd, _capacity * 2);
            var slot = _free.Pop();
            _slots[id] = (slot, splat);
            _windowWords[at] = (_windowWords[at] & 0xFFFF0000u) | (uint)slot + 1;
            Copy(cmd, MemoryMarshal.AsBytes(splat.AsSpan()), _cells, slot * SlotBytes);
            written = windowChanged = true;
        }

        // (Painted tiles packed since: a slot each and all of it copied up, one a frame; those no longer wanted let go.)
        var copied = false;
        foreach (var (id, (edits, version, cells, work)) in _packing.ToList())
        {
            if (!work.IsCompleted)
                continue;
            var wanted = held.TryGetValue(id, out var tile) && tile.Edits == edits && edits.AnyEdits && InWindow(id) is not null;
            if (wanted && copied)
                continue;
            _packing.Remove(id);
            if (wanted)
            {
                _painted[id] = (edits, version);
                _squares.Put(id, work.Result);
                _windowWords[InWindow(id)!.Value] = (_windowWords[InWindow(id)!.Value] & 0xFFFFu) | _squares.TableOf(id) << 16;
                // (Rows painted since may be copied over it this same frame, below: after it.)
                FlushPaint(cmd);
                copied = written = windowChanged = true;
            }

            if (_packed.Count < MostPacking)
                _packed.Push(cells);
        }

        // (Those with a slot: only the rows painted since copied up. Those without: packed, the nearest first.)
        var due = new List<(Tile Id, TileEdits Edits)>();
        foreach (var (id, tile) in held)
        {
            if (tile.Edits is not { AnyEdits: true } edits || InWindow(id) is null)
                continue;
            if (_painted.TryGetValue(id, out var had))
            {
                if (had.Version == edits.PaintVersion)
                    continue;
                if (edits.TakePaintRows() is { } rows)
                    CopyPaint(cmd, id, edits, rows.Z0, rows.Z1);
                _painted[id] = (edits, edits.PaintVersion);
                written = true;
                continue;
            }

            if (!_packing.ContainsKey(id))
                due.Add((id, edits));
        }

        foreach (var (id, edits) in due.OrderBy(d => Math.Max(Math.Abs(d.Id.I - camera.I), Math.Abs(d.Id.J - camera.J))).Take(MostPacking - _packing.Count))
        {
            // (What's painted from here on is in its rows, packed again over this.)
            edits.TakePaintRows();
            var words = _packed.Count > 0 ? _packed.Pop() : new uint[PaintRowWords * TileEdits.GroundCells];
            _packing[id] = (edits, edits.PaintVersion, words, Task.Run(() =>
            {
                using var working = Workers.Pool("Ground paint").Begin();
                edits.Pack(0, TileEdits.GroundCells - 1, words);
                return PaintSquares.Sort(words);
            }));
        }

        if (windowChanged)
        {
            // (What reads the window from the frame before done with it first.)
            cmd.PipelineBarrier(Reading, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [], [], []);
            Copy(cmd, MemoryMarshal.AsBytes(_windowWords.AsSpan()), _window, 0);
            written = true;
        }

        if (written)
        {
            var barrier = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit };
            cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, Reading, VkDependencyFlags.None, [barrier], [], []);
        }
    }

    private const VkPipelineStageFlags Reading = VkPipelineStageFlags.VertexShaderBit | VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit;

    private int? InWindow(Tile id)
    {
        var (wx, wy) = (id.I - _centre.I + Window / 2, id.J - _centre.J + Window / 2);
        return wx < 0 || wy < 0 || wx >= Window || wy >= Window ? null : Header + wy * Window + wx;
    }

    /// A painted tile's rows z0 to z1 packed and copied into its squares.
    private void CopyPaint(CommandBuffer cmd, Tile tile, TileEdits edits, int z0, int z1)
    {
        var words = new uint[(z1 - z0 + 1) * PaintRowWords];
        edits.Pack(z0, z1, words);
        _squares.PutRows(tile, z0, words);
        FlushPaint(cmd);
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
        _paint = Buffers.Create(PaintSquares.SlotBytes, usage, MemoryPreference.PreferGpu, "terrain.cover.paint");
        _paintCapacity = 1;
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

    /// The paint waiting to be copied up (PaintSquares.Writes) copied, the buffer made bigger first if there has to be more room than it has;
    /// done before anything copied after it.
    private void FlushPaint(CommandBuffer cmd)
    {
        if (_squares.Capacity > _paintCapacity)
            MovePaint(cmd, [new VkBufferCopy { SrcOffset = new ByteSize64(0), DstOffset = new ByteSize64(0), Size = new ByteSize64((ulong)(_paintCapacity * PaintSquares.SlotBytes)) }]);
        if (_squares.Writes.Count == 0)
            return;
        var staging = Buffers.Staging(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_squares.Data)), "terrain.cover.staging");
        cmd.CopyBuffer(staging.VkBuffer, _paint.VkBuffer, [.. _squares.Writes.Select(w => new VkBufferCopy
            { SrcOffset = new ByteSize64((ulong)(w.From * 4L)), DstOffset = new ByteSize64((ulong)(w.To * 4L)), Size = new ByteSize64((ulong)(w.Count * 4L)) })]);
        Gpu.Defer(staging.Dispose);
        _squares.Written();
        var after = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.TransferWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [after], [], []);
    }

    /// A new buffer for the paint, as big as it has to be, these pieces of the old one copied across on the GPU, the old let go once the
    /// frames using it are done.
    private void MovePaint(CommandBuffer cmd, VkBufferCopy[] pieces)
    {
        const VkBufferUsageFlags usage = VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.TransferDstBit | VkBufferUsageFlags.TransferSrcBit;
        var made = Buffers.Create(_squares.Capacity * PaintSquares.SlotBytes, usage, MemoryPreference.PreferGpu, "terrain.cover.paint");
        if (pieces.Length > 0)
        {
            var before = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.TransferReadBit };
            cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [before], [], []);
            cmd.CopyBuffer(_paint.VkBuffer, made.VkBuffer, pieces);
            var after = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.TransferWriteBit };
            cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [after], [], []);
        }

        var old = _paint;
        Gpu.Defer(old.Dispose);
        (_paint, _paintCapacity) = (made, _squares.Capacity);
        Point();
    }

    /// A new set pointing at the buffers (the old one let go once the frames using it are done).
    private void Point()
    {
        var oldPool = _pool;
        if (!oldPool.IsNull())
            Gpu.Defer(() => Gpu.Device.DestroyDescriptorPool(oldPool, Gpu.Device.VkAllocator));
        var size = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 3 };
        var pool = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 1, PoolSizes = &size };
        _pool = Gpu.Device.CreateDescriptorPool(in pool, Gpu.Device.VkAllocator);
        var layout = SetLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        Set = sets[0];
        var tilesInfo = new VkDescriptorBufferInfo { Buffer = _window.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of((Header + Window * Window) * 4L) };
        var cellsInfo = new VkDescriptorBufferInfo { Buffer = _cells.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(_capacity * SlotBytes) };
        var paintInfo = new VkDescriptorBufferInfo { Buffer = _paint.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(_paintCapacity * PaintSquares.SlotBytes) };
        Gpu.Device.UpdateDescriptorSets([
            new VkWriteDescriptorSet { DstSet = Set, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &tilesInfo },
            new VkWriteDescriptorSet { DstSet = Set, DstBinding = 1, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &cellsInfo },
            new VkWriteDescriptorSet { DstSet = Set, DstBinding = 2, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &paintInfo },
        ], []);
    }

    public void Bind(CommandBuffer cmd, VkPipelineLayout layout) =>
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, layout, 3, [Set], []);

    /// Bound for a compute pass (at set 3, as cover.glsl has it): the snow field's (SnowField), which keeps snow off water.
    public void BindCompute(CommandBuffer cmd, VkPipelineLayout layout) =>
        cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, layout, 3, [Set], []);

    public void Dispose()
    {
        var (window, cells, paint, pool) = (_window, _cells, _paint, _pool);
        if (!pool.IsNull())
            Gpu.Defer(() => Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator));
        if (!window.IsNull())
            Gpu.Defer(window.Dispose);
        if (!cells.IsNull())
            Gpu.Defer(cells.Dispose);
        if (!paint.IsNull())
            Gpu.Defer(paint.Dispose);
        (_window, _cells, _paint, _pool, Set) = (default, default, default, default, default);
    }
}
