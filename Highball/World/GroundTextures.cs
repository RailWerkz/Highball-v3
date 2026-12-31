using System.Runtime.InteropServices;
using Brutal.Numerics;
using Brutal.StbApi;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The terrain's detail textures: its materials' maps from Content/Materials/Library/Ground/{Material}/{Size}/{Material}_{Map}.png, each map
/// one texture array with a layer for each material (Materials' order), so terrain.frag binds four arrays and picks the material by
/// layer: albedo (BC1, sRGB), normals (BC5: x and y), the packed ambient occlusion and roughness (BC5) and displacement (BC4), each with
/// its whole mip chain; then the broad noise (BroadNoise) and the pictures of far grass (GrassPictures).
/// Bound in that order.
///
/// The maps are compressed here, once, on every core (BlockCompress), and kept compressed in %LocalAppData%/Highball/TextureCache, so
/// after the first time they load in moments. Their size is the Terrain textures setting (1K, 2K or 4K); when it changes, the new ones
/// are got ready in the background and swapped in, the ground drawn with the old ones meanwhile.
public sealed class GroundTextures : IDisposable
{
    /// How many textures are bound: the four maps' arrays, the broad noise, then the far grass.
    public const int Count = 6;

    /// The materials, in their layers' order: what a GroundPaint's numbers mean, saved with what's painted, so a new one goes on the end
    /// (no more than GroundPaint.Most). terrain_ground.glsl and cover.glsl have them in the same order.
    public static readonly string[] Materials =
    [
        "Grass", "Dirt", "Cliff", "Bare", "Sand", "Gravel", "Ballast", "ForestFloor", "DryGrass", "WeedyGrass", "TilledSoil", "Mud",
    ];

    /// Where some of them are.
    public const int Dirt = 1, Gravel = 5, Ballast = 6, WeedyGrass = 9;

    private static readonly (string Map, BlockCompress.Kind Kind)[] Maps =
    [
        ("Albedo", BlockCompress.Kind.Color), ("Normal", BlockCompress.Kind.Normal), ("AoRoughMetal", BlockCompress.Kind.TwoChannels),
        ("Displacement", BlockCompress.Kind.OneChannel),
    ];

    /// How many of the noise's lattice cells the broad noise texture holds across before it repeats (terrain.frag's NoisePeriod).
    public const int NoisePeriod = 32;
    private const int NoiseSize = 1024;

    /// The sizes the Terrain textures setting offers.
    public static readonly int[] Sizes = [1024, 2048, 4096];

    /// A size as its folder's name: 1K, 2K, 4K.
    public static string SizeName(int size) => $"{size / 1024}K";

    /// What's cached is made over if this changes (the compressor, or the layout of the file).
    private const int CacheVersion = 1;

    private static string CacheFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Highball", "TextureCache", "Terrain");

    private readonly Texture2D _noise;
    private Texture2D? _grass;
    private (byte[] Data, (int Offset, int Width, int Height)[] Levels) _grassMade;
    private Texture2D[] _arrays = [];
    private int _size;
    private Task<(byte[] Data, (int Offset, int Width, int Height)[] Levels)[]>? _baking;
    private int _bakingSize;

    /// The textures, once the first set is ready (null until then).
    public TextureBinding? Binding { get; private set; }

    public GroundTextures() => _noise = BroadNoise();

    /// Once a frame, on the main thread: starts getting the set the setting asks for ready if it isn't the one in use, and swaps it in
    /// once it is.
    public void Update()
    {
        var setting = RailWerkz.Core.Settings.Settings.Current.TerrainTextures;
        var wanted = Sizes.Contains(setting) ? setting : 2048;
        if (_baking is null && wanted != _size)
        {
            _bakingSize = wanted;
            _baking = Task.Run(() =>
            {
                using var working = Workers.Pool("Terrain textures").Begin();
                // (The far grass, once: the same whatever the size.)
                if (_grassMade.Data is null)
                    _grassMade = GrassPictures.Bake();
                return Bake(wanted);
            });
        }

        if (_baking is not { IsCompleted: true } baking)
            return;
        _baking = null;
        if (!baking.IsCompletedSuccessfully)
        {
            Log.Warn($"Terrain textures {SizeName(_bakingSize)}: {baking.Exception?.GetBaseException().Message}");
            _size = _bakingSize;
            return;
        }

        var arrays = new Texture2D[Maps.Length];
        for (var m = 0; m < Maps.Length; m++)
        {
            var (data, levels) = baking.Result[m];
            var format = Maps[m].Kind switch
            {
                BlockCompress.Kind.Color => Brutal.VulkanApi.VkFormat.Bc1RGBASRGBBlock,
                BlockCompress.Kind.OneChannel => Brutal.VulkanApi.VkFormat.Bc4UNormBlock,
                _ => Brutal.VulkanApi.VkFormat.Bc5UNormBlock,
            };
            arrays[m] = Texture2D.FromBlockLayers($"terrain.{Maps[m].Map}", format, _bakingSize, _bakingSize, Materials.Length, data, levels);
        }

        var (oldArrays, oldBinding) = (_arrays, Binding);
        (_arrays, _size) = (arrays, _bakingSize);
        _grass ??= Texture2D.FromBlockLayers("terrain.farGrass", Brutal.VulkanApi.VkFormat.Bc1RGBAUNormBlock, GrassPictures.Size, GrassPictures.Size,
            GrassPictures.Count, _grassMade.Data!, _grassMade.Levels);
        Binding = new TextureBinding([.. arrays, _noise, _grass]);
        oldBinding?.Dispose();
        foreach (var texture in oldArrays)
            texture.Dispose();
    }

    /// Every map's array at a size: each material's layer from the cache, or compressed from its PNG (and cached) if it isn't there or
    /// was made from an older PNG. Worker threads.
    private static (byte[] Data, (int Offset, int Width, int Height)[] Levels)[] Bake(int size)
    {
        var name = SizeName(size);
        var layers = new (byte[] Data, (int Offset, int Width, int Height)[] Levels)[Maps.Length, Materials.Length];
        Parallel.For(0, Maps.Length * Materials.Length, n =>
        {
            var (m, l) = (n / Materials.Length, n % Materials.Length);
            var material = Materials[l];
            var source = ContentPath.Get(Path.Combine("Materials", "Library", "Ground", material, name, $"{material}_{Maps[m].Map}.png"));
            var cache = Path.Combine(CacheFolder, name, $"{material}_{Maps[m].Map}.bc");
            layers[m, l] = Cached(source, cache, size, Maps[m].Kind);
        });

        var result = new (byte[] Data, (int Offset, int Width, int Height)[] Levels)[Maps.Length];
        for (var m = 0; m < Maps.Length; m++)
        {
            var each = layers[m, 0].Data.Length;
            var data = new byte[each * Materials.Length];
            for (var l = 0; l < Materials.Length; l++)
                layers[m, l].Data.CopyTo(data, l * each);
            result[m] = (data, layers[m, 0].Levels);
        }

        return result;
    }

    /// One map's compressed mip chain: read from its cache file when that was made from this PNG (its length and time) by this
    /// compressor; otherwise compressed and written there. size: how big a side it has to be (0: any size); fit: a bigger image halved
    /// (each pixel the mean of four) until it's no bigger, and a smaller one taken as it is, rather than refused. (The material library's
    /// textures and the vehicles' are kept the same way.)
    internal static (byte[] Data, (int Offset, int Width, int Height)[] Levels) Cached(string source, string cache, int size, BlockCompress.Kind kind,
        bool fit = false)
    {
        var info = new FileInfo(source);
        if (!info.Exists)
            throw new FileNotFoundException($"no {source}");
        var (length, ticks) = (info.Length, info.LastWriteTimeUtc.Ticks);
        try
        {
            if (File.Exists(cache))
            {
                using var r = new BinaryReader(File.OpenRead(cache));
                if (r.ReadInt32() == CacheVersion && r.ReadInt64() == length && r.ReadInt64() == ticks && r.ReadInt32() == size && r.ReadInt32() == (int)kind)
                {
                    var levels = new (int Offset, int Width, int Height)[r.ReadInt32()];
                    for (var l = 0; l < levels.Length; l++)
                        levels[l] = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
                    var data = r.ReadBytes(r.ReadInt32());
                    return (data, levels);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Textures: {cache} unreadable ({e.Message}); made again");
        }

        byte[] pixels;
        int imageWidth, imageHeight;
        using (var image = Stb.Load(source, 4))
        {
            if (size != 0 && !fit && (image.Width != size || image.Height != size))
                throw new InvalidDataException($"{source} is {image.Width} x {image.Height}, not {size} x {size}");
            (imageWidth, imageHeight) = (image.Width, image.Height);
            pixels = MemoryMarshal.AsBytes(image.AsSpan<byte4>()).ToArray();
        }

        while (fit && size != 0 && Math.Max(imageWidth, imageHeight) > size && imageWidth % 2 == 0 && imageHeight % 2 == 0)
            (pixels, imageWidth, imageHeight) = Halved(pixels, imageWidth, imageHeight);

        var made = BlockCompress.Chain(pixels, imageWidth, imageHeight, kind);
        // (Kept for next time as best it can be: another game on this machine may be writing it too, so each writes its own part and
        // the last moved in stays; one that can't be kept is made again next time.)
        var part = $"{cache}.{Guid.NewGuid():N}.part";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            using (var w = new BinaryWriter(File.Create(part)))
            {
                w.Write(CacheVersion);
                w.Write(length);
                w.Write(ticks);
                w.Write(size);
                w.Write((int)kind);
                w.Write(made.Levels.Length);
                foreach (var (offset, width, height) in made.Levels)
                {
                    w.Write(offset);
                    w.Write(width);
                    w.Write(height);
                }

                w.Write(made.Data.Length);
                w.Write(made.Data);
            }

            File.Move(part, cache, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Textures: {cache} not kept ({e.Message})");
            try { File.Delete(part); } catch (Exception gone) when (gone is IOException or UnauthorizedAccessException) { }
        }

        return made;
    }

    /// An RGBA image half the size each way, each pixel the mean of the four it covers.
    private static (byte[] Pixels, int Width, int Height) Halved(byte[] pixels, int width, int height)
    {
        var (w, h) = (width / 2, height / 2);
        var half = new byte[w * h * 4];
        Parallel.For(0, h, y =>
        {
            for (var x = 0; x < w; x++)
                for (var c = 0; c < 4; c++)
                {
                    var a = ((2 * y) * width + 2 * x) * 4 + c;
                    var b = a + width * 4;
                    half[(y * w + x) * 4 + c] = (byte)((pixels[a] + pixels[a + 4] + pixels[b] + pixels[b + 4] + 2) / 4);
                }
        });
        return (half, w, h);
    }

    /// fbm of value noise (noise.glsl's, five octaves, each half the size and half the weight of the last) that repeats every
    /// NoisePeriod cells, for terrain.frag's broad patterns: read from a texture, the GPU's mips fade the finer octaves out with
    /// distance as the shader's fbm did by hand, at one read instead of twenty hashes. Made once, here (about 20 ms on a few cores).
    private static Texture2D BroadNoise()
    {
        var pixels = new byte[NoiseSize * NoiseSize * 4];
        Parallel.For(0, NoiseSize, y =>
        {
            for (var x = 0; x < NoiseSize; x++)
            {
                var i = (y * NoiseSize + x) * 4;
                // Red and green: two of it, unlike each other.
                for (var channel = 0; channel < 2; channel++)
                {
                    var value = Broad((double)x / NoiseSize * NoisePeriod, (double)y / NoiseSize * NoisePeriod, channel);
                    pixels[i + channel] = (byte)Math.Clamp(Math.Round(value * 255.0), 0, 255);
                }

                pixels[i + 3] = 255;
            }
        });
        return Texture2D.FromPixels(NoiseSize, NoiseSize, pixels, repeat: true, mipmaps: true, name: "ground.broadnoise");
    }

    /// The broad noise at a place (in its lattice's cells), 0 to 1: one of the two.
    internal static double Broad(double x, double y, int channel)
    {
        double sum = 0, total = 0, amplitude = 0.5;
        for (var octave = 0; octave < 5; octave++)
        {
            sum += Noise(x, y, NoisePeriod << octave, (uint)(octave + channel * 16)) * amplitude;
            total += amplitude;
            (x, y) = (x * 2.0, y * 2.0);
            amplitude *= 0.5;
        }

        return sum / total;
    }

    private static readonly Lazy<float3[]> Averages = new(() =>
    {
        var averages = new float3[Materials.Length];
        Parallel.For(0, averages.Length, m =>
        {
            using var image = Stb.Load(ContentPath.Get(Path.Combine("Materials", "Library", "Ground", Materials[m], "1K", $"{Materials[m]}_Albedo.png")), 4);
            var pixels = MemoryMarshal.AsBytes(image.AsSpan<byte4>());
            var (counts, count) = (new long[3, 256], pixels.Length / 4);
            for (var i = 0; i < pixels.Length; i += 4)
                for (var c = 0; c < 3; c++)
                    counts[c, pixels[i + c]]++;
            float Mean(int c)
            {
                var sum = 0.0;
                for (var v = 0; v < 256; v++)
                    sum += counts[c, v] * (v <= 10 ? v / 255.0 / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4));
                return (float)(sum / count);
            }

            averages[m] = new float3(Mean(0), Mean(1), Mean(2));
        });
        return averages;
    });

    /// A material's average colour (linear), as terrain_ground.glsl's averageOf reads it; worked out once, on whichever thread first asks.
    internal static float3 AverageOf(int material) => Averages.Value[material];

    /// Value noise whose lattice wraps every period cells (smoothstep between the corners' hashes, as noise.glsl's).
    private static double Noise(double x, double y, int period, uint seed)
    {
        var (cx, cy) = (Math.Floor(x), Math.Floor(y));
        var (fx, fy) = (x - cx, y - cy);
        var (ux, uy) = (fx * fx * (3 - 2 * fx), fy * fy * (3 - 2 * fy));
        var (ix, iy) = ((int)cx, (int)cy);
        double H(int a, int b) => Hash((uint)(((a % period) + period) % period), (uint)(((b % period) + period) % period), seed);
        var bottom = H(ix, iy) + (H(ix + 1, iy) - H(ix, iy)) * ux;
        var top = H(ix, iy + 1) + (H(ix + 1, iy + 1) - H(ix, iy + 1)) * ux;
        return bottom + (top - bottom) * uy;
    }

    /// noise.glsl's integer hash, with a seed for each octave.
    private static double Hash(uint x, uint y, uint seed)
    {
        var (vx, vy) = (x * 1664525u + 1013904223u + seed * 374761393u, y * 1664525u + 1013904223u);
        vx += vy * 1664525u;
        vy += vx * 1664525u;
        vx ^= vx >> 16;
        vy ^= vy >> 16;
        vx += vy * 1664525u;
        vy += vx * 1664525u;
        vx ^= vx >> 16;
        vy ^= vy >> 16;
        return (vx ^ vy) * (1.0 / 4294967296.0);
    }

    public void Dispose()
    {
        Binding?.Dispose();
        foreach (var texture in _arrays)
            texture.Dispose();
        _noise.Dispose();
        _grass?.Dispose();
    }
}
