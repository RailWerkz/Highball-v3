using Brutal.StbApi;
using Brutal.VulkanApi;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The route's road signs (RouteObject, Kind Sign), drawn: the sign packs (Packs: Content/Meshes/Signage, at the Signage textures
/// setting's size), each of their signs (their "... Parent" nodes: the sign as named, at the foot of its post, facing +z) placed where a
/// sign stands, turned to face the way it's set to (PlacedModels: a tile's signs one mesh for each of the packs' textures, drawn with the
/// models' pipeline as the crossings' masts are, and into the sun's shadows). When the setting changes the packs are read again at the new
/// size and every tile built again.
public sealed class SignMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres).
    private const float DrawReach = 1500f;

    /// The sizes the Signage textures setting offers.
    public static readonly int[] TextureSizes = [1024, 4096];

    /// The packs, each its file at the smaller size and the larger: the revamped pack (1k, 2k), and the Australian/American one (1k, 4k:
    /// as Tools/Signage/au_us_pack.py makes it from the download, grouped and sized to match the revamped).
    private static readonly (string Stem, string Small, string Large)[] Packs =
        [("road_signs_pack_revamped", "1k", "2k"), ("road_signs_au_us", "1k", "4k")];

    private static int WantedSize => TextureSizes.Contains(RailWerkz.Core.Settings.Settings.Current.SignageTextures)
        ? RailWerkz.Core.Settings.Settings.Current.SignageTextures
        : TextureSizes[0];

    /// The packs' signs at a size, by name (one already read from an earlier pack kept), and, given faces, where each one's plates are
    /// on it; a pack that can't be read left out.
    private static Dictionary<string, List<(ModelFile.Shape Shape, ModelFile.Look Look)>> ReadPacks(int size,
        Dictionary<string, (float2 Min, float2 Max)>? faces = null)
    {
        var signs = new Dictionary<string, List<(ModelFile.Shape, ModelFile.Look)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (stem, small, large) in Packs)
        {
            var path = ContentPath.Get($"Meshes/Signage/{stem}_{(size == TextureSizes[0] ? small : large)}.glb");
            try
            {
                if (File.Exists(path))
                    foreach (var (name, looks) in ModelFile.ReadGroups(path, " Parent", faces))
                        signs.TryAdd(name, looks);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
            {
                Log.Warn($"Signage: {Path.GetFileName(path)}: {e.Message}");
            }
        }

        return signs;
    }

    private static string[]? _names;
    private static readonly Dictionary<string, Preview> Previews = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ModelPreviews Pictures = new();

    /// The packs' signs' names, in order (read the first time they're wanted, from the smaller files, with their pictures: each seen
    /// from in front, framed on its plates).
    public static string[] Names
    {
        get
        {
            if (_names is not null)
                return _names;
            var faces = new Dictionary<string, (float2 Min, float2 Max)>(StringComparer.OrdinalIgnoreCase);
            var signs = ReadPacks(TextureSizes[0], faces);
            foreach (var (name, looks) in signs)
                if (Pictures.Of(looks, faces.TryGetValue(name, out var face) ? face : null) is { } preview)
                    Previews[name] = preview;
            _names = [.. signs.Keys.Order(StringComparer.OrdinalIgnoreCase)];
            return _names;
        }
    }

    /// The images the pictures are drawn with (their files' bytes), by number.
    public static IReadOnlyList<byte[]> PreviewImages => Names.Length >= 0 ? Pictures.Images : [];

    /// A sign as seen from in front, if it has a face to show.
    public static Preview? PreviewOf(string name) => Names.Length >= 0 && Previews.TryGetValue(name, out var preview) ? preview : null;

    private Dictionary<string, List<(ModelFile.Shape Shape, ModelFile.Look Look)>>? _signs;
    private int _size;
    private readonly PlacedModels _placed;

    public SignMeshes() => _placed = new PlacedModels("signage", DrawReach, name => _signs?.GetValueOrDefault(name));

    /// Counts the times what's drawn changed (for the shadows' kept layers).
    public int Version => _placed.Version;

    /// The packs read at the setting's size, if they aren't already (and, if that's changed, everything built again).
    private void Load()
    {
        var size = WantedSize;
        if (_signs is not null && size == _size)
            return;
        _size = size;
        _signs = ReadPacks(size);
        _placed.Rebuild();
    }

    /// Once a frame: the packs read again if the Signage textures setting's changed.
    public void Update()
    {
        if (_signs is not null && WantedSize != _size)
            Load();
    }

    /// The signs built in the background taken in (PlacedModels.TakeIn).
    public void TakeIn() => _placed.TakeIn();

    /// The signs to draw in the tiles given, in place of those there before: each tile whose signs changed built again.
    public void Set(IEnumerable<RouteObject> objects, IReadOnlySet<Tile> only)
    {
        if (_signs is null)
            Load();
        _placed.Set(objects.Where(o => o.Kind == ObjectKind.Sign), only);
    }

    public void Draw(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push) =>
        _placed.Draw(cmd, layout, origin, cx, cy, cz, view, push);

    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float3> push) =>
        _placed.DrawCasters(cmd, origin, cx, cy, cz, inCascade, push);

    public void Dispose() => _placed.Dispose();
}
