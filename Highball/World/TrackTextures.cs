using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The track's textures (and a grade crossing's road and panels): Content/Materials/Track/{Category}, or Content/Materials/{Category}
/// for Road and Crossing; under it each variant's folder (at any depth, as Road/Asphalt/Road013C), holding {Size}/..._{Map}.png. Each
/// category its own texture arrays (albedo, BC1 sRGB; normals, BC5; ambient occlusion and roughness, BC5), a layer for each of its
/// variants (in their names' order), so adding a variant is adding a folder; track.frag picks a variant by layer. Bound in Categories'
/// order, three arrays each. Their size is the Track textures setting (1K, 2K or 4K), Road and Crossing's the Road textures setting;
/// when either changes, the new ones are got ready in the background and swapped in, the track drawn with the old ones meanwhile. Compressed once and cached in
/// %LocalAppData%/Highball/TextureCache/Track, as the terrain's are.
public sealed class TrackTextures : IDisposable
{
    /// The categories, in their bindings' order (track.frag's).
    public static readonly string[] Categories = ["Ballast", "Sleepers", "BasePlate", "RailBase", "RailHead", "Road", "Crossing", "Bridges"];

    private static readonly (string Map, BlockCompress.Kind Kind)[] Maps =
        [("Albedo", BlockCompress.Kind.Color), ("Normal", BlockCompress.Kind.Normal), ("AoRoughMetal", BlockCompress.Kind.TwoChannels)];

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
            var (category, map) = (Categories[n / Maps.Length], Maps[n % Maps.Length]);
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

    /// The number from 0 to 1 that picks a category's variant (TrackVertex.Material): the middle of its layer's share, or 0 (the first)
    /// if there's no such variant.
    public static float SeedOf(string category, string variant)
    {
        var variants = VariantsOf(category);
        var k = Array.FindIndex(variants, v => string.Equals(v.Name, variant, StringComparison.OrdinalIgnoreCase));
        return k < 0 ? 0f : (k + 0.5f) / variants.Length;
    }

    /// The categories kept in Content/Materials itself rather than its Track folder: a grade crossing's road and panels.
    private static readonly string[] OwnFolders = ["Road", "Crossing"];

    /// The size a category's read at: the road's or the track's.
    private static int SizeOf(string category, (int Track, int Road) sizes) => OwnFolders.Contains(category) ? sizes.Road : sizes.Track;

    /// Where a category's variants are: Content/Materials/Track/{Category}, or Content/Materials/{Category} for the road's and panels'.
    private static string FolderOf(string category) =>
        ContentPath.Get(OwnFolders.Contains(category) ? Path.Combine("Materials", category) : Path.Combine("Materials", "Track", category));

    /// A category's variants, in their names' order: every folder under it, at any depth, that has a 1K, 2K or 4K folder in it (its
    /// name, and where it is).
    private static (string Name, string Folder)[] VariantsOf(string category)
    {
        var folder = FolderOf(category);
        if (!Directory.Exists(folder))
            return [];
        return [.. Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories)
            .Where(d => GroundTextures.Sizes.Any(size => Directory.Exists(Path.Combine(d, GroundTextures.SizeName(size)))))
            .Select(d => (Name: Path.GetFileName(d), Folder: d))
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
            var variants = VariantsOf(category);
            if (variants.Length == 0)
                throw new FileNotFoundException($"no {category} in {FolderOf(category)}");
            for (var m = 0; m < Maps.Length; m++)
            {
                var layers = new (byte[] Data, (int Offset, int Width, int Height)[] Levels)[variants.Length];
                Parallel.For(0, variants.Length, v =>
                {
                    var source = MapOf(variants[v].Folder, size, Maps[m].Map);
                    var cache = Path.Combine(CacheFolder, category, size, $"{variants[v].Name}_{Maps[m].Map}.bc");
                    layers[v] = GroundTextures.Cached(source, cache, pixels, Maps[m].Kind);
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
