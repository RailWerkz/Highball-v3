using System.Collections.Concurrent;
using System.Globalization;
using System.Xml.Linq;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.World;

/// The material library: every surface the world's built of, each kept once, in Content/Materials/Library/{Kind}/{Name}, its maps in
/// {1K,2K,4K}/{Name}_{Map}.png (or .jpg), what it is in its Material.xml (Kind, Metres: how far one repeat covers, Metal, Maps: its three
/// maps' names where they aren't Albedo, Normal and AoRoughMetal; Parent: a material whose maps it takes where it has none of its own;
/// Tint: its colour multiplied by this; Scatter: laid on a road so its repeat never shows, track.frag's readRoad: Any, turned any way;
/// Along, its grain kept running one way; Relief: how deep its Displacement map's stones are, metres, for what's drawn with real depth:
/// track.frag's ballast). Adding one is adding a folder: it's read when the game starts.
///
/// What each part of the world is made of, unless set otherwise, is in Content/Materials/Uses.xml: a use (Track.Ballast, Bridge.Steel)
/// names one material or a set of them. A look is what a mesh is given: a set of materials (one, or several a piece picks between by its
/// number), by its number (TrackVertex.Material: Code), registered the first time it's asked for; MaterialTextures loads what the looks
/// asked for name, so only materials in use are ever read.
public static class MaterialLibrary
{
    /// One material: its name, kind and folder, what it's made of and how it's laid.
    public sealed record Material(int Id, string Name, string Kind, string Folder, string? Parent, float Metres, bool Metal, float3 Tint, string[] Maps, int Scatter, float Relief);

    /// One use: its name, its materials, and which texture-size setting it's read at (Road, else Track).
    public sealed record Use(string Name, string[] Materials, bool RoadSize);

    /// The parts track.frag draws (TrackVertex.Material's first number, below Parts), each with the use it's made of unless its look
    /// says otherwise: what the look 0 of each part means.
    public static readonly string?[] PartUses =
    [
        "Track.Ballast", "Track.Ties", "Track.TiePlates", "Track.RailBase", "Track.RailHead", null, "Road.Asphalt", "Crossing.Timber",
        "Bridge.Deck", "Road.Lines", null, "Pole.Concrete", "Pole.Galvanized", "Track.Oil",
        null, "Track.RailMarks", "Track.Mat", "Road.Wear",
    ];

    /// How many part numbers there are room for (a code's part is its remainder by this).
    public const int Parts = 32;

    /// A mesh's material code (TrackVertex.Material.x): its part and its look.
    public static float Code(int part, int look) => part + Parts * (float)look;

    private static readonly Lazy<(Material[] Materials, Dictionary<string, Use> Uses)> Catalogue = new(Read);

    /// Every material, by id.
    public static Material[] Materials => Catalogue.Value.Materials;

    /// Every use, by name.
    public static IReadOnlyDictionary<string, Use> Uses => Catalogue.Value.Uses;

    /// The kinds of material, in their names' order.
    public static IEnumerable<string> Kinds => Materials.Select(m => m.Kind).Distinct().Order(StringComparer.OrdinalIgnoreCase);

    /// A material by name (null if there's none).
    public static Material? Find(string name) =>
        Array.Find(Materials, m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));

    private static string Root => ContentPath.Get(Path.Combine("Materials", "Library"));

    /// The library's materials (by kind then name: their ids) and the uses.
    private static (Material[], Dictionary<string, Use>) Read()
    {
        var found = new List<(string Name, string Kind, string Folder, XElement Root)>();
        if (Directory.Exists(Root))
        {
            foreach (var kindFolder in Directory.EnumerateDirectories(Root))
            {
                foreach (var folder in Directory.EnumerateDirectories(kindFolder))
                {
                    var file = Path.Combine(folder, "Material.xml");
                    if (!File.Exists(file))
                        continue;
                    try
                    {
                        found.Add((Path.GetFileName(folder), Path.GetFileName(kindFolder), folder, XDocument.Load(file).Root!));
                    }
                    catch (Exception e) when (e is IOException or System.Xml.XmlException)
                    {
                        Log.Warn($"Materials: {file} unreadable ({e.Message})");
                    }
                }
            }
        }

        static float Number(XElement e, string name, float fallback) =>
            float.TryParse((string?)e.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
        var materials = found
            .OrderBy(f => f.Kind, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select((f, id) =>
            {
                var tint = ((string?)f.Root.Attribute("Tint"))?.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(t => float.Parse(t, CultureInfo.InvariantCulture)).ToArray();
                var maps = ((string?)f.Root.Attribute("Maps"))?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return new Material(id, f.Name, (string?)f.Root.Attribute("Kind") ?? f.Kind, f.Folder, (string?)f.Root.Attribute("Parent"),
                    Number(f.Root, "Metres", 2f), (bool?)f.Root.Attribute("Metal") ?? false,
                    tint is { Length: 3 } ? new float3(tint[0], tint[1], tint[2]) : new float3(1f),
                    maps is { Length: 3 } ? maps : ["Albedo", "Normal", "AoRoughMetal"],
                    (string?)f.Root.Attribute("Scatter") switch { "Any" => 1, "Along" => 2, _ => 0 },
                    Number(f.Root, "Relief", 0f));
            }).ToArray();

        var uses = new Dictionary<string, Use>(StringComparer.OrdinalIgnoreCase);
        var usesFile = ContentPath.Get(Path.Combine("Materials", "Uses.xml"));
        try
        {
            foreach (var e in XDocument.Load(usesFile).Root!.Elements("Use"))
            {
                var name = (string?)e.Attribute("Name") ?? "";
                var names = ((string?)e.Attribute("Materials") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
                uses[name] = new Use(name, names, string.Equals((string?)e.Attribute("Size"), "Road", StringComparison.OrdinalIgnoreCase));
            }
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException)
        {
            Log.Warn($"Materials: {usesFile} unreadable ({e.Message})");
        }

        foreach (var use in uses.Values)
            foreach (var name in use.Materials.Where(n => !materials.Any(m => string.Equals(m.Name, n, StringComparison.OrdinalIgnoreCase))))
                Log.Warn($"Materials: {use.Name} names {name}, not in the library");
        return (materials, uses);
    }

    /// The looks asked for so far: each one's materials (ids) and whether it's read at the road's size. Their numbers start past the
    /// parts' own looks (look 0 of a code means the part's use: PartUses), so a look's number is Parts + its place here.
    private static readonly List<(int[] Materials, bool RoadSize)> Registered = [];
    private static readonly ConcurrentDictionary<string, int> ByKey = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();
    private static readonly ConcurrentDictionary<string, bool> Warned = new(StringComparer.OrdinalIgnoreCase);

    /// Bumped each time a look's registered (MaterialTextures loads what it names).
    public static int LooksVersion { get; private set; }

    /// The look of a use as Uses.xml has it (its number for Code).
    public static int Look(string use) => LookOf(null, use);

    /// The look of a set of materials (space between) set on something in place of a use's: the use's own where it's not set, or where
    /// none of what's named is in the library (said once in the log). Any thread.
    public static int LookOf(string? materials, string use)
    {
        var road = Uses.TryGetValue(use, out var u) && u.RoadSize;
        var names = string.IsNullOrWhiteSpace(materials) ? null : materials.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var ids = names?.Select(Find).Where(m => m is not null).Select(m => m!.Id).ToArray();
        if (names is not null && ids!.Length < names.Length && Warned.TryAdd(materials!, true))
            Log.Warn($"Materials: {materials} (for {use}): not all in the library; {(ids.Length == 0 ? use + "'s own used" : "the rest used")}");
        if (ids is not { Length: > 0 })
            ids = u?.Materials.Select(Find).Where(m => m is not null).Select(m => m!.Id).ToArray() ?? [];
        if (ids.Length == 0)
            ids = [0];
        var key = $"{(road ? "R" : "T")}:{string.Join(',', ids)}";
        if (ByKey.TryGetValue(key, out var look))
            return look;
        lock (Gate)
        {
            if (ByKey.TryGetValue(key, out look))
                return look;
            Registered.Add((ids, road));
            look = Parts + Registered.Count - 1;
            ByKey[key] = look;
            LooksVersion++;
            return look;
        }
    }

    /// Which of a set of materials (as LookOf's) a piece's number picks, as track.frag does (materialOf); null if there's none.
    public static Material? Picked(string? materials, string use, float seed)
    {
        Material[] Of(IEnumerable<string>? names) => names?.Select(Find).OfType<Material>().ToArray() ?? [];
        var of = Of(materials?.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (of.Length == 0)
            of = Of(Uses.TryGetValue(use, out var u) ? u.Materials : null);
        return of.Length == 0 ? null : of[Math.Min((int)(seed * of.Length), of.Length - 1)];
    }

    /// Every look so far, in their numbers' order from Parts (main thread: what MaterialTextures loads and tells the GPU).
    public static (int[] Materials, bool RoadSize)[] Looks()
    {
        lock (Gate)
            return [.. Registered];
    }

    /// The materials of the looks of the parts (PartUses) and of every use: what's loaded before the track's first drawn, so what's
    /// drawn by default never shows unloaded.
    public static void RegisterUses()
    {
        foreach (var use in Uses.Keys)
            Look(use);
    }

    /// A material's map at a size (its folder for that size, else the nearest larger, else the largest smaller; its parent's where it has
    /// none of its own), and the size it's at; null if it has none.
    public static (string File, int Size)? MapOf(Material material, int map, int size) => MapOf(material, material.Maps[map], size);

    /// The same for its height map (Material.Relief).
    public static (string File, int Size)? HeightOf(Material material, int size) => MapOf(material, "Displacement", size);

    private static (string File, int Size)? MapOf(Material material, string map, int size)
    {
        for (var m = material; m is not null; m = m.Parent is { } parent && !string.Equals(parent, m.Name, StringComparison.OrdinalIgnoreCase) ? Find(parent) : null)
        {
            var sizes = GroundTextures.Sizes.Where(s => Directory.Exists(Path.Combine(m.Folder, GroundTextures.SizeName(s)))).ToArray();
            var ordered = sizes.Where(s => s >= size).Order().Concat(sizes.Where(s => s < size).OrderDescending());
            foreach (var s in ordered)
            {
                var folder = Path.Combine(m.Folder, GroundTextures.SizeName(s));
                var file = Directory.EnumerateFiles(folder).FirstOrDefault(f =>
                {
                    var name = Path.GetFileName(f);
                    return (name.EndsWith($"_{map}.png", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith($"_{map}.jpg", StringComparison.OrdinalIgnoreCase));
                });
                if (file is not null)
                    return (file, Math.Min(s, size));
            }
        }

        return null;
    }

    /// A material's preview image (its folder's {Name}.png), or null.
    public static string? PreviewOf(Material material)
    {
        var file = Path.Combine(material.Folder, material.Name + ".png");
        return File.Exists(file) ? file : null;
    }
}
