using System.Collections.Concurrent;
using Brutal.VulkanApi;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// Where a signal stands, as it's drawn: its foot (a mast's, at the track's height beside it; a bridge's signal's, on the bridge's
/// catwalk over its track, Floor over the track), the way its heads face (toward the trains it speaks to), its heads top first
/// (SignalType names, by spaces), whether it's on a bridge, and what it shows (SignalShow: its heads' lamps and its orbit lamps).
public sealed record SignalPlacement(Tile Tile, double X, double Y, double Z, double FaceX, double FaceZ, string Heads, bool OnBridge, string Lamps, string Orbit);

/// What a signal shows: its heads' lamps top first, by spaces, as a rule set's display has them (a colour light's or searchlight's G Y R L,
/// f before it flashing, - dark; a position light's colour then its lamps lit, as a keypad has them, + between colours), and a colour
/// position light's orbit lamps (colour @ where: T TL TR B BL BR; none, empty).
public readonly record struct SignalShow(string Lamps, string Orbit)
{
    /// Every head at stop: a colour light's or searchlight's red, a position light's row across, a colour position light's red pair across.
    public static SignalShow Stop(SignalType[] heads) => new(string.Join(' ', heads.Select(h => h switch
    {
        SignalType.PositionLight => "Y456",
        SignalType.ColorPositionLight => "R46",
        _ => "R",
    })), "");

    /// Every head dark (an approach lit signal with no train coming).
    public static SignalShow Dark(SignalType[] heads) => new(string.Join(' ', heads.Select(_ => "-")), "");
}

/// Where a signal bridge stands, as it's drawn: the middle of it (y the track's height there), the way the tracks under it run (degrees
/// clockwise from north: its front, the catwalk behind), the end its leg's at (-1, +1), the most heads a signal on it has, and how many bays its arm's let
/// out by (SignalGantry).
public sealed record BridgePlacement(Tile Tile, double X, double Y, double Z, double Heading, int Leg, int Heads, int Bays);

/// The route's signals and signal bridges, drawn from the Trainz packs' models (Content/Meshes/Signals, their textures in its Textures; made by
/// Tools/Trainz/import_signals.py): a colour light's (cl_1h, cl_2h, cl_3h: Safetran's), a searchlight's (sl_1h..3: the H-style pack's),
/// a dwarf's (dwarf_sl, a searchlight; dwarf_sl2, two; dwarf_cl, three colour lights; dwarf_cl4 and dwarf_sl2l, those with a lunar:
/// Tools/Trainz/make_dwarf_lunar.py), each standing on its own footing beside the
/// track, a model a signal by its kind and its heads; on a bridge, its gantry heads over its track (cl_1h_gantry..., or a
/// searchlight's: sl_1h_gantry..., its heads on a mast cut to stand on the catwalk). A signal whose heads aren't all of one kind, or
/// that has a two-light colour light, is stacked a head at a time (head_cl, head_cl2, head_sl) on the kit's mast (mast), stretched to
/// them, or on its pole on a gantry's catwalk. A
/// bridge is one of the signal kit's two gantries as it is (an L over two tracks, its leg at one end: gantry_2h, or gantry_3h for three
/// heads), its arm let out as far as the bridge is long (SignalGantry), mirrored if its leg's at its other end. Each part drawn with its own texture (model.frag: lit by the sun, the sky and the lamps, shadowed, in the
/// haze); a head's lenses lit as its aspect has it (a model's Light parts: glowing in their colour; one flashing, on and off together
/// with every other flashing lens, FlashesAMinute), and each lens lit a lamp too (Lamps). A position light's or colour position light's
/// head is made here, not read: a black round target, a lamp at each place on it (a keypad's: a colour position light's has no middle
/// one) and, a colour position light's, its orbit lamps over and under it; its lamps lit as the aspect has them, the rest dark. A tile's at a time, grouped by texture, built again only where what stands in it has changed, in the background
/// (BackgroundBuilds: a tile drawn as it was until it's done, TakeIn); they cast shadows (DrawCasters).
public sealed class SignalMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres).
    private const float DrawReach = 2500f;

    /// The gantry (the kit's): its catwalk over the track (where a bridge's heads stand), its top, its length (its model's x, from its
    /// arm's end to its own: a bridge's, its arm not let out), its front and back (out from its middle), and where its leg stands along it.
    public const double Floor = 8.74, DeckHeight = 10.61, GantryLength = GantryEnd - GantryStart;
    private const double GantryStart = -2.96, GantryEnd = 8.85;
    public const double GantryFront = 0.2, GantryBack = 1.32, GantryLeg = 7.215 - GantryStart;

    /// How far a lit lens stands out before the dark one it's drawn over (metres), so the two don't fight; and how far a bridge's heads
    /// stand out before the gantry's front, clear of its truss.
    private const float LitAhead = 0.006f, GantryHeadsAhead = 0.25f;

    /// A lit lens's lamp: how far it reaches (metres), how bright (at a metre: the lamps' own measure), and its beam (degrees off its
    /// middle: full to there, nothing past the edge).
    private const float LensReach = 12f, LensPower = 4f, LensInner = 30f, LensEdge = 70f;
    private static readonly Dictionary<string, float3> LensLight = new()
    {
        ["red"] = new(1f, 0.01f, 0f), ["yellow"] = new(1f, 0.6f, 0f), ["green"] = new(0f, 1f, 0.35f), ["lunar"] = new(0.75f, 0.85f, 1f),
        ["white"] = new(1f, 0.9f, 0.75f),
    };

    /// A lamp letter's lens (a model's Light part's name ends with it): green, yellow, red, lunar, white.
    private static string? LensOf(char letter) => letter switch
    {
        'G' => "green",
        'Y' => "yellow",
        'R' => "red",
        'L' => "lunar",
        'W' => "white",
        _ => null,
    };

    /// How often a flashing lens flashes (a minute: within the 30 to 60 the rule books allow), and whether it's lit now.
    private const double FlashesAMinute = 55.0;

    public static bool FlashLit => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency * FlashesAMinute / 60.0 % 1.0 < 0.5;

    /// The lamps each head of a signal can light (top first): a colour light's or searchlight's lens letters (G Y R, and L where its model
    /// has a lunar lens: a head of a colour light mast of two or three alike, or a searchlight mast of three; not a mast of two
    /// searchlights, sl_2h), or PL (a position light's target, any of its lamps) or CPL (a colour
    /// position light's). As it's drawn (ModelOf, Stack): what a rule set's display may ask of it.
    public static string[] LensesOf(SignalType[] heads)
    {
        if (heads.Length == 0)
            return [];
        if (TrackSignal.IsDwarf(heads[0]))
            return heads[0] switch
            {
                SignalType.DwarfTwo => ["GYR", "GYR"],
                SignalType.DwarfTwoLunar => ["GYR", "GYRL"],
                SignalType.DwarfFour => ["GYRL"],
                _ => ["GYR"],
            };
        if (Stacked(heads))
            return [.. heads.Select(h => h switch
            {
                SignalType.PositionLight => "PL",
                SignalType.ColorPositionLight => "CPL",
                SignalType.ColorLightTwo => "GR",
                SignalType.ColorLightFour => "GYRL",
                _ => "GYR",
            })];
        var count = Math.Min(heads.Length, 3);
        var lunar = count == 3 || (count == 2 && heads[0] != SignalType.Searchlight);
        return [.. Enumerable.Repeat(lunar ? "GYRL" : "GYR", count)];
    }

    /// Whether a mast's heads are stacked a head at a time (not one of the kits' models): of more than one kind, or a two-light colour
    /// light, or a position light's.
    private static bool Stacked(SignalType[] heads) =>
        !TrackSignal.IsDwarf(heads[0]) && (heads.Any(h => h != heads[0]) || heads.Any(h => h is SignalType.ColorLightTwo or SignalType.ColorLightFour or SignalType.PositionLight or SignalType.ColorPositionLight));

    /// A model's part: the texture it's drawn with (a file in Textures; empty for none), which lens it is if it's one (shown lit only
    /// when the aspect lights it), its shape.
    private sealed record Part(string Texture, string? Light, ModelFile.Shape Shape);

    /// Each model's parts, by its name (read in the background too).
    private readonly ConcurrentDictionary<string, Lazy<List<Part>?>> _models = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextureBinding> _textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Texture2D> _images = [];

    /// Each tile's: its meshes by texture, what's wanted standing in it (what its meshes are being built from, once they differ), and its
    /// lit lenses' lamps (the route's metres).
    private readonly Dictionary<Tile, (List<(TextureBinding Texture, Mesh Mesh)> Meshes, List<SignalPlacement> Signals, List<BridgePlacement> Bridges, List<Lamp> Lamps)> _tiles = [];

    /// A tile built in the background: from what (taken in only if it's still what's wanted there), its meshes' vertices and indices
    /// by texture (metres from its corner), and its lamps.
    private sealed record Built(Tile Tile, List<SignalPlacement> Signals, List<BridgePlacement> Bridges, List<(string Texture, TrackVertex[] Vertices, uint[] Indices)> Groups,
        List<Lamp> Lamps);

    private readonly BackgroundBuilds<Built> _builds = new("Signals");

    /// Counts the times what's drawn changed (for the shadows' kept layers).
    public int Version { get; private set; }

    /// A model's parts, read the first time it's wanted, once (none if there's no such file, or it won't read).
    private List<Part>? Model(string name) => _models.GetOrAdd(name, n => new Lazy<List<Part>?>(() => ReadModel(n))).Value;

    private static List<Part>? ReadModel(string name)
    {
        List<Part>? parts = null;
        var path = ContentPath.Get($"Meshes/Signals/{name}.glb");
        try
        {
            if (File.Exists(path))
                parts = [.. ModelFile.ReadParts(path).Select(p =>
                {
                    var words = p.Key.Split('|');
                    return words[0] == "Light" && words.Length > 2 ? new Part(words[2], words[1], p.Value) : new Part(words.Length > 1 ? words[1] : "", null, p.Value);
                })];
            else
                Log.Warn($"Signals: no {name}.glb (Tools/Trainz/import_signals.py makes it)");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            Log.Warn($"Signals: {name}: {e.Message}");
        }

        return parts;
    }

    /// The gantry's parts (the three head one's, or the two's), its arm let out by so many bays, made once.
    private List<Part>? Gantry(bool three, int bays)
    {
        var name = three ? "gantry_3h" : "gantry_2h";
        return bays <= 0 ? Model(name) : _models.GetOrAdd($"{name}+{bays}", _ => new Lazy<List<Part>?>(() => Model(name) is { } parts
            ? [.. parts.Select(p => p with { Shape = SignalGantry.Lengthened(p.Shape, bays, p.Texture.Contains("grate", StringComparison.OrdinalIgnoreCase), three) })]
            : null)).Value;
    }

    /// A texture's binding (white where there's none, or it won't load), made the first time it's wanted.
    private TextureBinding TextureOf(string name)
    {
        if (_textures.TryGetValue(name, out var known))
            return known;
        Texture2D image;
        var path = ContentPath.Get($"Meshes/Signals/Textures/{name}");
        try
        {
            image = name.StartsWith('#') ? Texture2D.Solid(new byte4(Convert.ToByte(name[1..3], 16), Convert.ToByte(name[3..5], 16), Convert.ToByte(name[5..7], 16), 255))
                : name.Length > 0 && File.Exists(path) ? Texture2D.LoadFile(path, true, true, srgb: true) : Texture2D.Solid(new byte4(255, 255, 255, 255));
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            Log.Warn($"Signals: {name}: {e.Message}");
            image = Texture2D.Solid(new byte4(255, 255, 255, 255));
        }

        _images.Add(image);
        return _textures[name] = new TextureBinding(image);
    }

    /// The model a signal's drawn with: a dwarf's (three colour lights, else a searchlight's, of one head or two); else a colour light's
    /// or (its top head one) a searchlight's, of as many heads as it has (three at most), its gantry heads on a bridge.
    private static string ModelOf(SignalType[] heads, bool onBridge)
    {
        var count = Math.Clamp(heads.Length, 1, 3);
        if (heads.Length > 0 && TrackSignal.IsDwarf(heads[0]))
            return heads[0] switch
            {
                SignalType.DwarfThree => "dwarf_cl", SignalType.DwarfFour => "dwarf_cl4", SignalType.DwarfTwo => "dwarf_sl2", SignalType.DwarfTwoLunar => "dwarf_sl2l",
                _ => "dwarf_sl",
            };
        var kind = heads.Length > 0 && heads[0] == SignalType.Searchlight ? "sl" : "cl";
        return onBridge ? $"{kind}_{count}h_gantry" : $"{kind}_{count}h";
    }

    /// The lenses a model's heads' lamps light (a second head's l..., a third's b...), each 1 lit or 2 flashing.
    private static Dictionary<string, int> LitLenses(string[] lamps)
    {
        string[] prefix = ["", "l", "b"];
        var lit = new Dictionary<string, int>();
        for (var k = 0; k < Math.Min(lamps.Length, 3); k++)
            if (Lit(lamps[k]) is var (lens, flashing))
                lit[prefix[k] + lens] = flashing ? 2 : 1;
        return lit;
    }

    /// A colour light's or searchlight's lamp letter's lens, and whether it flashes (none: dark, or not a lens it has).
    private static (string Lens, bool Flashing)? Lit(string lamp)
    {
        var flashing = lamp.StartsWith('f');
        var letter = flashing ? lamp[1..] : lamp;
        return letter.Length == 1 && LensOf(letter[0]) is { } lens ? (lens, flashing) : null;
    }

    /// The signals and bridges to draw in the tiles given (only: those given standing elsewhere left out), in place of those there
    /// before: each tile where they've changed built again (in the background; one left with none let go now).
    public void Set(IEnumerable<SignalPlacement> signals, IEnumerable<BridgePlacement> bridges, IReadOnlySet<Tile> only)
    {
        var signalsBy = signals.Where(s => only.Contains(s.Tile)).GroupBy(s => s.Tile).ToDictionary(g => g.Key, g => g.ToList());
        var bridgesBy = bridges.Where(b => only.Contains(b.Tile)).GroupBy(b => b.Tile).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var tile in _tiles.Keys.Where(t => only.Contains(t) && !signalsBy.ContainsKey(t) && !bridgesBy.ContainsKey(t)).ToList())
        {
            foreach (var (_, mesh) in _tiles[tile].Meshes)
                mesh.Dispose();
            _tiles.Remove(tile);
            Version++;
        }

        var due = new List<(Tile Tile, List<SignalPlacement> Signals, List<BridgePlacement> Bridges)>();
        foreach (var tile in signalsBy.Keys.Union(bridgesBy.Keys))
        {
            var here = signalsBy.TryGetValue(tile, out var s) ? s : [];
            var spans = bridgesBy.TryGetValue(tile, out var b) ? b : [];
            if (_tiles.TryGetValue(tile, out var was) && was.Signals.SequenceEqual(here) && was.Bridges.SequenceEqual(spans))
                continue;
            _tiles[tile] = (was.Meshes ?? [], here, spans, was.Lamps ?? []);
            due.Add((tile, here, spans));
        }

        if (due.Count > 0)
            _builds.Start(() => [.. due.Select(d => Build(d.Tile, d.Signals, d.Bridges))]);
    }

    /// Once a frame: the tiles built in the background taken in, each in place of what was drawn there (if it's still what's wanted).
    public void TakeIn()
    {
        foreach (var (tile, signals, bridges, groups, lamps) in _builds.Finished())
        {
            if (!_tiles.TryGetValue(tile, out var now) || !ReferenceEquals(now.Signals, signals) || !ReferenceEquals(now.Bridges, bridges))
                continue;
            foreach (var (_, mesh) in now.Meshes)
                mesh.Dispose();
            _tiles[tile] = ([.. groups.Select(g => (TextureOf(g.Texture), Mesh.Create<TrackVertex>(g.Vertices, TrackVertex.Layout, g.Indices, later: true)))],
                signals, bridges, lamps);
            Version++;
        }
    }

    /// A tile's signals and bridges as a mesh's vertices and indices for each texture (metres from its south-west corner), and their lit
    /// lenses' lamps. In the background.
    private Built Build(Tile tile, List<SignalPlacement> signals, List<BridgePlacement> bridges)
    {
        var lights = new List<Lamp>();
        var (x0, z0) = (tile.I * Tiles.Size, -tile.J * Tiles.Size);
        var groups = new Dictionary<string, (List<TrackVertex> Vertices, List<uint> Indices)>(StringComparer.OrdinalIgnoreCase);
        foreach (var signal in signals)
        {
            var heads = signal.Heads.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Enum.Parse<SignalType>).ToArray();
            var lamps = signal.Lamps.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var along = new float3((float)signal.FaceX, 0f, (float)signal.FaceZ);
            var foot = new float3((float)(signal.X - x0), (float)(signal.Y - (signal.OnBridge ? Floor : 0.0)), (float)(signal.Z - z0));
            if (signal.OnBridge)
                foot += along * GantryHeadsAhead;
            if (Stacked(heads))
                Stack(heads, lamps, signal.Orbit, signal.OnBridge, foot, along, groups, lights, new double2(x0, z0));
            else if (Model(ModelOf(heads, signal.OnBridge)) is { } parts)
                Place(parts, foot, along, LitLenses(lamps), groups, lights, new double2(x0, z0));
        }

        foreach (var bridge in bridges)
            Bridge(bridge, new float3((float)(bridge.X - x0), (float)bridge.Y, (float)(bridge.Z - z0)), groups);

        return new Built(tile, signals, bridges, [.. groups.Where(g => g.Value.Vertices.Count > 0).Select(g => (g.Key, g.Value.Vertices.ToArray(), g.Value.Indices.ToArray()))],
            lights);
    }

    /// A mast's: where its pole starts (its footing's top), how high its bottom head's foot is (a gantry's catwalk's, OverCatwalk over
    /// it), and the gap between heads.
    private const float PoleFrom = 0.19f, LowestHead = 3.8f, OverCatwalk = 0.25f, StackGap = 0.15f;

    /// A signal of heads of both kinds (or with a two- or four-light colour light, or a position light's), a head at a time (a colour
    /// light's head_cl, two-light head_cl2, four-light head_cl4, a searchlight's head_sl; a position light's or colour position light's target made here: Target),
    /// each head's lamps lit as given: up a mast (the kit's, its pole stretched to the top head's top) from LowestHead; on a bridge, up a
    /// pole (the mast's, without its footing) from the catwalk. A colour position light's orbit lamps go with its top target.
    private void Stack(SignalType[] heads, string[] lit, string orbit, bool onBridge, float3 foot, float3 along, Dictionary<string, (List<TrackVertex>, List<uint>)> groups,
        List<Lamp> lamps, double2 corner)
    {
        var units = heads.Select(h => h is SignalType.PositionLight or SignalType.ColorPositionLight ? null
            : Model(h switch { SignalType.Searchlight => "head_sl", SignalType.ColorLightTwo => "head_cl2", SignalType.ColorLightFour => "head_cl4", _ => "head_cl" })).ToArray();
        if (units.Where((u, k) => u is null && heads[k] is not (SignalType.PositionLight or SignalType.ColorPositionLight)).Any() || Model("mast") is not { } mast)
            return;
        var top = heads.Length > 0 && heads[0] == SignalType.ColorPositionLight;
        var heights = heads.Select((h, k) => h switch
        {
            SignalType.PositionLight => PositionRadius * 2f,
            SignalType.ColorPositionLight => ColorPositionRadius * 2f + (k == 0 ? OrbitOut * 2f : 0f),
            _ => units[k]!.Where(p => p.Light is null).SelectMany(p => p.Shape.Positions).Max(p => p.Y),
        }).ToArray();
        var at = onBridge ? (float)Floor + OverCatwalk : LowestHead;
        var feet = new float[heads.Length];
        for (var k = heads.Length - 1; k >= 0; k--)
        {
            feet[k] = at;
            at += heights[k] + StackGap;
        }

        var reach = at - StackGap;
        for (var k = 0; k < heads.Length; k++)
        {
            var lamp = k < lit.Length ? lit[k] : "-";
            var at0 = foot + new float3(0f, feet[k], 0f);
            if (heads[k] is SignalType.PositionLight or SignalType.ColorPositionLight)
            {
                var cpl = heads[k] == SignalType.ColorPositionLight;
                var radius = cpl ? ColorPositionRadius : PositionRadius;
                var middle = at0 + new float3(0f, radius + (cpl && k == 0 ? OrbitOut : 0f), 0f) + along * MastFront;
                Target(cpl, lamp, k == 0 && top ? orbit : "", middle, along, groups, lamps, corner);
            }
            else
                Place(units[k]!, at0, along, Lit(lamp) is var (lens, flashing) ? new Dictionary<string, int> { [lens] = flashing ? 2 : 1 } : [], groups, lamps, corner);
        }

        // (The mast's pole stretched from its footing (or, on a bridge, from the catwalk) to the top head's top.)
        var across = new float3(along.Z, 0f, -along.X);
        var poleTop = mast.Where(p => p.Light is null).SelectMany(p => p.Shape.Positions).Max(p => p.Y);
        var from = onBridge ? (float)Floor : PoleFrom;
        var stretch = (reach - from) / (poleTop - PoleFrom);
        foreach (var part in mast)
        {
            var footing = part.Shape.Positions.All(p => p.Y <= PoleFrom + 1e-3f);
            if (footing && onBridge)
                continue;
            if (footing)
                Append(part.Shape, foot, across, along, new float3(1f), default, groups, part.Texture);
            else
                Append(part.Shape, foot + new float3(0f, from - PoleFrom * stretch, 0f), across, along, new float3(1f, stretch, 1f), default, groups, part.Texture);
        }
    }

    /// A position light's target: its radius, how far its lamps are out from its middle, and each lamp's radius; a colour position
    /// light's; how far a colour position light's orbit lamps stand out past its target (over and under it), and their radius; how far
    /// before the mast a target stands.
    private const float PositionRadius = 0.62f, PositionOut = 0.42f, PositionLamp = 0.085f;
    private const float ColorPositionRadius = 0.46f, ColorPositionOut = 0.3f, ColorPositionLamp = 0.075f, OrbitOut = 0.2f, OrbitLamp = 0.06f, MastFront = 0.12f;

    /// The colour a target's lamp is drawn in lit, and dark; its backplate's.
    private static string LampTexture(char letter) => letter switch
    {
        'G' => "#19ff32",//"#20FF70",
        'Y' => "#ffff32", //FFB020
        'R' => "#ff0505",//"#FF2010",
        'L' => "#C8DCFF",
        
        'W' => "#FFF0D8",
        _ => "#FFFFFF",
    };

    private const string DarkLamp = "#262626", Backplate = "#121212";

    /// Where a keypad's lamp is on a target (1 to 9, as a keypad has them: 5 the middle), out from its middle so far: across and up.
    private static (float Across, float Up) KeypadAt(int key, float out_)
    {
        var (col, row) = ((key - 1) % 3 - 1, (key - 1) / 3 - 1);
        var scale = col != 0 && row != 0 ? 0.7071f : 1f;
        return (col * out_ * scale, row * out_ * scale);
    }

    /// Where an orbit lamp is (T TL TR B BL BR), over or under a colour position light's target.
    private static (float Across, float Up)? OrbitAt(string where)
    {
        var up = ColorPositionRadius + OrbitOut * 0.6f;
        return where switch
        {
            "T" => (0f, up),
            "TL" => (-ColorPositionRadius * 0.6f, up * 0.9f),
            "TR" => (ColorPositionRadius * 0.6f, up * 0.9f),
            "B" => (0f, -up),
            "BL" => (-ColorPositionRadius * 0.6f, -up * 0.9f),
            "BR" => (ColorPositionRadius * 0.6f, -up * 0.9f),
            _ => null,
        };
    }

    /// A position light's (or colour position light's) target, its middle where given, facing along: its black backplate, a lamp at each
    /// place (a position light's nine; a colour position light's eight, no middle one, and its six orbit lamps' places), each lit as its
    /// lamps say (colour then keypad places, + between colours; f before a colour, flashing) or dark, its orbit lamps as the orbit says.
    private static void Target(bool colourPosition, string lit, string orbit, float3 middle, float3 along, Dictionary<string, (List<TrackVertex>, List<uint>)> groups,
        List<Lamp> lamps, double2 corner)
    {
        var across = new float3(along.Z, 0f, -along.X);
        var (radius, out_, lampRadius) = colourPosition ? (ColorPositionRadius, ColorPositionOut, ColorPositionLamp) : (PositionRadius, PositionOut, PositionLamp);
        Disc(middle, across, along, radius, 0.04f, Backplate, default, groups);

        // (Which places are lit, in what colour, flashing or not.)
        var on = new Dictionary<int, (char Colour, bool Flashing)>();
        if (lit != "-")
            foreach (var piece in lit.Split('+', StringSplitOptions.RemoveEmptyEntries))
            {
                var flashing = piece.StartsWith('f');
                var text = flashing ? piece[1..] : piece;
                if (text.Length < 2)
                    continue;
                foreach (var key in text[1..])
                    if (key is >= '1' and <= '9')
                        on[key - '0'] = (text[0], flashing);
            }

        void Lamp((float Across, float Up) at, float size, (char Colour, bool Flashing)? lamp)
        {
            var centre = middle + across * at.Across + new float3(0f, at.Up, 0f) + along * 0.05f;
            if (lamp is not var (colour, flashing))
            {
                Disc(centre, across, along, size, 0.03f, DarkLamp, default, groups);
                return;
            }

            Disc(centre, across, along, size, 0.03f, LampTexture(colour), flashing ? new float2(0f, 1f) : new float2(1f, 0f), groups);
            var light = LensLight.GetValueOrDefault(LensOf(colour) ?? "white", LensLight["white"]);
            var (inner, edge) = (MathF.Cos(LensInner * MathF.PI / 180f), MathF.Cos(LensEdge * MathF.PI / 180f));
            var spot = centre + along * 0.05f;
            lamps.Add(new Lamp(corner.X + spot.X, spot.Y, corner.Y + spot.Z, along, LensReach, light * LensPower * 0.5f, inner, edge, edge, default));
        }

        for (var key = 1; key <= 9; key++)
            if (!(colourPosition && key == 5))
                Lamp(KeypadAt(key, out_), lampRadius, on.TryGetValue(key, out var l) ? l : null);
        if (!colourPosition)
            return;
        var orbits = new Dictionary<string, (char, bool)>();
        foreach (var piece in orbit.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (piece.Split('@') is [var look, var where] && look.Length > 0)
                orbits[where] = (look[^1], look.StartsWith('f'));
        foreach (var where in (ReadOnlySpan<string>)["T", "TL", "TR", "B", "BL", "BR"])
            if (OrbitAt(where) is { } place)
            {
                // (A marker lamp of its own on its own small background; one over or under the pole on the pole, one off to a side held
                // to the pole by a cross piece and an angle-iron brace back towards the target.)
                var at = middle + across * place.Across + new float3(0f, place.Up, 0f);
                Disc(at, across, along, OrbitLamp * MarkerBackground, 0.04f, Backplate, default, groups);
                if (place.Across != 0f)
                {
                    var behind = along * -0.04f;
                    var pole = middle + new float3(0f, place.Up, 0f) + behind;
                    Bar(pole, at + behind, MarkerIron, MarkerIron, across, along, Backplate, groups);
                    Bar(at + behind, middle + new float3(0f, MathF.Sign(place.Up) * radius * 0.75f, 0f) + behind, MarkerIron, MarkerIron, across, along,
                        Backplate, groups);
                }

                Lamp(place, OrbitLamp, orbits.TryGetValue(where, out var o) ? o : null);
            }
    }

    /// A marker lamp's background's radius (so many times its lamp's), and the width of the iron that holds one off to a side.
    private const float MarkerBackground = 1.6f, MarkerIron = 0.03f;

    /// A square bar (a marker lamp's cross piece or brace) from one place to another in a target's plane, so wide and so thick (back from
    /// its face), facing along, of a solid colour (a texture's name).
    private static void Bar(float3 from, float3 to, float width, float thick, float3 across, float3 along, string texture,
        Dictionary<string, (List<TrackVertex> Vertices, List<uint> Indices)> groups)
    {
        if (!groups.TryGetValue(texture, out var group))
            groups[texture] = group = ([], []);
        var (vertices, indices) = group;
        var side = Unit(Cross(along, Unit(to - from))) * (width * 0.5f);
        var back = along * -thick;
        float3[] corners = [from - side, from + side, to + side, to - side];
        void Face(float3 a, float3 b, float3 c, float3 d, float3 normal)
        {
            var first = (uint)vertices.Count;
            foreach (var v in (ReadOnlySpan<float3>)[a, b, c, d])
                vertices.Add(new TrackVertex(v, normal, new float2(0.5f, 0.5f), default));
            // (Wound as Disc's faces are: clockwise seen from the side it faces.)
            indices.AddRange(Dot(Cross(b - a, c - a), normal) < 0f
                ? [first, first + 1, first + 2, first, first + 2, first + 3]
                : [first, first + 2, first + 1, first, first + 3, first + 2]);
        }

        var sideways = Unit(side);
        Face(corners[0], corners[1], corners[2], corners[3], along);
        Face(corners[0] + back, corners[1] + back, corners[2] + back, corners[3] + back, along * -1f);
        Face(corners[1], corners[2], corners[2] + back, corners[1] + back, sideways);
        Face(corners[0], corners[3], corners[3] + back, corners[0] + back, sideways * -1f);
    }

    private static float3 Unit(float3 v) => v / MathF.Sqrt(Dot(v, v));
    private static float3 Cross(float3 a, float3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    private static float Dot(float3 a, float3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    /// A flat disc (a target's backplate, a lamp), its middle where given, facing along (towards the trains), so thick (back to its back
    /// face), of a solid colour (a texture's name, #RRGGBB), its material as Append's.
    private static void Disc(float3 middle, float3 across, float3 along, float radius, float thick, string texture, float2 material,
        Dictionary<string, (List<TrackVertex> Vertices, List<uint> Indices)> groups)
    {
        if (!groups.TryGetValue(texture, out var group))
            groups[texture] = group = ([], []);
        var (vertices, indices) = group;
        const int Sides = 20;
        var up = new float3(0f, 1f, 0f);
        foreach (var (face, normal) in (ReadOnlySpan<(float, float3)>)[(0f, along), (-thick, along * -1f)])
        {
            var first = (uint)vertices.Count;
            var centre = middle + along * face;
            vertices.Add(new TrackVertex(centre, normal, new float2(0.5f, 0.5f), material));
            for (var k = 0; k < Sides; k++)
            {
                var angle = k * MathF.Tau / Sides;
                vertices.Add(new TrackVertex(centre + across * (MathF.Cos(angle) * radius) + up * (MathF.Sin(angle) * radius), normal, new float2(0.5f, 0.5f), material));
            }

            for (var k = 0; k < Sides; k++)
            {
                var (p, q) = (first + 1 + (uint)k, first + 1 + (uint)((k + 1) % Sides));
                indices.AddRange(face == 0f ? [first, q, p] : [first, p, q]);
            }
        }

        // (Its rim, round between its faces.)
        var rim = (uint)vertices.Count;
        for (var k = 0; k <= Sides; k++)
        {
            var angle = k * MathF.Tau / Sides;
            var out_ = across * MathF.Cos(angle) + up * MathF.Sin(angle);
            vertices.Add(new TrackVertex(middle + out_ * radius, out_, new float2(0.5f, 0.5f), default));
            vertices.Add(new TrackVertex(middle + out_ * radius - along * thick, out_, new float2(0.5f, 0.5f), default));
        }

        for (var k = 0; k < Sides; k++)
        {
            var i = rim + (uint)k * 2;
            indices.AddRange([i, i + 1, i + 2, i + 2, i + 1, i + 3]);
        }
    }

    /// A signal bridge: the kit's gantry, its arm let out as far as it is, its middle on the bridge's (its leg at its +x end; mirrored for a bridge whose leg's at
    /// its other end).
    private void Bridge(BridgePlacement bridge, float3 middle, Dictionary<string, (List<TrackVertex>, List<uint>)> groups)
    {
        if (Gantry(bridge.Heads >= 3, bridge.Bays) is not { } parts)
            return;
        var way = TrackNetwork.WayOf(bridge.Heading);
        var along = new float3((float)way.X, 0f, (float)way.Z);
        var across = new float3(along.Z, 0f, -along.X);
        var side = bridge.Leg < 0 ? -1f : 1f;
        var origin = middle - across * ((float)(GantryStart - bridge.Bays * SignalGantry.Bay + GantryEnd) * 0.5f * side);
        foreach (var part in parts)
            Append(part.Shape, origin, across, along, new float3(side, 1f, 1f), default, groups, part.Texture);
    }

    /// A model's parts, its foot where given, turned to face along (its x across, z along), its lenses but those lit left out, each lit one
    /// glowing (1; 2, flashing) and a lamp.
    private static void Place(List<Part> parts, float3 foot, float3 along, Dictionary<string, int> lit, Dictionary<string, (List<TrackVertex>, List<uint>)> groups,
        List<Lamp> lamps, double2 corner)
    {
        var across = new float3(along.Z, 0f, -along.X);
        foreach (var part in parts)
        {
            var how = part.Light is { } light ? lit.GetValueOrDefault(light) : 0;
            if (part.Light is not null && how == 0)
                continue;
            var material = how switch { 1 => new float2(1f, 0f), 2 => new float2(0f, 1f), _ => default };
            Append(part.Shape, part.Light is null ? foot : foot + along * LitAhead, across, along, new float3(1f), material, groups, part.Texture);
            if (part.Light is null || part.Shape.Positions.Length == 0)
                continue;
            var (low, high) = (part.Shape.Positions.Aggregate(float3.Min), part.Shape.Positions.Aggregate(float3.Max));
            var c = (low + high) * 0.5f;
            var at = foot + across * c.X + new float3(0f, c.Y, 0f) + along * (high.Z + 0.02f);
            var colour = LensLight.FirstOrDefault(l => part.Light.EndsWith(l.Key, StringComparison.Ordinal)).Value;
            var (inner, edge) = (MathF.Cos(LensInner * MathF.PI / 180f), MathF.Cos(LensEdge * MathF.PI / 180f));
            lamps.Add(new Lamp(corner.X + at.X, at.Y, corner.Y + at.Z, along, LensReach, colour * LensPower, inner, edge, edge, default));
        }
    }

    /// A part's corners added to its texture's group, turned (its x across, z along), stretched and moved so its origin's where given;
    /// its material (model.frag's: x 1 a lit lens; y 1 a flashing one, lit while FlashLit).
    private static void Append(ModelFile.Shape part, float3 origin, float3 across, float3 along, float3 scale, float2 material,
        Dictionary<string, (List<TrackVertex> Vertices, List<uint> Indices)> groups, string texture)
    {
        if (!groups.TryGetValue(texture, out var group))
            groups[texture] = group = ([], []);
        var (vertices, indices) = group;
        var first = (uint)vertices.Count;
        var mirrored = scale.X * scale.Y * scale.Z < 0f;
        for (var k = 0; k < part.Positions.Length; k++)
        {
            var (p, n) = (part.Positions[k], part.Normals[k]);
            var at = origin + across * (p.X * scale.X) + new float3(0f, p.Y * scale.Y, 0f) + along * (p.Z * scale.Z);
            var normal = across * (n.X / scale.X) + new float3(0f, n.Y / scale.Y, 0f) + along * (n.Z / scale.Z);
            normal *= 1f / MathF.Max(MathF.Sqrt(normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z), 1e-6f);
            vertices.Add(new TrackVertex(at, normal, part.Uvs[k], material));
        }

        for (var t = 0; t + 2 < part.Indices.Length; t += 3)
            if (mirrored)
                indices.AddRange([first + part.Indices[t], first + part.Indices[t + 2], first + part.Indices[t + 1]]);
            else
                indices.AddRange([first + part.Indices[t], first + part.Indices[t + 1], first + part.Indices[t + 2]]);
    }

    /// Every lit lens's lamp (its metres, from the terrain's origin tile, as the camera's).
    public IEnumerable<Lamp> Lamps(Tile origin)
    {
        var (ox, oz) = (origin.I * Tiles.Size, -origin.J * Tiles.Size);
        foreach (var (_, _, _, lamps) in _tiles.Values)
            foreach (var lamp in lamps)
                yield return lamp with { X = lamp.X - ox, Z = lamp.Z - oz };
    }

    /// The offset of a tile's corner from the camera, and whether it's near enough (and, as sees says, where it's wanted) to draw.
    private static (float3 Offset, bool Drawn) Where(Tile tile, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> sees)
    {
        var offset = new float3((float)((tile.I - origin.I) * Tiles.Size - cx), (float)-cy, (float)(-(tile.J - origin.J) * Tiles.Size - cz));
        var centre = offset + new float3((float)Tiles.Size * 0.5f, 0f, (float)-Tiles.Size * 0.5f);
        var far = MathF.Sqrt(centre.X * centre.X + centre.Z * centre.Z) - (float)Tiles.Size * 0.75f;
        return (offset, far <= DrawReach && sees(centre, (float)Tiles.Size * 0.75f + 30f));
    }

    /// Draws them in view within DrawReach, with the models' pipeline bound (its layout's set 0 each texture; push as the track's, with
    /// the flashing lenses' lamp mask: 1 while they're lit, FlashLit).
    public void Draw(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3, float> push)
    {
        var flash = FlashLit ? 1f : 0f;
        foreach (var (tile, (meshes, _, _, _)) in _tiles)
        {
            var (offset, drawn) = Where(tile, origin, cx, cy, cz, view.Sees);
            if (!drawn)
                continue;
            push(offset, flash);
            foreach (var (texture, mesh) in meshes)
            {
                texture.Bind(cmd, layout);
                mesh.Draw(cmd);
            }
        }
    }

    /// The signal outlined (the one the pointer's over; none, none), its mesh built here when it changes: every part of it as one.
    public void Outline(SignalPlacement? signal)
    {
        if (signal == _outlined)
            return;
        _outline?.Dispose();
        (_outline, _outlined) = (null, signal);
        if (signal is null)
            return;
        var (vertices, indices) = (new List<TrackVertex>(), new List<uint>());
        foreach (var (_, v, i) in Build(signal.Tile, [signal], []).Groups)
        {
            var first = (uint)vertices.Count;
            vertices.AddRange(v);
            indices.AddRange(i.Select(k => k + first));
        }

        if (indices.Count > 0)
            _outline = Mesh.Create<TrackVertex>([.. vertices], TrackVertex.Layout, [.. indices], later: true);
    }

    private SignalPlacement? _outlined;
    private Mesh? _outline;

    /// Draws the signal outlined into the outline's mask, with its pipeline bound (push its tile's corner from the camera, its height kept
    /// whole, unturned: VehicleOutline.Record). Where it stands from the camera, foot to top (none outlined, none).
    public (float3 Min, float3 Max)? DrawSilhouette(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Action<float4, System.Numerics.Quaternion> push)
    {
        if (_outline is null || _outlined is not { } signal)
            return null;
        push(new float4(Where(signal.Tile, origin, cx, cy, cz, (_, _) => true).Offset, 1f), System.Numerics.Quaternion.Identity);
        _outline.Draw(cmd);
        var foot = new float3((float)(signal.X - origin.I * Tiles.Size - cx), (float)(signal.Y - cy), (float)(signal.Z + origin.J * Tiles.Size - cz));
        return (foot, foot + new float3(0f, OutlineTall, 0f));
    }

    /// How tall a signal's taken to be for where its outline's laid over the picture (metres: its top head's top, about).
    private const float OutlineTall = 9f;

    /// Draws them into the sun's shadows, those that could shade the cascade (with its casters' pipeline bound; push each tile's offset).
    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float3> push)
    {
        foreach (var (tile, (meshes, _, _, _)) in _tiles)
        {
            var (offset, drawn) = Where(tile, origin, cx, cy, cz, inCascade);
            if (!drawn)
                continue;
            push(offset);
            foreach (var (_, mesh) in meshes)
                mesh.Draw(cmd);
        }
    }

    public void Dispose()
    {
        _outline?.Dispose();
        _outline = null;
        foreach (var (meshes, _, _, _) in _tiles.Values)
            foreach (var (_, mesh) in meshes)
                mesh.Dispose();
        _tiles.Clear();
        foreach (var binding in _textures.Values)
            binding.Dispose();
        foreach (var image in _images)
            image.Dispose();
        _textures.Clear();
        _images.Clear();
    }
}
