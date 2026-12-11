using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Brutal.VulkanApi.Vma;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// A plant model's corner: where it is (its foot at 0), which way it faces, where on its texture.
[StructLayout(LayoutKind.Sequential)]
public readonly record struct PlantVertex(float3 Position, float3 Normal, float2 Uv)
{
    public static readonly VertexAttribute[] Layout = [new(0, 3, 0), new(1, 3, 12), new(2, 2, 24)];
}

/// One plant standing: where (metres from the origin tile, its x and z wrapped: Camera.Wrap), how big, its tint and its random number (which turns
/// it, and says how soon it thins out with distance).
[StructLayout(LayoutKind.Sequential)]
public struct PlantInstance
{
    public float4 Place;
    public float4 Look;

    public static readonly VertexAttribute[] Layout = [new(3, 4, 0), new(4, 4, 16)];
}

/// What grows on the route: grass and flowers close to, bushes further, trees out to the Tree distance setting's reach (past it the far
/// woods, canopy.frag, carry on to the horizon) (Content/Meshes/Vegetation, their
/// textures in its Textures/1K or Textures/2K, as the Plant textures setting asks: a texture missing at 2K is read at 1K; made by
/// Tools/Vegetation/import_vegetation.py). When the setting changes, the plants' models and textures are loaded again and the trees'
/// impostors baked again; the cells stand as they are. Grown in cells round the camera (grass in 32 m cells,
/// bushes and trees in 128 m ones near, bigger further), each on a worker from its tile's land cover (WorldCover's 8 m classes), what's painted over it in
/// the editor (TileEdits.Vegetation), its heights and its trackbed (nothing grows on the formation, and nothing woody near it); the
/// same wherever it's seen from, each cell seeded by its place on the route. A cell's grown again only when what it stands on
/// changes: its tile's heights come in, or are shaped, or its vegetation's painted.
///
/// Trees further off are grown in bigger cells, ring by ring (Rings), each only the share of its trees that can be kept that far.
///
/// Each plant's levels of detail (a grass's every blade, half and a quarter of them; a bush's or tree's full bark, its reduced bark;
/// a tree's octahedral impostor far off, baked when it loads: ImpostorBaker) draw the same instances, each collapsing outside its
/// distances and dithering into the next across the change (plant_common.glsl). Every cell's instances stand in one pool on the GPU;
/// every frame the GPU culls them (vegetation_cull.comp) into each level's place, counting its indirect draw, so a level's one draw
/// however many cells there are and the CPU never walks the plants (Update, before the frame's drawing; Draw, in it). Lit as the world is (plant.frag, impostor.frag), shadowed by the sun, and casting shadows into it (DrawShadows).
public sealed class Vegetation : IDisposable
{
    private enum Group { Grass, Bush, Tree }

    /// A plant: its model's name, what it is, whether it's a conifer, how often it's picked of its group, how big it's drawn, and
    /// whether it keeps its own colours (a flower) rather than the ground's.
    private sealed record Species(string Name, Group Group, bool Conifer, float Share, float Scale = 1f, bool Flower = false)
    {
        /// Whether it's one of KSA's (its colour maps' detail is round the ground's colour, so its tint's the ground's).
        public bool Ksa => Name.StartsWith("ksa_", StringComparison.Ordinal);
    }

    private static readonly Species[] All =
    [
        new("grass_tussocks", Group.Grass, false, 520f, 0.65f), new("grass_tall", Group.Grass, false, 170f, 0.55f),
        new("grass_wispy", Group.Grass, false, 260f, 0.65f), new("grass_short", Group.Grass, false, 320f, 0.7f),
        new("flowers_orange_purple", Group.Grass, false, 22f, 0.6f, true), new("flowers_grass", Group.Grass, false, 55f, 0.6f, true),
        new("flowers_yellow", Group.Grass, false, 22f, 0.6f, true),

        // (The KSA saplings and seedlings in the bushes' place: three about 4 m, three about 1.5 m.)
        new("ksa_tree_10", Group.Bush, false, 3f), new("ksa_tree_11", Group.Bush, false, 3f), new("ksa_tree_12", Group.Bush, false, 3f),
        new("ksa_tree_13", Group.Bush, false, 2f), new("ksa_tree_14", Group.Bush, false, 2f), new("ksa_tree_15", Group.Bush, false, 2f),

        // (The KSA trees, for comparing (Tools/Vegetation/import_vegetation.py ksa): three tall, six middling. The forest pack's are
        // oak, maple, pine (a conifer), ash, birch, tall_birch, common_birch, fir (a conifer), deciduous, apple, cherry and noble_fir
        // (a conifer), 6, 6, 5, 5, 5, 4, 4, 4, 3, 3, 3 and 3.)
        new("ksa_tree_1", Group.Tree, false, 5f), new("ksa_tree_2", Group.Tree, false, 5f), new("ksa_tree_3", Group.Tree, false, 5f),
        new("ksa_tree_4", Group.Tree, false, 4f), new("ksa_tree_5", Group.Tree, false, 4f), new("ksa_tree_6", Group.Tree, false, 4f),
        new("ksa_tree_7", Group.Tree, false, 4f), new("ksa_tree_8", Group.Tree, false, 4f), new("ksa_tree_9", Group.Tree, false, 4f),
    ];

    /// How far each group's seen (metres): grass and bushes thin out to nothing by then, each its own way (plant_common.glsl); trees are
    /// all kept to the last fifth of it and thin out across that.
    private static float ReachOf(Group group) => group switch { Group.Grass => 300f, Group.Bush => 450f, _ => TreeReach };

    /// The Tree distance setting's reach (metres): Low, Medium and High so far, Ultra as far as the view distance.
    public static float TreeDistanceOf(int level) => level switch
    {
        <= 0 => 2000f,
        1 => 4000f,
        2 => 8000f,
        _ => RailWerkz.Core.Settings.Settings.Current.ViewDistance,
    };

    /// How far trees are drawn now: the Tree distance setting's reach, never past the view distance.
    public static float TreeReach => MathF.Min(TreeDistanceOf(RailWerkz.Core.Settings.Settings.Current.TreeDistance),
        MathF.Max(RailWerkz.Core.Settings.Settings.Current.ViewDistance, 500f));

    /// Where the far woods (canopy.frag) come in under the trees (metres): across the trees' last fifth where they reach no further than
    /// Medium's; from WoodsUnder where they reach further, the trees standing out of them on to their reach.
    public static float WoodsFrom => MathF.Min(TreeReach * 0.8f, WoodsUnder);
    private const float WoodsUnder = 3000f;

    /// Past this far (metres), fewer trees are kept the farther they are: ThinFrom over the distance of them, those with the lowest
    /// random numbers, each drawn a little bigger to keep the woods' cover (plant_common.glsl's treeShare). A tree there's a few pixels
    /// across; under a pixel and a half it's left out (vegetation_cull.comp), the far woods under it carrying on.
    private const float ThinFrom = 1500f;

    /// The rings trees are grown in round the camera: each its cells' size (metres a side, within a tile), from and to how far (metres).
    /// The first's cells grow every tree; a further ring's only the share of them its nearest trees can keep (Share), so the far ones
    /// cost as few as are drawn. Neighbouring rings hand over across a stretch either side of where they meet (Handover), each tree by a
    /// steady number of its own (vegetation_cull.comp), their cells grown out to its far side.
    private readonly record struct Ring(int Size, float From, float To)
    {
        public float Share => From <= 0f ? 1f : MathF.Min(1f, ThinFrom / (From - Handover(From)) + 0.04f);
    }

    private static readonly Ring[] Rings =
    [
        new(TreeCell, 0f, 2000f), new(512, 2000f, 5000f), new(1024, 5000f, 9000f), new(2048, 9000f, 15000f), new(2048, 15000f, 25000f),
        new(2048, 25000f, float.PositiveInfinity),
    ];

    /// How far either side of where two rings meet they hand over (metres).
    private static float Handover(float at) => at * 0.05f;

    /// The size a far ring's cell's grown in steps of (metres): each step's trees from the thickest its 8 m cover calls for, each kept
    /// as its own place's calls for.
    private const int FarStep = 64;

    /// Where a plant's detail changes (metres from the camera, each instance's own up to a tenth either way): a grass's every blade to
    /// half of them, then a quarter; a bush's or tree's full bark to its reduced bark; a tree to its impostor.
    private const float GrassHalf = 10f, GrassQuarter = 35f, BarkReduced = 55f, TreeImpostor = 300f;

    /// Where a bush with far cards of its own (KSA's) changes to them (metres; a tree's at TreeImpostor).
    private const float BushCards = 150f;

    /// How near the camera plants are gathered whether or not they're in view, for the shadows they cast into it (metres); and, further
    /// out, the longest a plant's shadow's taken to be (metres, the sun low) for whether it reaches into view, so one out of view whose
    /// shadow falls in it is kept (else it pops in and out of the shadows as the view turns).
    private const float ShadowNear = 120f, LongestShadow = 200f;

    /// How long the longest tree's shadow is this frame (metres, on level ground; no longer than LongestShadow, none with the sun down),
    /// so DrawShadows draws into a near cascade the trees further off whose shadows fall in it.
    private float _treeShadow;

    /// The longest tree's shadow with the sun that way (its tallest species at its largest size, grown a little for thinning).
    private float TreeShadow(float3 sun)
    {
        if (sun.Y <= 0.02f)
            return 0f;
        var tallest = 0f;
        for (var s = 0; s < All.Length; s++)
            if (All[s].Group == Group.Tree)
                tallest = MathF.Max(tallest, _heights[s]);
        var across = MathF.Sqrt(sun.X * sun.X + sun.Z * sun.Z);
        return MathF.Min(LongestShadow, tallest * 1.3f * across / sun.Y);
    }

    /// The farthest sun shadow cascade each group casts into (SunShadows: 0 the nearest, out to 15 m; 1 out to 60 m): grass only the
    /// nearest, bushes the near two, trees all of them. Past those a blade's or a sapling's a fraction of a cascade's texel.
    private static int LastCascadeOf(Group group) => group switch { Group.Grass => 1, Group.Bush => 1, _ => int.MaxValue };

    /// The first cascade trees cast into as their plainest model (texels a fifth of a metre and more: finer than it).
    private const int CoarseFrom = 2;

    /// How much a plant's normals lean up: a grass's nearly all the way (lit as the ground it grows from); its leaves' a third of the
    /// way (their cards face out of the crown, so unleaned its far side and its underside go dark against the sun, where light through
    /// and between the leaves keeps a real crown soft: v1 leaned them so, and its trees looked the better for it; an impostor's as its
    /// leaves'); its bark's not at all (a solid thing, under 0.1).
    private const float GrassLean = 0.975f, LeafLean = 0.35f;

    /// Cells' sizes (metres a side, so many to a tile): grass's, and the bushes' and trees'.
    private const int GrassCell = 32, TreeCell = 128;

    /// How many cells are grown at once, on workers.
    private static readonly int MostBuilding = Math.Max(2, Environment.ProcessorCount / 2);

    [StructLayout(LayoutKind.Sequential)]
    public struct Push
    {
        public float4x4 ViewProjection;
        public float4 Camera;
        public float4 CameraLow;
        public float4 Sun;
        public float4 Band;
    }

    private const VkShaderStageFlags Stages = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit;

    /// One draw of a plant: one of its levels (a mesh with its texture, or its impostor), drawn from From to To metres off; its
    /// place this frame in the culled buffer (First, Capacity: as many as could be in it), its instances counted there on the GPU.
    private sealed class Level
    {
        public required int Species { get; init; }
        public required Mesh Mesh { get; init; }
        public required TextureBinding Texture { get; init; }
        public required float From { get; init; }
        public required float To { get; init; }
        public required float Lean { get; init; }
        public bool Impostor { get; init; }
        /// Whether its cut-out's a map of its own (its texture's second; else its colour map's alpha).
        public bool OwnCutout { get; init; }
        /// An impostor's sphere's centre's height and radius, at a size of 1.
        public float Centre { get; init; }
        public float Radius { get; init; }
        public int First, Capacity;
    }

    /// A cell grown: its instances' place in the pool (Start, Length), and how many of each species.
    private sealed record Grown(int Start, int Length, int[] Count);

    /// A cell round the camera: what's drawn of it, whether it's being grown, whether what it stands on has changed since it was, and
    /// whether it's been let go (what's being grown for it then is thrown away, or not grown at all).
    private sealed class Cell
    {
        public Grown? Drawn;
        public volatile bool Dropped;
        public bool Building, Stale;
    }

    /// A cell: grass's, or a tree ring's (Ring; the first's holds the bushes too).
    private readonly record struct CellKey(bool Grass, int Ring, int X, int Z)
    {
        public int Size => Grass ? GrassCell : Rings[Ring].Size;
        public double X0 => (double)X * Size;
        public double Z0 => (double)Z * Size;
        public Tile Tile => Tiles.Under(X0 + 1.0, Z0 + 1.0);
    }

    /// The pool's places (instances): taken and given back, first fit, those next to each other given back made one, the top let down
    /// when what's under it's given back.
    private sealed class Places
    {
        private readonly SortedList<int, int> _free = [];

        /// Past the last place taken.
        public int Top { get; private set; }

        public int Take(int count)
        {
            for (var k = 0; k < _free.Count; k++)
            {
                var (start, length) = (_free.Keys[k], _free.Values[k]);
                if (length < count)
                    continue;
                _free.RemoveAt(k);
                if (length > count)
                    _free.Add(start + count, length - count);
                return start;
            }

            var at = Top;
            Top += count;
            return at;
        }

        public void Give(int start, int count)
        {
            var keys = _free.Keys;
            var (lo, hi) = (0, keys.Count);
            while (lo < hi)
            {
                var mid = (lo + hi) / 2;
                if (keys[mid] < start)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            if (lo < keys.Count && keys[lo] == start + count)
            {
                count += _free.Values[lo];
                _free.RemoveAt(lo);
            }

            if (lo > 0 && keys[lo - 1] + _free.Values[lo - 1] == start)
            {
                start = keys[lo - 1];
                count += _free.Values[lo - 1];
                _free.RemoveAt(lo - 1);
            }

            if (start + count >= Top)
                Top = start;
            else
                _free.Add(start, count);
        }

        public void Clear()
        {
            _free.Clear();
            Top = 0;
        }
    }

    private readonly List<Level> _levels = [];
    private readonly List<Mesh> _meshes = [];
    private readonly List<Texture2D> _images = [];
    private readonly Dictionary<string, PlantTexture> _textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<TextureBinding> _bindings = [];
    private readonly bool[] _present = new bool[All.Length];
    private readonly float[] _heights = new float[All.Length];
    private bool _loaded;

    /// The sizes the Plant textures setting offers, and the size loaded.
    public static readonly int[] TextureSizes = [1024, 2048];
    private int _textureSize;
    private static int WantedSize => TextureSizes.Contains(RailWerkz.Core.Settings.Settings.Current.PlantTextures)
        ? RailWerkz.Core.Settings.Settings.Current.PlantTextures
        : TextureSizes[0];

    /// The Tree density setting's share of the trees the land calls for (Off: none): Low, Medium, High, Ultra (all of them), Insane (a quarter more).
    public static readonly float[] TreeShares = [0.25f, 0.5f, 0.75f, 1f, 1.25f];
    private static float WantedTreeShare => TreesShown ? TreeShares[Math.Min(RailWerkz.Core.Settings.Settings.Current.TreeDensity, TreeShares.Length - 1)] : 0f;

    /// Whether there are trees (and far woods) at all: the Tree density setting isn't Off.
    public static bool TreesShown => RailWerkz.Core.Settings.Settings.Current.TreeDensity >= 0;
    private float _treeShare = WantedTreeShare;

    /// The Grass density setting's share of the grass the land calls for (Off: none, and no bushes), Low to Insane: Low as it always grew, each step a quarter more.
    public static readonly float[] GrassShares = [1f, 1.25f, 1.5f, 1.75f, 2f];
    private static float WantedGrassShare => RailWerkz.Core.Settings.Settings.Current.GrassDensity < 0 ? 0f
        : GrassShares[Math.Min(RailWerkz.Core.Settings.Settings.Current.GrassDensity, GrassShares.Length - 1)];
    private float _grassShare = WantedGrassShare;

    /// Whether the settings leave nothing for a cell to grow: grass's, with the grass off; a tree ring's, with the trees off (the first's,
    /// which grows the bushes too, with both off).
    private bool Off(CellKey key) => key.Grass ? _grassShare <= 0f : _treeShare <= 0f && (key.Ring > 0 || _grassShare <= 0f);

    private readonly Dictionary<CellKey, Cell> _cells = [];
    private readonly ConcurrentQueue<(CellKey Key, Cell Cell, PlantInstance[] Instances, int[] Count)> _grown = new();
    private int _building;
    private int _frame;

    /// What each tile near the camera stood on when last looked at: its data, its full heights' version, its trackbed.
    private readonly Dictionary<Tile, (TerrainSource.TileData Data, int Heights, object? Trackbed)> _seen = [];

    /// Every cell's instances, in one pool on the GPU (its places Places; a place given back zeroed, its size 0, so the cull passes it
    /// over); how many it holds; how many of each species stand in it.
    private BufferEx _pool;
    private int _poolCapacity;
    private readonly Places _places = new();
    private readonly long[] _speciesTotal = new long[All.Length];

    /// What's to be done to the pool before this frame's cull: places zeroed, and cells' instances copied in from staging buffers.
    private readonly List<(int Start, int Length)> _zeroed = [];
    private readonly List<(BufferEx Staging, int Start, int Length)> _uploads = [];

    /// This frame's culled instances, each level's in its place; the levels' indirect draws; what the cull's told (FrameWords and each
    /// level's); and the cull itself (vegetation_cull.comp).
    private BufferEx _culled, _draws, _frameInfo;
    private int _culledCapacity, _drawsLevels;
    private VkDescriptorSetLayout _cullSetLayout;
    private VkDescriptorPool _cullPool;
    private VkDescriptorSet _cullSet;
    private VkPipelineLayout _cullLayout;
    private VkPipeline _cull;
    private bool _culledAny;

    /// What the cull's told before its levels (vegetation_cull.comp's Frame), in 32-bit words.
    private const int FrameWords = 6 * 4 + 8 * 4 + 32 * 4 + 32 * 4 + 4 + 4;

    // --- Loading. ---

    /// The plants' models, their textures, and the trees' impostors baked: once, the first frame. A plant whose model's missing is left
    /// out.
    private void Load()
    {
        _loaded = true;
        _textureSize = WantedSize;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var quad = Own(Mesh.Create<PlantVertex>(
            [
                new(new float3(-1f, -1f, 0f), new float3(0f, 0f, 1f), new float2(0f, 1f)), new(new float3(1f, -1f, 0f), new float3(0f, 0f, 1f), new float2(1f, 1f)),
                new(new float3(1f, 1f, 0f), new float3(0f, 0f, 1f), new float2(1f, 0f)), new(new float3(-1f, 1f, 0f), new float3(0f, 0f, 1f), new float2(0f, 0f)),
            ],
            PlantVertex.Layout, [0u, 1u, 2u, 0u, 2u, 3u]));

        using var baker = new ImpostorBaker();
        for (var s = 0; s < All.Length; s++)
        {
            var species = All[s];
            var path = ContentPath.Get($"Meshes/Vegetation/{species.Name}.glb");
            Dictionary<string, (string Texture, ModelFile.Shape Shape)> parts;
            try
            {
                if (!File.Exists(path))
                {
                    Log.Warn($"Vegetation: no {species.Name}.glb (Tools/Vegetation/import_vegetation.py makes it)");
                    continue;
                }

                parts = ModelFile.ReadParts(path).ToDictionary(p => p.Key.Split('|')[0], p => (p.Key.Split('|').ElementAtOrDefault(1) ?? "", p.Value));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
            {
                Log.Warn($"Vegetation: {species.Name}: {e.Message}");
                continue;
            }

            (Mesh Mesh, PlantTexture Texture)? Part(string name) =>
                parts.TryGetValue(name, out var part) && (name == "Cards" ? Upright(part.Shape) : part.Shape) is { Indices.Length: > 0 } shape
                    ? (Own(MeshOf(shape)), TextureOf(part.Texture)) : null;

            _heights[s] = parts.Values.SelectMany(p => p.Shape.Positions).Select(p => p.Y).DefaultIfEmpty(1f).Max();
            if (species.Group == Group.Grass)
            {
                foreach (var (name, from, to) in new[] { ("Lod0", 0f, GrassHalf), ("Lod1", GrassHalf, GrassQuarter), ("Lod2", GrassQuarter, float.PositiveInfinity) })
                    if (Part(name) is { } lod)
                        _levels.Add(new Level
                        {
                            Species = s, Mesh = lod.Mesh, Texture = lod.Texture.Binding, OwnCutout = lod.Texture.OwnCutout, From = from, To = to, Lean = GrassLean,
                        });
                _present[s] = true;
                continue;
            }

            if (Part("Bark") is not { } trunk || Part("Leaves") is not { } crown)
            {
                Log.Warn($"Vegetation: {species.Name}.glb has no Bark or no Leaves");
                continue;
            }

            var ((bark, barkTexture), (leaves, leafTexture)) = (trunk, crown);

            // (Its reduced bark, and its reduced leaves where it has them, past BarkReduced; past those, its far cards where it has them
            // (KSA's), else a tree's impostor.)
            var reduced = Part("BarkReduced")?.Mesh ?? bark;
            var fewerLeaves = Part("LeavesReduced")?.Mesh;
            var cards = Part("Cards");
            var far = cards is not null ? species.Group == Group.Tree ? TreeImpostor : BushCards : species.Group == Group.Tree ? TreeImpostor : float.PositiveInfinity;
            _levels.Add(new Level { Species = s, Mesh = bark, Texture = barkTexture.Binding, OwnCutout = barkTexture.OwnCutout, From = 0f, To = BarkReduced, Lean = 0f });
            _levels.Add(new Level { Species = s, Mesh = reduced, Texture = barkTexture.Binding, OwnCutout = barkTexture.OwnCutout, From = BarkReduced, To = far, Lean = 0f });
            _levels.Add(new Level
            {
                Species = s, Mesh = leaves, Texture = leafTexture.Binding, OwnCutout = leafTexture.OwnCutout, From = 0f, To = fewerLeaves is null ? far : BarkReduced, Lean = LeafLean,
            });
            if (fewerLeaves is not null)
                _levels.Add(new Level { Species = s, Mesh = fewerLeaves, Texture = leafTexture.Binding, OwnCutout = leafTexture.OwnCutout, From = BarkReduced, To = far, Lean = LeafLean });
            _present[s] = true;
            if (cards is { } flat)
            {
                _levels.Add(new Level
                {
                    Species = s, Mesh = flat.Mesh, Texture = flat.Texture.Binding, OwnCutout = flat.Texture.OwnCutout, From = far, To = float.PositiveInfinity, Lean = LeafLean,
                });
                continue;
            }

            if (species.Group != Group.Tree)
                continue;

            // (Its impostor, baked from its full bark and leaves, framed on the sphere round them.)
            var corners = parts["Bark"].Shape.Positions.Concat(parts["Leaves"].Shape.Positions).ToArray();
            var (low, high) = (corners.Min(p => p.Y), corners.Max(p => p.Y));
            var centre = (low + high) * 0.5f;
            var radius = corners.Max(p => MathF.Sqrt(p.X * p.X + (p.Y - centre) * (p.Y - centre) + p.Z * p.Z)) * 1.02f;
            var (color, normal) = baker.Bake([new(bark, barkTexture.Binding, false, barkTexture.OwnCutout), new(leaves, leafTexture.Binding, true, leafTexture.OwnCutout)],
                new float3(0f, centre, 0f), radius, species.Name);
            _images.Add(color);
            _images.Add(normal);
            var atlases = new TextureBinding(color, normal);
            _bindings.Add(atlases);
            _levels.Add(new Level
            {
                Species = s, Mesh = quad, Texture = atlases, From = TreeImpostor, To = float.PositiveInfinity, Lean = LeafLean, Impostor = true, Centre = centre, Radius = radius,
            });
        }

        Log.Info($"Vegetation: {_present.Count(p => p)} plants of {All.Length}, {_levels.Count} levels, loaded and baked in {watch.ElapsedMilliseconds} ms");
    }

    /// A plant's far cards with only their upright ones: KSA's have a card lying flat across the middle of the crown as well, which from
    /// above shows as a disc over the tree, and shades its trunk and the ground under it as one.
    private static ModelFile.Shape Upright(ModelFile.Shape shape)
    {
        var kept = new List<uint>(shape.Indices.Length);
        for (var k = 0; k + 2 < shape.Indices.Length; k += 3)
        {
            var (a, b, c) = (shape.Positions[shape.Indices[k]], shape.Positions[shape.Indices[k + 1]], shape.Positions[shape.Indices[k + 2]]);
            var (u, v) = (b - a, c - a);
            var n = new float3(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
            var length = MathF.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z);
            if (length > 0f && MathF.Abs(n.Y) / length < FlatCard)
                kept.AddRange([shape.Indices[k], shape.Indices[k + 1], shape.Indices[k + 2]]);
        }

        return shape with { Indices = [.. kept] };
    }

    /// How near level (the share of a card's facing that's up) a card has to lie to be left out of the far cards.
    private const float FlatCard = 0.7f;

    private Mesh Own(Mesh mesh)
    {
        _meshes.Add(mesh);
        return mesh;
    }

    private static Mesh MeshOf(ModelFile.Shape shape)
    {
        var vertices = new PlantVertex[shape.Positions.Length];
        for (var k = 0; k < vertices.Length; k++)
            vertices[k] = new PlantVertex(shape.Positions[k], shape.Normals[k], shape.Uvs[k]);
        return Mesh.Create<PlantVertex>(vertices, PlantVertex.Layout, shape.Indices);
    }

    /// A plant's part's maps as they're bound (plant_maps.glsl: colour, cut-out, normal, occlusion-roughness-metalness, thickness),
    /// and whether they're KSA's (read as its clutter's are).
    private sealed record PlantTexture(TextureBinding Binding, bool OwnCutout);

    /// The maps a part goes without: a flat normal, no occlusion, roughness 0.85 and no metal, and nothing thick (all light through).
    private Texture2D? _flatNormal, _plainSurface, _thin;

    /// A texture's binding, made the first time it's wanted: a PNG (its cut-out in its alpha) from Textures at the size the setting
    /// asks for, the other maps plain; or, named ksa/<name>, the KSA trees' block-compressed maps from Textures/KSA: <name>_Diffuse
    /// (read linear: plant_maps.glsl decodes it), _Opacity, _Normal, _Pbr and _Thickness, those it has (solid, flat, plain or thin
    /// where it hasn't: their colour maps' alpha isn't a cut-out). White where there's no colour map, or it won't load.
    private PlantTexture TextureOf(string name)
    {
        if (_textures.TryGetValue(name, out var known))
            return known;
        Texture2D Load(Func<Texture2D> load)
        {
            Texture2D image;
            try
            {
                image = load();
            }
            catch (Exception e) when (e is IOException or InvalidDataException)
            {
                Log.Warn($"Vegetation: {name}: {e.Message}");
                image = Texture2D.Solid(new byte4(255, 255, 255, 255));
            }

            _images.Add(image);
            return image;
        }

        var flatNormal = _flatNormal ??= Load(() => Texture2D.Solid(new byte4(128, 128, 255, 255)));
        var plainSurface = _plainSurface ??= Load(() => Texture2D.Solid(new byte4(255, 217, 0, 255)));
        var thin = _thin ??= Load(() => Texture2D.Solid(new byte4(0, 0, 0, 255)));
        TextureBinding binding;
        var ownCutout = false;
        if (name.StartsWith("ksa/", StringComparison.Ordinal))
        {
            string Map(string kind) => ContentPath.Get($"Meshes/Vegetation/Textures/KSA/{name[4..]}_{kind}.ktx2");
            Texture2D Or(string kind, bool srgb, Texture2D otherwise) => File.Exists(Map(kind)) ? Load(() => Texture2D.LoadKtx2File(Map(kind), srgb)) : otherwise;
            var white = Load(() => Texture2D.Solid(new byte4(255, 255, 255, 255)));
            ownCutout = true;
            binding = new TextureBinding(Or("Diffuse", false, white), Or("Opacity", false, white), Or("Normal", false, flatNormal), Or("Pbr", false, plainSurface),
                Or("Thickness", false, thin));
        }
        else
        {
            var path = ContentPath.Get($"Meshes/Vegetation/Textures/{GroundTextures.SizeName(_textureSize)}/{name}");
            if (!File.Exists(path))
                path = ContentPath.Get($"Meshes/Vegetation/Textures/{GroundTextures.SizeName(TextureSizes[0])}/{name}");
            var image = Load(() => name.Length > 0 && File.Exists(path) ? Texture2D.LoadFile(path, true, true, srgb: true) : Texture2D.Solid(new byte4(255, 255, 255, 255)));
            binding = new TextureBinding(image, image, flatNormal, plainSurface, thin);
        }

        _bindings.Add(binding);
        return _textures[name] = new PlantTexture(binding, ownCutout);
    }

    // --- Keeping the cells round the camera. ---

    /// Brings the cells round the camera up to date and gathers those in view for this frame's draws. Before the frame's drawing
    /// starts (it records copies).
    public void Update(CommandBuffer cmd, TerrainSource source, Camera camera, float aspect, int height, float3 sun)
    {
        _culledAny = false;
        _frame++;
        if (_loaded && WantedSize != _textureSize)
            Unload();
        if (!_loaded)
            Load();
        if (_levels.Count == 0)
            return;

        TakeGrown();
        // (The Tree or Grass density setting changed: every cell of it grown again, drawn as it was till it is.)
        if (WantedTreeShare != _treeShare || WantedGrassShare != _grassShare)
        {
            var (trees, grass) = (WantedTreeShare != _treeShare, WantedGrassShare != _grassShare);
            // (Bushes, grown with the first ring's trees, come and go with the grass.)
            var bushes = _grassShare <= 0f != WantedGrassShare <= 0f;
            (_treeShare, _grassShare) = (WantedTreeShare, WantedGrassShare);
            foreach (var (key, cell) in _cells)
                if (key.Grass ? grass : trees || bushes && key.Ring == 0)
                    cell.Stale = true;
        }

        MarkChanged(source, camera);
        Want(source, camera);
        Cull(cmd, camera, aspect, height, sun);
    }

    /// The cells grown on the workers since last frame put in the pool (copied in before this frame's cull), in place of what they had.
    private void TakeGrown()
    {
        while (_grown.TryDequeue(out var done))
        {
            _building--;
            done.Cell.Building = false;
            if (done.Cell.Dropped || !_cells.TryGetValue(done.Key, out var cell) || cell != done.Cell)
                continue;
            if (cell.Drawn is { } old)
                Release(old);
            cell.Drawn = Place(done.Instances, done.Count);
        }
    }

    /// A cell's instances given places in the pool, to be copied in before this frame's cull.
    private Grown Place(PlantInstance[] instances, int[] count)
    {
        if (instances.Length == 0)
            return new Grown(0, 0, count);
        var start = _places.Take(instances.Length);
        _uploads.Add((Buffers.Staging(MemoryMarshal.AsBytes(instances.AsSpan()), "vegetation.cell"), start, instances.Length));
        for (var s = 0; s < count.Length; s++)
            _speciesTotal[s] += count[s];
        return new Grown(start, instances.Length, count);
    }

    /// A cell's places in the pool given back, zeroed before this frame's cull.
    private void Release(Grown grown)
    {
        if (grown.Length == 0)
            return;
        // (Not copied in yet: never to be.)
        var pending = _uploads.FindIndex(u => u.Start == grown.Start);
        if (pending >= 0)
        {
            _uploads[pending].Staging.Dispose();
            _uploads.RemoveAt(pending);
        }

        _places.Give(grown.Start, grown.Length);
        _zeroed.Add((grown.Start, grown.Length));
        for (var s = 0; s < grown.Count.Length; s++)
            _speciesTotal[s] -= grown.Count[s];
    }

    /// The cells whose ground has changed marked to be grown again: a tile near the camera whose data, full heights or trackbed have
    /// changed (all its cells), the rows of a tile painted, and the heights shaped.
    private void MarkChanged(TerrainSource source, Camera camera)
    {
        var reach = TreeReach + Tiles.Size;
        var (t0, t1) = (Tiles.Under(camera.X - reach, camera.Z + reach), Tiles.Under(camera.X + reach, camera.Z - reach));
        for (var j = t0.J; j <= t1.J; j++)
            for (var i = t0.I; i <= t1.I; i++)
            {
                var tile = new Tile(i, j);
                if (!source.TilesHeld.TryGetValue(tile, out var data))
                {
                    if (_seen.Remove(tile))
                        Mark(tile, 0, Tiles.Size);
                    continue;
                }

                var now = (data, data.HeightsVersion, (object?)data.Edits?.Trackbed);
                if (!_seen.TryGetValue(tile, out var was) || was != now)
                {
                    if (_seen.ContainsKey(tile))
                        Mark(tile, 0, Tiles.Size);
                    _seen[tile] = now;
                }

                if (data.Edits?.TakePlantRows() is var (z0, z1))
                    Mark(tile, z0 * TileEdits.GroundCell, (z1 + 1) * TileEdits.GroundCell);
            }

        foreach (var (x0, z0, x1, z1) in source.TakePlantChanges())
            foreach (var (key, cell) in _cells)
                if (key.X0 <= x1 && key.X0 + key.Size >= x0 && key.Z0 <= z1 && key.Z0 + key.Size >= z0)
                    cell.Stale = true;
    }

    /// A tile's cells from so far to so far from its north edge (metres) marked stale.
    private void Mark(Tile tile, double from, double to)
    {
        var north = -(tile.J + 1) * Tiles.Size;
        foreach (var (key, cell) in _cells)
            if (key.Tile == tile && key.Z0 + key.Size > north + from && key.Z0 < north + to)
                cell.Stale = true;
    }

    /// The cells within reach that aren't grown (or are stale) grown, nearest first, so many at once; those well out of reach let go.
    private void Want(TerrainSource source, Camera camera)
    {
        var wanted = new List<(double Distance, CellKey Key)>();
        for (var r = -1; r < Rings.Length; r++)
        {
            var grass = r < 0;
            var ring = grass ? 0 : r;
            if (!grass && Rings[ring].From >= TreeReach)
                break;
            var size = grass ? GrassCell : Rings[ring].Size;
            var (inner, outer) = grass ? (0.0, (double)ReachOf(Group.Grass)) : Span(ring);
            var reach = outer;
            var (x0, x1) = ((int)Math.Floor((camera.X - reach) / size), (int)Math.Floor((camera.X + reach) / size));
            var (z0, z1) = ((int)Math.Floor((camera.Z - reach) / size), (int)Math.Floor((camera.Z + reach) / size));
            for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++)
                {
                    var key = new CellKey(grass, ring, x, z);
                    if (Off(key))
                        continue;
                    var distance = FlatDistance(key, camera);
                    if (distance > reach || FarDistance(key, camera) < inner)
                        continue;
                    if (_cells.TryGetValue(key, out var cell) && (cell.Building || !cell.Stale && cell.Drawn is not null))
                        continue;
                    if (source.TilesHeld.ContainsKey(key.Tile))
                        wanted.Add((distance, key));
                }
        }

        wanted.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        foreach (var (_, key) in wanted)
        {
            if (_building >= MostBuilding)
                break;
            if (!source.TilesHeld.TryGetValue(key.Tile, out var data))
                continue;
            if (!_cells.TryGetValue(key, out var cell))
                _cells[key] = cell = new Cell();
            cell.Building = true;
            cell.Stale = false;
            _building++;
            var route = source.Route(key.Tile);
            var quads = source.Quads;
            var (treeShare, grassShare) = (_treeShare, _grassShare);
            Task.Run(() =>
            {
                using var working = Workers.Pool("Vegetation cells").Begin();
                // (Let go while it waited for a worker: not grown.)
                if (cell.Dropped)
                {
                    _grown.Enqueue((key, cell, [], new int[All.Length]));
                    return;
                }

                try
                {
                    var edits = data.Edits ?? TerrainSource.Edits.Find(route);
                    var (instances, count) = key.Grass || key.Ring == 0
                        ? Grow(key, data, edits, route, quads, _present, treeShare, grassShare)
                        : GrowFar(key, data, edits, route, quads, _present, treeShare);
                    _grown.Enqueue((key, cell, instances, count));
                }
                catch (Exception e)
                {
                    Log.Warn($"Vegetation: growing a cell: {e.Message}");
                    _grown.Enqueue((key, cell, [], new int[All.Length]));
                }
            });
        }

        // (Those well out of their ring (or past their reach), or turned off, let go: what's being grown for them thrown away when it's done.)
        foreach (var (key, cell) in _cells.ToList())
        {
            var ringShown = key.Grass || Rings[key.Ring].From < TreeReach;
            var (inner, outer) = key.Grass ? (0.0, (double)ReachOf(Group.Grass)) : ringShown ? Span(key.Ring) : (0.0, 0.0);
            if (ringShown && !Off(key) && FlatDistance(key, camera) <= outer + key.Size * 2 && FarDistance(key, camera) >= inner - key.Size * 2)
                continue;
            cell.Dropped = true;
            if (cell.Drawn is { } drawn)
                Release(drawn);
            _cells.Remove(key);
        }
    }

    /// From and to how far a tree ring's cells are wanted (metres, across the ground): from the near side of the stretch it takes over
    /// across, to the far side of the one it hands over across (the last ring shown, to the trees' reach), and a cell further, to be
    /// grown before they're needed.
    private static (double Inner, double Outer) Span(int ring)
    {
        var (size, from, to) = (Rings[ring].Size, Rings[ring].From, Rings[ring].To);
        var last = ring + 1 >= Rings.Length || Rings[ring + 1].From >= TreeReach;
        var outer = last ? TreeReach : to + Handover(to);
        return (from <= 0f ? 0.0 : from - Handover(from) - size, outer + size);
    }

    /// How far a cell's nearest point is from the camera, across the ground.
    private static double FlatDistance(CellKey key, Camera camera)
    {
        var dx = Math.Max(0.0, Math.Max(key.X0 - camera.X, camera.X - (key.X0 + key.Size)));
        var dz = Math.Max(0.0, Math.Max(key.Z0 - camera.Z, camera.Z - (key.Z0 + key.Size)));
        return Math.Sqrt(dx * dx + dz * dz);
    }

    /// How far a cell's furthest corner is from the camera, across the ground.
    private static double FarDistance(CellKey key, Camera camera)
    {
        var dx = Math.Max(Math.Abs(key.X0 - camera.X), Math.Abs(key.X0 + key.Size - camera.X));
        var dz = Math.Max(Math.Abs(key.Z0 - camera.Z), Math.Abs(key.Z0 + key.Size - camera.Z));
        return Math.Sqrt(dx * dx + dz * dz);
    }

    // --- Culling and drawing. ---

    /// How far off a level's instances can be drawn at all (metres): each instance's levels move by up to a tenth, and hand over across
    /// a stretch either side (plant_common.glsl). A tree's reduced level from its foot (DrawShadows' far cascades draw every tree as it).
    private static float LowerOf(Level level) =>
        All[level.Species].Group == Group.Tree && level.From == BarkReduced ? 0f : level.From * 0.9f * 0.94f;

    private static float UpperOf(Level level) => float.IsPositiveInfinity(level.To) ? 1e30f : level.To * 1.1f * 1.06f;

    /// The pool brought up to date (places zeroed, cells' instances copied in) and culled on the GPU (vegetation_cull.comp): each
    /// level's instances this frame into its place in _culled, its indirect draw counting them. Outside any render pass. Nothing here
    /// walks the instances: the CPU sees only the cells near enough for a near level, and the levels.
    private void Cull(CommandBuffer cmd, Camera camera, float aspect, int height, float3 sun)
    {
        if (_pool.IsNull() && _uploads.Count == 0)
            return;
        var stride = Marshal.SizeOf<PlantInstance>();

        // (Each level's place: as many as could be in it. One drawn out to the horizon, all of its species; a nearer one, those of the
        // cells near enough for it, only ever the first ring's or grass's.)
        var finiteReach = 0f;
        foreach (var level in _levels)
        {
            var finite = !float.IsPositiveInfinity(level.To);
            level.Capacity = finite ? 0 : (int)Math.Min(_speciesTotal[level.Species], int.MaxValue / 2);
            if (finite)
                finiteReach = MathF.Max(finiteReach, UpperOf(level));
        }

        foreach (var (key, cell) in _cells)
        {
            if (cell.Drawn is not { Length: > 0 } grown || !key.Grass && key.Ring > 0)
                continue;
            var near = FlatDistance(key, camera);
            if (near > finiteReach)
                continue;
            foreach (var level in _levels)
                if (!float.IsPositiveInfinity(level.To) && near <= UpperOf(level))
                    level.Capacity += grown.Count[level.Species];
        }

        var total = 0;
        foreach (var level in _levels)
        {
            level.First = total;
            total += level.Capacity;
        }

        // (The buffers as big as they're asked to be: the pool kept as it is, copied into a bigger one.)
        EnsureCullPipeline();
        var rebuild = false;
        var reaching = _places.Top;
        foreach (var (start, length) in _zeroed)
            reaching = Math.Max(reaching, start + length);
        foreach (var (_, start, length) in _uploads)
            reaching = Math.Max(reaching, start + length);
        BufferEx? oldPool = null;
        var oldCapacity = _poolCapacity;
        if (reaching > _poolCapacity)
        {
            if (!_pool.IsNull())
                oldPool = _pool;
            _poolCapacity = Math.Max(reaching * 3 / 2, 1 << 18);
            _pool = Buffers.Create((long)_poolCapacity * stride, VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.TransferDstBit | VkBufferUsageFlags.TransferSrcBit,
                MemoryPreference.PreferGpu, "vegetation.pool");
            rebuild = true;
        }

        if (total > _culledCapacity || _culled.IsNull())
        {
            if (!_culled.IsNull())
            {
                var old = _culled;
                Gpu.Defer(() => old.Dispose());
            }

            _culledCapacity = Math.Max(total * 3 / 2, 1 << 16);
            _culled = Buffers.Create((long)_culledCapacity * stride, VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.VertexBufferBit, MemoryPreference.PreferGpu,
                "vegetation.culled");
            rebuild = true;
        }

        if (_draws.IsNull() || _drawsLevels != _levels.Count)
        {
            if (!_draws.IsNull())
            {
                var (oldDraws, info) = (_draws, _frameInfo);
                Gpu.Defer(() =>
                {
                    oldDraws.Dispose();
                    info.Dispose();
                });
            }

            _drawsLevels = _levels.Count;
            _draws = Buffers.Create(Math.Max(_levels.Count, 1) * 20L, VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.IndirectBufferBit | VkBufferUsageFlags.TransferDstBit,
                MemoryPreference.PreferGpu, "vegetation.draws");
            _frameInfo = Buffers.Create((FrameWords + Math.Max(_levels.Count, 1) * 8L) * 4, VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.TransferDstBit,
                MemoryPreference.PreferGpu, "vegetation.frame");
            rebuild = true;
        }

        if (rebuild)
            RebuildCullSet();

        // (Nothing in flight still reading last frame's while these are written.)
        var before = new VkMemoryBarrier
        {
            SrcAccessMask = VkAccessFlags.VertexAttributeReadBit | VkAccessFlags.IndirectCommandReadBit | VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit,
            DstAccessMask = VkAccessFlags.TransferWriteBit | VkAccessFlags.TransferReadBit | VkAccessFlags.ShaderWriteBit,
        };
        cmd.PipelineBarrier(VkPipelineStageFlags.VertexInputBit | VkPipelineStageFlags.DrawIndirectBit | VkPipelineStageFlags.ComputeShaderBit,
            VkPipelineStageFlags.TransferBit | VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [before], [], []);
        var transfers = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.TransferWriteBit };
        if (oldPool is { } previous)
        {
            cmd.CopyBuffer(previous.VkBuffer, _pool.VkBuffer, [new VkBufferCopy { SrcOffset = new ByteSize64(0UL), DstOffset = new ByteSize64(0UL), Size = new ByteSize64((ulong)((long)oldCapacity * stride)) }]);
            Gpu.Defer(() => previous.Dispose());
            cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [transfers], [], []);
        }

        foreach (var (start, length) in _zeroed)
            cmd.FillBuffer(_pool.VkBuffer, new ByteSize64((ulong)((long)start * stride)), new ByteSize64((ulong)((long)length * stride)), 0);
        if (_zeroed.Count > 0 && _uploads.Count > 0)
            cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [transfers], [], []);
        foreach (var (staging, start, length) in _uploads)
        {
            cmd.CopyBuffer(staging.VkBuffer, _pool.VkBuffer,
                [new VkBufferCopy { SrcOffset = new ByteSize64(0UL), DstOffset = new ByteSize64((ulong)((long)start * stride)), Size = new ByteSize64((ulong)((long)length * stride)) }]);
            var used = staging;
            Gpu.Defer(() => used.Dispose());
        }

        _zeroed.Clear();
        _uploads.Clear();

        // (The levels' draws, none counted yet, and what the cull's told.)
        var draws = new uint[_levels.Count * 5];
        for (var k = 0; k < _levels.Count; k++)
            draws[k * 5] = (uint)_levels[k].Mesh.IndexCount;
        var words = new uint[FrameWords + _levels.Count * 8];
        void Vec(int at, float x, float y, float z, float w)
        {
            words[at] = BitConverter.SingleToUInt32Bits(x);
            words[at + 1] = BitConverter.SingleToUInt32Bits(y);
            words[at + 2] = BitConverter.SingleToUInt32Bits(z);
            words[at + 3] = BitConverter.SingleToUInt32Bits(w);
        }

        var (atX, atZ) = camera.Wrapped;
        var (hx, hy, hz) = ((float)atX, (float)camera.Y, (float)atZ);
        var tanY = MathF.Tan(camera.FieldOfView * 0.5f);
        var tanX = tanY * aspect;
        var (forward, right, up) = (camera.Forward, camera.Right, camera.Up);
        Vec(0, hx, hy, hz, 0f);
        Vec(4, (float)(atX - hx), (float)(camera.Y - hy), (float)(atZ - hz), TreeReach);
        Vec(8, forward.X, forward.Y, forward.Z, tanX);
        Vec(12, right.X, right.Y, right.Z, tanY);
        Vec(16, up.X, up.Y, up.Z, MathF.Sqrt(1f + tanX * tanX));
        Vec(20, MathF.Sqrt(1f + tanY * tanY), ShadowNear, height / (2f * tanY), ThinFrom);
        for (var k = 0; k < Rings.Length; k++)
        {
            var ring = Rings[k];
            var to = float.IsPositiveInfinity(ring.To) ? 1e9f : ring.To;
            Vec(24 + k * 4, ring.From, to, MathF.Max(Handover(ring.From), 1f), MathF.Max(Handover(to), 1f));
        }

        for (var s = 0; s < All.Length; s++)
            Vec(56 + s * 4, _heights[s], (float)(int)All[s].Group, All[s].Group == Group.Tree ? TreeReach : ReachOf(All[s].Group), 0f);
        for (var k = 0; k < _levels.Count; k++)
        {
            var s = _levels[k].Species;
            if (words[184 + s * 4 + 1] == 0)
                words[184 + s * 4] = (uint)k;
            words[184 + s * 4 + 1]++;
        }

        words[312] = (uint)_places.Top;
        words[313] = (uint)_levels.Count;
        // (The way to the sun, and the longest shadow; none once it's down.)
        Vec(316, sun.X, sun.Y, sun.Z, sun.Y > 0.02f ? LongestShadow : 0f);
        _treeShadow = TreeShadow(sun);
        for (var k = 0; k < _levels.Count; k++)
        {
            var level = _levels[k];
            Vec(FrameWords + k * 8, LowerOf(level), UpperOf(level), 0f, 0f);
            words[FrameWords + k * 8 + 4] = (uint)level.First;
            words[FrameWords + k * 8 + 5] = (uint)level.Capacity;
        }

        if (draws.Length > 0)
            cmd.UpdateBuffer(_draws.VkBuffer, new ByteSize64(0UL), MemoryMarshal.AsBytes(draws.AsSpan()));
        var bytes = MemoryMarshal.AsBytes(words.AsSpan());
        for (var offset = 0; offset < bytes.Length; offset += 65536)
            cmd.UpdateBuffer(_frameInfo.VkBuffer, new ByteSize64((ulong)offset), bytes.Slice(offset, Math.Min(65536, bytes.Length - offset)));

        var written = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [written], [], []);
        if (_places.Top == 0 || total == 0 || _levels.Count == 0)
            return;

        cmd.BindPipeline(VkPipelineBindPoint.Compute, _cull);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, _cullLayout, 0, [_cullSet], []);
        cmd.PushConstants(_cullLayout, VkShaderStageFlags.ComputeBit, ByteSize.Zero, 0u);
        cmd.Dispatch((_places.Top + 255) / 256, 1, 1);
        var counted = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [counted], [], []);
        cmd.PushConstants(_cullLayout, VkShaderStageFlags.ComputeBit, ByteSize.Zero, 1u);
        cmd.Dispatch((_levels.Count + 255) / 256, 1, 1);
        var culled = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.VertexAttributeReadBit | VkAccessFlags.IndirectCommandReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.VertexInputBit | VkPipelineStageFlags.DrawIndirectBit, VkDependencyFlags.None, [culled], [],
            []);
        _culledAny = true;
    }

    /// The cull's pipeline and its set's layout: four storage buffers (the pool, the culled, the draws, what it's told), and which pass
    /// in its push constants.
    private unsafe void EnsureCullPipeline()
    {
        if (!_cull.IsNull())
            return;
        var bindings = stackalloc VkDescriptorSetLayoutBinding[4];
        for (var i = 0; i < 4; i++)
            bindings[i] = new VkDescriptorSetLayoutBinding { Binding = i, DescriptorType = VkDescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = VkShaderStageFlags.ComputeBit };
        var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 4, Bindings = bindings };
        _cullSetLayout = Gpu.Device.CreateDescriptorSetLayout(in info, Gpu.Device.VkAllocator);
        var range = new VkPushConstantRange { StageFlags = VkShaderStageFlags.ComputeBit, Offset = (ByteSize32)0, Size = (ByteSize32)4 };
        _cullLayout = Gpu.Device.CreatePipelineLayout([_cullSetLayout], [range], Gpu.Device.VkAllocator);
        using var shader = Shader.Load("vegetation_cull.comp");
        _cull = Pipelines.CreateCompute(shader, _cullLayout);
    }

    /// The cull's set made again for the buffers as they are now (the one before let go once the frames using it are done).
    private unsafe void RebuildCullSet()
    {
        if (!_cullPool.IsNull())
        {
            var old = _cullPool;
            Gpu.Defer(() => Gpu.Device.DestroyDescriptorPool(old, Gpu.Device.VkAllocator));
        }

        var size = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 4 };
        var pool = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 1, PoolSizes = &size };
        _cullPool = Gpu.Device.CreateDescriptorPool(in pool, Gpu.Device.VkAllocator);
        var layout = _cullSetLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _cullPool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        _cullSet = sets[0];
        var stride = Marshal.SizeOf<PlantInstance>();
        var poolInfo = new VkDescriptorBufferInfo { Buffer = _pool.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of((long)_poolCapacity * stride) };
        var culledInfo = new VkDescriptorBufferInfo { Buffer = _culled.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of((long)_culledCapacity * stride) };
        var drawsInfo = new VkDescriptorBufferInfo { Buffer = _draws.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(Math.Max(_drawsLevels, 1) * 20L) };
        var frameInfo = new VkDescriptorBufferInfo { Buffer = _frameInfo.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of((FrameWords + Math.Max(_drawsLevels, 1) * 8L) * 4) };
        Gpu.Device.UpdateDescriptorSets([
            new VkWriteDescriptorSet { DstSet = _cullSet, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &poolInfo },
            new VkWriteDescriptorSet { DstSet = _cullSet, DstBinding = 1, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &culledInfo },
            new VkWriteDescriptorSet { DstSet = _cullSet, DstBinding = 2, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &drawsInfo },
            new VkWriteDescriptorSet { DstSet = _cullSet, DstBinding = 3, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &frameInfo },
        ], []);
    }

    /// A group's reach as plant_common.glsl's thinned takes it: a tree's given less than nothing, so it's thinned as trees are.
    private static float BandReach(Group group) => group == Group.Tree ? -ReachOf(group) : ReachOf(group);

    /// Draws what Update culled: every model's level with plants (its layout's set 0 each texture), then every impostor with
    /// impostors' (set 0 its atlases), bindShared binding the sky, shadows and lamps (sets 1 to 3) for each layout; each level one
    /// indirect draw, its count the cull's.
    public void Draw(CommandBuffer cmd, Camera camera, float4x4 viewProjection, float3 sun, VkPipeline plants, VkPipelineLayout plantLayout, VkPipeline impostors,
        VkPipelineLayout impostorLayout, Action<VkPipelineLayout> bindShared)
    {
        if (!_culledAny)
            return;
        var (atX, atZ) = camera.Wrapped;
        var (hx, hy, hz) = ((float)atX, (float)camera.Y, (float)atZ);
        var push = new Push
        {
            ViewProjection = viewProjection,
            Camera = new float4(hx, hy, hz, _frame % 4096 * 0.618034f % 1f),
            CameraLow = new float4((float)(atX - hx), (float)(camera.Y - hy), (float)(atZ - hz), 0f),
            Sun = new float4(sun, 0f),
        };
        var stride = Marshal.SizeOf<PlantInstance>();
        foreach (var impostor in (ReadOnlySpan<bool>)[false, true])
        {
            var (pipeline, layout) = impostor ? (impostors, impostorLayout) : (plants, plantLayout);
            var bound = false;
            for (var k = 0; k < _levels.Count; k++)
            {
                var level = _levels[k];
                if (level.Impostor != impostor || level.Capacity == 0)
                    continue;
                if (!bound)
                {
                    cmd.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);
                    bindShared(layout);
                    bound = true;
                }

                level.Texture.Bind(cmd, layout);
                push.Band = new float4(level.From, float.IsPositiveInfinity(level.To) ? 1e9f : level.To, BandReach(All[level.Species].Group), level.Lean);
                // (An impostor's sphere in CameraLow.w and Sun.w; a model's whether its cut-out's a map of its own in Sun.w.)
                push.CameraLow.W = level.Centre;
                push.Sun.W = level.Impostor ? level.Radius : level.OwnCutout ? 1f : 0f;
                cmd.PushConstants(layout, Stages, ByteSize.Zero, push);
                level.Mesh.DrawIndirect(cmd, _culled, (long)level.First * stride, _draws, k * 20L);
            }
        }
    }

    /// Draws what Update culled into a sun shadow cascade (light: its matrix, for places relative to the camera; reach: how far along
    /// the view it reaches; cascade: which, 0 the nearest), with plant.vert and shadow_plant.frag: each group into the cascades it shows
    /// in (LastCascadeOf), every model's level that begins within the cascade's reach (not impostors: their trees' cards or models cast
    /// instead, as far as they're drawn). From CoarseFrom on, each tree as its plainest model wherever it stands: its full bark and
    /// leaves left out, the reduced ones that follow them drawn from its foot (the cull keeps every tree from its foot in those).
    public void DrawShadows(CommandBuffer cmd, Camera camera, float4x4 light, float reach, int cascade, VkPipeline pipeline, VkPipelineLayout layout)
    {
        if (!_culledAny)
            return;
        var (atX, atZ) = camera.Wrapped;
        var (hx, hy, hz) = ((float)atX, (float)camera.Y, (float)atZ);
        var push = new Push
        {
            ViewProjection = light,
            Camera = new float4(hx, hy, hz, _frame % 4096 * 0.618034f % 1f),
            CameraLow = new float4((float)(atX - hx), (float)(camera.Y - hy), (float)(atZ - hz), 0f),
        };
        var stride = Marshal.SizeOf<PlantInstance>();
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);
        for (var k = 0; k < _levels.Count; k++)
        {
            var level = _levels[k];
            var group = All[level.Species].Group;
            var coarse = cascade >= CoarseFrom && group == Group.Tree;
            // (A level that begins past the cascade's reach can still cast into it: a tree that far off, its shadow as long as
            // _treeShadow, reaches back into it, as a low sun's long shadows do.)
            var casts = reach + (group == Group.Tree ? _treeShadow : 0f);
            if (level.Impostor || level.Capacity == 0 || level.From > casts || cascade > LastCascadeOf(group) || coarse && level.To <= BarkReduced)
                continue;
            level.Texture.Bind(cmd, layout);
            var from = coarse && level.From == BarkReduced ? 0f : level.From;
            push.Band = new float4(from, float.IsPositiveInfinity(level.To) ? 1e9f : level.To, BandReach(group), level.Lean);
            push.Sun = new float4(0f, 1f, 0f, level.OwnCutout ? 1f : 0f);
            cmd.PushConstants(layout, Stages, ByteSize.Zero, push);
            level.Mesh.DrawIndirect(cmd, _culled, (long)level.First * stride, _draws, k * 20L);
        }
    }

    // --- Growing a cell. ---

    /// A first ring's or grass's cell's plants, and how many of each species: an 8 m cover cell at a time, so
    /// many of each group as its density there calls for (most, a fraction more at random), each at a random place in it, a species
    /// picked by its share of its group, kept off the track. Trees and grass as the Tree and Grass density settings' shares of them
    /// (treeShare, grassShare): fewer, a steady few of those there'd be at all of them left out (the same ones each time, so the rest
    /// stand where they did); more, those and a further share grown from a second seed.
    private static (PlantInstance[] Instances, int[] Count) Grow(CellKey key, TerrainSource.TileData data, TileEdits? edits, Tile route,
        int quads, bool[] present, float treeShare, float grassShare)
    {
        var ground = new Ground(data, edits, quads);
        var (tileX, tileZ) = (key.Tile.I * Tiles.Size, -(key.Tile.J + 1) * Tiles.Size);
        var (sx0, sz0) = ((int)(key.X0 - tileX), (int)(key.Z0 - tileZ));
        // (Where it is on the route, which seeds it: the same whatever the tiles' origin.)
        var (rx0, rz0) = ((long)route.I * quads + sx0, -(long)(route.J + 1) * quads + sz0);
        var bySpecies = new List<PlantInstance>[All.Length];
        for (var s = 0; s < All.Length; s++)
            bySpecies[s] = [];
        const int Cover = 8;
        var cells = key.Size / Cover;
        for (var cz = 0; cz < cells; cz++)
            for (var cx = 0; cx < cells; cx++)
            {
                var (sx, sz) = (sx0 + cx * Cover, sz0 + cz * Cover);
                var (rx, rz) = (rx0 + cx * Cover, rz0 + cz * Cover);
                var main = new Random32(Hash(rx, rz, key.Grass ? 1 : 2));
                var conifers = ground.PaintedConifers(sx, sz, out var painted) ? painted ? 1f : 0f : ConiferShare(rx, rz);
                var (grass, bush, tree) = ground.Growth(sx, sz);
                foreach (var group in key.Grass ? [Group.Grass] : (ReadOnlySpan<Group>)[Group.Bush, Group.Tree])
                {
                    var density = group switch { Group.Grass => grass * GrassPatch(rx, rz), Group.Bush => bush * Clustered(rx, rz, 22), _ => tree * Clustered(rx, rz, 21) };
                    var expected = density * Cover * Cover;
                    var count = (int)expected + (main.Next() < expected - (int)expected ? 1 : 0);
                    // (Past all of them, the further trees or grass from a seed of their own, after the rest.)
                    var share = group switch { Group.Tree => treeShare, Group.Grass => grassShare, _ => grassShare > 0f ? 1f : 0f };
                    var extra = 0;
                    var more = new Random32(Hash(rx, rz, key.Grass ? 4 : 3));
                    if (share > 1f)
                    {
                        var further = expected * (share - 1f);
                        extra = (int)further + (more.Next() < further - (int)further ? 1 : 0);
                    }

                    for (var n = 0; n < count + extra; n++)
                    {
                        ref var rng = ref n < count ? ref main : ref more;
                        var (px, pz) = (sx + rng.Next() * Cover, sz + rng.Next() * Cover);
                        var conifer = rng.Next() < conifers;
                        var s = Pick(group, conifer, rng.Next(), present, px + tileX, pz + tileZ);
                        if (s < 0)
                            continue;
                        var size = group switch
                        {
                            Group.Grass => All[s].Scale * (0.8f + 0.4f * rng.Next()),
                            Group.Bush => 0.7f + 0.4f * rng.Next(),
                            _ => 0.8f + 0.35f * rng.Next(),
                        };
                        if (!ground.Clear(px, pz, group))
                            continue;
                        var sink = group switch { Group.Grass => 0.03f, Group.Bush => 0.1f, _ => 0.15f };
                        var y = ground.Height(px, pz) - sink;
                        var random = rng.Next();
                        var brightness = 0.85f + 0.25f * rng.Next();
                        var warmth = rng.Next() * 2f - 1f;
                        var tint = All[s].Ksa ? ground.Albedo(px, pz) * brightness
                            : group == Group.Grass && !All[s].Flower ? ground.GrassTint(px, pz) * brightness : new float3(brightness);
                        tint = new float3(tint.X * (1f + warmth * 0.05f), tint.Y, tint.Z * (1f - warmth * 0.08f));
                        // (Fewer: this one left out unless its own steady number's within the share kept.)
                        if (share < 1f && (Hash(rx * 64 + n, rz, key.Grass ? 24 : 23) & 0xFFFFFF) / 16777216f >= share)
                            continue;
                        bySpecies[s].Add(new PlantInstance
                        {
                            Place = new float4((float)Camera.Wrap(tileX + px), y, (float)Camera.Wrap(tileZ + pz), size),
                            Look = new float4(tint, Coded(s, 0, random)),
                        });
                    }
                }
            }

        return Gathered(bySpecies);
    }

    /// A cell's instances, a species' together, and how many of each.
    private static (PlantInstance[] Instances, int[] Count) Gathered(List<PlantInstance>[] bySpecies)
    {
        var counts = new int[All.Length];
        var instances = new List<PlantInstance>();
        for (var s = 0; s < All.Length; s++)
        {
            counts[s] = bySpecies[s].Count;
            instances.AddRange(bySpecies[s]);
        }

        return ([.. instances], counts);
    }

    /// An instance's species, ring and random number in one (its Look.w): the whole part species + 32 * ring, the fraction its random
    /// number (vegetation_cull.comp, plant.vert and impostor.vert take them apart; kept short of 1, so it never rounds up into the next).
    private static float Coded(int species, int ring, float random) => species + 32 * ring + MathF.Min(random, 0.9999f);

    /// A further ring's cell's trees (no bushes: they're not seen so far), and how many of each species: FarStep at a time, as many as
    /// the thickest of its 8 m cover cells calls for (its trees' clustering at its thickest, the ring's Share of them, the Tree density
    /// setting's share), each at a random place in it kept as the trees there call for against that; a species picked, kept off the
    /// track, as a first ring's. Their random numbers within the ring's share, so plant_common.glsl's thinning keeps them as it keeps a
    /// first ring's.
    private static (PlantInstance[] Instances, int[] Count) GrowFar(CellKey key, TerrainSource.TileData data, TileEdits? edits, Tile route, int quads, bool[] present,
        float treeShare)
    {
        var ground = new Ground(data, edits, quads);
        var (tileX, tileZ) = (key.Tile.I * Tiles.Size, -(key.Tile.J + 1) * Tiles.Size);
        var (sx0, sz0) = ((int)(key.X0 - tileX), (int)(key.Z0 - tileZ));
        var (rx0, rz0) = ((long)route.I * quads + sx0, -(long)(route.J + 1) * quads + sz0);
        var bySpecies = new List<PlantInstance>[All.Length];
        for (var s = 0; s < All.Length; s++)
            bySpecies[s] = [];
        var ringShare = Rings[key.Ring].Share;
        const int Cover = 8;
        const float Thickest = 1.65f; // (Clustered's most)
        var steps = key.Size / FarStep;
        for (var cz = 0; cz < steps; cz++)
            for (var cx = 0; cx < steps; cx++)
            {
                var (sx, sz) = (sx0 + cx * FarStep, sz0 + cz * FarStep);
                var (rx, rz) = (rx0 + cx * FarStep, rz0 + cz * FarStep);
                var most = 0f;
                for (var z = 0; z < FarStep; z += Cover)
                    for (var x = 0; x < FarStep; x += Cover)
                        most = MathF.Max(most, ground.Growth(sx + x, sz + z).Tree);
                if (most <= 0f)
                    continue;
                var rng = new Random32(Hash(rx, rz, 30 + key.Ring));
                var expected = most * Thickest * FarStep * FarStep * ringShare * treeShare;
                var count = (int)expected + (rng.Next() < expected - (int)expected ? 1 : 0);
                for (var n = 0; n < count; n++)
                {
                    var (px, pz) = (sx + rng.Next() * FarStep, sz + rng.Next() * FarStep);
                    var keep = rng.Next();
                    // (Its own 8 m cover cell, and where that is on the route.)
                    var (ox, oz) = ((int)px / Cover * Cover, (int)pz / Cover * Cover);
                    var (orx, orz) = (rx0 + (ox - sx0), rz0 + (oz - sz0));
                    if (keep * most * Thickest >= ground.Growth(ox, oz).Tree * Clustered(orx, orz, 21))
                        continue;
                    var conifers = ground.PaintedConifers(ox, oz, out var painted) ? painted ? 1f : 0f : ConiferShare(orx, orz);
                    var s = Pick(Group.Tree, rng.Next() < conifers, rng.Next(), present, px + tileX, pz + tileZ);
                    var size = 0.8f + 0.35f * rng.Next();
                    if (s < 0 || !ground.Clear(px, pz, Group.Tree))
                        continue;
                    var y = ground.Height(px, pz) - 0.15f;
                    var random = rng.Next() * ringShare;
                    var brightness = 0.85f + 0.25f * rng.Next();
                    var warmth = rng.Next() * 2f - 1f;
                    var tint = All[s].Ksa ? ground.Albedo(px, pz) * brightness : new float3(brightness);
                    tint = new float3(tint.X * (1f + warmth * 0.05f), tint.Y, tint.Z * (1f - warmth * 0.08f));
                    bySpecies[s].Add(new PlantInstance
                    {
                        Place = new float4((float)Camera.Wrap(tileX + px), y, (float)Camera.Wrap(tileZ + pz), size),
                        Look = new float4(tint, Coded(s, key.Ring, random)),
                    });
                }
            }

        return Gathered(bySpecies);
    }

    /// A species of a group (a conifer, or not, where the group has both), picked by their shares; -1 if none's loaded. Bushes and
    /// trees in clumps of their own kind, as KSA's clutter's object types fall: each species' share made more or less where it stands
    /// (x, z) by a noise of its own, over about Clump metres.
    private static int Pick(Group group, bool conifer, float random, bool[] present, double x, double z)
    {
        bool Fits(int s) => present[s] && All[s].Group == group && (group == Group.Grass || All[s].Conifer == conifer);
        float Share(int s) => group == Group.Grass ? All[s].Share : All[s].Share * (0.15f + 1.7f * ValueNoise(x / Clump, z / Clump, 100 + s));
        var total = 0f;
        for (var s = 0; s < All.Length; s++)
            if (Fits(s))
                total += Share(s);
        if (total <= 0f)
            return conifer && group != Group.Grass ? Pick(group, false, random, present, x, z) : -1;
        var at = random * total;
        for (var s = 0; s < All.Length; s++)
            if (Fits(s) && (at -= Share(s)) <= 0f)
                return s;
        return -1;
    }

    /// How far across a clump of one species of bush or tree is, about (metres).
    private const double Clump = 70.0;

    /// Bushes and trees grown in clusters (as KSA's are: its distribution's clusters), thicker and thinner over about 45 m.
    private static float Clustered(long x, long z, int salt) => 0.35f + 1.3f * ValueNoise(x / 45.0, z / 45.0, salt);

    /// How much of a wood is conifers here (0 to 1): stands of each, a few hundred metres across.
    private static float ConiferShare(long x, long z)
    {
        var n = ValueNoise(x / 420.0, z / 420.0, 11) * 0.7f + ValueNoise(x / 130.0, z / 130.0, 12) * 0.3f;
        return Smooth(0.38f, 0.62f, n);
    }

    /// The grass's patches: thicker and thinner over twenty metres or so.
    private static float GrassPatch(long x, long z) => 0.45f + 0.85f * ValueNoise(x / 23.0, z / 23.0, 13);

    private static float Smooth(float a, float b, float v)
    {
        var t = Math.Clamp((v - a) / (b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// Smooth noise 0 to 1 over a lattice of whole numbers.
    private static float ValueNoise(double x, double z, int salt)
    {
        var (ix, iz) = ((long)Math.Floor(x), (long)Math.Floor(z));
        var (fx, fz) = ((float)(x - ix), (float)(z - iz));
        (fx, fz) = (fx * fx * (3f - 2f * fx), fz * fz * (3f - 2f * fz));
        float At(long a, long b) => (Hash(a, b, salt) & 0xFFFFFF) / 16777216f;
        var top = At(ix, iz) + (At(ix + 1, iz) - At(ix, iz)) * fx;
        var bottom = At(ix, iz + 1) + (At(ix + 1, iz + 1) - At(ix, iz + 1)) * fx;
        return top + (bottom - top) * fz;
    }

    private static uint Hash(long x, long z, int salt)
    {
        var h = (ulong)x * 0x9E3779B97F4A7C15UL ^ (ulong)z * 0xC2B2AE3D27D4EB4FUL ^ (ulong)salt * 0x165667B19E3779F9UL;
        h ^= h >> 31;
        h *= 0xBF58476D1CE4E5B9UL;
        h ^= h >> 29;
        return (uint)h;
    }

    /// A small random-number sequence (xorshift), the same from the same seed.
    private struct Random32(uint seed)
    {
        private uint _state = seed == 0 ? 0x9E3779B9u : seed;

        /// 0 (inclusive) to 1 (exclusive).
        public float Next()
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;
            return (_state >> 8) / 16777216f;
        }
    }

    /// What a cell stands on, from its tile: its heights (full, or coarse; shaped by its edits, and its trackbed), its land cover, its
    /// paint and the ground's colour. Samples in metres from the tile's north-west corner.
    private sealed class Ground(TerrainSource.TileData data, TileEdits? edits, int quads)
    {
        private readonly float[]? _full = data.Full;
        private readonly float[] _coarse = data.Coarse;
        private readonly byte[]? _cover = data.Cover;
        private readonly uint[]? _splat = data.Splat;
        private readonly int _coarseSamples = quads / TerrainSource.CoarseStride + 1;

        /// The ground's height at a point, between its samples.
        public float Height(double x, double z)
        {
            var (gx, gz) = ((int)Math.Floor(x), (int)Math.Floor(z));
            var (tx, tz) = ((float)(x - gx), (float)(z - gz));
            var (a, b, c, d) = (Sample(gx, gz), Sample(gx + 1, gz), Sample(gx, gz + 1), Sample(gx + 1, gz + 1));
            var top = a + (b - a) * tx;
            var bottom = c + (d - c) * tx;
            return top + (bottom - top) * tz;
        }

        private float Sample(int sx, int sz)
        {
            (sx, sz) = (Math.Clamp(sx, 0, quads), Math.Clamp(sz, 0, quads));
            float height;
            if (_full is { } full)
                height = full[sz * (quads + 1) + sx];
            else
            {
                var cs = _coarseSamples;
                var (fx, fz) = (sx / (float)TerrainSource.CoarseStride, sz / (float)TerrainSource.CoarseStride);
                var (x0, z0) = (Math.Min((int)fx, cs - 2), Math.Min((int)fz, cs - 2));
                var (tx, tz) = (fx - x0, fz - z0);
                var top = _coarse[z0 * cs + x0] + (_coarse[z0 * cs + x0 + 1] - _coarse[z0 * cs + x0]) * tx;
                var bottom = _coarse[(z0 + 1) * cs + x0] + (_coarse[(z0 + 1) * cs + x0 + 1] - _coarse[(z0 + 1) * cs + x0]) * tx;
                height = top + (bottom - top) * tz;
            }

            if (edits is null)
                return height;
            if (edits.Heights.Any && edits.Heights.Get(sx, sz) is { Mask: > 0 } edit)
                height += (edit.Target - height) * (edit.Mask / 255f);
            if (edits.Trackbed is { Any: true } bed && bed.Get(sx, sz) is { On: > 0 } sample)
                height = Trackbed.Apply(sample, height);
            return height;
        }

        /// Whether a plant of a group may stand here: none on the track's formation, bushes a little past its edge, trees further.
        public bool Clear(double x, double z, Group group)
        {
            if (edits?.Trackbed is not { Any: true } bed)
                return true;
            var sample = bed.Get(Math.Clamp((int)Math.Round(x), 0, quads), Math.Clamp((int)Math.Round(z), 0, quads));
            if (sample.On == 0)
                return true;
            var past = group switch { Group.Grass => 0.3, Group.Bush => 2.5, _ => 5.0 };
            return sample.Distance > Trackbed.Formation + past;
        }

        /// How thickly each group grows in an 8 m cell (per square metre): grass, bushes, trees; from what's painted there, else its
        /// land cover.
        public (float Grass, float Bush, float Tree) Growth(int sx, int sz)
        {
            var (cx, cz) = (Math.Clamp(sx / 8, 0, TerrainSource.CoverCells - 1), Math.Clamp(sz / 8, 0, TerrainSource.CoverCells - 1));
            var cover = _cover is { } c ? c[cz * TerrainSource.CoverCells + cx] : (byte)30;
            var paint = edits?.Vegetation is { Any: true } v ? v.Get(cx, cz) : default;
            var d = paint.Density / 255f;
            var own = OwnGrowth(cover);
            return paint.Kind switch
            {
                0 => own,
                1 => (d, 0f, 0f),
                2 => (0.6f * d, 0.015f * d, 0f),
                3 or 4 => (0.25f, 0.004f * d, 0.009f * d),
                TileEdits.LandCover => Scaled(own, d / MathF.Max(Canopy(sx, sz), 0.05f)),
                _ => (0f, 0f, 0f),
            };
        }

        /// What a WorldCover class grows of itself.
        private static (float Grass, float Bush, float Tree) OwnGrowth(byte cover) => cover switch
        {
            10 => (0.25f, 0.004f, 0.008f),
            20 => (0.6f, 0.012f, 0.0015f),
            30 => (1f, 0.0008f, 0.0004f),
            40 => (0.7f, 0.0003f, 0.0002f),
            50 => (0.35f, 0.001f, 0.001f),
            90 => (0.9f, 0.002f, 0.0008f),
            95 => (0.2f, 0.006f, 0.006f),
            100 => (0.4f, 0.0005f, 0f),
            _ => (0f, 0f, 0f),
        };

        /// The land cover's own growth, its bushes and trees thickened or thinned (the grass as it is).
        private static (float Grass, float Bush, float Tree) Scaled((float Grass, float Bush, float Tree) own, float by)
        {
            var k = Math.Clamp(by, 0f, 3f);
            return (own.Grass, own.Bush * k, own.Tree * k);
        }

        /// Whether a painted wood is conifers: painted Conifers is, Deciduous trees isn't; otherwise as the stands fall.
        public bool PaintedConifers(int sx, int sz, out bool conifers)
        {
            var (cx, cz) = (Math.Clamp(sx / 8, 0, TerrainSource.CoverCells - 1), Math.Clamp(sz / 8, 0, TerrainSource.CoverCells - 1));
            var kind = edits?.Vegetation is { Any: true } v ? v.Get(cx, cz).Kind : (byte)0;
            conifers = kind == 4;
            return kind is 3 or 4;
        }

        /// How much tree canopy the land cover has here (its splat's, 0 to 1).
        private float Canopy(int sx, int sz) => _splat is { } splat ? ((splat[SplatIndex(sx, sz)] >> 24) & 0xFF) / 255f : 0f;

        private static int SplatIndex(int sx, int sz)
        {
            var cell = Tiles.Size / TerrainSource.SplatCells;
            var (cx, cz) = (Math.Clamp((int)(sx / cell), 0, TerrainSource.SplatCells - 1), Math.Clamp((int)(sz / cell), 0, TerrainSource.SplatCells - 1));
            return (cz * TerrainSource.SplatCells + cx) * 2;
        }

        /// The ground's colour here (linear albedo): its land cover's, as the splat has it (grassland's where there's none yet).
        public float3 Albedo(double x, double z)
        {
            if (_splat is not { } splat)
                return new float3(0.078f, 0.100f, 0.044f);
            var word = splat[SplatIndex((int)x, (int)z)];
            float Channel(int k) => MathF.Pow(((word >> (k * 8)) & 0xFF) / 255f, 2f);
            return new float3(Channel(0), Channel(1), Channel(2));
        }

        /// A grass's tint: the ground's colour here over grassland's own, so it's drier on farmland and lusher in the woods, within
        /// reason.
        public float3 GrassTint(double x, double z)
        {
            if (_splat is not { } splat)
                return new float3(1f);
            var word = splat[SplatIndex((int)x, (int)z)];
            float Channel(int k) => MathF.Pow(((word >> (k * 8)) & 0xFF) / 255f, 2f);
            var grassland = new float3(0.078f, 0.100f, 0.044f);
            var tint = new float3(Channel(0) / grassland.X, Channel(1) / grassland.Y, Channel(2) / grassland.Z);
            var mean = (tint.X + tint.Y + tint.Z) / 3f;
            tint = new float3(1f) + (tint / MathF.Max(mean, 1e-3f) - new float3(1f)) * 0.35f;
            return new float3(Math.Clamp(tint.X, 0.75f, 1.3f), Math.Clamp(tint.Y, 0.75f, 1.3f), Math.Clamp(tint.Z, 0.75f, 1.3f));
        }
    }

    /// The plants' models, textures and impostors let go (once the frames drawing with them are done), to be loaded again.
    private void Unload()
    {
        foreach (var mesh in _meshes)
            mesh.Dispose();
        foreach (var binding in _bindings)
            binding.Dispose();
        foreach (var image in _images)
            image.Dispose();
        _meshes.Clear();
        _bindings.Clear();
        _images.Clear();
        _textures.Clear();
        _levels.Clear();
        Array.Clear(_present);
        (_flatNormal, _plainSurface, _thin) = (null, null, null);
        _loaded = false;
    }

    public void Dispose()
    {
        foreach (var cell in _cells.Values)
            cell.Dropped = true;
        _cells.Clear();
        foreach (var (staging, _, _) in _uploads)
            staging.Dispose();
        _uploads.Clear();
        _zeroed.Clear();
        _places.Clear();
        var (pool, culled, draws, info, descriptors, cull, layout, setLayout) = (_pool, _culled, _draws, _frameInfo, _cullPool, _cull, _cullLayout, _cullSetLayout);
        Gpu.Defer(() =>
        {
            foreach (var buffer in new[] { pool, culled, draws, info })
                if (!buffer.IsNull())
                    buffer.Dispose();
            if (!descriptors.IsNull())
                Gpu.Device.DestroyDescriptorPool(descriptors, Gpu.Device.VkAllocator);
            if (!cull.IsNull())
                Gpu.Device.DestroyPipeline(cull, Gpu.Device.VkAllocator);
            if (!layout.IsNull())
                Gpu.Device.DestroyPipelineLayout(layout, Gpu.Device.VkAllocator);
            if (!setLayout.IsNull())
                Gpu.Device.DestroyDescriptorSetLayout(setLayout, Gpu.Device.VkAllocator);
        });
        (_pool, _culled, _draws, _frameInfo) = (default, default, default, default);
        Unload();
    }
}
