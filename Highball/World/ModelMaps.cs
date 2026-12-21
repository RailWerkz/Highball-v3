using Brutal.VulkanApi;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The textured models' set 0 (model.frag: the signals, the crossings, the buildings, the signage): a part's colour, its relief (a
/// normal map, OpenGL: green up the image) and its surface (AO red, roughness green, metal blue: the vehicles' AoRoughMetal). A
/// painted model's texture <c>name.png</c> has them beside it as <c>name_Normal.png</c> and <c>name_AoRoughMetal.png</c> (Substance
/// Painter's exports, block-compressed and cached as the vehicles' are); a part without them gets a flat normal and a surface with
/// nothing in it (its alpha 0: model.frag then lights it as it always has).
public static class ModelMaps
{
    /// The set's layout: colour, normal, surface.
    public static VkDescriptorSetLayout SetLayout => TextureBinding.SetLayoutFor(3);

    /// A colour (a texture already made) bound with no maps of its own: the flat normal and the empty surface (made the first time,
    /// into the owner's images, which it frees).
    public static TextureBinding Plain(Texture2D colour, List<Texture2D> images) => new(colour, Flat(images), Nothing(images));

    /// A painted model's texture file bound with its maps, if they're there (each compressed and cached; white where it won't read),
    /// else plain. Its textures go into the owner's images.
    public static TextureBinding Painted(string path, List<Texture2D> images)
    {
        var folder = Path.GetDirectoryName(path) ?? "";
        var stem = Path.GetFileNameWithoutExtension(path);
        var (normal, surface) = (Path.Combine(folder, $"{stem}_Normal.png"), Path.Combine(folder, $"{stem}_AoRoughMetal.png"));
        Texture2D colour;
        try
        {
            colour = File.Exists(normal) || File.Exists(surface)
                ? ModelTextures.Make(ModelTextures.Compressed(path, BlockCompress.Kind.Color), stem)
                : Texture2D.LoadFile(path, true, true, srgb: true);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException)
        {
            Log.Warn($"{path}: {e.Message}");
            colour = Texture2D.Solid(new byte4(255, 255, 255, 255));
        }

        images.Add(colour);
        var n = File.Exists(normal) ? Map(normal, BlockCompress.Kind.Normal) : null;
        var s = File.Exists(surface) ? Map(surface, BlockCompress.Kind.Data) : null;
        if (n is not null)
            images.Add(n);
        if (s is not null)
            images.Add(s);
        return new TextureBinding(colour, n ?? Flat(images), s ?? Nothing(images));
    }

    private static Texture2D? Map(string path, BlockCompress.Kind kind)
    {
        try
        {
            return ModelTextures.Make(ModelTextures.Compressed(path, kind), Path.GetFileNameWithoutExtension(path), colour: false);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException)
        {
            Log.Warn($"{path}: {e.Message}");
            return null;
        }
    }

    // (Each owner's own pair, made once into its images (again once it's freed them). A surface map read has alpha 1; this
    // one's 0, which model.frag reads as none.)
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<List<Texture2D>, Texture2D[]> Defaults = [];

    private static Texture2D[] DefaultsOf(List<Texture2D> images)
    {
        if (Defaults.TryGetValue(images, out var pair) && images.Contains(pair[0]))
            return pair;
        Defaults.Remove(images);
        pair = [Texture2D.Solid(new byte4(128, 128, 255, 255)), Texture2D.Solid(new byte4(255, 255, 255, 0))];
        images.AddRange(pair);
        Defaults.Add(images, pair);
        return pair;
    }

    private static Texture2D Flat(List<Texture2D> images) => DefaultsOf(images)[0];

    private static Texture2D Nothing(List<Texture2D> images) => DefaultsOf(images)[1];
}
