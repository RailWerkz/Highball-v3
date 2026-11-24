namespace Highball.World;

/// The textures paved surfaces are laid with: the roads' asphalt, and a grade crossing's panels (asphalt, concrete or wood). Each
/// kind's are whatever materials are in its folder under Content/Materials (Asphalt, Concrete, Wood), in name order, however
/// many there are.
///
/// Only the ones in use are loaded: the roads' own, and whichever each crossing's laid with (Use, as its deck's built; the track's
/// cache keeps which, InUse). line.frag
/// has Slots of them bound (TrackTextures, after the paints' palette), the roads' always in the first, and a lookup from a
/// texture's number (its place in All) to the slot it's in. A line's asphalt code carries which it's laid with
/// (TrackMeshes.SurfaceBits): 0 for the roads' asphalt, 1 for their dirt, otherwise 2 + its number.
public static class SurfaceTextures
{
    /// (Track: every other material, in any folder under Content/Materials, for the track's looks chosen by hand (TrackTags.Ballast,
    /// RailSide, RailTop, and the oil mat's). Last, so the others' numbers stay what the track's cache has them as.)
    public enum Kind { Asphalt, Concrete, Wood, Track }

    private const int Kinds = 4;

    /// How many are bound at once, and how many there can be in all (the lookup's width, and what the code's bits hold).
    public const int Slots = 32;
    public const int Max = 62;

    /// The surface code (TrackMeshes.SurfaceBits) of unpaved roads' dirt, which is always in the second slot (TrackMaterials.RoadDirt);
    /// the roads' asphalt is 0, always in the first; a texture's is FirstNumberCode + its number. (Kept small: the code rides in a
    /// float the GPU interpolates across each triangle, and near 2^23 that's a whole number out, which turned dirt's pixels into
    /// other materials in triangles. Dirt was 63 at first.)
    public const int RoadDirtCode = 1;
    public const int FirstNumberCode = 2;

    /// The slots before the crossings': the roads' asphalt and dirt.
    private const int RoadSlots = 2;

    private static string[][]? _found;
    private static string[]? _all;
    /// Which texture each crossing's laid with, by its id: only what's in use now is bound, so trying one after another never
    /// fills the slots up.
    private static readonly Dictionary<long, int> _used = [];
    private static int[] _bound = [];
    private static readonly object Gate = new();
    private static bool _full;

    /// Moves on whenever another texture comes into use.
    public static int Version { get; private set; }

    /// Each kind's textures, by id (as TrackMaterials names them: "Asphalt/Road012C").
    public static IReadOnlyList<string> Of(Kind kind) => (_found ??= Find())[(int)kind];

    /// Every kind's, one after the other: a texture's number is its place here.
    public static IReadOnlyList<string> All => _all ??= [.. Enumerable.Range(0, Kinds).SelectMany(k => Of((Kind)k))];

    /// A hash of every material's id in order (All): a texture's number is its place there, so it changes when one's added or taken away.
    public static ulong ListHash
    {
        get
        {
            // (FNV-1a over the ids, each ended with a zero.)
            var hash = 14695981039346656037UL;
            foreach (var id in All)
                foreach (var c in id.ToLowerInvariant() + "\0")
                    hash = (hash ^ c) * 1099511628211UL;
            return hash;
        }
    }

    /// The number of a track texture by its id ("Terrain/Rocks022"), or null if there's no such texture.
    public static int? TrackNumber(string? id)
    {
        if (id is null)
            return null;
        var index = Of(Kind.Track).ToList().FindIndex(i => string.Equals(i, id, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? null : Math.Min(Enumerable.Range(0, (int)Kind.Track).Sum(k => Of((Kind)k).Count) + index, Max - 1);
    }

    /// Marks a track texture in use for as long as the program runs (there are only a few, and a look's chunks can be built again at any
    /// time), and gives its surface code (FirstNumberCode + its number), or 0 if there's no such texture.
    public static int UseTrack(string? id)
    {
        if (TrackNumber(id) is not { } number)
            return 0;
        Use(TrackOwner - number, number);
        return FirstNumberCode + number;
    }

    /// The owners track textures are used under (Use): far below any crossing's id.
    private const long TrackOwner = -(1L << 50);

    /// The number of a kind's texture, by its id (the first of the kind if it isn't there any more).
    public static int Number(Kind kind, string? id)
    {
        var ids = Of(kind);
        var index = id is null ? -1 : ids.ToList().FindIndex(i => string.Equals(i, id, StringComparison.OrdinalIgnoreCase));
        var offset = Enumerable.Range(0, (int)kind).Sum(k => Of((Kind)k).Count);
        return Math.Min(offset + Math.Max(index, 0), Max - 1);
    }

    /// Marks the texture a crossing's laid with as in use (in place of what it was laid with before), so it's loaded and bound.
    public static void Use(long owner, int number)
    {
        lock (Gate)
        {
            _used[owner] = number;
            // The ones bound stay in their slots while they're used; one no longer used gives its slot up.
            var used = _used.Values.Distinct().ToHashSet();
            var bound = _bound.Where(used.Contains).ToList();
            foreach (var n in used.Order())
                if (!bound.Contains(n) && bound.Count < Slots - RoadSlots)
                    bound.Add(n);
            // (One left out is drawn with the roads' asphalt, in the first slot: said, so it isn't taken for the texture itself.)
            if (used.Count > bound.Count && !_full)
            {
                _full = true;
                RailWerkz.Core.Logging.Log.Warn($"Surface textures: {used.Count} in use, more than the {Slots - RoadSlots} slots; the rest are drawn as the roads' asphalt");
            }
            if (!bound.SequenceEqual(_bound))
            {
                _bound = [.. bound];
                Version++;
            }
        }
    }

    /// What's bound in each slot: the roads' asphalt and dirt, then the rest in use, in the order they came into use ("" for none). And by
    /// each texture's number, its slot and its kind, for line.frag to look up.
    public static string[] Bound(out (byte Slot, byte Kind, byte Across, byte Along)[] lookup)
    {
        var all = All;
        var slots = new string[Slots];
        Array.Fill(slots, "");
        lookup = new (byte, byte, byte, byte)[Max];
        var materials = TrackMaterials.Current;
        slots[0] = materials.RoadAsphaltTexture;
        slots[1] = materials.RoadDirtTexture;
        lock (Gate)
        {
            for (var s = 0; s < _bound.Length && s + RoadSlots < Slots; s++)
            {
                var number = _bound[s];
                if (number < 0 || number >= all.Count || number >= Max)
                    continue;
                slots[s + RoadSlots] = all[number];
                var (across, along) = LayoutOf(all[number]);
                // (Its kind, and in the top bit whether it has a height map for line.frag's parallax.)
                lookup[number] = ((byte)(s + RoadSlots), (byte)((int)KindOf(number) | (HasHeight(all[number]) ? 128 : 0)), across, along);
            }
        }

        return slots;
    }

    /// Whether a material has a height map (a file named height or displacement in it, or in one of its sizes).
    private static bool HasHeight(string id)
    {
        foreach (var root in (string[])[RailWerkz.Core.IO.ContentPath.Root, RailWerkz.Core.IO.ContentPath.SourceRoot])
        {
            var dir = Path.Combine(root, "Materials", id);
            if (!Directory.Exists(dir))
                continue;
            return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetFileNameWithoutExtension(f).ToLowerInvariant())
                .Any(n => n.EndsWith("height") || n.Contains("displacement"));
        }

        return false;
    }

    /// How a material's laid along track, from its material.json ("across" and "along", metres): once across one track's bed and once
    /// every so far along it (a ballast stained between and under the rails), in tenths of a metre; or 0, 0, laid by where it is.
    private static (byte Across, byte Along) LayoutOf(string id)
    {
        foreach (var root in (string[])[RailWerkz.Core.IO.ContentPath.Root, RailWerkz.Core.IO.ContentPath.SourceRoot])
        {
            var file = Path.Combine(root, "Materials", id, "material.json");
            if (!File.Exists(file))
                continue;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
                var json = doc.RootElement;
                static byte Tenths(System.Text.Json.JsonElement e) => (byte)Math.Clamp((int)Math.Round(e.GetDouble() * 10.0), 1, 255);
                if (json.TryGetProperty("across", out var across) && json.TryGetProperty("along", out var along))
                    return (Tenths(across), Tenths(along));
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidOperationException)
            {
            }

            break;
        }

        return (0, 0);
    }

    /// Which texture each crossing's laid with, by its id, as Use was told.
    public static Dictionary<long, int> InUse()
    {
        lock (Gate)
            return new Dictionary<long, int>(_used);
    }

    /// Which kind a texture's number is.
    public static Kind KindOf(int number)
    {
        for (var k = 0; k < Kinds; k++)
        {
            if (number < Of((Kind)k).Count)
                return (Kind)k;
            number -= Of((Kind)k).Count;
        }

        return Kind.Asphalt;
    }

    private static string[][] Find()
    {
        var found = new string[Kinds][];
        for (var k = 0; k < Kinds; k++)
        {
            var ids = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in (string[])[Path.Combine(RailWerkz.Core.IO.ContentPath.Root, "Materials"), Path.Combine(RailWerkz.Core.IO.ContentPath.SourceRoot, "Materials")])
            {
                if (!Directory.Exists(root))
                    continue;
                // The kind's folder; for Track, every folder the others aren't.
                var folders = (Kind)k == Kind.Track
                    ? Directory.EnumerateDirectories(root).Select(Path.GetFileName).Where(f => !Enum.TryParse<Kind>(f, true, out var other) || other == Kind.Track)
                    : [((Kind)k).ToString()];
                foreach (var folder in folders)
                {
                    var dir = Path.Combine(root, folder!);
                    if (!Directory.Exists(dir))
                        continue;
                    // Each material: a folder of its own with a material.json (Content/Materials/Asphalt/Road012C).
                    foreach (var material in Directory.EnumerateDirectories(dir))
                        if (File.Exists(Path.Combine(material, "material.json")))
                            ids.Add(folder + "/" + Path.GetFileName(material));
                }
            }

            found[k] = [.. ids];
        }

        return found;
    }
}
