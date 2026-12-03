using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The track's textures (and the roads' surfaces and paint, and a grade crossing's panels): Content/Materials/Track/{Category}, or for
/// Road, Crossing and Lines their own folders (OwnFolders); under it each variant's folder (at any depth, as Road/Asphalt/Road013C),
/// holding {Size}/..._{Map}.png. Each category its own texture arrays (albedo, BC1 sRGB; normals, BC5; ambient occlusion and roughness,
/// BC5; the paint's colour, normals and opacity in their place), a layer for each of its variants (in their names' order), so adding a
/// variant is adding a folder; track.frag picks a variant by layer. Bound in Categories' order, three arrays each. Their size is the
/// Track textures setting (1K, 2K or 4K), those in OwnFolders the Road textures setting;
/// when either changes, the new ones are got ready in the background and swapped in, the track drawn with the old ones meanwhile. Compressed once and cached in
/// %LocalAppData%/Highball/TextureCache/Track, as the terrain's are.
public sealed class TrackTextures : IDisposable
{
    /// The categories, in their bindings' order (track.frag's).
    public static readonly string[] Categories =
        ["Ballast", "Sleepers", "BasePlate", "RailBase", "RailHead", "Road", "Crossing", "Bridges", "Lines", "Utility", "UtilityMetal"];

    /// Each category's maps, as they're bound: its colour, its normals and its surface; the paint's surface its opacity (a road line's
    /// worn stripes: RoadSection.LineMaterial), its colour its grime.
    private static readonly (string Map, BlockCompress.Kind Kind)[] Maps =
        [("Albedo", BlockCompress.Kind.Color), ("Normal", BlockCompress.Kind.Normal), ("AoRoughMetal", BlockCompress.Kind.TwoChannels)];
    private static readonly (string Map, BlockCompress.Kind Kind)[] LineMaps =
        [("Color", BlockCompress.Kind.Color), ("Normal", BlockCompress.Kind.Normal), ("Opacity", BlockCompress.Kind.TwoChannels)];

    private static (string Map, BlockCompress.Kind Kind)[] MapsOf(string category) => category == "Lines" ? LineMaps : Maps;

    public static int Count => Categories.Length * Maps.Length;

    private static string CacheFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Highball", "TextureCache", "Track");

    private Task<(int Layers, byte[] Data, (int Offset, int Width, int Height)[] Levels)[]>? _baking;
    private (int Track, int Road) _size, _bakingSize;
    private Texture2D[] _arrays = [];

    /// The textures, once the first set is ready (null until then, or if a category has no variant).
    public TextureBinding? Binding { get; private set; }

    /// Once a frame, on the main thread: starts getting the set the setting asks for ready if it isn't the one in use, and swaps it in
    /// once it is.
    public void Update()
    {
        var settings = RailWerkz.Core.Settings.Settings.Current;
        static int Valid(int size) => GroundTextures.Sizes.Contains(size) ? size : 2048;
        var wanted = (Valid(settings.TrackTextures), Valid(settings.RoadTextures));
        if (_baking is null && wanted != _size)
        {
            _bakingSize = wanted;
            _baking = Task.Run(() =>
            {
                using var working = Workers.Pool("Track textures").Begin();
                return Bake(wanted);
            });
        }

        if (_baking is not { IsCompleted: true } baking)
            return;
        _baking = null;
        if (!baking.IsCompletedSuccessfully)
        {
            Log.Warn($"Track textures {GroundTextures.SizeName(_bakingSize.Track)}, road {GroundTextures.SizeName(_bakingSize.Road)}: " +
                $"{baking.Exception?.GetBaseException().Message}");
            _size = _bakingSize;
            return;
        }

        var arrays = new Texture2D[Count];
        for (var n = 0; n < Count; n++)
        {
            var (layers, data, levels) = baking.Result[n];
            var category = Categories[n / Maps.Length];
            var map = MapsOf(category)[n % Maps.Length];
            var format = map.Kind == BlockCompress.Kind.Color ? Brutal.VulkanApi.VkFormat.Bc1RGBASRGBBlock : Brutal.VulkanApi.VkFormat.Bc5UNormBlock;
            var size = SizeOf(category, _bakingSize);
            arrays[n] = Texture2D.FromBlockLayers($"track.{category}.{map.Map}", format, size, size, layers, data, levels);
        }

        var (oldArrays, oldBinding) = (_arrays, Binding);
        (_arrays, _size) = (arrays, _bakingSize);
        Binding = new TextureBinding(arrays);
        oldBinding?.Dispose();
        foreach (var texture in oldArrays)
            texture.Dispose();
    }

    /// Each category's variants as last read (by the last bake, else when first asked for): what SeedOf picks from, so the meshes (which
    /// ask once a piece, a line, a pole) don't walk the category's folders each time, and what they pick is what was baked.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Name, string Folder)[]> Known = new();

    /// The number from 0 to 1 that picks a category's variant (TrackVertex.Material): the middle of its layer's share, or 0 (the first)
    /// if there's no such variant.
    public static float SeedOf(string category, string variant)
    {
        var variants = Known.GetOrAdd(category, VariantsOf);
        var k = Array.FindIndex(variants, v => string.Equals(v.Name, variant, StringComparison.OrdinalIgnoreCase));
        return k < 0 ? 0f : (k + 0.5f) / variants.Length;
    }

    /// The categories kept outside Content/Materials/Track: where (under Content/Materials), whether they're read at the Road textures
    /// size (else the Track's), and which of the folder's variants are theirs (all, none given): the roads' surfaces, a grade crossing's
    /// panels, the roads' paint, and the lights' and poles' wood and concrete, and their metals (the metals apart, so track.frag lights
    /// them as metal: the arrays keep no metalness), all at the road's size.
    private static readonly Dictionary<string, (string Folder, bool RoadSize, Func<string, bool>? Takes)> OwnFolders = new()
    {
        ["Road"] = ("Road", true, null),
        ["Crossing"] = ("Crossing", true, null),
        ["Lines"] = (Path.Combine("Road", "Lines"), true, null),
        ["Utility"] = ("LightsAndUtility", true, name => !IsMetal(name)),
        ["UtilityMetal"] = ("LightsAndUtility", true, IsMetal),
    };

    private static bool IsMetal(string variant) => variant.StartsWith("Metal", StringComparison.OrdinalIgnoreCase);

    /// The size a category's read at: the road's or the track's.
    private static int SizeOf(string category, (int Track, int Road) sizes) =>
        OwnFolders.TryGetValue(category, out var own) && own.RoadSize ? sizes.Road : sizes.Track;

    /// Where a category's variants are: Content/Materials/Track/{Category}, or its own folder.
    private static string FolderOf(string category) =>
        ContentPath.Get(Path.Combine("Materials", OwnFolders.TryGetValue(category, out var own) ? own.Folder : Path.Combine("Track", category)));

    /// The folders under a category that aren't its variants: the road's paint (Road/Lines), a category of its own.
    private static readonly string[] NotVariants = ["Lines"];

    /// A category's variants, in their names' order: every folder under it, at any depth, that has a 1K, 2K or 4K folder in it (its
    /// name, and where it is), but those under NotVariants, and only those its own folder says are its.
    private static (string Name, string Folder)[] VariantsOf(string category)
    {
        var folder = FolderOf(category);
        if (!Directory.Exists(folder))
            return [];
        var takes = OwnFolders.TryGetValue(category, out var own) ? own.Takes : null;
        return [.. Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories)
            .Where(d => !Path.GetRelativePath(folder, d).Split(Path.DirectorySeparatorChar).Any(NotVariants.Contains))
            .Where(d => GroundTextures.Sizes.Any(size => Directory.Exists(Path.Combine(d, GroundTextures.SizeName(size)))))
            .Select(d => (Name: Path.GetFileName(d), Folder: d))
            .Where(v => takes is null || takes(v.Name))
            .OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// A variant's map at a size: the file in its size's folder whose name ends _{Map}.png.
    private static string MapOf(string folder, string size, string map)
    {
        var inSize = Path.Combine(folder, size);
        var found = Directory.Exists(inSize)
            ? Directory.EnumerateFiles(inSize, "*.png").FirstOrDefault(f => Path.GetFileName(f).EndsWith($"_{map}.png", StringComparison.OrdinalIgnoreCase))
            : null;
        return found ?? throw new FileNotFoundException($"no {map} in {inSize}");
    }

    /// Every category's arrays at its size, each map's layers one after another. Worker threads.
    private static (int Layers, byte[] Data, (int Offset, int Width, int Height)[] Levels)[] Bake((int Track, int Road) sizes)
    {
        var result = new (int, byte[], (int, int, int)[])[Count];
        for (var c = 0; c < Categories.Length; c++)
        {
            var category = Categories[c];
            var pixels = SizeOf(category, sizes);
            var size = GroundTextures.SizeName(pixels);
            var variants = Known[category] = VariantsOf(category);
            if (variants.Length == 0)
                throw new FileNotFoundException($"no {category} in {FolderOf(category)}");
            var maps = MapsOf(category);
            for (var m = 0; m < maps.Length; m++)
            {
                var layers = new (byte[] Data, (int Offset, int Width, int Height)[] Levels)[variants.Length];
                Parallel.For(0, variants.Length, v =>
                {
                    var source = MapOf(variants[v].Folder, size, maps[m].Map);
                    var cache = Path.Combine(CacheFolder, category, size, $"{variants[v].Name}_{maps[m].Map}.bc");
                    layers[v] = GroundTextures.Cached(source, cache, pixels, maps[m].Kind);
                });

                var each = layers[0].Data.Length;
                var data = new byte[each * variants.Length];
                for (var v = 0; v < variants.Length; v++)
                    layers[v].Data.CopyTo(data, v * each);
                result[c * Maps.Length + m] = (variants.Length, data, layers[0].Levels);
            }
        }

        return result;
    }

    public void Dispose()
    {
        Binding?.Dispose();
        foreach (var texture in _arrays)
            texture.Dispose();
    }
}
