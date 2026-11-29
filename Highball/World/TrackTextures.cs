using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The track's textures (and a grade crossing's road and panels: Road, Crossing, in Content/Materials/Road and Crossing): Content/Materials/Track/{Category}/{Variant}/{Size}/{Variant}_{Map}.png, each category its own texture arrays
/// (albedo, BC1 sRGB; normals, BC5; ambient occlusion and roughness, BC5), a layer for each of its variants (its folders, in name
/// order), so a category can be its own size and adding a variant is adding a folder; track.frag picks a variant by layer. Bound in
/// Categories' order, three arrays each. Compressed once and cached in %LocalAppData%/Highball/TextureCache/Track, as the terrain's are.
public sealed class TrackTextures : IDisposable
{
    /// The categories, in their bindings' order (track.frag's).
    public static readonly string[] Categories = ["Ballast", "Sleepers", "BasePlate", "RailBase", "RailHead", "Road", "Crossing"];

    /// The size each category's read at (all 1K for now).
    private const int Size = 1024;

    private static readonly (string Map, BlockCompress.Kind Kind)[] Maps =
        [("Albedo", BlockCompress.Kind.Color), ("Normal", BlockCompress.Kind.Normal), ("AoRoughMetal", BlockCompress.Kind.TwoChannels)];

    public static int Count => Categories.Length * Maps.Length;

    private static string CacheFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Highball", "TextureCache", "Track");

    private Task<(int Layers, byte[] Data, (int Offset, int Width, int Height)[] Levels)[]>? _baking = Task.Run(() =>
    {
        using var working = Workers.Pool("Track textures").Begin();
        return Bake();
    });
    private Texture2D[] _arrays = [];

    /// The textures, once they're ready (null until then, or if a category has no variant).
    public TextureBinding? Binding { get; private set; }

    /// Once a frame, on the main thread: the arrays made once they're baked.
    public void Update()
    {
        if (_baking is not { IsCompleted: true } baking)
            return;
        _baking = null;
        if (!baking.IsCompletedSuccessfully)
        {
            Log.Warn($"Track textures: {baking.Exception?.GetBaseException().Message}");
            return;
        }

        var arrays = new Texture2D[Count];
        for (var n = 0; n < Count; n++)
        {
            var (layers, data, levels) = baking.Result[n];
            var (category, map) = (Categories[n / Maps.Length], Maps[n % Maps.Length]);
            var format = map.Kind == BlockCompress.Kind.Color ? Brutal.VulkanApi.VkFormat.Bc1RGBASRGBBlock : Brutal.VulkanApi.VkFormat.Bc5UNormBlock;
            arrays[n] = Texture2D.FromBlockLayers($"track.{category}.{map.Map}", format, Size, Size, layers, data, levels);
        }

        _arrays = arrays;
        Binding = new TextureBinding(arrays);
    }

    /// The number from 0 to 1 that picks a category's variant (TrackVertex.Material): the middle of its layer's share, or 0 (the first)
    /// if there's no such variant.
    public static float SeedOf(string category, string variant)
    {
        var variants = VariantsOf(category);
        var k = Array.FindIndex(variants, v => string.Equals(v, variant, StringComparison.OrdinalIgnoreCase));
        return k < 0 ? 0f : (k + 0.5f) / variants.Length;
    }

    /// The categories kept in Content/Materials itself rather than its Track folder: a grade crossing's road and panels.
    private static readonly string[] OwnFolders = ["Road", "Crossing"];

    /// Where a category's variants are: Content/Materials/Track/{Category}, or Content/Materials/{Category} for the road's and panels'.
    private static string FolderOf(string category) =>
        ContentPath.Get(OwnFolders.Contains(category) ? Path.Combine("Materials", category) : Path.Combine("Materials", "Track", category));

    /// A category's variants: its folders with every map at the size.
    private static string[] VariantsOf(string category)
    {
        var folder = FolderOf(category);
        if (!Directory.Exists(folder))
            return [];
        var size = $"{Size / 1024}K";
        return [.. Directory.EnumerateDirectories(folder).Select(Path.GetFileName).OfType<string>()
            .Where(v => Maps.All(m => File.Exists(Path.Combine(folder, v, size, $"{v}_{m.Map}.png"))))
            .Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// Every category's arrays, each map's layers one after another. Worker threads.
    private static (int Layers, byte[] Data, (int Offset, int Width, int Height)[] Levels)[] Bake()
    {
        var size = $"{Size / 1024}K";
        var result = new (int, byte[], (int, int, int)[])[Count];
        for (var c = 0; c < Categories.Length; c++)
        {
            var category = Categories[c];
            var variants = VariantsOf(category);
            if (variants.Length == 0)
                throw new FileNotFoundException($"no {category} in Materials/Track");
            for (var m = 0; m < Maps.Length; m++)
            {
                var layers = new (byte[] Data, (int Offset, int Width, int Height)[] Levels)[variants.Length];
                Parallel.For(0, variants.Length, v =>
                {
                    var source = Path.Combine(FolderOf(category), variants[v], size, $"{variants[v]}_{Maps[m].Map}.png");
                    var cache = Path.Combine(CacheFolder, category, size, $"{variants[v]}_{Maps[m].Map}.bc");
                    layers[v] = GroundTextures.Cached(source, cache, Size, Maps[m].Kind);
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
