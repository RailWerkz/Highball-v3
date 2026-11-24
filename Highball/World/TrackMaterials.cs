using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Brutal.StbApi;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.World;

/// Which textures the track and the roads are drawn with, read from Content/Presets/Track.json (v2's, as its Track Materials
/// window saved them). TrackTextures loads what this says.
///
/// A texture is a material, named by where it is under Content/Materials: "Metal/Metal021" is the folder
/// Content/Materials/Metal/Metal021, which has a material.json and a folder of maps for each size it comes in (1K/, 2K/). A folder
/// of loose maps or a zip anywhere on disk works too. Maps are found by name: albedo (or Color, BaseColor, Diffuse), normal (OpenGL's
/// way up; NormalDX is flipped), roughness, metalness, ao (or AmbientOcclusion) and height (or Displacement). Names from before the
/// materials had their own folders still work (Canonical).
///
/// The track's parts made in Blender (the switch and bridge kits) have their meshes named after a paint (Fixed_Black): each paint has
/// a texture, a colour it tints it with, how strongly the texture shows through, and whether it's metal.
public sealed class TrackMaterials
{
    /// The textures the track itself has. The order is the order line.frag takes them in (TrackTextures).
    public enum Slot { Ballast, RailTop, RailSide, BridgeSteel, PoleWood, Ties, Plates }

    public static readonly (Slot Slot, string Default)[] Slots =
    [
        (Slot.Ballast, "Track/CleanBallast"), (Slot.RailTop, "Metal/Metal021"), (Slot.RailSide, "Metal/Metal025"), (Slot.Ties, "Wood/Wood062"),
        (Slot.Plates, "Metal/Metal025"), (Slot.PoleWood, "Wood/Wood062"), (Slot.BridgeSteel, "Metal/Metal024"),
    ];

    /// The paints line.frag knows, in its order (TrackMeshes.Paints), with the shader's own values as their defaults.
    public static readonly (string Name, Paint Default)[] Paints =
    [
        ("Black", new Paint("Metal/Metal024", [0.018f, 0.018f, 0.018f], 0.3f, false, 0.45f)),
        ("White", new Paint("Metal/Metal024", [0.62f, 0.62f, 0.60f], 0.3f, false, 0.45f)),
        ("Galv", new Paint("Metal/Metal024", [0.26f, 0.27f, 0.28f], 0.8f, true, 0.5f)),
        ("Yellow", new Paint("Metal/Metal024", [0.60f, 0.42f, 0.05f], 0.3f, false, 0.45f)),
        ("Red", new Paint("Metal/Metal024", [0.50f, 0.02f, 0.015f], 0.3f, false, 0.45f)),
        ("Green", new Paint("Metal/Metal024", [0.02f, 0.32f, 0.12f], 0.3f, false, 0.45f)),
        ("Concrete", new Paint("Metal/Metal024", [0.30f, 0.29f, 0.26f], 0.3f, false, 0.45f)),
    ];

    /// What roads are laid with: paved roads' asphalt (a material under Content/Materials/Asphalt), and unpaved roads' dirt (any texture,
    /// as the track's are named).
    public const string DefaultRoadAsphalt = "Asphalt/Road012C";
    public const string DefaultRoadDirt = "Terrain/Ground079S";
    public string? RoadAsphalt { get; set; }
    public string? RoadDirt { get; set; }

    public string RoadAsphaltTexture => string.IsNullOrWhiteSpace(RoadAsphalt) ? DefaultRoadAsphalt : RoadAsphalt;
    public string RoadDirtTexture => string.IsNullOrWhiteSpace(RoadDirt) ? DefaultRoadDirt : RoadDirt;

    /// One paint: its texture, its linear colour (what the texture's tinted to), how much of the texture's own colour comes
    /// through (0 flat paint, 1 the texture's colour times the paint's, doubled), whether it's metal, and its roughness before
    /// the texture's roughness map is mixed in.
    public sealed record Paint(string Texture, float[] Color, float Strength, bool Metal, float Roughness);

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DictionaryKeyPolicy = null,
        Converters = { new JsonStringEnumConverter() },
    };

    public Dictionary<Slot, string> Textures { get; set; } = [];
    public Dictionary<string, Paint> PaintSettings { get; set; } = [];
    private static TrackMaterials? _current;
    public static TrackMaterials Current => _current ??= Load();

    /// A material's id as it's named now: the ground textures were under Textures/Terrain/Rocks before they were materials, then under
    /// Materials/Ground (the default ballast, Ground/rocks_ground_09) before that was Materials/Terrain; and the ballasts were named
    /// Track/BallastClean and Track/BallastDirtyLight at first.
    public static string Canonical(string id)
    {
        id = id.Trim().Replace('\\', '/');
        if (string.Equals(id, "Ground/rocks_ground_09", StringComparison.OrdinalIgnoreCase) || string.Equals(id, "Track/BallastClean", StringComparison.OrdinalIgnoreCase))
            return "Track/CleanBallast";
        if (string.Equals(id, "Track/BallastDirtyLight", StringComparison.OrdinalIgnoreCase))
            return "Track/DirtyBallastLight";
        foreach (var old in (string[])["Terrain/Rocks/", "Ground/"])
            if (id.StartsWith(old, StringComparison.OrdinalIgnoreCase))
                return "Terrain/" + id[old.Length..];
        return id;
    }

    public string TextureOf(Slot slot) =>
        Textures.TryGetValue(slot, out var id) && !string.IsNullOrWhiteSpace(id) ? id : Slots.First(s => s.Slot == slot).Default;

    public Paint PaintOf(int index)
    {
        var (name, fallback) = Paints[index];
        return PaintSettings.TryGetValue(name, out var paint) && paint.Color is { Length: 3 } ? paint : fallback;
    }

    private static TrackMaterials Defaults() => new()
    {
        Textures = Slots.ToDictionary(s => s.Slot, s => s.Default),
        PaintSettings = Paints.ToDictionary(p => p.Name, p => p.Default),
    };

    private static TrackMaterials Load()
    {
        var path = ContentPath.Preset("Track.json");
        if (File.Exists(path))
            try
            {
                if (JsonSerializer.Deserialize<TrackMaterials>(File.ReadAllText(path), Options) is { } loaded)
                {
                    var defaults = Defaults();
                    foreach (var (slot, id) in defaults.Textures)
                        loaded.Textures.TryAdd(slot, id);
                    foreach (var (name, paint) in defaults.PaintSettings)
                        loaded.PaintSettings.TryAdd(name, paint);
                    return loaded;
                }
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                Log.Warn($"Track materials: {path}: {e.Message}; using the defaults");
            }

        return Defaults();
    }

    // --- Reading textures. ---

    // (4K at most: larger than that isn't used, see TrackTextures.SizeOf.)
    private static readonly string[] SizeLabels = ["1K", "2K", "4K"];

    private static IEnumerable<string> Roots()
    {
        yield return Path.Combine(ContentPath.Root, "Materials");
        yield return Path.Combine(ContentPath.SourceRoot, "Materials");
    }

    /// Decoded maps, ready to upload: colour (sRGB), normal (OpenGL's way up), and ambient occlusion, roughness, metalness
    /// and height packed into one, in that order.
    public sealed record Maps(byte[] Color, byte[] Normal, byte[] Packed, int Width, int Height, string Source);

    /// Loads a texture at a size (1K, 2K...), or the nearest it comes in. Null, with a warning, if it can't be found or read.
    public static Maps? Decode(string id, string size)
    {
        try
        {
            var (files, source) = Open(id, size) ?? throw new FileNotFoundException("not found under Content/Materials or on disk");
            using (files)
            {
                var color = files.Read("color") ?? throw new InvalidDataException("no colour map (a file named ..._Color)");
                var (colorPixels, width, height) = Image(color);
                byte[] normal;
                if (files.Read("normalgl") is { } gl)
                    normal = Fit(Image(gl), width, height);
                else if (files.Read("normal") is { } plain)
                    normal = Fit(Image(plain), width, height);
                else if (files.Read("normaldx") is { } dx)
                {
                    normal = Fit(Image(dx), width, height);
                    for (var p = 1; p < normal.Length; p += 4)
                        normal[p] = (byte)(255 - normal[p]);
                }
                else
                    normal = Fill(width, height, 128, 128, 255);

                byte[]? Map(string key) => files.Read(key) is { } bytes ? Fit(Image(bytes), width, height) : null;
                var rough = Map("roughness");
                var metal = Map("metalness");
                var occlusion = Map("ao");
                var displacement = Map("height");

                var packed = new byte[width * height * 4];
                for (var p = 0; p < packed.Length; p += 4)
                {
                    packed[p] = occlusion is null ? (byte)255 : occlusion[p];
                    packed[p + 1] = rough is null ? (byte)200 : rough[p];
                    packed[p + 2] = metal is null ? (byte)0 : metal[p];
                    packed[p + 3] = displacement is null ? (byte)128 : displacement[p];
                }

                return new Maps(colorPixels, normal, packed, width, height, source);
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Warn($"Track materials: {id} ({size}): {e.Message}");
            return null;
        }
    }

    /// Where a texture's files are: the zip for the size (or the nearest), a zip given by name, or a folder.
    private static (MapSource Files, string Source)? Open(string id, string size)
    {
        id = Canonical(id);
        var candidates = Path.IsPathRooted(id) ? [id] : Roots().Select(r => Path.Combine(r, id)).ToArray();
        var at = Array.IndexOf(SizeLabels, size);
        var order = SizeLabels.Take(at + 1).Reverse().Concat(SizeLabels.Skip(at + 1)).ToArray();
        foreach (var path in candidates)
        {
            if (Directory.Exists(path))
            {
                // A material: the size asked for, then smaller, then larger. A folder of loose maps as it is.
                foreach (var label in order)
                    if (Directory.Exists(Path.Combine(path, label)))
                        return (new FolderSource(Path.Combine(path, label)), Path.Combine(path, label));
                return (new FolderSource(path), path);
            }
            if (File.Exists(path) && path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                return (new ZipSource(path), path);

            // ambientCG's zips, one a size: the one asked for, then smaller, then larger.
            foreach (var label in order)
            {
                foreach (var kind in (string[])["JPG", "PNG"])
                {
                    var zip = $"{path}_{label}-{kind}.zip";
                    if (File.Exists(zip))
                        return (new ZipSource(zip), zip);
                }
            }
        }

        return null;
    }

    /// The key a map's file name says it is ("color", "normalgl", "roughness"...), or null.
    private static string? KeyOf(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ext is not (".jpg" or ".jpeg" or ".png" or ".tga" or ".bmp"))
            return null;
        // The last word of the name: Rocks022_2K-JPG_Color, rock_basecolor, coal-albedo.
        var word = name.Split('_', '-', ' ', '.').LastOrDefault() ?? name;
        return word switch
        {
            "color" or "albedo" or "basecolor" or "diffuse" or "col" or "diff" => "color",
            "normalgl" or "nor" or "normal" or "nrm" => word == "normalgl" ? "normalgl" : "normal",
            "normaldx" => "normaldx",
            "roughness" or "rough" or "rgh" => "roughness",
            "metalness" or "metallic" or "metal" => "metalness",
            "ambientocclusion" or "ao" or "occlusion" => "ao",
            "displacement" or "height" or "disp" => "height",
            _ => name.Contains("basecolor") || name.EndsWith("color") || name.Contains("albedo") ? "color"
                : name.Contains("normal") ? (name.Contains("dx") ? "normaldx" : "normal")
                : name.Contains("rough") ? "roughness"
                : name.Contains("metal") ? "metalness"
                : name.Contains("occlusion") ? "ao"
                : name.Contains("displace") || name.Contains("height") ? "height"
                : null,
        };
    }

    private static Dictionary<string, string> MapFiles(string dir)
    {
        var maps = new Dictionary<string, string>();
        foreach (var file in Directory.EnumerateFiles(dir))
        {
            if (KeyOf(file) is { } key)
                maps.TryAdd(key, file);
        }

        return maps;
    }

    private abstract class MapSource : IDisposable
    {
        public abstract byte[]? Read(string key);
        public virtual void Dispose() { }
    }

    private sealed class FolderSource(string dir) : MapSource
    {
        private readonly Dictionary<string, string> _maps = MapFiles(dir);
        public override byte[]? Read(string key) => _maps.TryGetValue(key, out var file) ? File.ReadAllBytes(file) : null;
    }

    private sealed class ZipSource : MapSource
    {
        private readonly ZipArchive _zip;
        private readonly Dictionary<string, ZipArchiveEntry> _maps = [];

        public ZipSource(string path)
        {
            _zip = ZipFile.OpenRead(path);
            foreach (var entry in _zip.Entries)
            {
                // A preview image at the top of an ambientCG zip is named after the texture alone: not a map.
                if (KeyOf(entry.Name) is { } key)
                    _maps.TryAdd(key, entry);
            }
        }

        public override byte[]? Read(string key)
        {
            if (!_maps.TryGetValue(key, out var entry))
                return null;
            using var stream = entry.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }

        public override void Dispose() => _zip.Dispose();
    }

    private static (byte[] Pixels, int Width, int Height) Image(byte[] encoded)
    {
        using var image = Stb.LoadFromMemory(encoded, 4);
        return (image.AsSpan().ToArray(), image.Width, image.Height);
    }

    private static byte[] Fit((byte[] Pixels, int Width, int Height) image, int width, int height) =>
        image.Width == width && image.Height == height ? image.Pixels : Resample(image.Pixels, image.Width, image.Height, width, height);

    /// Box-filtered when shrinking, nearest when growing.
    private static byte[] Resample(byte[] pixels, int width, int height, int toWidth, int toHeight)
    {
        var result = new byte[toWidth * toHeight * 4];
        var stepX = (float)width / toWidth;
        var stepY = (float)height / toHeight;
        for (var y = 0; y < toHeight; y++)
        {
            var y0 = (int)(y * stepY);
            var y1 = Math.Max(y0 + 1, Math.Min(height, (int)((y + 1) * stepY)));
            for (var x = 0; x < toWidth; x++)
            {
                var x0 = (int)(x * stepX);
                var x1 = Math.Max(x0 + 1, Math.Min(width, (int)((x + 1) * stepX)));
                int r = 0, g = 0, b = 0, a = 0, n = 0;
                for (var sy = y0; sy < y1; sy++)
                {
                    for (var sx = x0; sx < x1; sx++)
                    {
                        var i = (sy * width + sx) * 4;
                        r += pixels[i];
                        g += pixels[i + 1];
                        b += pixels[i + 2];
                        a += pixels[i + 3];
                        n++;
                    }
                }

                var o = (y * toWidth + x) * 4;
                result[o] = (byte)(r / n);
                result[o + 1] = (byte)(g / n);
                result[o + 2] = (byte)(b / n);
                result[o + 3] = (byte)(a / n);
            }
        }

        return result;
    }

    private static byte[] Fill(int width, int height, byte r, byte g, byte b)
    {
        var pixels = new byte[width * height * 4];
        for (var p = 0; p < pixels.Length; p += 4)
            (pixels[p], pixels[p + 1], pixels[p + 2], pixels[p + 3]) = (r, g, b, 255);
        return pixels;
    }


}
