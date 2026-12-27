using Brutal.StbApi;
using Brutal.VulkanApi;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The route's road signs (RouteObject, Kind Sign), drawn: the sign packs (Packs: Content/Meshes/Signage/<group>, at the Signage textures
/// setting's size), each of their signs (their "... Parent" nodes: the sign as named, at the foot of its post, facing +z) placed where a
/// sign stands, turned to face the way it's set to (PlacedModels: a tile's signs one mesh for each of the packs' textures, drawn with the
/// models' pipeline as the crossings' masts are, and into the sun's shadows). When the setting changes the packs are read again at the new
/// size and every tile built again. The railway signs (CSX, CN and Ground, as Tools/Signage/signs.py makes them) are one file each for both
/// sizes, painted with the textures beside it (Textures: ModelMaps.Painted); each has where its text goes (its text quads, taken out of
/// what's drawn: SignText.Place), where the sign's text is laid (SignText: a line of its Text to each), or words that never change.
public sealed class SignMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres).
    private const float DrawReach = 1500f;

    /// The sizes the Signage textures setting offers.
    public static readonly int[] TextureSizes = [1024, 4096];

    /// The packs, each the group (and folder) it's in, its file, and its sizes, the smaller and the larger: the revamped pack (1k, 2k), and the Australian/American one (1k, 4k:
    /// as Tools/Signage/au_us_pack.py makes it from the download, grouped and sized to match the revamped).
    private static readonly (string Group, string Stem, string Small, string Large)[] Packs =
    [
        ("Road", "road_signs_pack_revamped", "1k", "2k"), ("Road", "road_signs_au_us", "1k", "4k"),
        ("CSX", "csx_signs", "", ""), ("CN", "cn_signs", "", ""), ("Ground", "ground_signs", "", ""),
    ];

    /// The groups signs are picked from: a railroad's, the ground signs, the roads'.
    public static readonly string[] Groups = ["CSX", "CN", "Ground", "Road"];

    /// The group a sign's in.
    public static string GroupOf(string name) => Names.Length >= 0 ? InGroup.GetValueOrDefault(name, "") : "";

    private static readonly Dictionary<string, string> InGroup = new(StringComparer.OrdinalIgnoreCase);

    /// The railway signs' names.
    public const string Milepost = "Milepost", StationSign = "Station Sign", TrackSign = "Track Sign", SpeedSign = "Speed Sign",
        WhistlePost = "Whistle Post";

    /// Where the railway signs' painted textures are.
    private static string Textures => ContentPath.Get("Meshes/Signage/Textures");

    /// Whether a sign that stands by the track faces it (read from the train going by: a station's or a track's name) rather than along
    /// it (read coming up to it: a milepost, a speed).
    public static bool FacesTrack(string model) => model is StationSign or TrackSign;

    private static int WantedSize => TextureSizes.Contains(RailWerkz.Core.Settings.Settings.Current.SignageTextures)
        ? RailWerkz.Core.Settings.Settings.Current.SignageTextures
        : TextureSizes[0];

    /// The packs' signs at a size, by name (one already read from an earlier pack kept), and, given faces, where each one's plates are
    /// on it, given groups, the group each is in, and given areas, where each one's text goes (its text quads left out either way); a pack that can't be read left out.
    private static Dictionary<string, List<(ModelFile.Shape Shape, ModelFile.Look Look)>> ReadPacks(int size,
        Dictionary<string, (float2 Min, float2 Max)>? faces = null, Dictionary<string, List<SignText.Area>>? areas = null,
        Dictionary<string, string>? groups = null)
    {
        var signs = new Dictionary<string, List<(ModelFile.Shape, ModelFile.Look)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (group, stem, small, large) in Packs)
        {
            var suffix = size == TextureSizes[0] ? small : large;
            var path = ContentPath.Get($"Meshes/Signage/{group}/{stem}{(suffix.Length > 0 ? "_" + suffix : "")}.glb");
            try
            {
                if (File.Exists(path))
                    foreach (var (name, looks) in ModelFile.ReadGroups(path, " Parent", faces))
                    {
                        if (signs.ContainsKey(name))
                            continue;
                        groups?.TryAdd(name, group);
                        var text = looks.Where(l => SignText.PlaceOf(l.Look.Name) is not null).ToList();
                        var places = text.SelectMany(l => SignText.AreasOf(SignText.PlaceOf(l.Look.Name)!, l.Shape)).ToList();
                        signs[name] = [.. looks.Except(text)];
                        foreach (var said in places)
                            if (said.Place.Words is { } words && SignText.Lay(words, said) is { } shape && SignText.InkOf(said.Place.Ink) is { } ink)
                                signs[name].Add((shape, ink));
                        if (areas is not null && places.Where(a => a.Place.Words is null).ToList() is { Count: > 0 } own)
                            areas[name] = own;
                    }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
            {
                Log.Warn($"Signage: {Path.GetFileName(path)}: {e.Message}");
            }
        }

        return signs;
    }

    /// How many lines of text a sign takes (none: it takes none).
    public static int LinesOf(string model) => Names.Length >= 0 && LineCounts.TryGetValue(model, out var lines) ? lines : 0;

    private static readonly Dictionary<string, int> LineCounts = new(StringComparer.OrdinalIgnoreCase);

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
            var areas = new Dictionary<string, List<SignText.Area>>(StringComparer.OrdinalIgnoreCase);
            var signs = ReadPacks(TextureSizes[0], faces, areas, InGroup);
            foreach (var (name, these) in areas)
                LineCounts[name] = these.Max(a => a.Line);
            // (A painted look's picture drawn with its texture's own file.)
            var painted = new Dictionary<string, byte[]?>();
            ModelFile.Look Shown(ModelFile.Look look)
            {
                if (look.Name.IndexOf('|') is not (> 0 and var bar))
                    return look;
                if (!painted.TryGetValue(look.Name, out var image))
                    painted[look.Name] = image = Path.Combine(Textures, look.Name[(bar + 1)..]) is var file && File.Exists(file) ? File.ReadAllBytes(file) : null;
                return image is null ? look : look with { Image = image, Colour = new float4(1f, 1f, 1f, 1f) };
            }

            foreach (var (name, looks) in signs)
                if (Pictures.Of([.. looks.Select(l => (l.Shape, Shown(l.Look)))], faces.TryGetValue(name, out var face) ? face : null) is { } preview)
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
    private Dictionary<string, List<SignText.Area>> _areas = new(StringComparer.OrdinalIgnoreCase);
    private int _size;
    private readonly PlacedModels _placed;

    public SignMeshes() => _placed = new PlacedModels("signage", DrawReach, name => _signs?.GetValueOrDefault(name), TextOf, painted: Textures);

    /// A sign's text laid where its model has it go: each line on each face it's on (in the background, as the sign's built).
    private List<(ModelFile.Shape Shape, ModelFile.Look Look)>? TextOf(RouteObject sign)
    {
        if (sign.Text.Length == 0 || !_areas.TryGetValue(sign.Model, out var areas) || SignText.Look is not { } look)
            return null;
        var lines = sign.Text.Split('\n');
        string LineOf(SignText.Area area) => area.Line <= lines.Length ? lines[area.Line - 1] : "";
        var shapes = new List<(ModelFile.Shape, ModelFile.Look)>();
        // (On each face, where some of its lines are blank, those with text moved up or down together to the middle of where all of
        // them go: a milepost's number, with no prefix over it, in the middle of its plate.)
        foreach (var face in areas.GroupBy(a => (MathF.Round(a.Normal.X, 2), MathF.Round(a.Normal.Y, 2), MathF.Round(a.Normal.Z, 2))))
        {
            var all = face.Where(a => a.Place is { Alone: false, Rule: false }).ToList();
            var shown = all.Where(a => !string.IsNullOrWhiteSpace(LineOf(a))).ToList();
            if (shown.Count == 0)
                continue;
            // (One line with a place of its own for when it's the only one: a speed with no freight's under it. All there: the rule between.)
            if (shown.Count < all.Count && shown is [{ Line: 1 }] && face.FirstOrDefault(a => a.Place.Alone) is { } alone)
            {
                if (SignText.Lay(LineOf(alone), alone) is { } only)
                    shapes.Add((only, look));
                continue;
            }

            if (shown.Count == all.Count)
                foreach (var rule in face.Where(a => a.Place.Rule))
                    if (SignText.RuleOf(rule) is { } line)
                        shapes.Add((line, look));
            var shift = 0f;
            if (shown.Count < all.Count)
            {
                float Middle(List<SignText.Area> these) =>
                    (these.Max(a => Up(a) + a.Height * 0.5f) + these.Min(a => Up(a) - a.Height * 0.5f)) * 0.5f;
                shift = Middle(all) - Middle(shown);
            }

            foreach (var area in shown)
                if (SignText.Lay(LineOf(area), area with { Centre = area.Centre + area.Up * shift }) is { } shape)
                    shapes.Add((shape, look));
        }

        return shapes;
    }

    /// Counts the times what's drawn changed (for the shadows' kept layers).
    public int Version => _placed.Version;

    /// The packs read at the setting's size, if they aren't already (and, if that's changed, everything built again).
    private void Load()
    {
        var size = WantedSize;
        if (_signs is not null && size == _size)
            return;
        _size = size;
        var areas = new Dictionary<string, List<SignText.Area>>(StringComparer.OrdinalIgnoreCase);
        _signs = ReadPacks(size, areas: areas);
        _areas = areas;
        _placed.Rebuild();
    }

    /// How high an area's middle is, along its own up.
    private static float Up(SignText.Area area) => area.Centre.X * area.Up.X + area.Centre.Y * area.Up.Y + area.Centre.Z * area.Up.Z;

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
