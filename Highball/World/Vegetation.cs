using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Brutal.Concurrency.Jobs;
using Highball.App;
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

/// What grows on the route: grass (its blades: Vegetation.Blades.cs) close to, bushes further, trees out to the Tree distance setting's
/// reach (Content/Meshes/Vegetation, their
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
public sealed partial class Vegetation : IDisposable
{
    private enum Group { Grass, Bush, Tree, Rock }


    /// Where a tree grows, by the land cover there: Any (though not on shrubland or bare ground, where Dry ones do), Dry (only there),
    /// Wet (anywhere, but most in wetlands).
    private enum Habitat { Any, Dry, Wet }

    /// A plant: its name, what it is, whether it's a conifer, how often it's picked of its group, how big it's drawn (a bush: how tall), and
    /// whether it keeps its own colours (a flower) rather than the ground's.
    private sealed record Species(string Name, Group Group, bool Conifer, float Share, float Scale = 1f, bool Flower = false)
    {
        /// Its model (Meshes/Vegetation/<Model>.glb): its name, unless it's another's drawn smaller (a bush, a young tree).
        public string Model { get; init; } = Name;

        /// The region it grows in (Regions.xml's names); null, every one.
        public string? Region { get; init; }

        /// Where in it it grows: anywhere, only where it's dry, or most in wetlands.
        public Habitat Habitat { get; init; }

        /// The vegetation paint it grows for (TileEdits.VegetationKinds, from 1), and nowhere else; 0, it grows by itself.
        public byte Painted { get; init; }

        /// A rock's (Vegetation.Rocks.cs): how far it's seen (metres; each its own from a quarter of that, shrinking away), where each of its levels
        /// begins (less than 0: not used), and the farthest shadow cascade it casts into.
        public float Reach { get; init; }
        public float[] From { get; init; } = [];
        public int LastCascade { get; init; }
    }

    private static readonly Species[] Trees =
    [
        // (Our trees, Tools/Vegetation/Highball: five of each region's own, and the Midwest's two more conifers. A tile's trees are its region's (Tile.xml); Dry ones grow
        // only on shrubland and bare ground, and most there; Wet ones most in wetlands.)
        new("white_pine", Group.Tree, true, 5f) { Region = "Northeast" }, new("hemlock", Group.Tree, true, 4f) { Region = "Northeast" },
        new("sugar_maple", Group.Tree, false, 5f) { Region = "Northeast" }, new("paper_birch", Group.Tree, false, 4f) { Region = "Northeast" },
        new("beech", Group.Tree, false, 4f) { Region = "Northeast" },
        new("red_pine", Group.Tree, true, 5f) { Region = "Midwest" }, new("bur_oak", Group.Tree, false, 5f) { Region = "Midwest" },
        new("cottonwood", Group.Tree, false, 4f) { Region = "Midwest" }, new("shagbark_hickory", Group.Tree, false, 4f) { Region = "Midwest" },
        new("elm", Group.Tree, false, 4f) { Region = "Midwest" },
        new("eastern_redcedar", Group.Tree, true, 4f) { Region = "Midwest" }, new("white_spruce", Group.Tree, true, 3f) { Region = "Midwest" },
        new("loblolly_pine", Group.Tree, true, 6f) { Region = "South" }, new("bald_cypress", Group.Tree, true, 2f) { Region = "South", Habitat = Habitat.Wet },
        new("live_oak", Group.Tree, false, 5f) { Region = "South" }, new("magnolia", Group.Tree, false, 3f) { Region = "South" },
        new("sweetgum", Group.Tree, false, 5f) { Region = "South" },
        new("douglas_fir", Group.Tree, true, 6f) { Region = "West" }, new("ponderosa_pine", Group.Tree, true, 5f) { Region = "West" },
        new("utah_juniper", Group.Tree, true, 5f) { Region = "West", Habitat = Habitat.Dry },
        new("aspen", Group.Tree, false, 5f) { Region = "West" }, new("joshua_tree", Group.Tree, false, 4f) { Region = "West", Habitat = Habitat.Dry },
    ];

    /// How tall a bush is about (metres): its tree's model drawn that tall (from 0.7 to 1.1 of it).
    private const float BushHeight = 3.2f;

    private static readonly Species[] All =
    [
        // (No grass models: the grass is its blades, Vegetation.Blades.cs; its cells grow only their fields. The flowers' models are
        // left out for now: lit from behind they showed bright against the blades.)

        .. Trees,

        // (Bushes: the same trees young, BushHeight tall about.)
        .. Trees.Select(t => t with { Name = $"young {t.Name}", Group = Group.Bush, Scale = BushHeight }),

        // (Ours: the West's desert shrubs, where it's dry (and where the land round about is, its woods and grassland too: Arid), as tall
        // as they're given.)
        new("creosote_bush", Group.Bush, false, 9f, 1.8f) { Region = "West", Habitat = Habitat.Dry },
        new("chamise", Group.Bush, false, 9f, 2.0f) { Region = "West", Habitat = Habitat.Dry },
        new("scrub_oak", Group.Bush, false, 7f, 2.8f) { Region = "West", Habitat = Habitat.Dry },
        new("rabbitbrush", Group.Bush, false, 6f, 1.2f) { Region = "West", Habitat = Habitat.Dry },
        new("chaparral_yucca", Group.Bush, false, 5f, 0.9f) { Region = "West", Habitat = Habitat.Dry },

        // (SpeedTree's sample oak, to try: Tools/Vegetation/SpeedTree. Last, so the others keep their numbers, and so their clumps.)
        new("speedtree_oak", Group.Tree, false, 0f) { Painted = TileEdits.SpeedTreeOak },

        // (Our own oak to that quality, to try beside it: Tools/Vegetation/RwTrees.)
        new("rw_oak", Group.Tree, false, 0f) { Painted = TileEdits.RwOak },

        // (Dead wood: Vegetation.DeadWood.cs, which takes them for the eight before the rocks. Drawn as rocks are.)
        new("rw_dead_leafy", Group.Rock, false, 0f) { Reach = 1000f, From = [0f, 60f, 200f], LastCascade = 2 },
        new("rw_dead_conifer", Group.Rock, true, 0f) { Reach = 1000f, From = [0f, 60f, 200f], LastCascade = 2 },
        new("rw_dead_snapped", Group.Rock, false, 0f) { Reach = 1000f, From = [0f, 50f, 150f], LastCascade = 2 },
        new("rw_fallen_tree", Group.Rock, false, 0f) { Reach = 350f, From = [0f, 35f, 110f], LastCascade = 1 },
        new("rw_fallen_log", Group.Rock, false, 0f) { Reach = 350f, From = [0f, 30f, 90f], LastCascade = 1 },
        new("rw_dead_stump", Group.Rock, false, 0f) { Reach = 150f, From = [0f, 20f, 55f], LastCascade = 1 },
        new("rw_dead_bush", Group.Rock, false, 0f) { Reach = 150f, From = [0f, 16f, 45f], LastCascade = 1 },
        new("rw_dead_heap", Group.Rock, false, 0f) { Reach = 150f, From = [0f, 16f, 45f], LastCascade = 1 },

        // (Rocks: Vegetation.Rocks.cs, which takes them for the last four.)
        new("rw_boulder_a", Group.Rock, false, 0f) { Reach = 1000f, From = [0f, 45f, 130f], LastCascade = 2 },
        new("rw_boulder_b", Group.Rock, false, 0f) { Reach = 1000f, From = [0f, 45f, 130f], LastCascade = 2 },
        new("rw_rock", Group.Rock, false, 0f) { Reach = 300f, From = [0f, 16f, 45f], LastCascade = 1 },
        new("rw_stone", Group.Rock, false, 0f) { Model = "rw_rock", Reach = 80f, From = [-1f, 0f, 9f], LastCascade = 0 },
    ];

    /// How far off grass goes on being drawn on the ground past its blades, by the Grass distance setting's level (metres), 0 to 3 (Low, Medium, High,
    /// Ultra): Ultra, as far as the view distance.
    public static float GrassDistanceOf(int level) => level switch
    {
        <= 0 => 300f,
        1 => 1000f,
        2 => 3000f,
        _ => RailWerkz.Core.Settings.Settings.Current.ViewDistance,
    };

    /// How far that is now, never past the view distance.
    public static float GrassReach => MathF.Min(GrassDistanceOf(RailWerkz.Core.Settings.Settings.Current.GrassDistance), RailWerkz.Core.Settings.Settings.Current.ViewDistance);

    /// How far each group's seen (metres): grass and bushes thin out to nothing by then, each its own way (plant_common.glsl); trees are
    /// all kept to the last fifth of it and thin out across that.
    private static float ReachOf(Group group) => group switch { Group.Grass => 128f, Group.Bush => 450f, _ => TreeReach };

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

    /// Past this far (metres), fewer trees are kept the farther they are: ThinFrom over the distance of them, those with the lowest
    /// random numbers, each drawn a little bigger to keep the woods' cover (plant_common.glsl's treeShare). A tree there's a few pixels
    /// across; under a pixel and a half it's left out (vegetation_cull.comp).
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
    /// half of them, then a quarter; a tree's full bark and leaves to its reduced, then its clump, then its far model, then its
    /// impostor (baked from its far model at 8 x 8 frames of 192 texels: as sharp as the far model from where it takes over).
    private const float GrassHalf = 10f, GrassQuarter = 35f, BarkReduced = 220f, ClumpFrom = 350f, FarFrom = 520f, TreeImpostor = 700f;

    /// A detailed tree's (one with a BarkNear and LeavesNear): where its near, full, Mid, Reduced, Clump and Far models begin, and its impostor
    /// (ImpostorBaker.FineFrames), metres.
    private static readonly float[] DetailedFrom = [0f, 25f, 60f, 120f, 220f, 350f];
    private const float DetailedImpostor = 500f;

    /// Where a bush's (a young tree's) detail changes: its tree's models, each nearer, its far one as far as bushes are seen (no impostor).
    private static readonly float[] BushFrom = [0f, 120f, 250f, 380f];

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

    /// The farthest sun shadow cascade each group casts into (SunShadows: 0 the nearest, out to 15 m; 1 out to 60 m): the grass's flowers
    /// none (the grass casts none either: its blades shade themselves, Vegetation.Blades.cs), bushes the near two, trees all of them. Past
    /// those a sapling's a fraction of a cascade's texel.
    private static int LastCascadeOf(Group group) => group switch { Group.Grass => -1, Group.Bush => 1, _ => int.MaxValue };

    /// The first cascade trees cast into as their plainest model (its texels half a metre and more: finer than it). Before it, each
    /// tree casts as the model it's seen as, so the shadows on its leaves are its own leaves' (cast as another model's, they didn't line
    /// up with the leaves, and shifted as the tree changed model).
    private const int CoarseFrom = 3;

     /// How much a plant's normals lean up: a grass's nearly all the way (lit as the ground it grows from); its leaves' a third of the
    /// way (their cards face out of the crown, so unleaned its far side and its underside go dark against the sun, where light through
    /// and between the leaves keeps a real crown soft: v1 leaned them so, and its trees looked the better for it; an impostor's as its
    /// leaves'); its bark's not at all (a solid thing, under 0.1).
    private const float GrassLean = 0.975f, LeafLean = 0.35f;

    /// By a track, where the grass begins (just onto its ballast's toe, TrackMesh's 2.52 m out) and from where it's as thick as the land
    /// has it (metres from its middle); how far its edge wanders in and out either way, over a few metres along.
    private const float GrassFromTrack = 2.45f, GrassFullTrack = 4.3f, GrassWander = 0.45f;

    /// The same past an uncurbed road's or a paved surface's edge.
    private const float GrassFromRoad = 0.75f, GrassFullRoad = 3.6f;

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
        /// Whether it's a rock's (Vegetation.Rocks.cs), drawn with shaders of its own.
        public bool Rock { get; init; }
        /// Whether it's a tree's plainest model (its last before its impostor): the far shadow cascades draw every tree as it.
        public bool Plainest { get; init; }
        /// Whether its maps are our trees' (Textures/<size>/Highball: a cut-out of their own, and the rest: plant_maps.glsl).
        public bool Ours { get; init; }
        /// An impostor's cylinder's centre's height, its radius and half its height, at a size of 1.
        public float Centre { get; init; }
        public float Radius { get; init; }
        public float HalfHeight { get; init; }
        /// Whether it's a detailed tree's: its impostor of ImpostorBaker.FineFrames, its cut-out hardly raised far off (plant_maps.glsl's holdCoverage).
        public bool Fine { get; init; }
        public int First, Capacity;
    }

    /// A cell grown: its instances' place in the pool (Start, Length), and how many of each species.
    private sealed record Grown(int Start, int Length, int[] Count);

    /// A cell round the camera: what's drawn of it, whether it's being grown, whether what it stands on has changed since it was, and
    /// whether it's been let go (what's being grown for it then is thrown away, or not grown at all).
    private sealed class Cell
    {
        public Grown? Drawn;
        /// A grass cell's field's page (Vegetation.Blades.cs); none, -1.
        public int Field = -1;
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

    /// Each species' size at its model's own (a bush's: BushHeight over its model's height).
    private readonly float[] _sizes = new float[All.Length];
    private readonly float[] _heights = new float[All.Length];

    /// The wind on them (PlantWind: set 4 of their layouts), made with the first frame.
    private PlantWind? _wind;

    /// How a species' leaves go through the year (PlantWind.Turns), a young tree's as its grown one's: the broadleaves turn and drop
    /// theirs, each its own autumn colour (maple orange to red, sweetgum crimson, the birches, aspen, cottonwood, elm and hickory gold,
    /// beech bronze, the oaks russet; bald cypress, a conifer that drops its needles, rust); the evergreens (the other conifers, the live
    /// oak, magnolia, the desert's trees and shrubs) keep theirs, as does grass.
    /// The olive a conifer's needles are dulled toward in the winter (linear, at full brightness).
    private static readonly float3 WinterNeedles = new(0.62f, 0.58f, 0.20f);

    /// The bronze an eastern redcedar's foliage goes in the winter.
    private static readonly float3 WinterCedar = new(0.62f, 0.40f, 0.20f);

    private static PlantWind.Turns TurnsOf(Species species)
    {
        var name = species.Name.StartsWith("young ") ? species.Name[6..] : species.Name;
        if (species.Group == Group.Grass)
            return default;
        float3? colour = name switch
        {
            "sugar_maple" => new float3(0.90f, 0.22f, 0.04f),
            "sweetgum" => new float3(0.70f, 0.10f, 0.12f),
            "paper_birch" or "aspen" or "cottonwood" or "elm" or "shagbark_hickory" => new float3(0.95f, 0.68f, 0.08f),
            "beech" => new float3(0.80f, 0.45f, 0.12f),
            "bur_oak" or "speedtree_oak" or "rw_oak" => new float3(0.55f, 0.28f, 0.08f),
            "bald_cypress" => new float3(0.75f, 0.32f, 0.10f),
            "live_oak" or "magnolia" or "joshua_tree" or "scrub_oak" or "creosote_bush" or "chamise" or "rabbitbrush" or "chaparral_yucca" => null,
            _ when species.Conifer => null,
            _ => new float3(0.90f, 0.50f, 0.10f),
        };
        // (A conifer keeps its needles, dulled a little toward olive through the winter: PlantWind.Turns with Drops false.)
        return colour is { } c ? new PlantWind.Turns(true, c)
            : species.Conifer ? new PlantWind.Turns(false, name == "eastern_redcedar" ? WinterCedar : WinterNeedles) : default;
    }

    /// How a species gives to the wind (PlantWind.Give). Conifers stiff and slow, their needles barely fluttering; broadleaves bending
    /// more; aspen's and cottonwood's flat-stalked leaves shimmering in any breeze; birch bending most of the trees; the big oaks barely
    /// at all; a Joshua tree or a juniper hardly; a young tree bending further than it will grown, and the desert shrubs as bushes do.
    private static PlantWind.Give GiveOf(Species species)
    {
        if (species.Group == Group.Grass)
            return new(0.8f, 1f, 0.6f, Grass: true);
        var name = species.Name.StartsWith("young ", StringComparison.Ordinal) ? species.Name[6..] : species.Name;
        var give = name switch
        {
            "aspen" => new PlantWind.Give(0.05f, 1.8f, 0.3f),
            "cottonwood" => new(0.04f, 1.3f, 0.28f),
            "paper_birch" => new(0.07f, 1.0f, 0.35f),
            "bur_oak" or "live_oak" or "speedtree_oak" or "rw_oak" => new(0.015f, 0.5f, 0.25f),
            "magnolia" => new(0.025f, 0.35f, 0.3f),
            "joshua_tree" => new(0.004f, 0f, 0.5f),
            "utah_juniper" => new(0.01f, 0.1f, 0.4f),
            "bald_cypress" => new(0.03f, 0.3f, 0.28f),
            "chaparral_yucca" => new(0.01f, 0.2f, 0.5f),
            "creosote_bush" or "chamise" or "rabbitbrush" => new(0.06f, 0.6f, 0.45f),
            "scrub_oak" => new(0.03f, 0.5f, 0.4f),
            _ when species.Conifer => new(0.025f, 0.15f, 0.25f),
            _ => new(0.035f, 0.7f, 0.3f),
        };
        return name != species.Name ? give with { Bend = give.Bend * 1.8f } : give;
    }
    private bool _loaded;

    // (While loading: the workers reading the models, what they've read (each model's parts, null where it's missing; our maps
    // compressed, by file), the next species to set up, and what setting them up takes.)
    private JobStream? _reading;
    private readonly ConcurrentDictionary<string, Dictionary<string, (string Texture, ModelFile.Shape Shape)>?> _read = new();
    private readonly ConcurrentDictionary<string, ModelTextures.Blocks> _blocks = new(StringComparer.OrdinalIgnoreCase);
    private int _next;
    private Mesh? _quad;
    private ImpostorBaker? _baker, _fineBaker;
    private readonly System.Diagnostics.Stopwatch _watch = new();

    /// How many species are still to load (all of them till loading's begun; none once loaded).
    public int Loading => _loaded ? 0 : All.Length - _next;

    /// The sizes the Plant textures setting offers, and the size loaded.
    public static readonly int[] TextureSizes = [1024, 2048];
    private int _textureSize;
    private static int WantedSize => TextureSizes.Contains(RailWerkz.Core.Settings.Settings.Current.PlantTextures)
        ? RailWerkz.Core.Settings.Settings.Current.PlantTextures
        : TextureSizes[0];

    /// The Tree density setting's share of the trees the land calls for (Off: none): Low, Medium, High, Ultra (all of them), Insane (a quarter more).
    public static readonly float[] TreeShares = [0.25f, 0.5f, 0.75f, 1f, 1.25f];
    private static float WantedTreeShare => TreesShown ? TreeShares[Math.Min(RailWerkz.Core.Settings.Settings.Current.TreeDensity, TreeShares.Length - 1)] : 0f;

    /// Whether there are trees at all: the Tree density setting isn't Off.
    public static bool TreesShown => RailWerkz.Core.Settings.Settings.Current.TreeDensity >= 0;
    private float _treeShare = WantedTreeShare;

    /// The Grass density setting's share of the grass the land calls for (Off: none, and no bushes), Low to Insane: Low as it always grew, each step a quarter more.
    public static readonly float[] GrassShares = [1f, 1.25f, 1.5f, 1.75f, 2f];
    private static float WantedGrassShare => RailWerkz.Core.Settings.Settings.Current.GrassDensity < 0 ? 0f
        : GrassShares[Math.Min(RailWerkz.Core.Settings.Settings.Current.GrassDensity, GrassShares.Length - 1)];
    private float _grassShare = WantedGrassShare;

    /// Whether the settings leave nothing for a cell to grow: grass's, with the grass off; a tree ring's, with the trees off (the first's,
    /// which grows the bushes and the rocks too, never).
    private bool Off(CellKey key) => key.Grass ? _grassShare <= 0f : _treeShare <= 0f && key.Ring > 0;

    private readonly Dictionary<CellKey, Cell> _cells = [];
    private readonly ConcurrentQueue<(CellKey Key, Cell Cell, PlantInstance[] Instances, int[] Count, uint[]? Field)> _grown = new();
    private int _building;
    private int _frame;

    /// What each tile near the camera stood on when last looked at: its data, its full heights' version, its trackbed.
    private readonly Dictionary<Tile, (TerrainSource.TileData Data, int Heights, object? Trackbed, bool Splat)> _seen = [];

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
    private const int FrameWords = 6 * 4 + 8 * 4 + MostSpecies * 4 + MostSpecies * 4 + 4 + 4;

    /// The most species there can be (vegetation_cull.comp's species and speciesLevels; an instance's code, Coded).
    private const int MostSpecies = 64;

    // --- Loading. ---

    /// The plants' models, their textures and the trees' impostors, loaded while the loading screen's up: their models read and their
    /// maps block-compressed on the workers (Read), then a few species a frame set up here (SetUp: meshes and textures made, a tree's
    /// impostor baked), so the screen keeps drawing. A plant whose model's missing is left out. Nothing's grown till all are loaded.
    private void Load()
    {
        if (_reading is null)
        {
            _textureSize = WantedSize;
            _watch.Restart();
            _next = 0;
            _quad = Own(Mesh.Create<PlantVertex>(
                [
                    new(new float3(-1f, -1f, 0f), new float3(0f, 0f, 1f), new float2(0f, 1f)), new(new float3(1f, -1f, 0f), new float3(0f, 0f, 1f), new float2(1f, 1f)),
                    new(new float3(1f, 1f, 0f), new float3(0f, 0f, 1f), new float2(1f, 0f)), new(new float3(-1f, 1f, 0f), new float3(0f, 0f, 1f), new float2(0f, 0f)),
                ],
                PlantVertex.Layout, [0u, 1u, 2u, 0u, 2u, 3u]));
            _baker = new ImpostorBaker();
            _reading = new JobStream("Plants", 0.5);
            var models = All.Select(s => s.Model).Distinct().ToArray();
            _reading.TryRun(models.Select(m => ((IJob)new Job($"plants {m}", () => Read(m)), 1)));
            return;
        }

        if (_reading.Busy)
            return;
        var until = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency * SetUpBudget / 1000;
        do
            SetUp(_next++);
        while (_next < All.Length && System.Diagnostics.Stopwatch.GetTimestamp() < until);
        if (_next < All.Length)
            return;

        _baker?.Dispose();
        _fineBaker?.Dispose();
        (_baker, _fineBaker) = (null, null);
        _reading.Dispose();
        _reading = null;
        _read.Clear();
        _blocks.Clear();
        _loaded = true;
        Log.Info($"Vegetation: {_present.Count(p => p)} plants of {All.Length}, {_levels.Count} levels, loaded and baked in {_watch.ElapsedMilliseconds} ms");
    }

    /// How long a frame sets plants up for while they load (milliseconds; at least one a frame).
    private const long SetUpBudget = 25;

    /// A model read on a worker: its parts (none where it's missing or won't read), and its maps of ours block-compressed (kept in the
    /// texture cache, so it's only slow the first time).
    private void Read(string model)
    {
        var path = ContentPath.Get($"Meshes/Vegetation/{model}.glb");
        Dictionary<string, (string Texture, ModelFile.Shape Shape)>? parts = null;
        try
        {
            if (File.Exists(path))
                parts = ModelFile.ReadParts(path).ToDictionary(p => p.Key.Split('|')[0], p => (p.Key.Split('|').ElementAtOrDefault(1) ?? "", p.Value));
            else
                Log.Warn($"Vegetation: no {model}.glb (Tools/Vegetation/Highball/export.py puts it there)");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            Log.Warn($"Vegetation: {model}: {e.Message}");
        }

        _read[model] = parts;
        foreach (var texture in parts?.Values.Select(p => p.Texture).Distinct() ?? [])
            if (texture.StartsWith("highball/", StringComparison.Ordinal))
                foreach (var (kind, compress) in OurMaps)
                    if (OurMap(texture, kind) is { } map && File.Exists(map))
                        try
                        {
                            _blocks[map] = ModelTextures.Compressed(map, compress);
                        }
                        catch (Exception e) when (e is IOException or InvalidDataException)
                        {
                            Log.Warn($"Vegetation: {map}: {e.Message}");
                        }
    }

    /// Our trees' maps (Textures/<size>/Highball/<name>_<kind>.png) and how each's compressed.
    private static readonly (string Kind, BlockCompress.Kind Compress)[] OurMaps =
        [("Colour", BlockCompress.Kind.Color), ("Cutout", BlockCompress.Kind.OneChannel), ("Normal", BlockCompress.Kind.Normal), ("Pbr", BlockCompress.Kind.Data)];

    /// One of our maps' file (texture: highball/<name>): at the size loaded, else the smallest.
    private string OurMap(string texture, string kind)
    {
        var path = ContentPath.Get($"Meshes/Vegetation/Textures/{GroundTextures.SizeName(_textureSize)}/Highball/{texture[9..]}_{kind}.png");
        return File.Exists(path) ? path : ContentPath.Get($"Meshes/Vegetation/Textures/{GroundTextures.SizeName(TextureSizes[0])}/Highball/{texture[9..]}_{kind}.png");
    }

    /// One species set up from its model read: its meshes and textures made, its levels, and a tree's impostor baked.
    private void SetUp(int s)
    {
        var species = All[s];
        if (!_read.TryGetValue(species.Model, out var read) || read is not { } parts)
            return;

        (Mesh Mesh, PlantTexture Texture)? Part(string name) =>
            parts.TryGetValue(name, out var part) && part.Shape is { Indices.Length: > 0 } shape
                ? (Own(MeshOf(shape)), TextureOf(part.Texture)) : null;

        // (Its full bark and leaves' height: its plainer models' bigger cards can stand a little above it.)
        var tallest = parts.Where(p => p.Key is "Bark" or "Leaves" or "Lod0").ToList();
        _heights[s] = (tallest.Count > 0 ? tallest : [.. parts]).SelectMany(p => p.Value.Shape.Positions).Select(p => p.Y).DefaultIfEmpty(1f).Max();
        _sizes[s] = species.Group == Group.Bush ? species.Scale / MathF.Max(_heights[s], 0.1f) : 1f;
        // (How it gives to the wind, by its shape: its crown's reach from its trunk from all of its models.)
        var reach = parts.Values.SelectMany(p => p.Shape.Positions).Select(p => MathF.Sqrt(p.X * p.X + p.Z * p.Z)).DefaultIfEmpty(1f).Max();
        var tall = species.Group switch { Group.Bush => species.Scale, Group.Grass => _heights[s] * species.Scale, _ => _heights[s] };
        _wind?.SetSpecies(s, _heights[s], reach, tall, GiveOf(species), TurnsOf(species));
        if (species.Group == Group.Rock)
        {
            SetUpRock(s, Part);
            return;
        }

        if (species.Group == Group.Grass)
        {
            foreach (var (name, from, to) in new[] { ("Lod0", 0f, GrassHalf), ("Lod1", GrassHalf, GrassQuarter), ("Lod2", GrassQuarter, float.PositiveInfinity) })
                if (Part(name) is { } lod)
                    _levels.Add(new Level
                    {
                        Species = s, Mesh = lod.Mesh, Texture = lod.Texture.Binding, Ours = lod.Texture.Ours, From = from, To = to, Lean = GrassLean,
                    });
            _present[s] = true;
            return;
        }

        if (Part("Bark") is not { } trunk || Part("Leaves") is not { } crown)
        {
            Log.Warn($"Vegetation: {species.Name}.glb has no Bark or no Leaves");
            return;
        }

        var ((bark, barkTexture), (leaves, leafTexture)) = (trunk, crown);

        // (Its full bark and leaves, its reduced, its clump and its far ones, those it has, each to the next: a tree's at BarkReduced,
        // ClumpFrom and FarFrom, then its impostor past TreeImpostor; a bush's at BushFrom, its far one as far as it's seen.)
        var tree = species.Group == Group.Tree;
        var detailed = tree && parts.ContainsKey("LeavesNear");
        var far = detailed ? DetailedImpostor : tree ? TreeImpostor : float.PositiveInfinity;
        float[] starts = tree ? [0f, BarkReduced, ClumpFrom, FarFrom] : BushFrom;
        // (Each returns its plainest model and which of its parts that is: the impostor's baked from it, so the two hand over smoothly.)
        (Mesh Mesh, string Name) Stages(Mesh full, PlantTexture texture, string part, float lean)
        {
            var stages = (detailed
                ? new[] { "Near", "", "Mid", "Reduced", "Clump", "Far" }.Select((name, k) => (Mesh: name == "" ? full : Part(part + name)?.Mesh, From: DetailedFrom[k], Name: part + name))
                : new (Mesh? Mesh, float From, string Name)[]
                {
                    (full, starts[0], part), (Part($"{part}Reduced")?.Mesh, starts[1], $"{part}Reduced"), (Part($"{part}Clump")?.Mesh, starts[2], $"{part}Clump"),
                    (Part($"{part}Far")?.Mesh, starts[3], $"{part}Far"),
                })
                .Where(m => m.Mesh is not null).ToArray();
            for (var k = 0; k < stages.Length; k++)
                _levels.Add(new Level
                {
                    Species = s, Mesh = stages[k].Mesh!, Texture = texture.Binding, Ours = texture.Ours, From = stages[k].From, To = k + 1 < stages.Length ? stages[k + 1].From : far,
                    Lean = lean, Plainest = tree && k == stages.Length - 1, Fine = detailed,
                });
            return (stages[^1].Mesh!, stages[^1].Name);
        }

        var plainBark = Stages(bark, barkTexture, "Bark", 0f);
        var plainLeaves = Stages(leaves, leafTexture, "Leaves", LeafLean);
        _present[s] = true;
        if (!tree)
            return;

        // (Its impostor, baked from its plainest bark and leaves, framed on the upright cylinder round them.)
        var corners = parts[plainBark.Name].Shape.Positions.Concat(parts[plainLeaves.Name].Shape.Positions).ToArray();
        var (low, high) = (corners.Min(p => p.Y), corners.Max(p => p.Y));
        var centre = (low + high) * 0.5f;
        var radius = corners.Max(p => MathF.Sqrt(p.X * p.X + p.Z * p.Z)) * 1.02f;
        var halfHeight = (high - low) * 0.5f * 1.02f;
        var baker = detailed ? _fineBaker ??= new ImpostorBaker(ImpostorBaker.FineFrames) : _baker!;
        var atlases = baker.Bake([new(plainBark.Mesh, barkTexture.Binding, false, barkTexture.Ours), new(plainLeaves.Mesh, leafTexture.Binding, true, leafTexture.Ours)],
            new float3(0f, centre, 0f), radius, halfHeight, species.Model);
        _images.AddRange([atlases.Color, atlases.Coverage, atlases.Normal, atlases.Depth]);
        var binding = new TextureBinding(atlases.Color, atlases.Coverage, atlases.Normal, atlases.Depth);
        _bindings.Add(binding);
        _levels.Add(new Level
        {
            Species = s, Mesh = _quad!, Texture = binding, From = far, To = float.PositiveInfinity, Lean = LeafLean, Impostor = true, Centre = centre, Radius = radius,
            HalfHeight = halfHeight, Fine = detailed,
        });
    }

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
        return Mesh.Create<PlantVertex>(vertices, PlantVertex.Layout, shape.Indices, name: "plant.mesh");
    }

    /// A plant's part's maps as they're bound (plant_maps.glsl: colour, cut-out, normal, occlusion-roughness-through), and whether
    /// they're our trees' (else a PNG's: its cut-out in its colour's alpha).
    private sealed record PlantTexture(TextureBinding Binding, bool Ours);

    /// The maps a part goes without: a flat normal, and no occlusion, roughness 0.85 and all light through.
    private Texture2D? _flatNormal, _plainSurface;

    /// A texture's binding, made the first time it's wanted: a PNG (its cut-out in its alpha) from Textures at the size the setting
    /// asks for, the other maps plain; named highball/<name>, our trees' maps from Textures/<size>/Highball: <name>_Colour, _Cutout,
    /// _Normal and _Pbr, those it has (white, flat or plain where it hasn't). White where there's no colour map, or it won't load.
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
        var plainSurface = _plainSurface ??= Load(() => Texture2D.Solid(new byte4(255, 217, 255, 255)));
        TextureBinding binding;
        var ours = false;
        if (name.StartsWith("highball/", StringComparison.Ordinal))
        {
            // (Ours, Tools/Vegetation/Highball/export.py's: block-compressed on the workers as the models were read (Read), kept so in
            // the texture cache. Leaves have a cut-out of their own, bark a normal map; each its occlusion, roughness and the light
            // through it in its Pbr.)
            Texture2D Or(string kind, BlockCompress.Kind compress, Texture2D otherwise) => File.Exists(OurMap(name, kind))
                ? Load(() =>
                {
                    // (Uploaded now, not at the next frame: its impostor's baked from it straight away.)
                    var blocks = _blocks.TryGetValue(OurMap(name, kind), out var read) ? read : ModelTextures.Compressed(OurMap(name, kind), compress);
                    return Texture2D.FromBlockLevels($"plant.{name}.{kind}", blocks.Format, blocks.Width, blocks.Height, blocks.Data, blocks.Levels, later: false);
                })
                : otherwise;
            var white = Load(() => Texture2D.Solid(new byte4(255, 255, 255, 255)));
            ours = true;
            binding = new TextureBinding(Or("Colour", BlockCompress.Kind.Color, white), Or("Cutout", BlockCompress.Kind.OneChannel, white),
                Or("Normal", BlockCompress.Kind.Normal, flatNormal), Or("Pbr", BlockCompress.Kind.Data, plainSurface));
        }
        else
        {
            var path = ContentPath.Get($"Meshes/Vegetation/Textures/{GroundTextures.SizeName(_textureSize)}/{name}");
            if (!File.Exists(path))
                path = ContentPath.Get($"Meshes/Vegetation/Textures/{GroundTextures.SizeName(TextureSizes[0])}/{name}");
            var image = Load(() => name.Length > 0 && File.Exists(path) ? Texture2D.LoadFile(path, true, true, srgb: true, name: "plant." + name) : Texture2D.Solid(new byte4(255, 255, 255, 255)));
            binding = new TextureBinding(image, image, flatNormal, plainSurface);
        }

        _bindings.Add(binding);
        return _textures[name] = new PlantTexture(binding, ours);
    }

    // --- Keeping the cells round the camera. ---

    /// Brings the cells round the camera up to date and gathers those in view for this frame's draws. Before the frame's drawing
    /// starts (it records copies).
    /// wakes: the trains near the camera stirring the air (VehicleMeshes.Wakes), for the plants they push.
    public void Update(CommandBuffer cmd, TerrainSource source, Camera camera, float aspect, int height, float3 sun, IReadOnlyList<TrainWake> wakes)
    {
        _culledAny = false;
        _frame++;
        _wind ??= new PlantWind();
        if (_loaded && WantedSize != _textureSize)
            Unload();
        if (!_loaded)
            Load();
        if (!_loaded || _levels.Count == 0)
            return;

        var (windX, windZ) = Sim.Weather.Now.Wind;
        _wind.Update(cmd, windX, windZ, wakes, source.Origin, camera);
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
        GrowBlades(cmd, camera, aspect, sun);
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
            if (done.Field is { } field)
                PlaceField(cell, field);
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

                var now = (data, data.HeightsVersion, (object?)data.Edits?.Trackbed, data.Splat is not null);
                if (!_seen.TryGetValue(tile, out var was) || was != now)
                {
                    if (_seen.ContainsKey(tile))
                        Mark(tile, 0, Tiles.Size);
                    _seen[tile] = now;
                }

                if (data.Edits?.TakePlantRows() is var (z0, z1))
                    Mark(tile, z0 * TileEdits.GroundCell, (z1 + 1) * TileEdits.GroundCell);
            }

        // (Tiles left behind, out of the reach looked at and let go by the terrain (a jump, say), forgotten as they would be within it:
        // else each would hold on to its tile's data for good.)
        List<Tile>? left = null;
        foreach (var tile in _seen.Keys)
            if ((tile.I < t0.I || tile.I > t1.I || tile.J < t0.J || tile.J > t1.J) && !source.TilesHeld.ContainsKey(tile))
                (left ??= []).Add(tile);
        if (left is not null)
            foreach (var tile in left)
            {
                _seen.Remove(tile);
                Mark(tile, 0, Tiles.Size);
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
                    _grown.Enqueue((key, cell, [], new int[All.Length], null));
                    return;
                }

                try
                {
                    var edits = data.Edits ?? TerrainSource.Edits.Find(route);
                    var (instances, count) = key.Grass || key.Ring == 0
                        ? Grow(key, data, edits, route, quads, _present, _sizes, treeShare, grassShare)
                        : GrowFar(key, data, edits, route, quads, _present, treeShare);
                    var field = key.Grass ? GrowField(key, data, edits, route, quads) : null;
                    _grown.Enqueue((key, cell, instances, count, field));
                }
                catch (Exception e)
                {
                    Log.Warn($"Vegetation: growing a cell: {e.Message}");
                    _grown.Enqueue((key, cell, [], new int[All.Length], null));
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
            ReleaseField(cell);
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
    /// a stretch either side (plant_common.glsl). A tree's plainest level from its foot (DrawShadows' far cascades draw every tree as it).
    private static float LowerOf(Level level) => level.Plainest ? 0f : level.From * 0.9f * 0.94f;

    /// (A tree's plainest level as far as any shadows reach, too: the far cascades draw the trees as it out to there, impostors
    /// casting none.)
    private static float UpperOf(Level level) =>
        float.IsPositiveInfinity(level.To) ? 1e30f : (level.Plainest ? MathF.Max(level.To, SunShadows.MaxDistance) : level.To) * 1.1f * 1.06f;

    /// The pool brought up to date (places zeroed, cells' instances copied in) and culled on the GPU (vegetation_cull.comp): each
    /// level's instances this frame into its place in _culled, its indirect draw counting them. Outside any render pass. Nothing here
    /// walks the instances: the CPU sees only the cells near enough for a near level, and the levels.
    private void Cull(CommandBuffer cmd, Camera camera, float aspect, int height, float3 sun)
    {
        if (_pool.IsNull() && _uploads.Count == 0)
            return;
        var stride = Marshal.SizeOf<PlantInstance>();

        // (Each level's place: as many as could be in it. One drawn out to the horizon, all of its species; a nearer one, those of the
        // cells near enough for it, of any ring: a tree's plainest models reach past the first. Fewer places than drawn would leave out
        // whichever the cull came to last, different ones each frame.)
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
            if (cell.Drawn is not { Length: > 0 } grown)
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

        const int Levels = 56 + MostSpecies * 4, Counts = Levels + MostSpecies * 4;
        for (var s = 0; s < All.Length; s++)
            // (A rock's culled as a bush is, by its own reach.)
            Vec(56 + s * 4, _heights[s], (float)(int)(All[s].Group == Group.Rock ? Group.Bush : All[s].Group),
                All[s].Group switch { Group.Tree => TreeReach, Group.Rock => All[s].Reach, var group => ReachOf(group) }, 0f);
        for (var k = 0; k < _levels.Count; k++)
        {
            var s = _levels[k].Species;
            if (words[Levels + s * 4 + 1] == 0)
                words[Levels + s * 4] = (uint)k;
            words[Levels + s * 4 + 1]++;
        }

        words[Counts] = (uint)_places.Top;
        words[Counts + 1] = (uint)_levels.Count;
        // (The way to the sun, and the longest shadow; none once it's down.)
        Vec(Counts + 4, sun.X, sun.Y, sun.Z, sun.Y > 0.02f ? LongestShadow : 0f);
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
    /// impostors' (set 0 its atlases), bindShared binding the sky, shadows, lamps and motion (sets 1 to 3, and 5) for each layout; each
    /// level one indirect draw, its count the cull's. Then all of them again with plantMotion and impostorMotion (plant_motion.frag, a
    /// sun.y of 3 telling their vertex shaders): where the wind had each last frame, written where it's what's seen (MotionVectors), so
    /// the temporal pass and frame generation know how it swayed.
    public void Draw(CommandBuffer cmd, Camera camera, float4x4 viewProjection, float3 sun, VkPipeline plants, VkPipelineLayout plantLayout, VkPipeline impostors,
        VkPipelineLayout impostorLayout, VkPipeline blades, VkPipeline rocks, VkPipeline plantMotion, VkPipeline impostorMotion, Action<VkPipelineLayout> bindShared)
    {
        if (!_culledAny && !_bladesAny)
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
        // (The blades first: solid, they hide what's behind them from the plants drawn after.)
        DrawBlades(cmd, blades, plantLayout, push, bindShared);
        if (!_culledAny)
            return;
        DrawRocks(cmd, rocks, plantLayout, push, sun, bindShared);
        var stride = Marshal.SizeOf<PlantInstance>();
        foreach (var (impostor, motion) in (ReadOnlySpan<(bool, bool)>)[(false, false), (true, false), (false, true), (true, true)])
        {
            var (pipeline, layout) = impostor ? (motion ? impostorMotion : impostors, impostorLayout) : (motion ? plantMotion : plants, plantLayout);
            if (pipeline.IsNull())
                continue;
            var bound = false;
            for (var k = 0; k < _levels.Count; k++)
            {
                var level = _levels[k];
                if (level.Impostor != impostor || level.Rock || level.Capacity == 0)
                    continue;
                if (!bound)
                {
                    cmd.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);
                    bindShared(layout);
                    _wind?.Bind(cmd, layout);
                    bound = true;
                }

                level.Texture.Bind(cmd, layout);
                // (An impostor's cylinder in CameraLow.w, Sun.w and Band.w; a model's maps' kind in Sun.w: plant_maps.glsl.)
                push.Band = new float4(level.From, float.IsPositiveInfinity(level.To) ? 1e9f : level.To, BandReach(All[level.Species].Group),
                    level.Impostor ? level.Fine ? -level.HalfHeight : level.HalfHeight : level.Lean);
                push.CameraLow.W = level.Centre;
                push.Sun = new float4(sun.X, motion ? 3f : sun.Y, sun.Z, level.Impostor ? level.Radius : level.Fine ? 2f : level.Ours ? 1f : 0f);
                cmd.PushConstants(layout, Stages, ByteSize.Zero, push);
                level.Mesh.DrawIndirect(cmd, _culled, (long)level.First * stride, _draws, k * 20L);
            }
        }
    }

    /// Draws what Update culled into a sun shadow cascade (light: its matrix, for places relative to the camera; reach: how far along
    /// the view it reaches; cascade: which, 0 the nearest), with plant.vert and shadow_plant.frag: each group into the cascades it shows
    /// in (LastCascadeOf), every model's level that begins within the cascade's reach (not impostors: their trees' models cast instead,
    /// as far as they're drawn). From CoarseFrom on, each tree as its plainest model wherever it stands: its others left out, that one
    /// drawn from its foot (the cull keeps every tree from its foot in it).
    public void DrawShadows(CommandBuffer cmd, Camera camera, float4x4 light, float reach, int cascade, VkPipeline pipeline, VkPipeline rocks, VkPipelineLayout layout)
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
        _wind?.Bind(cmd, layout);
        // (The far cascades' plants are kept for frames at a time: drawn still, plant.vert told so by a sun.y of 2, else they'd jump
        // from one sway to the next each time they're drawn again.)
        var still = cascade >= SunShadows.CachedFrom;
        var onRocks = false;
        for (var k = 0; k < _levels.Count; k++)
        {
            var level = _levels[k];
            var group = All[level.Species].Group;
            var coarse = cascade >= CoarseFrom && group == Group.Tree;
            // (A level that begins past the cascade's reach can still cast into it: a tree that far off, its shadow as long as
            // _treeShadow, reaches back into it, as a low sun's long shadows do.)
            var casts = reach + (group == Group.Tree ? _treeShadow : 0f);
            if (level.Impostor || level.Capacity == 0 || level.From > casts || cascade > (level.Rock ? All[level.Species].LastCascade : LastCascadeOf(group)) || coarse && !level.Plainest)
                continue;
            // (The rocks come last, with a vertex shader of their own; the same layout, so what's bound stays.)
            if (level.Rock != onRocks)
            {
                onRocks = level.Rock;
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, onRocks ? rocks : pipeline);
            }

            level.Texture.Bind(cmd, layout);
            // (Coarse: from its foot to as far as the cull keeps it, past where its impostor takes over.)
            var (from, to) = coarse ? (0f, 1e9f) : (level.From, float.IsPositiveInfinity(level.To) ? 1e9f : level.To);
            push.Band = new float4(from, to, level.Rock ? All[level.Species].Reach : BandReach(group), level.Lean);
            push.Sun = new float4(0f, still ? 2f : 1f, 0f, level.Fine ? 2f : level.Ours ? 1f : 0f);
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
        int quads, bool[] present, float[] sizes, float treeShare, float grassShare)
    {
        var ground = new Ground(data, edits, quads);
        var region = RegionOf(route);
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
                var conifers = ground.PaintedConifers(sx, sz, out var painted) ? painted ? 1f : 0f : ConiferShare(rx, rz, region);
                var (bush, tree) = ground.Plants(sx, sz);
                foreach (var group in key.Grass ? [Group.Grass] : (ReadOnlySpan<Group>)[Group.Bush, Group.Tree])
                {
                    var habitat = ground.HabitatAt(sx, sz, rx, rz);
                    // (The grass's cells grow no models: only their fields, Vegetation.Blades.cs.)
                    var density = group switch
                    {
                        Group.Grass => 0f,
                        Group.Bush => bush * Clustered(rx, rz, 22),
                        _ => tree * Clustered(rx, rz, 21),
                    };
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
                        var s = Pick(group, conifer, rng.Next(), present, px + tileX, pz + tileZ, region, habitat, ground.PaintedTree(sx, sz));
                        if (s < 0)
                            continue;
                        var size = group switch
                        {
                            Group.Grass => All[s].Scale * (0.8f + 0.4f * rng.Next()),
                            Group.Bush => sizes[s] * (0.7f + 0.4f * rng.Next()),
                            _ => 0.8f + 0.35f * rng.Next(),
                        };
                        if (!ground.Clear(px, pz, group))
                            continue;
                        var sink = group switch { Group.Grass => 0.03f, Group.Bush => 0.1f, _ => 0.15f };
                        var y = ground.Height(px, pz) - sink;
                        var random = rng.Next();
                        var brightness = 0.85f + 0.25f * rng.Next();
                        var warmth = rng.Next() * 2f - 1f;
                        var tint = new float3(brightness);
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

                if (!key.Grass)
                    GrowRocks(ground, sx, sz, rx, rz, tileX, tileZ, quads, present, bySpecies);
            }

        // (The dead wood once all the cell's trees stand, to keep clear of them.)
        if (!key.Grass && treeShare > 0f)
            for (var cz = 0; cz < cells; cz++)
                for (var cx = 0; cx < cells; cx++)
                    GrowDeadWood(ground, sx0 + cx * Cover, sz0 + cz * Cover, rx0 + cx * Cover, rz0 + cz * Cover, tileX, tileZ, quads, region, MathF.Min(treeShare, 1f), present, bySpecies);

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

    /// An instance's species, ring and random number in one (its Look.w): the whole part species + MostSpecies * ring, the fraction its random
    /// number (vegetation_cull.comp, plant.vert and impostor.vert take them apart; kept short of 1, so it never rounds up into the next).
    private static float Coded(int species, int ring, float random) => species + MostSpecies * ring + MathF.Min(random, 0.9999f);

    /// A further ring's cell's trees (no bushes: they're not seen so far), and how many of each species: FarStep at a time, as many as
    /// the thickest of its 8 m cover cells calls for (its trees' clustering at its thickest, the ring's Share of them, the Tree density
    /// setting's share), each at a random place in it kept as the trees there call for against that; a species picked, kept off the
    /// track, as a first ring's. Their random numbers within the ring's share, so plant_common.glsl's thinning keeps them as it keeps a
    /// first ring's.
    private static (PlantInstance[] Instances, int[] Count) GrowFar(CellKey key, TerrainSource.TileData data, TileEdits? edits, Tile route, int quads, bool[] present,
        float treeShare)
    {
        var ground = new Ground(data, edits, quads);
        var region = RegionOf(route);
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
                        most = MathF.Max(most, ground.Plants(sx + x, sz + z).Tree);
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
                    if (keep * most * Thickest >= ground.Plants(ox, oz).Tree * Clustered(orx, orz, 21))
                        continue;
                    var conifers = ground.PaintedConifers(ox, oz, out var painted) ? painted ? 1f : 0f : ConiferShare(orx, orz, region);
                    var s = Pick(Group.Tree, rng.Next() < conifers, rng.Next(), present, px + tileX, pz + tileZ, region, ground.HabitatAt(ox, oz, orx, orz),
                        ground.PaintedTree(ox, oz));
                    var size = 0.8f + 0.35f * rng.Next();
                    if (s < 0 || !ground.Clear(px, pz, Group.Tree))
                        continue;
                    var y = ground.Height(px, pz) - 0.15f;
                    var random = rng.Next() * ringShare;
                    var brightness = 0.85f + 0.25f * rng.Next();
                    var warmth = rng.Next() * 2f - 1f;
                    var tint = new float3(brightness);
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
    private static int Pick(Group group, bool conifer, float random, bool[] present, double x, double z, string region = "", Habitat ground = Habitat.Any, byte painted = 0)
    {
        if (painted != 0)
            return Array.FindIndex(All, a => a.Painted == painted && a.Group == group) is var its and >= 0 && present[its] ? its : -1;

        // (A tree of the region's, if it has any loaded; where it's dry, only the dry ones if it has any.)
        bool Any(Func<int, bool> fits)
        {
            for (var s = 0; s < All.Length; s++)
                if (present[s] && All[s].Painted == 0 && All[s].Group == group && fits(s))
                    return true;
            return false;
        }

        var regional = region.Length > 0 && Any(s => All[s].Region == region);
        var dryOnes = ground == Habitat.Dry && Any(s => All[s].Habitat == Habitat.Dry && (!regional || All[s].Region == region));
        bool Fits(int s) => present[s] && All[s].Painted == 0 && All[s].Group == group && (group == Group.Grass || All[s].Conifer == conifer)
            && (!regional || All[s].Region == region)
            && (group == Group.Grass ? All[s].Habitat != Habitat.Dry || ground == Habitat.Dry : (All[s].Habitat == Habitat.Dry) == dryOnes);
        float Share(int s) => group == Group.Grass ? All[s].Share
            : All[s].Share * (0.15f + 1.7f * ValueNoise(x / Clump, z / Clump, 100 + s)) * (All[s].Habitat == Habitat.Wet ? ground == Habitat.Wet ? 6f : 0.3f : 1f);
        var total = 0f;
        for (var s = 0; s < All.Length; s++)
            if (Fits(s))
                total += Share(s);
        if (total <= 0f)
            return conifer && group != Group.Grass ? Pick(group, false, random, present, x, z, region, ground) : -1;
        var at = random * total;
        for (var s = 0; s < All.Length; s++)
            if (Fits(s) && (at -= Share(s)) <= 0f)
                return s;
        return -1;
    }

    /// Each route tile's region, as its Tile.xml files it ("" if it says none), read the first time a cell of it grows.
    private static readonly ConcurrentDictionary<Tile, string> TileRegions = new();

    private static string RegionOf(Tile route) => TileRegions.GetOrAdd(route, tile =>
    {
        try
        {
            var file = Path.Combine(TileFiles.FolderOf(tile), "Tile.xml");
            return File.Exists(file) ? (string?)System.Xml.Linq.XDocument.Load(file).Root?.Element("Region") ?? "" : "";
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or UnauthorizedAccessException)
        {
            return "";
        }
    });

    /// How dry the ground's splat says the land round about is (0 to 1) as its open land and woods go from not arid at all to wholly
    /// (a real forest's own cover keeps it humid, so only open country's dry), and how far the edge wanders either way (metres).
    private const float AridFrom = 0.05f;
    private const float AridTo = 0.35f;
    private const double AridWander = 160.0;

    /// How far across a clump of one species of bush or tree is, about (metres).
    private const double Clump = 70.0;

    /// Bushes and trees grown in clusters (as KSA's are: its distribution's clusters), thicker and thinner over about 45 m.
    private static float Clustered(long x, long z, int salt) => 0.35f + 1.3f * ValueNoise(x / 45.0, z / 45.0, salt);

    /// How much of a wood is conifers here (0 to 1): stands of each, a few hundred metres across, as many of them as the region's woods
    /// have (the Midwest's mostly hardwoods, about 15% pine; the Northeast's about 30%; elsewhere about half).
    private static float ConiferShare(long x, long z, string region)
    {
        var n = ValueNoise(x / 420.0, z / 420.0, 11) * 0.7f + ValueNoise(x / 130.0, z / 130.0, 12) * 0.3f;
        return region switch
        {
            "Midwest" => Smooth(0.60f, 0.76f, n),
            "Northeast" => Smooth(0.50f, 0.68f, n),
            _ => Smooth(0.38f, 0.62f, n),
        };
    }

    /// The grass's patches: thicker and thinner over twenty metres or so.
    private static float GrassPatch(long x, long z) => 0.45f + 0.85f * ValueNoise(x / 23.0, z / 23.0, 13);

    internal static float Smooth(float a, float b, float v)
    {
        var t = Math.Clamp((v - a) / (b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// Smooth noise 0 to 1 over a lattice of whole numbers.
    internal static float ValueNoise(double x, double z, int salt)
    {
        var (ix, iz) = ((long)Math.Floor(x), (long)Math.Floor(z));
        var (fx, fz) = ((float)(x - ix), (float)(z - iz));
        (fx, fz) = (fx * fx * (3f - 2f * fx), fz * fz * (3f - 2f * fz));
        float At(long a, long b) => (Hash(a, b, salt) & 0xFFFFFF) / 16777216f;
        var top = At(ix, iz) + (At(ix + 1, iz) - At(ix, iz)) * fx;
        var bottom = At(ix, iz + 1) + (At(ix + 1, iz + 1) - At(ix, iz + 1)) * fx;
        return top + (bottom - top) * fz;
    }

    internal static uint Hash(long x, long z, int salt)
    {
        var h = (ulong)x * 0x9E3779B97F4A7C15UL ^ (ulong)z * 0xC2B2AE3D27D4EB4FUL ^ (ulong)salt * 0x165667B19E3779F9UL;
        h ^= h >> 31;
        h *= 0xBF58476D1CE4E5B9UL;
        h ^= h >> 29;
        return (uint)h;
    }

    /// A small random-number sequence (xorshift), the same from the same seed.
    internal struct Random32(uint seed)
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
        private readonly WallLine[]? _walls = data.Walls;
        private readonly GroundCuts[]? _cuts = data.Cuts;

        /// A place in the tile in the samples its retaining walls are in.
        private (double X, double Z) Here(double x, double z) => (x + data.Id.I * quads, z - (data.Id.J + 1) * quads);

        /// The ground's height at a point, between its samples.
        public float Height(double x, double z)
        {
            if (_walls is not null && Here(x, z) is var (hx, hz) && TerrainSource.ByWall(_walls, hx, hz) is { } beside)
                return beside;
            // (By a curb, as it's cut along it.)
            if (_cuts is not null && Here(x, z) is var (cx, cz) && Here(0.0, 0.0) is var (ox, oz) && GroundCuts.HeightBy(_cuts, cx, cz, true, (px, pz) => Between(px - ox, pz - oz)) is { } cut)
                return (float)cut;
            return Between(x, z);
        }

        private float Between(double x, double z)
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

            var sample = default(TrackbedSample);
            if (edits is not null)
            {
                if (edits.Heights.Any && edits.Heights.Get(sx, sz) is { Mask: > 0 } edit)
                    height += (edit.Target - height) * (edit.Mask / 255f);
                if (edits.Trackbed is { Any: true } bed && (sample = bed.Get(sx, sz)).On > 0)
                    height = Trackbed.Apply(sample, height);
            }

            if (_walls is not null && Here(sx, sz) is var (hx, hz) && TerrainSource.NearestWall(_walls, hx, hz) is var (wall, place) && (!Trackbed.OnBed(sample) || wall.Closed && !place.High))
                height = wall.Shape(hx, hz, place, height);
            return height;
        }

        private bool ClearOfWalls(double x, double z, Group group) =>
            _walls is null || TerrainSource.NearestWall(_walls, Here(x, z).X, Here(x, z).Z) is not { } near ||
            !(near.Wall.Closed && !near.Place.High) && near.Place.Off > near.Wall.Stands(near.Place) + group switch { Group.Grass => 0.55, Group.Bush => 0.8, _ => 1.5 };

        /// Whether a plant of a group may stand here: none on the track's formation, bushes a little past its edge, trees further.
        /// (And none in a retaining wall, or so near it'd grow through it; nor in a turntable's pit.)
        public bool Clear(double x, double z, Group group)
        {
            if (!ClearOfWalls(x, z, group))
                return false;
            if (edits?.Trackbed is not { Any: true } bed)
                return true;
            var sample = bed.Get(Math.Clamp((int)Math.Round(x), 0, quads), Math.Clamp((int)Math.Round(z), 0, quads));
            if (sample.On == 0)
                return true;
            // (Ground held up over or beside a tunnel (5) in a square of samples with the track's formation or a mouth (6): a wall or a
            // headwall stands across it, the ground drawn against it (TerrainSource.ToWalls), not sloping through it as its height's read.)
            if (sample.On == 5)
            {
                var (x0, z0) = (Math.Clamp((int)Math.Floor(x), 0, quads - 1), Math.Clamp((int)Math.Floor(z), 0, quads - 1));
                for (var dz = 0; dz <= 1; dz++)
                    for (var dx = 0; dx <= 1; dx++)
                        if (bed.Get(x0 + dx, z0 + dz) is { On: 6 } or { On: 1 or 7, Distance: <= (float)Trackbed.Formation })
                            return false;
                return true;
            }

            // (Right by a curb or a sidewalk, exactly as they run.)
            if (_cuts is not null && sample.On is 2 or 8 && Here(x, z) is var (cx, cz) && GroundCuts.Grows(_cuts, cx, cz) is { } grows)
            {
                if (!grows)
                    return false;
                if (sample.On == 8 && sample.Distance > 0f && group == Group.Grass)
                    return true;
            }

            // (By a curbed road, grass in the strip behind its curb and past its sidewalk, to their very edges.)
            if (sample.On == 8 && group == Group.Grass)
            {
                var (x0, z0) = (Math.Clamp((int)Math.Floor(x), 0, quads - 1), Math.Clamp((int)Math.Floor(z), 0, quads - 1));
                var (fx, fz) = ((float)Math.Clamp(x - x0, 0.0, 1.0), (float)Math.Clamp(z - z0, 0.0, 1.0));
                float D(int a, int b) => bed.Get(a, b) is var s && s.On == 8 ? s.Distance : s.On == 0 ? 3f : s.Distance > Trackbed.Formation ? 3f : -1f;
                var top = D(x0, z0) + (D(x0 + 1, z0) - D(x0, z0)) * fx;
                var bottom = D(x0, z0 + 1) + (D(x0 + 1, z0 + 1) - D(x0, z0 + 1)) * fx;
                return Trackbed.Kerb.Grassy(top + (bottom - top) * fz);
            }

            var past = group switch { Group.Grass => 0.3, Group.Bush => 2.5, _ => 5.0 };
            return sample.Distance > Trackbed.Formation + past;
        }

        /// How thick the grass grows by a track (0 to 1, at a place as Clear takes it): thinning from full at GrassFullTrack from the
        /// nearest track's middle to none at GrassFromTrack (just onto its ballast's toe), by the distance read between the trackbed's
        /// samples round it, so its edge runs smoothly along the track rather than in steps; wander (metres) moving it in and out.
        /// By a road or a paved surface with no curb the same, past its edge (GrassFromRoad, GrassFullRoad). Elsewhere by a tunnel, a curb or
        /// a bridge, as Clear says.
        public float GrassByTrack(double x, double z, float wander)
        {
            if (!ClearOfWalls(x, z, Group.Grass))
                return 0f;
            if (edits?.Trackbed is not { Any: true } bed)
                return 1f;
            var on = bed.Get(Math.Clamp((int)Math.Round(x), 0, quads), Math.Clamp((int)Math.Round(z), 0, quads)).On;
            if (on == 2 && !(_cuts is not null && Here(x, z) is var (cx, cz) && GroundCuts.Grows(_cuts, cx, cz) is not null))
                return ByRoad();
            if (on is not (1 or 4 or 7))
                return Clear(x, z, Group.Grass) ? 1f : 0f;
            var (x0, z0) = (Math.Clamp((int)Math.Floor(x), 0, quads - 1), Math.Clamp((int)Math.Floor(z), 0, quads - 1));
            var (fx, fz) = ((float)Math.Clamp(x - x0, 0.0, 1.0), (float)Math.Clamp(z - z0, 0.0, 1.0));
            float D(int a, int b) => bed.Get(a, b) is { On: 1 or 4 or 7 } s ? s.Distance : (float)Trackbed.Reach;
            var top = D(x0, z0) + (D(x0 + 1, z0) - D(x0, z0)) * fx;
            var bottom = D(x0, z0 + 1) + (D(x0 + 1, z0 + 1) - D(x0, z0 + 1)) * fx;
            return Smooth(GrassFromTrack, GrassFullTrack, top + (bottom - top) * fz + wander);

            float ByRoad()
            {
                var (rx, rz) = (Math.Clamp((int)Math.Floor(x), 0, quads - 1), Math.Clamp((int)Math.Floor(z), 0, quads - 1));
                var (gx, gz) = ((float)Math.Clamp(x - rx, 0.0, 1.0), (float)Math.Clamp(z - rz, 0.0, 1.0));
                float Past(int a, int b) => bed.Get(a, b) is { On: 2 } s ? Trackbed.PastPavement(s) : GrassFullRoad;
                var near = Past(rx, rz) + (Past(rx + 1, rz) - Past(rx, rz)) * gx;
                var far = Past(rx, rz + 1) + (Past(rx + 1, rz + 1) - Past(rx, rz + 1)) * gx;
                return Smooth(GrassFromRoad, GrassFullRoad, near + (far - near) * gz + wander);
            }
        }

        /// How thickly each group grows in an 8 m cell (per square metre): grass, bushes, trees; from what's painted there, else its
        /// land cover.
        public (float Grass, float Bush, float Tree) Growth(int sx, int sz)
        {
            var (cx, cz) = (Math.Clamp(sx / 8, 0, TerrainSource.CoverCells - 1), Math.Clamp(sz / 8, 0, TerrainSource.CoverCells - 1));
            var cover = _cover is { } c ? c[cz * TerrainSource.CoverCells + cx] : (byte)30;
            var paint = edits?.Vegetation is { Any: true } v ? v.Get(cx, cz) : default;
            var d = paint.Density / 255f;
            var own = OwnGrowth(cover, cover is 10 or 20 or 30 or 40 or 50 ? Arid(sx, sz) : 0f);
            return paint.Kind switch
            {
                0 => own,
                1 => (d, 0f, 0f),
                2 => (0.6f * d, 0.015f * d, 0f),
                TileEdits.SpeedTreeOak or TileEdits.RwOak => (0.25f, 0f, 0.009f * d),
                3 or 4 => (0.25f, 0.004f * d, 0.009f * d),
                TileEdits.LandCover => Scaled(own, d / MathF.Max(Canopy(sx, sz), 0.05f)),
                _ => (0f, 0f, 0f),
            };
        }

        /// How thickly bushes and trees grow in an 8 m cell: Growth's, by the ground they'd stand on (GroundMix.Stands) and thinning out up a
        /// steep bank; and in farmland along the weeds between its fields. What's painted to grow there grows as it's painted.
        public (float Bush, float Tree) Plants(int sx, int sz)
        {
            var (_, bush, tree) = Growth(sx, sz);
            var (cover, painted) = CoverAt(sx, sz);
            if (painted is not (0 or TileEdits.LandCover) || bush <= 0f && tree <= 0f)
                return (bush, tree);
            var (x, z) = (Math.Floor(sx / 8.0) * 8.0 + 4.0, Math.Floor(sz / 8.0) * 8.0 + 4.0);
            var on = MixAt(x, z);
            if (cover == 40)
                (bush, tree) = (bush + 0.012f * on.Weedy, tree + 0.0022f * on.Weedy);
            var steep = 1f - Smooth(0.55f, 1.1f, Steepness(x, z, 4.0));
            return (bush * on.Bush * steep, tree * on.Tree * steep);
        }

        /// How steep the ground is at a place, over so far either side (metres up a metre along).
        public float Steepness(double x, double z, double over)
        {
            var (dx, dz) = (Height(x + over, z) - Height(x - over, z), Height(x, z + over) - Height(x, z - over));
            return MathF.Sqrt(dx * dx + dz * dz) / (float)(2.0 * over);
        }

        /// Which plants the land cover here suits: shrubland and bare ground the dry ones, and woods, grassland, fields and towns too where the land
        /// round about is arid (chaparral, desert grass: Arid, its edge wandering over about AridWander metres, (rx, rz) where it is on
        /// the route); wetlands and mangroves the wet ones.
        public Habitat HabitatAt(int sx, int sz, long rx, long rz)
        {
            var (cx, cz) = (Math.Clamp(sx / 8, 0, TerrainSource.CoverCells - 1), Math.Clamp(sz / 8, 0, TerrainSource.CoverCells - 1));
            return (_cover is { } c ? c[cz * TerrainSource.CoverCells + cx] : (byte)30) switch
            {
                20 or 60 => Habitat.Dry,
                10 or 30 or 40 or 50 when Arid(sx, sz) > 0.2f + 0.6f * ValueNoise(rx / AridWander, rz / AridWander, 31) => Habitat.Dry,
                90 or 95 => Habitat.Wet,
                _ => Habitat.Any,
            };
        }

        /// How arid the land round about is (0 to 1): the ground's dryness (its splat's, from the land cover out to some hundreds of
        /// metres round), past AridFrom; none till its splat's worked out (its cells grown again then).
        private float Arid(int sx, int sz) =>
            _splat is { } splat ? Smooth(AridFrom, AridTo, ((splat[SplatIndex(sx, sz) + 2] >> 24) & 0xFF) / 255f) : 0f;

        /// What a WorldCover class grows of itself, the land round about so arid (0 to 1): woods there chaparral, thick shrubs; scrub
        /// thicker shrubs; grassland shrubs among it; and hardly a tree in any (a juniper or a Joshua tree here and there, a few more in
        /// towns).
        private static (float Grass, float Bush, float Tree) OwnGrowth(byte cover, float arid) => cover switch
        {
            10 => (0.25f + 0.1f * arid, 0.004f + 0.056f * arid, 0.008f - 0.0077f * arid),
            30 => (1f, 0.0008f + 0.0112f * arid, 0.0004f - 0.00037f * arid),
            20 => (0.6f, 0.012f + 0.038f * arid, 0.0015f - 0.00142f * arid),
            40 => (0.7f, 0.0003f, 0.0002f - 0.00018f * arid),
            50 => (0.35f, 0.001f + 0.002f * arid, 0.001f - 0.0007f * arid),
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

        /// The paint here that a tree of its own grows for (Species.Painted); 0, none.
        public byte PaintedTree(int sx, int sz) => CoverAt(sx, sz).Painted is var kind and (TileEdits.SpeedTreeOak or TileEdits.RwOak) ? kind : (byte)0;

        /// How much tree canopy the land cover has here (its splat's, 0 to 1).
        public float Canopy(int sx, int sz) => _splat is { } splat ? ((splat[SplatIndex(sx, sz)] >> 24) & 0xFF) / 255f : 0f;

        private static int SplatIndex(int sx, int sz)
        {
            var cell = Tiles.Size / TerrainSource.SplatCells;
            var (cx, cz) = (Math.Clamp((int)(sx / cell), 0, TerrainSource.SplatCells - 1), Math.Clamp((int)(sz / cell), 0, TerrainSource.SplatCells - 1));
            return (cz * TerrainSource.SplatCells + cx) * TerrainSource.SplatWords;
        }

        /// The land cover's colour at a point (linear), between its splat's cells as the ground's drawn (cover.glsl's groundAt; within
        /// the tile); grassland's where its splat's not worked out yet.
        public float3 GroundColour(double x, double z)
        {
            if (_splat is not { } splat)
                return new float3(0.078f, 0.100f, 0.044f);
            var cell = Tiles.Size / (double)TerrainSource.SplatCells;
            var (qx, qz) = (x / cell - 0.5, z / cell - 0.5);
            var (cx, cz) = ((int)Math.Floor(qx), (int)Math.Floor(qz));
            var (fx, fz) = ((float)(qx - cx), (float)(qz - cz));
            var sum = new float3(0f);
            for (var k = 0; k < 4; k++)
            {
                var (ox, oz) = (k & 1, k >> 1);
                var (ix, iz) = (Math.Clamp(cx + ox, 0, TerrainSource.SplatCells - 1), Math.Clamp(cz + oz, 0, TerrainSource.SplatCells - 1));
                var word = splat[(iz * TerrainSource.SplatCells + ix) * TerrainSource.SplatWords];
                float Channel(int c) => MathF.Pow(((word >> (c * 8)) & 0xFF) / 255f, 2f);
                var w = (ox == 1 ? fx : 1f - fx) * (oz == 1 ? fz : 1f - fz);
                sum += new float3(Channel(0), Channel(1), Channel(2)) * w;
            }

            return sum;
        }

        /// How thick grass grows on the ground's materials at a point (0 to 1: GroundMix.Grows), and how much of it is dry grass and weedy
        /// grass: the land's own mix, between its splat's cells as the ground's drawn, and what's painted over it. (Where what grows is
        /// painted too it grows whatever it's on.)
        public (float Grows, float Dry, float Weedy, float Bush, float Tree) MixAt(double x, double z)
        {
            var (grows, dry, weedy, bush, tree, total) = (0f, 0f, 0f, 0f, 0f, 0f);
            void Take(int material, float share)
            {
                grows += GroundMix.Grows(material) * share;
                dry += material == 8 ? share : 0f;
                weedy += material == 9 ? share : 0f;
                var stands = GroundMix.Stands(material);
                bush += stands.Bush * share;
                tree += stands.Tree * share;
                total += share;
            }

            if (_splat is { } splat)
            {
                var cell = Tiles.Size / (double)TerrainSource.SplatCells;
                var (qx, qz) = (x / cell - 0.5, z / cell - 0.5);
                var (cx, cz) = ((int)Math.Floor(qx), (int)Math.Floor(qz));
                var (fx, fz) = ((float)(qx - cx), (float)(qz - cz));
                for (var k = 0; k < 4; k++)
                {
                    var (ox, oz) = (k & 1, k >> 1);
                    var at = (Math.Clamp(cz + oz, 0, TerrainSource.SplatCells - 1) * TerrainSource.SplatCells + Math.Clamp(cx + ox, 0, TerrainSource.SplatCells - 1)) * TerrainSource.SplatWords;
                    var w = (ox == 1 ? fx : 1f - fx) * (oz == 1 ? fz : 1f - fz);
                    for (var s = 0; s < 4; s++)
                        if ((splat[at + 1] >> 8 * s & 0xFF) is > 0 and var amount)
                            Take((int)(splat[at + 2] >> 4 * s & 0xF), amount * w);
                }
            }

            if (total <= 0f)
                (grows, bush, tree, total) = (1f, 1f, 1f, 1f);
            (grows, dry, weedy, bush, tree) = (grows / total, dry / total, weedy / total, bush / total, tree / total);
            if (edits is not { } laid || !laid.Ground.Any && !laid.Trackbed.Any)
                return (grows, dry, weedy, bush, tree);
            var (px, pz) = (Math.Clamp((int)(x / TileEdits.GroundCell), 0, TileEdits.GroundCells - 1), Math.Clamp((int)(z / TileEdits.GroundCell), 0, TileEdits.GroundCells - 1));
            var paint = laid.Covered(px, pz);
            var under = 1f - Math.Min(paint.Total / 255f, 1f);
            (grows, dry, weedy, bush, tree) = (grows * under, dry * under, weedy * under, bush * under, tree * under);
            for (var s = 0; s < GroundPaint.Slots; s++)
                if (paint.AmountIn(s) > 0)
                    Take(paint.MaterialIn(s), paint.AmountIn(s) / 255f);
            return (grows, dry, weedy, bush, tree);
        }

        /// The colour the ground's drawn in at a point where grass stands on it (linear; terrain_ground.glsl's, its grain and its broad light and
        /// dark left out): its materials' there, each by how much grass it grows.
        public float3 DrawnAt(double x, double z)
        {
            var cover = GroundColour(x, z);
            if (_splat is not { } splat)
                return cover;
            var (sum, total) = (new float3(0f), 0f);
            var at = SplatIndex((int)x, (int)z);
            var (woods, dry) = ((splat[at] >> 24) / 255f, (splat[at + 2] >> 24) / 255f);
            var over = 1f;
            if (edits is { } laid && (laid.Ground.Any || laid.Trackbed.Any))
            {
                var paint = laid.Covered(Math.Clamp((int)(x / TileEdits.GroundCell), 0, TileEdits.GroundCells - 1), Math.Clamp((int)(z / TileEdits.GroundCell), 0, TileEdits.GroundCells - 1));
                over = 1f - Math.Min(paint.Total / 255f, 1f);
                for (var s = 0; s < GroundPaint.Slots; s++)
                    if (paint.AmountIn(s) / 255f * GroundMix.Grows(paint.MaterialIn(s)) is > 0f and var share)
                        (sum, total) = (sum + GroundMix.Painted(paint.MaterialIn(s)) * share, total + share);
            }

            // (Blended between its cells, as MixAt has it.)
            var cell = Tiles.Size / (double)TerrainSource.SplatCells;
            var (qx, qz) = (x / cell - 0.5, z / cell - 0.5);
            var (cx, cz) = ((int)Math.Floor(qx), (int)Math.Floor(qz));
            var (fx, fz) = ((float)(qx - cx), (float)(qz - cz));
            for (var k = 0; k < 4; k++)
            {
                var (ox, oz) = (k & 1, k >> 1);
                var word = (Math.Clamp(cz + oz, 0, TerrainSource.SplatCells - 1) * TerrainSource.SplatCells + Math.Clamp(cx + ox, 0, TerrainSource.SplatCells - 1)) * TerrainSource.SplatWords;
                var w = (ox == 1 ? fx : 1f - fx) * (oz == 1 ? fz : 1f - fz) * over;
                for (var s = 0; s < 4; s++)
                {
                    var material = (int)(splat[word + 2] >> 4 * s & 0xF);
                    if ((splat[word + 1] >> 8 * s & 0xFF) / 255f * w * GroundMix.Grows(material) is > 0f and var share)
                        (sum, total) = (sum + GroundMix.Drawn(material, cover, woods, dry) * share, total + share);
                }
            }

            return total > 0f ? sum * (1f / total) : cover;
        }

        /// The WorldCover class at a point (its 8 m cell's), and what's painted there (0: nothing).
        public (byte Cover, byte Painted) CoverAt(int sx, int sz)
        {
            var (cx, cz) = (Math.Clamp(sx / 8, 0, TerrainSource.CoverCells - 1), Math.Clamp(sz / 8, 0, TerrainSource.CoverCells - 1));
            var cover = _cover is { } c ? c[cz * TerrainSource.CoverCells + cx] : (byte)30;
            return (cover, edits?.Vegetation is { Any: true } v ? v.Get(cx, cz).Kind : (byte)0);
        }

        /// How near water an 8 m cell is by the land cover, within the tile (0 to 1: right by it).
        public float ByWater(int sx, int sz)
        {
            if (_cover is not { } c)
                return 0f;
            var (cx, cz, near) = (sx / 8, sz / 8, 0f);
            for (var dz = -2; dz <= 2; dz++)
                for (var dx = -2; dx <= 2; dx++)
                    if (cx + dx is >= 0 and < TerrainSource.CoverCells and var ax && cz + dz is >= 0 and < TerrainSource.CoverCells and var az && c[az * TerrainSource.CoverCells + ax] == TerrainSource.WaterClass)
                        near = MathF.Max(near, Math.Max(Math.Abs(dx), Math.Abs(dz)) <= 1 ? 1f : 0.4f);
            return near;
        }

        /// How arid the land round about is (0 to 1): Arid's.
        public float AridAt(int sx, int sz) => Arid(sx, sz);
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
        (_flatNormal, _plainSurface) = (null, null);
        _reading?.Dispose();
        _reading = null;
        _baker?.Dispose();
        _baker = null;
        _read.Clear();
        _blocks.Clear();
        (_next, _quad) = (0, null);
        _loaded = false;
    }

    public void Dispose()
    {
        _wind?.Dispose();
        _wind = null;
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
        DisposeBlades();
        Unload();
    }
}
