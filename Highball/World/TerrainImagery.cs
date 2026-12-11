using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The tiles' aerial photos on the GPU, for terrain.frag (set 5): the editor's reference, shown where Shown's on (the View menu's
/// Satellite imagery). The photos of the tiles within Reach of the camera's (TileFiles.ReadImagery, read in the background) in an array
/// of Layers layers (BC1, their whole mip chains), a layer a tile, and a window of Window by Window tiles round the camera saying which
/// layer each tile's is in (counting from 1; 0: none), after the tile it's centred on and whether they're shown. A tile that's gone
/// out of reach gives its layer back; one coming into reach takes a free one, only that layer copied up (after the frames drawing
/// from what was in it: the copy's barrier waits on them).
///
/// Nothing's made till they're first shown (an array of one blank layer stands in): the game never shows them.
public sealed unsafe class TerrainImagery : IDisposable
{
    /// How many tiles round the camera's have their photos read in (each way), how many layers that takes, and how many tiles the
    /// window is a side.
    private const int Reach = 3, Layers = (2 * Reach + 1) * (2 * Reach + 1), Window = 16;

    /// The window's three words before its tiles: the tile it's centred on (relative to the source's origin), and whether they're shown.
    private const int Header = 3;

    private const int Pixels = TileFiles.ImageryPixels;
    private static readonly int Levels = VulkanHelpers.MaxMipLevels(Pixels, Pixels);
    private const VkFormat Format = VkFormat.Bc1RGBASRGBBlock;

    private static VkDescriptorSetLayout _setLayout;
    private ImageEx _image;
    private ImageViewEx _view;
    private VkSampler _sampler;
    private BufferEx _window;
    private VkDescriptorPool _pool;
    private bool _full;

    private readonly int[] _windowWords = new int[Header + Window * Window];
    private bool _windowDue = true;
    private Tile _centre, _wrapped;
    private Tile _origin;

    /// Each tile's layer (by the tile, as the route numbers it), the free layers, which tiles have a photo (looked for once, till
    /// Forget), and the photos being read and read.
    private readonly Dictionary<Tile, int> _layers = [];
    private readonly Stack<int> _free = new();
    private readonly Dictionary<Tile, bool> _has = [];
    private readonly HashSet<Tile> _reading = [];
    private readonly ConcurrentQueue<(Tile Tile, (byte[] Blocks, (int Offset, int Width, int Height)[] Levels)? Photo)> _read = new();

    /// How many photos are read at once.
    private const int ReadsAtOnce = 2;

    public VkDescriptorSet Set { get; private set; }

    /// Whether the photos are shown (the editor's View menu).
    public bool Shown { get; set; }

    public static VkDescriptorSetLayout SetLayout
    {
        get
        {
            if (!_setLayout.IsNull())
                return _setLayout;
            var bindings = stackalloc VkDescriptorSetLayoutBinding[2];
            bindings[0] = new VkDescriptorSetLayoutBinding { Binding = 0, DescriptorType = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = VkShaderStageFlags.FragmentBit };
            bindings[1] = new VkDescriptorSetLayoutBinding { Binding = 1, DescriptorType = VkDescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = VkShaderStageFlags.FragmentBit };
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

    /// A tile's photo looked for afresh (it's been downloaded, or deleted): read again if it's in reach.
    public void Forget(Tile tile)
    {
        _has.Remove(tile);
        if (_layers.Remove(tile, out var layer))
        {
            _free.Push(layer);
            _windowDue = true;
        }
    }

    /// Once a frame, before the world's drawn (outside any render pass): the window centred on the camera's tile (relative to the
    /// source's origin; wrapped: the tiles the shaders' camera's place leaves out, Camera.WrapTiles), the photos in reach read and
    /// copied up, those gone out of it let go.
    public void Update(CommandBuffer cmd, TerrainSource source, Tile camera, Tile wrapped)
    {
        if (_window.IsNull())
            Create(1);
        if (Shown && !_full)
            Create(Layers);
        if (source.Origin != _origin)
        {
            // (Another route, or its origin moved: every photo let go.)
            foreach (var layer in _layers.Values)
                _free.Push(layer);
            _layers.Clear();
            _has.Clear();
            (_origin, _windowDue) = (source.Origin, true);
        }

        if (Shown != (_windowWords[2] != 0))
            (_windowWords[2], _windowDue) = (Shown ? 1 : 0, true);
        if (camera != _centre || wrapped != _wrapped)
            (_centre, _wrapped, _windowDue) = (camera, wrapped, true);

        if (Shown)
            Stream(cmd);

        if (_windowDue)
        {
            _windowDue = false;
            Array.Clear(_windowWords, Header, Window * Window);
            (_windowWords[0], _windowWords[1]) = (_centre.I - _wrapped.I, _centre.J - _wrapped.J);
            foreach (var (tile, layer) in _layers)
                if (InWindow(new Tile(tile.I - _origin.I, tile.J - _origin.J)) is { } at)
                    _windowWords[at] = layer + 1;
            var staging = Buffers.Staging(MemoryMarshal.AsBytes(_windowWords.AsSpan()), "terrain.imagery.staging");
            cmd.CopyBuffer(staging.VkBuffer, _window.VkBuffer, [new VkBufferCopy { SrcOffset = new ByteSize64(0), DstOffset = new ByteSize64(0), Size = new ByteSize64((ulong)(_windowWords.Length * 4)) }]);
            Gpu.Defer(staging.Dispose);
            var barrier = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit };
            cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.FragmentShaderBit, VkDependencyFlags.None, [barrier], [], []);
        }
    }

    /// The tiles in reach (as the route numbers them) nearest first; those out of reach let go; photos read in put in a free layer each,
    /// more of them asked for.
    private void Stream(CommandBuffer cmd)
    {
        var camera = new Tile(_centre.I + _origin.I, _centre.J + _origin.J);
        bool InReach(Tile t) => Math.Max(Math.Abs(t.I - camera.I), Math.Abs(t.J - camera.J)) <= Reach;
        foreach (var (tile, layer) in _layers.ToList())
            if (!InReach(tile))
            {
                _layers.Remove(tile);
                _free.Push(layer);
                _windowDue = true;
            }

        while (_read.TryDequeue(out var done))
        {
            _reading.Remove(done.Tile);
            // (A photo not as it should be is taken as none.)
            _has[done.Tile] = done.Photo is { } read && read.Levels.Length == Levels && read.Levels[0].Width == Pixels;
            if (!_has[done.Tile] || done.Photo is not { } photo || !InReach(done.Tile) || _layers.ContainsKey(done.Tile) || _free.Count == 0)
                continue;
            var layer = _free.Pop();
            Copy(cmd, layer, photo.Blocks, photo.Levels);
            _layers[done.Tile] = layer;
            _windowDue = true;
        }

        if (_reading.Count >= ReadsAtOnce)
            return;
        var wanted = new List<Tile>();
        for (var dj = -Reach; dj <= Reach; dj++)
            for (var di = -Reach; di <= Reach; di++)
                wanted.Add(new Tile(camera.I + di, camera.J + dj));
        foreach (var tile in wanted.OrderBy(t => Math.Max(Math.Abs(t.I - camera.I), Math.Abs(t.J - camera.J))))
        {
            if (_reading.Count >= ReadsAtOnce)
                break;
            if (_layers.ContainsKey(tile) || _reading.Contains(tile) || _has.TryGetValue(tile, out var has) && !has)
                continue;
            _reading.Add(tile);
            _ = Task.Run(() =>
            {
                try
                {
                    _read.Enqueue((tile, TileFiles.ReadImagery(tile)));
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException)
                {
                    RailWerkz.Core.Logging.Log.Warn($"Imagery {TileFiles.NameOf(tile)}: {e.Message}");
                    _read.Enqueue((tile, null));
                }
            });
        }
    }

    private int? InWindow(Tile id)
    {
        var (wx, wy) = (id.I - _centre.I + Window / 2, id.J - _centre.J + Window / 2);
        return wx < 0 || wy < 0 || wx >= Window || wy >= Window ? null : Header + wy * Window + wx;
    }

    /// A photo's mip chain copied into a layer (once the frames drawing from it before are done with it).
    private void Copy(CommandBuffer cmd, int layer, byte[] blocks, (int Offset, int Width, int Height)[] levels)
    {
        var range = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, BaseMipLevel = 0, LevelCount = Levels, BaseArrayLayer = layer, LayerCount = 1 };
        var regions = new VkBufferImageCopy[levels.Length];
        for (var level = 0; level < levels.Length; level++)
            regions[level] = new VkBufferImageCopy
            {
                BufferOffset = ByteSize.Of(levels[level].Offset),
                ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level, BaseArrayLayer = layer, LayerCount = 1 },
                ImageExtent = new VkExtent3D { Width = levels[level].Width, Height = levels[level].Height, Depth = 1 },
            };
        var staging = Buffers.Staging(blocks, "terrain.imagery.staging");
        var image = _image.VkImage;
        Gpu.Barrier(cmd, image, range, VkImageLayout.ShaderReadOnlyOptimal, VkImageLayout.TransferDstOptimal,
            VkPipelineStageFlags.FragmentShaderBit, VkPipelineStageFlags.TransferBit, VkAccessFlags.ShaderReadBit, VkAccessFlags.TransferWriteBit);
        cmd.CopyBufferToImage(staging.VkBuffer, image, VkImageLayout.TransferDstOptimal, regions);
        Gpu.Barrier(cmd, image, range, VkImageLayout.TransferDstOptimal, VkImageLayout.ShaderReadOnlyOptimal,
            VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.FragmentShaderBit, VkAccessFlags.TransferWriteBit, VkAccessFlags.ShaderReadBit);
        Gpu.Defer(staging.Dispose);
    }

    /// The array made, layers of them (one: a blank stand-in, a block a side), cleared, and the set pointing at it and the window.
    private void Create(int layers)
    {
        var full = layers > 1;
        var (size, levels) = full ? (Pixels, Levels) : (4, 1);
        ReleaseImage();
        _image = Gpu.Allocator.CreateImage(new ImageEx.CreateInfo
        {
            Name = "terrain.imagery",
            ImageType = VkImageType._2D,
            ImageFormat = Format,
            ImageExtent = new VkExtent3D { Width = size, Height = size, Depth = 1 },
            ImageMipLevels = levels,
            ImageArrayLayers = layers,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = VkImageUsageFlags.SampledBit | VkImageUsageFlags.TransferDstBit,
            ImageSharingMode = VkSharingMode.Exclusive,
            ImageInitialLayout = VkImageLayout.Undefined,
            AllocPreference = MemoryPreference.PreferGpu,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,
        });
        var all = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, BaseMipLevel = 0, LevelCount = levels, BaseArrayLayer = 0, LayerCount = layers };
        _view = _image.CreateImageView(VkImageViewType._2DArray, all, Gpu.Device.VkAllocator);
        var sampler = Presets.Sampler.SamplerLinearClamped;
        sampler.MaxLod = levels;
        if (Gpu.MaxAnisotropy > 0f)
        {
            sampler.AnisotropyEnable = new Bool32(true);
            sampler.MaxAnisotropy = Gpu.MaxAnisotropy;
        }

        _sampler = Gpu.Device.CreateSampler(in sampler, Gpu.Device.VkAllocator);
        var image = _image.VkImage;
        Gpu.Submit(cmd => Gpu.Barrier(cmd, image, all, VkImageLayout.Undefined, VkImageLayout.ShaderReadOnlyOptimal,
            VkPipelineStageFlags.TopOfPipeBit, VkPipelineStageFlags.FragmentShaderBit, VkAccessFlags.None, VkAccessFlags.ShaderReadBit));
        _full = full;
        _layers.Clear();
        _free.Clear();
        if (full)
            for (var layer = layers - 1; layer >= 0; layer--)
                _free.Push(layer);
        _windowDue = true;

        if (_window.IsNull())
        {
            const VkBufferUsageFlags usage = VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.TransferDstBit;
            _window = Buffers.Create(_windowWords.Length * 4L, usage, MemoryPreference.PreferGpu, "terrain.imagery.tiles");
            Gpu.Submit(cmd => cmd.FillBuffer(_window.VkBuffer, ByteSize.Zero, ByteSize.Of(_windowWords.Length * 4L), 0));
        }

        Point();
    }

    /// A new set pointing at the array and the window (the old one let go once the frames using it are done).
    private void Point()
    {
        var oldPool = _pool;
        if (!oldPool.IsNull())
            Gpu.Defer(() => Gpu.Device.DestroyDescriptorPool(oldPool, Gpu.Device.VkAllocator));
        var sizes = stackalloc VkDescriptorPoolSize[2];
        sizes[0] = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1 };
        sizes[1] = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 1 };
        var pool = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 2, PoolSizes = sizes };
        _pool = Gpu.Device.CreateDescriptorPool(in pool, Gpu.Device.VkAllocator);
        var layout = SetLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        Set = sets[0];
        var imageInfo = new VkDescriptorImageInfo { Sampler = _sampler, ImageView = _view.VkImageView, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var windowInfo = new VkDescriptorBufferInfo { Buffer = _window.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(_windowWords.Length * 4L) };
        Gpu.Device.UpdateDescriptorSets([
            new VkWriteDescriptorSet { DstSet = Set, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &imageInfo },
            new VkWriteDescriptorSet { DstSet = Set, DstBinding = 1, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &windowInfo },
        ], []);
    }

    public void Bind(CommandBuffer cmd, VkPipelineLayout layout) =>
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, layout, 5, [Set], []);

    /// The array, its view and its sampler let go once the frames using them are done.
    private void ReleaseImage()
    {
        if (_image.IsNull())
            return;
        var (image, view, sampler) = (_image, _view, _sampler);
        Gpu.Defer(() =>
        {
            Gpu.Device.DestroySampler(sampler, Gpu.Device.VkAllocator);
            view.Dispose();
            image.Dispose();
        });
        (_image, _view, _sampler) = (default, default, default);
    }

    public void Dispose()
    {
        ReleaseImage();
        var (window, pool) = (_window, _pool);
        if (!pool.IsNull())
            Gpu.Defer(() => Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator));
        if (!window.IsNull())
            Gpu.Defer(window.Dispose);
        (_window, _pool, Set) = (default, default, default);
    }
}
