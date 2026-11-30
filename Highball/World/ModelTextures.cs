using Brutal.StbApi;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// A model's material as a texture to draw it with: its image (sRGB, mipmapped), or with none its colour; decoded apart from making it
/// (Decode can run off the main thread), white where its image won't read.
public static class ModelTextures
{
    /// A material's pixels: its image decoded (RGBA, its size), or its colour as one pixel.
    public sealed record Pixels(int Width, int Height, byte[] Rgba, bool Image);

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

    public static Texture2D Make(Pixels pixels, string name) =>
        Texture2D.FromPixels(pixels.Width, pixels.Height, pixels.Rgba, true, pixels.Image, srgb: pixels.Image, name: name);
}
