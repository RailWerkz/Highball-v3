using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Brutal.VulkanApi.Vma;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The material library's textures on the GPU, for track.frag (the track, roads, crossings, bridges, poles): every loaded material's
/// three maps (albedo, BC1 sRGB; normals, BC5; ambient occlusion and roughness, BC5), each its own texture, in one array the shader
/// picks from by number (a material's maps at 3 × its id); and three small tables it reads beside them: each look's materials (where
/// in the list, how many), the list, and each material's tint, whether it's loaded, how far one repeat covers and whether it's metal.
///
/// Only what a look names is loaded (MaterialLibrary.Look, asked for as meshes are built), at the size its uses' setting asks (Track
/// textures or Road textures), in the background; one not loaded yet is drawn flat grey. Each map's compressed once and cached in
/// %LocalAppData%/Highball/TextureCache/Library. When a size setting changes, what it covers is made again and swapped in material by
/// material, the old drawn meanwhile.
public sealed unsafe class MaterialTextures : IDisposable
{
    /// The most maps the array holds (a material's three).
    public const int MaxMaps = 1024;

    /// A material's maps in turn: colour, normals, ambient occlusion and roughness; and its heights, where it has a Relief: in the array's
    /// last places, counted back (each material's in its info: Remake), as few have any.
    private static readonly BlockCompress.Kind[] Kinds = [BlockCompress.Kind.Color, BlockCompress.Kind.Normal, BlockCompress.Kind.TwoChannels, BlockCompress.Kind.OneChannel];
    private const int Heights = 3;

    private static VkDescriptorSetLayout _setLayout;

    /// Set 0 of track.frag: the maps (an array, not every slot written), the looks, the list, the materials.
    public static VkDescriptorSetLayout SetLayout
    {
        get
        {
            if (!_setLayout.IsNull())
                return _setLayout;
            var bindings = stackalloc VkDescriptorSetLayoutBinding[4];
            bindings[0] = new VkDescriptorSetLayoutBinding
            {
                Binding = 0, DescriptorType = VkDescriptorType.CombinedImageSampler, DescriptorCount = MaxMaps, StageFlags = VkShaderStageFlags.FragmentBit,
            };
            for (var i = 1; i < 4; i++)
                bindings[i] = new VkDescriptorSetLayoutBinding { Binding = i, DescriptorType = VkDescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = VkShaderStageFlags.FragmentBit };
            var flags = stackalloc VkDescriptorBindingFlags[4];
            flags[0] = VkDescriptorBindingFlags.PartiallyBoundBit;
            for (var i = 1; i < 4; i++)
                flags[i] = VkDescriptorBindingFlags.None;
            var bindingFlags = new VkDescriptorSetLayoutBindingFlagsCreateInfo { BindingCount = 4, BindingFlags = flags };
            var info = new VkDescriptorSetLayoutCreateInfo { Next = &bindingFlags, BindingCount = 4, Bindings = bindings };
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

    /// A loaded material's maps and the size they were made for.
    private readonly Dictionary<int, (Texture2D?[] Maps, int Size)> _loaded = [];
    private Task<List<(int Id, int Size, (byte[] Data, (int Offset, int Width, int Height)[] Levels)?[] Maps)>>? _baking;
    private int _looksVersion = -1;
    private bool _dirty;
    private VkDescriptorPool _pool;
    private BufferEx? _looks, _list, _materials;

    /// What's drawn where a material has no such map: flat normals; whole occlusion, middling roughness.
    private readonly Texture2D _flatNormal = Texture2D.Solid(new byte4(128, 128, 255, 255));
    private readonly Texture2D _plainSurface = Texture2D.Solid(new byte4(255, 204, 0, 255));

    public VkDescriptorSet Set { get; private set; }

    /// Whether the uses' materials are loaded and the set's made (the track isn't drawn before).
    public bool Ready { get; private set; }

    public MaterialTextures() => MaterialLibrary.RegisterUses();

    private static string CacheFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Highball", "TextureCache", "Library");

    /// Once a frame, on the main thread: starts loading what's asked for and not loaded at its size, takes in what's done, and remakes
    /// the set and tables when anything's changed.
    public void Update()
    {
        var settings = RailWerkz.Core.Settings.Settings.Current;
        static int Valid(int size) => GroundTextures.Sizes.Contains(size) ? size : 2048;
        var (track, road) = (Valid(settings.TrackTextures), Valid(settings.RoadTextures));

        if (_baking is { IsCompleted: true } baking)
        {
            _baking = null;
            if (baking.IsCompletedSuccessfully)
            {
                foreach (var (id, size, maps) in baking.Result)
                {
                    var made = new Texture2D?[Kinds.Length];
                    for (var m = 0; m < made.Length; m++)
                    {
                        if (maps[m] is not { } map)
                            continue;
                        var (width, height) = (map.Levels[0].Width, map.Levels[0].Height);
                        var format = m == 0 ? Brutal.VulkanApi.VkFormat.Bc1RGBASRGBBlock : m == Heights ? Brutal.VulkanApi.VkFormat.Bc4UNormBlock : Brutal.VulkanApi.VkFormat.Bc5UNormBlock;
                        made[m] = Texture2D.FromBlockLevels($"material.{MaterialLibrary.Materials[id].Name}.{m}", format, width, height, map.Data, map.Levels, later: false);
                    }

                    if (_loaded.TryGetValue(id, out var old))
                        foreach (var texture in old.Maps)
                            texture?.Dispose();
                    _loaded[id] = (made, size);
                }

                _dirty = true;
            }
            else
                Log.Warn($"Materials: {baking.Exception?.GetBaseException().Message}");
        }

        var version = MaterialLibrary.LooksVersion;
        var looks = MaterialLibrary.Looks();
        if (_baking is null)
        {
            var wanted = new Dictionary<int, int>();
            foreach (var (materials, roadSize) in looks)
                foreach (var id in materials)
                    wanted[id] = Math.Max(wanted.GetValueOrDefault(id), roadSize ? road : track);
            var missing = wanted.Where(w => !_loaded.TryGetValue(w.Key, out var l) || l.Size != w.Value).Select(w => (w.Key, w.Value)).ToArray();
            if (missing.Length > 0)
            {
                _baking = Task.Run(() =>
                {
                    using var working = Workers.Pool("Material textures").Begin();
                    return Bake(missing);
                });
            }
        }

        if (version != _looksVersion)
        {
            _looksVersion = version;
            _dirty = true;
        }

        if (!_dirty || _loaded.Count == 0)
            return;
        _dirty = false;
        Remake(looks);
        Ready = true;
    }

    /// Each material's maps from the cache, or compressed from its files (and cached). Worker threads.
    private static List<(int, int, (byte[], (int, int, int)[])?[])> Bake((int Id, int Size)[] wanted)
    {
        var result = wanted.Select(w => (w.Id, w.Size, new (byte[], (int, int, int)[])?[Kinds.Length])).ToList();
        Parallel.For(0, wanted.Length * Kinds.Length, n =>
        {
            var (k, m) = (n / Kinds.Length, n % Kinds.Length);
            var (id, size) = wanted[k];
            var material = MaterialLibrary.Materials[id];
            if ((m < Heights ? MaterialLibrary.MapOf(material, m, size) : material.Relief > 0f ? MaterialLibrary.HeightOf(material, size) : null) is not { } map)
                return;
            try
            {
                var cache = Path.Combine(CacheFolder, GroundTextures.SizeName(map.Size), Path.GetFileNameWithoutExtension(map.File) + ".bc");
                result[k].Item3[m] = GroundTextures.Cached(map.File, cache, map.Size, Kinds[m], fit: true);
            }
            catch (Exception e)
            {
                Log.Warn($"Materials: {material.Name}: {e.Message}");
            }
        });
        return result;
    }

    /// The set and tables made again from what's loaded and the looks asked for.
    private void Remake((int[] Materials, bool RoadSize)[] registered)
    {
        var materials = MaterialLibrary.Materials;

        // Looks: the parts' own (their uses'), then those registered, each where its materials start in the list and how many.
        var looks = new uint[(MaterialLibrary.Parts + registered.Length) * 2];
        var list = new List<uint>();
        void Put(int look, int[] ids)
        {
            looks[look * 2] = (uint)list.Count;
            looks[look * 2 + 1] = (uint)ids.Length;
            list.AddRange(ids.Select(i => (uint)i));
        }

        for (var r = 0; r < registered.Length; r++)
            Put(MaterialLibrary.Parts + r, registered[r].Materials);
        for (var part = 0; part < MaterialLibrary.PartUses.Length; part++)
            if (MaterialLibrary.PartUses[part] is { } use)
            {
                var look = MaterialLibrary.Look(use) - MaterialLibrary.Parts;
                if (look < registered.Length)
                    Put(part, registered[look].Materials);
            }
        if (list.Count == 0)
            list.Add(0);

        // Materials: tint and loaded; metres, metal, scatter, and its heights' place in the array with its relief as the fraction (0: none).
        var info = new float4[Math.Max(materials.Length, 1) * 2];
        foreach (var m in materials)
        {
            info[m.Id * 2] = new float4(m.Tint, _loaded.ContainsKey(m.Id) ? 1f : 0f);
            info[m.Id * 2 + 1] = new float4(m.Metres, m.Metal ? 1f : 0f, m.Scatter, 0f);
        }

        // (A material loaded without a colour map is marked unloaded: its slot's never read.)
        foreach (var (id, (maps, _)) in _loaded)
            if (maps[0] is null)
                info[id * 2].W = 0f;
        var heights = new List<(int Slot, Texture2D Map)>();
        foreach (var (id, (maps, _)) in _loaded)
            if (maps[Heights] is { } map && MaxMaps - 1 - heights.Count >= materials.Length * Heights)
            {
                var slot = MaxMaps - 1 - heights.Count;
                heights.Add((slot, map));
                info[id * 2 + 1].W = slot + Math.Clamp(materials[id].Relief, 0f, 0.9f);
            }

        var (oldPool, oldLooks, oldList, oldMaterials) = (_pool, _looks, _list, _materials);
        var (looksBuffer, listBuffer, materialsBuffer) = (Upload(MemoryMarshal.AsBytes(looks.AsSpan()), "materials.looks"),
            Upload(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(list)), "materials.list"), Upload(MemoryMarshal.AsBytes(info.AsSpan()), "materials.info"));
        (_looks, _list, _materials) = (looksBuffer, listBuffer, materialsBuffer);

        var sizes = stackalloc VkDescriptorPoolSize[2];
        sizes[0] = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = MaxMaps };
        sizes[1] = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 3 };
        var pool = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 2, PoolSizes = sizes };
        _pool = Gpu.Device.CreateDescriptorPool(in pool, Gpu.Device.VkAllocator);
        var layout = SetLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        Set = sets[0];

        var images = new List<(int Slot, VkDescriptorImageInfo Info)>();
        foreach (var (id, (maps, _)) in _loaded)
        {
            for (var m = 0; m < 3; m++)
            {
                var slot = id * 3 + m;
                if (slot >= MaxMaps)
                {
                    Log.Warn($"Materials: more than {MaxMaps / 3} materials; {materials[id].Name} not drawn");
                    break;
                }

                var texture = maps[m] ?? (m == 1 ? _flatNormal : m == 2 ? _plainSurface : null);
                if (texture is null)
                    continue;
                images.Add((slot, new VkDescriptorImageInfo { Sampler = texture.Sampler, ImageView = texture.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal }));
            }
        }

        images.AddRange(heights.Select(h => (h.Slot, new VkDescriptorImageInfo { Sampler = h.Map.Sampler, ImageView = h.Map.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal })));
        var infos = images.Select(i => i.Info).ToArray();
        var lookInfo = new VkDescriptorBufferInfo { Buffer = looksBuffer.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of((long)VK.WHOLE_SIZE) };
        var listInfo = new VkDescriptorBufferInfo { Buffer = listBuffer.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of((long)VK.WHOLE_SIZE) };
        var materialInfo = new VkDescriptorBufferInfo { Buffer = materialsBuffer.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of((long)VK.WHOLE_SIZE) };
        fixed (VkDescriptorImageInfo* imageInfos = infos)
        {
            var writes = new List<VkWriteDescriptorSet>();
            for (var i = 0; i < infos.Length; i++)
                writes.Add(new VkWriteDescriptorSet
                {
                    DstSet = Set, DstBinding = 0, DstArrayElement = images[i].Slot, DescriptorCount = 1,
                    DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = imageInfos + i,
                });
            writes.Add(new VkWriteDescriptorSet { DstSet = Set, DstBinding = 1, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &lookInfo });
            writes.Add(new VkWriteDescriptorSet { DstSet = Set, DstBinding = 2, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &listInfo });
            writes.Add(new VkWriteDescriptorSet { DstSet = Set, DstBinding = 3, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &materialInfo });
            Gpu.Device.UpdateDescriptorSets([.. writes], []);
        }

        Gpu.Defer(() =>
        {
            if (!oldPool.IsNull())
                Gpu.Device.DestroyDescriptorPool(oldPool, Gpu.Device.VkAllocator);
            oldLooks?.Dispose();
            oldList?.Dispose();
            oldMaterials?.Dispose();
        });
    }

    /// A host-visible storage buffer holding these bytes (read by the shader straight from there: they're small and change rarely).
    private static BufferEx Upload(ReadOnlySpan<byte> data, string name)
    {
        var buffer = Buffers.Create(data.Length, VkBufferUsageFlags.StorageBufferBit, MemoryPreference.PreferCpu, name);
        using var mapped = buffer.Map();
        data.CopyTo(mapped.AsSpan());
        return buffer;
    }

    public void Bind(CommandBuffer cmd, VkPipelineLayout layout, int set = 0) =>
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, layout, set, [Set], []);

    public void Dispose()
    {
        foreach (var (maps, _) in _loaded.Values)
            foreach (var texture in maps)
                texture?.Dispose();
        _flatNormal.Dispose();
        _plainSurface.Dispose();
        var (pool, looks, list, materials) = (_pool, _looks, _list, _materials);
        Gpu.Defer(() =>
        {
            if (!pool.IsNull())
                Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator);
            looks?.Dispose();
            list?.Dispose();
            materials?.Dispose();
        });
    }
}
