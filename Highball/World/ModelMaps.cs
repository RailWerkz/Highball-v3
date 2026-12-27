using Brutal.VulkanApi;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The textured models' set 0 (model.frag: the signals, the crossings, the buildings, the signage): a part's colour, its relief (a
/// normal map, OpenGL: green up the image) and its surface (AO red, roughness green, metal blue: the vehicles' AoRoughMetal). A
/// painted model's texture <c>name.png</c> has them beside it as <c>name_Normal.png</c> and <c>name_AoRoughMetal.png</c> (Substance
/// Painter's exports, block-compressed and cached as the vehicles' are); a part without them gets a flat normal and a surface with
/// nothing in it (its alpha 0: model.frag then lights it as it always has). Read here, on any thread; made and kept by KeptTextures.
public static class ModelMaps
{
    /// The set's layout: colour, normal, surface.
    public static VkDescriptorSetLayout SetLayout => TextureBinding.SetLayoutFor(3);

    /// A texture's maps read: its colour, and its relief and surface where it has them. Name: what its memory's called.
    public sealed record Maps(string Name, ModelTextures.Map Colour, ModelTextures.Map? Normal = null, ModelTextures.Map? Surface = null);

    /// Plain white: what's drawn where a texture won't read.
    public static Maps White => new("white", ModelTextures.Solid(1f, 1f, 1f));

    /// A painted model's texture file read with its maps, if they're there (each compressed and cached; white where it won't read).
    public static Maps Painted(string path)
    {
        var stem = Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path));
        var (normal, surface) = (stem + "_Normal.png", stem + "_AoRoughMetal.png");
        var mapped = File.Exists(normal) || File.Exists(surface);
        var colour = mapped ? Map(path, BlockCompress.Kind.Color) ?? White.Colour : ModelTextures.Decode(path);
        return new Maps(Path.GetFileName(stem), colour,
            File.Exists(normal) ? Map(normal, BlockCompress.Kind.Normal) : null, File.Exists(surface) ? Map(surface, BlockCompress.Kind.Data) : null);
    }

    private static ModelTextures.Map? Map(string path, BlockCompress.Kind kind)
    {
        try
        {
            return ModelTextures.Compressed(path, kind);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException)
        {
            Log.Warn($"{path}: {e.Message}");
            return null;
        }
    }
}
