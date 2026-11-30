using System.Security.Cryptography;
using System.Text;
using Brutal.StbApi;
using Brutal.VulkanApi;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// A model's material as a texture to draw it with: its image (sRGB, mipmapped), or with none its colour; or a map of a texture set
/// block-compressed (Compressed). Read apart from making it (Decode and Compressed can run off the main thread), white where an
/// image won't read.
public static class ModelTextures
{
    /// A map read, to be made into a texture: its pixels, or its levels block-compressed.
    public abstract record Map
    {
        /// How many bytes it uploads.
        public abstract int Bytes { get; }
    }

    /// A material's pixels: its image decoded (RGBA, its size), or its colour as one pixel.
    public sealed record Pixels(int Width, int Height, byte[] Rgba, bool Image) : Map
    {
        public override int Bytes => Rgba.Length;
    }

    /// A map's mip chain block-compressed (BlockCompress.Chain), and its format.
    public sealed record Blocks(VkFormat Format, int Width, int Height, byte[] Data, (int Offset, int Width, int Height)[] Levels) : Map
    {
        public override int Bytes => Data.Length;
    }

    /// Where the vehicles' maps are kept compressed: each by its file's whole path (GroundTextures.Cached, as the terrain's are).
    private static readonly string CacheFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Highball", "TextureCache", "Vehicles");

    /// A texture set's map (a PNG) block-compressed with its mips, from the cache when that was made from it, else compressed (on
    /// every core) and cached.
    public static Blocks Compressed(string path, BlockCompress.Kind kind)
    {
        var full = Path.GetFullPath(path);
        var cache = Path.Combine(CacheFolder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full.ToUpperInvariant())))[..32] + ".bc");
        var (data, levels) = GroundTextures.Cached(full, cache, 0, kind);
        var format = kind switch
        {
            BlockCompress.Kind.Color => VkFormat.Bc1RGBASRGBBlock,
            BlockCompress.Kind.Data => VkFormat.Bc1RGBAUNormBlock,
            BlockCompress.Kind.OneChannel => VkFormat.Bc4UNormBlock,
            _ => VkFormat.Bc5UNormBlock,
        };
        return new Blocks(format, levels[0].Width, levels[0].Height, data, levels);
    }

    public static Pixels Decode(ModelFile.Look look, string name)
    {
        if (look.Image is { } bytes)
        {
            try
            {
                using var decoded = Stb.LoadFromMemory(bytes, 4);
                return new Pixels(decoded.Width, decoded.Height, decoded.AsSpan().ToArray(), true);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException)
            {
                Log.Warn($"{name}: {look.Name}: {e.Message}");
                return new Pixels(1, 1, [255, 255, 255, 255], false);
            }
        }

        static byte Of(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
        return new Pixels(1, 1, [Of(look.Colour.X), Of(look.Colour.Y), Of(look.Colour.Z), 255], false);
    }

    /// Made into a texture: an image's in sRGB, mipmapped (a map that isn't a colour, its numbers as they are: linear); compressed
    /// levels as they are. later: uploaded at the top of the next frame, not drawn before it (Buffers.RecordLater); compressed levels
    /// always are.
    public static Texture2D Make(Map map, string name, bool colour = true, bool later = false) => map switch
    {
        Blocks blocks => Texture2D.FromBlockLevels(name, blocks.Format, blocks.Width, blocks.Height, blocks.Data, blocks.Levels),
        Pixels pixels => Texture2D.FromPixels(pixels.Width, pixels.Height, pixels.Rgba, true, pixels.Image, srgb: pixels.Image && colour, name: name, later: later),
        _ => throw new ArgumentOutOfRangeException(nameof(map)),
    };

    /// An image file decoded (RGBA); white where it won't read.
    public static Pixels Decode(string path)
    {
        try
        {
            using var decoded = Stb.LoadFromMemory(File.ReadAllBytes(path), 4);
            return new Pixels(decoded.Width, decoded.Height, decoded.AsSpan().ToArray(), true);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException)
        {
            Log.Warn($"{path}: {e.Message}");
            return new Pixels(1, 1, [255, 255, 255, 255], false);
        }
    }

    /// One pixel of a colour (0 to 1 each, alpha with it), as Pixels.
    public static Pixels Solid(float r, float g, float b, float a = 1f)
    {
        static byte Of(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
        return new Pixels(1, 1, [Of(r), Of(g), Of(b), Of(a)], false);
    }
}
