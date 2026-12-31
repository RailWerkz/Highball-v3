using System.Collections.Concurrent;
using Brutal.VulkanApi;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// Where a signal stands, as it's drawn: its foot (a mast's, at the track's height beside it; a bridge's signal's, on the bridge's
/// catwalk over its track, Floor over the track), the way its heads face (toward the trains it speaks to), its heads top first
/// (SignalType names, by spaces), whether it's on a bridge, what it shows (SignalShow: its heads' lamps and its orbit lamps), and whether
/// its mast carries a radio's antenna (TrackSignal.HasAntenna); its id (its builder's plate's number).
public sealed record SignalPlacement(Tile Tile, double X, double Y, double Z, double FaceX, double FaceZ, string Heads, bool OnBridge, string Lamps, string Orbit,
    bool Antenna, int Id);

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
/// clockwise from north: its front, the catwalk behind), the end its leg's at (-1, +1), the most heads a signal on it has, how many bays its arm's let
/// out by (SignalGantry), how many tracks it has signals over, and its id (its builder's plate's number).
public sealed record BridgePlacement(Tile Tile, double X, double Y, double Z, double Heading, int Leg, int Heads, int Bays, int Tracks, int Id);

/// Where a signal house or relay case stands (ObjectKind.SignalHouse), as it's drawn: the middle of its footprint on the ground, the way
/// its door faces (degrees clockwise from north), and its model (house_case, house_6x8, house_8x12; or a house's propane tank,
/// propane_tank, the way it lies). Or a track's buffer stop (TrackNode.BufferStop: bumper, its striking face's foot on the rail tops,
/// facing back along its track), leaning with its track's grade: how much it rises a metre the way it faces.
public sealed record HousePlacement(Tile Tile, double X, double Y, double Z, double Heading, string Model, double Rise = 0.0);

/// The route's signals and signal bridges, drawn from models in Content/Meshes/Signals (their textures in its Textures). A dwarf is its
/// own model (Tools/Models/blender/dwarfs.py: dwarf_sl, a searchlight; dwarf_sl2, two; dwarf_cl, three colour lights; dwarf_cl4 and
/// dwarf_sl2l, those with a lunar). Every other signal is built a head at a time, the same way
/// whatever its heads (Plans/SignalMasts.md: Stack): its heads (head_cl, head_cl2, head_cl4, head_sl; a position light's target made
/// here) up a pole from the same place, the bottom head's foot at LowestHead; beside the track on the masts' kit (Tools/Models/
/// signal_masts.py: its footing, its pole stretched to the top head, a ladder and a platform under each head: the colour-light kit's
/// if any head's a colour light, else the searchlight kit's), on a bridge on a pole from the catwalk, its base plate on a bracket
/// off the truss (bridge_bracket). A bridge is laid out from the bridges' kit (Tools/Models/blender/bridges.py, Plans/SignalBridges.md):
/// its tower (bridge_tower) at one end, as many of the truss's bays (bridge_bay) as fill it to its arm's end, and there the arm's
/// closed end (bridge_end), or, over SignalGantry.SpanFrom tracks or more, a second tower turned to face back along it; mirrored if
/// its tower's at its other end. Each part drawn with its own texture (model.frag: lit by the sun, the sky and the lamps, shadowed, in the
/// haze); a head's lenses lit as its aspect has it (a model's Light parts: glowing in their colour; one flashing, on and off together
/// with every other flashing lens, FlashesAMinute), and each lens lit a lamp too (Lamps). A position light's or colour position light's
/// head is made here, not read: a black round target, a lamp at each place on it (a keypad's: a colour position light's has no middle
/// one) and, a colour position light's, its orbit lamps over and under it; its lamps lit as the aspect has them, the rest dark. A tile's at a time, grouped by texture, built again only where what stands in it has changed, in the background
/// (BackgroundBuilds: a tile drawn as it was until it's done, TakeIn); they cast shadows (DrawCasters).
public sealed class SignalMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres).
    private const float DrawReach = 2500f;

    /// The gantry (the bridges' kit's, in its models' x): its catwalk over the track (where a bridge's heads stand, open over it), its
    /// handrails' top, its truss's bottom (the truss under the catwalk), its length
    /// (from its arm's end to its tower's outside: a bridge's, its arm not let out), its front and back (out from its middle), where its
    /// tower stands along it, and where its tower's inner face is at the truss (where the bays start).
    public const double Floor = 8.74, DeckHeight = Floor + 1.17, TrussBottom = Floor - 1.2, GantryLength = GantryEnd - GantryStart;
    internal const double GantryStart = -2.96, GantryEnd = 8.85, TowerInner = 6.615;
    public const double GantryFront = 0.2, GantryBack = 1.32, GantryLeg = 7.215 - GantryStart;

    /// How far a lit lens stands out before the dark one it's drawn over (metres), so the two don't fight; and how far a bridge's heads
    /// stand out before the gantry's front, clear of its truss.
    private const float LitAhead = 0.006f, GantryHeadsAhead = 0.25f;

    /// A lit lens's lamp: how far it reaches (metres), how bright (at a metre: the lamps' own measure), and its beam (degrees off its
    /// middle: full to there, nothing past the edge).
    private const float LensReach = 12f, LensPower = 4f, LensInner = 30f, LensEdge = 70f;

    /// A lit lens from far off, day and night: as far round as its light goes.
    private static readonly FarLight LensFar = new(5000f, 0.1f, 1f, MathF.Cos(LensInner * MathF.PI / 180f), MathF.Cos(LensEdge * MathF.PI / 180f), Day: true);

    /// A signal house's light over its door (a model's Lamp| part, its glass): lit as the sun goes down, down onto the ground round
    /// the door; how far it reaches (metres), how bright, its colour (kelvin), where its beam starts to fade and where it ends (degrees
    /// off straight down).
    private const string HouseLamp = "house lamp";
    private const float HouseLampReach = 12f, HouseLampPower = 30f, HouseLampKelvin = 3200f, HouseLampInner = 50f, HouseLampOuter = 80f;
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

    /// The lamps each head of a signal can light (top first): a colour light's or searchlight's lens letters (G Y R, and L: a head of a
    /// mast of two or three three-light colour lights alike, or of three searchlights alike; not of two searchlights), or PL (a position
    /// light's target, any of its lamps) or CPL (a colour position light's). What a rule set's display may ask of it. (Every head_cl and
    /// head_sl has a lunar lens at its red lamp's place (Tools/Trainz/make_head_lunar.py); only these masts may light it, as when they
    /// were whole models of their own.)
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
        if (!Alike(heads))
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

    /// Whether a mast's heads are all three-light colour lights or all searchlights (what LensesOf gives a lunar).
    private static bool Alike(SignalType[] heads) =>
        heads.All(h => h == heads[0]) && heads[0] is SignalType.ColorLight or SignalType.Searchlight;

    /// A model's part: the texture it's drawn with (a file in Textures; empty for none), which lens it is if it's one (shown lit only
    /// when the aspect lights it), its shape.
    private sealed record Part(string Texture, string? Light, ModelFile.Shape Shape);

    /// Each model's parts, by its name (read in the background too).
    private readonly ConcurrentDictionary<string, Lazy<List<Part>?>> _models = new(StringComparer.OrdinalIgnoreCase);
    private readonly KeptTextures<string> _textures = new("Signals textures", StringComparer.OrdinalIgnoreCase);

    /// Each tile's: its meshes by texture, what's wanted standing in it (what its meshes are being built from, once they differ), and its
    /// lit lenses' lamps (the route's metres).
    private readonly Dictionary<Tile, (List<(KeptTexture Texture, Mesh Mesh)> Meshes, List<SignalPlacement> Signals, List<BridgePlacement> Bridges, List<HousePlacement> Houses, List<Lamp> Lamps)> _tiles = [];

    /// A tile built in the background: from what (taken in only if it's still what's wanted there), its meshes' vertices and indices
    /// by texture (metres from its corner), and its lamps.
    private sealed record Built(Tile Tile, List<SignalPlacement> Signals, List<BridgePlacement> Bridges, List<HousePlacement> Houses, List<(string Texture, TrackVertex[] Vertices, uint[] Indices)> Groups,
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
                    return words[0] == "Light" && words.Length > 2 ? new Part(words[2], words[1], p.Value)
                        : words[0] == "Lamp" ? new Part(words.Length > 1 ? words[1] : "", HouseLamp, p.Value)
                        : new Part(words.Length > 1 ? words[1] : "", null, p.Value);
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

    /// A texture read (a painted one's with its maps: ModelMaps; a #rrggbb its colour; white where there's none, or it won't load).
    private static ModelMaps.Maps ReadTexture(string name)
    {
        if (name.StartsWith('#'))
            return new ModelMaps.Maps(name, ModelTextures.Solid(Convert.ToByte(name[1..3], 16) / 255f, Convert.ToByte(name[3..5], 16) / 255f, Convert.ToByte(name[5..7], 16) / 255f));
        var path = ContentPath.Get($"Meshes/Signals/Textures/{name}");
        return name.Length > 0 && File.Exists(path) ? ModelMaps.Painted(path) : ModelMaps.White;
    }

    /// A dwarf's model: three colour lights (four with a lunar), else a searchlight's, of one head or two.
    private static string DwarfModel(SignalType head) => head switch
    {
        SignalType.DwarfThree => "dwarf_cl", SignalType.DwarfFour => "dwarf_cl4", SignalType.DwarfTwo => "dwarf_sl2", SignalType.DwarfTwoLunar => "dwarf_sl2l",
        _ => "dwarf_sl",
    };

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

    /// The signals, bridges and houses to draw in the tiles given (only: those given standing elsewhere left out), in place of those there
    /// before: each tile where they've changed built again (in the background; one left with none let go now).
    public void Set(IEnumerable<SignalPlacement> signals, IEnumerable<BridgePlacement> bridges, IEnumerable<HousePlacement> houses, IReadOnlySet<Tile> only)
    {
        var signalsBy = signals.Where(s => only.Contains(s.Tile)).GroupBy(s => s.Tile).ToDictionary(g => g.Key, g => g.ToList());
        var bridgesBy = bridges.Where(b => only.Contains(b.Tile)).GroupBy(b => b.Tile).ToDictionary(g => g.Key, g => g.ToList());
        var housesBy = houses.Where(h => only.Contains(h.Tile)).GroupBy(h => h.Tile).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var tile in _tiles.Keys.Where(t => only.Contains(t) && !signalsBy.ContainsKey(t) && !bridgesBy.ContainsKey(t) && !housesBy.ContainsKey(t)).ToList())
        {
            foreach (var (_, mesh) in _tiles[tile].Meshes)
                mesh.Dispose();
            _tiles.Remove(tile);
            Version++;
        }

        var due = new List<(Tile Tile, List<SignalPlacement> Signals, List<BridgePlacement> Bridges, List<HousePlacement> Houses)>();
        foreach (var tile in signalsBy.Keys.Union(bridgesBy.Keys).Union(housesBy.Keys))
        {
            var here = signalsBy.TryGetValue(tile, out var s) ? s : [];
            var spans = bridgesBy.TryGetValue(tile, out var b) ? b : [];
            var standing = housesBy.TryGetValue(tile, out var h) ? h : [];
            if (_tiles.TryGetValue(tile, out var was) && was.Signals.SequenceEqual(here) && was.Bridges.SequenceEqual(spans) && was.Houses.SequenceEqual(standing))
                continue;
            _tiles[tile] = (was.Meshes ?? [], here, spans, standing, was.Lamps ?? []);
            due.Add((tile, here, spans, standing));
        }

        if (due.Count > 0)
            _builds.Start(() =>
            {
                var built = due.Select(d => Build(d.Tile, d.Signals, d.Bridges, d.Houses)).ToList();
                foreach (var (texture, _, _) in built.SelectMany(b => b.Groups))
                    _textures.Read(texture, () => ReadTexture(texture));
                return built;
            });
    }

    /// Once a frame: the tiles built in the background taken in, each in place of what was drawn there (if it's still what's wanted);
    /// and the textures no tile's used for a while let go.
    public void TakeIn()
    {
        foreach (var (tile, signals, bridges, houses, groups, lamps) in _builds.Finished())
        {
            if (!_tiles.TryGetValue(tile, out var now) || !ReferenceEquals(now.Signals, signals) || !ReferenceEquals(now.Bridges, bridges)
                || !ReferenceEquals(now.Houses, houses))
                continue;
            foreach (var (_, mesh) in now.Meshes)
                mesh.Dispose();
            _tiles[tile] = ([.. groups.Select(g => (_textures.Of(g.Texture, () => ReadTexture(g.Texture)), Mesh.Create<TrackVertex>(g.Vertices, TrackVertex.Layout, g.Indices, later: true, name: "models.mesh")))],
                signals, bridges, houses, lamps);
            Version++;
        }

        _textures.TakeIn(() => _tiles.Values.SelectMany(t => t.Meshes).Select(m => m.Texture));
    }

    /// A tile's signals and bridges as a mesh's vertices and indices for each texture (metres from its south-west corner), and their lit
    /// lenses' lamps. In the background.
    private Built Build(Tile tile, List<SignalPlacement> signals, List<BridgePlacement> bridges, List<HousePlacement> houses)
    {
        var lights = new List<Lamp>();
        var (x0, z0) = (tile.I * Tiles.Size, -tile.J * Tiles.Size);
        var groups = new Dictionary<string, (List<TrackVertex> Vertices, List<uint> Indices)>(StringComparer.OrdinalIgnoreCase);
        var corner = new double2(x0, z0);
        var masts = new List<(float3 Foot, float3 Along, SignalType[] Heads, string[] Lamps, string Orbit, bool Antenna, int Id)>();
        foreach (var signal in signals)
        {
            var heads = signal.Heads.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Enum.Parse<SignalType>).ToArray();
            var lamps = signal.Lamps.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var along = new float3((float)signal.FaceX, 0f, (float)signal.FaceZ);
            var foot = new float3((float)(signal.X - x0), (float)(signal.Y - (signal.OnBridge ? Floor : 0.0)), (float)(signal.Z - z0));
            if (signal.OnBridge)
                foot += along * ((float)GantryFront + GantryHeadsAhead);
            if (heads.Length == 0)
                continue;
            if (TrackSignal.IsDwarf(heads[0]))
            {
                if (Model(DwarfModel(heads[0])) is { } parts)
                    Place(parts, foot, along, LitLenses(lamps), groups, lights, corner);
            }
            else if (signal.OnBridge)
            {
                var colour = IsColour(heads);
                Mast(Stack(heads, lamps, signal.Orbit, true, colour, foot, along, groups, lights, corner), heads.Length, colour, false, true, signal.Antenna, signal.Id, foot, along, groups);
            }
            else
                masts.Add((foot, along, heads, lamps, signal.Orbit, signal.Antenna, signal.Id));
        }

        // (Signals on the ground at one place (one each way at a joint: TrackNetwork.SignalFor) share a mast, heads back to back: the
        // colour-light kit's if any of their heads is a colour light, as tall as the taller, its ladder at the side of the one facing
        // most east (then north), so it stays put however they're listed; its builder's plate the lower id's.)
        foreach (var mast in masts.GroupBy(m => ((int)MathF.Round(m.Foot.X * 20f), (int)MathF.Round(m.Foot.Z * 20f))))
        {
            var colour = mast.Any(m => IsColour(m.Heads));
            var reach = mast.Max(m => Stack(m.Heads, m.Lamps, m.Orbit, false, colour, m.Foot, m.Along, groups, lights, corner));
            var first = mast.MaxBy(m => (m.Along.X, m.Along.Z));
            Mast(reach, mast.Max(m => m.Heads.Length), colour, mast.Count() > 1, false, mast.Any(m => m.Antenna), mast.Min(m => m.Id), first.Foot, first.Along, groups);
        }

        foreach (var bridge in bridges)
            Bridge(bridge, new float3((float)(bridge.X - x0), (float)bridge.Y, (float)(bridge.Z - z0)), groups);

        // (Each signal house or relay case its model, its door the way it faces.)
        foreach (var house in houses)
            if (Model(house.Model) is { } parts)
            {
                var way = TrackNetwork.WayOf(house.Heading);
                Place(parts, new float3((float)(house.X - x0), (float)house.Y, (float)(house.Z - z0)), new float3((float)way.X, (float)house.Rise, (float)way.Z), new(), groups, lights, corner);
            }

        return new Built(tile, signals, bridges, houses, [.. groups.Where(g => g.Value.Vertices.Count > 0).Select(g => (g.Key, g.Value.Vertices.ToArray(), g.Value.Indices.ToArray()))],
            lights);
    }

    /// A mast's (Tools/Models/signal_masts.py has the same): where its pole starts (its footing's top), how high its bottom head's foot
    /// is (a gantry's catwalk's, OverCatwalk over it), how far apart its heads' feet are on the colour-light kit (a platform under each)
    /// and on the searchlight kit, the least gap between one head's top and the next's foot, and the most heads a kit's ladder has
    /// platforms or stays for (more stand on up the pole).
    private const float PoleFrom = 0.19f, LowestHead = 3.8f, OverCatwalk = 0.25f, PitchColour = 2.15f, PitchSearchlight = 1.54f, StackGap = 0.15f;
    private const int LadderHeads = 4;

    /// A signal's heads a head at a time (a colour light's head_cl, two-light head_cl2, four-light head_cl4, a searchlight's head_sl, or
    /// head_sl_cl on the colour-light kit's thicker pole, its mount made for that pole; a
    /// position light's or colour position light's target made here: Target), each head's lamps lit as given, the bottom head's foot at
    /// LowestHead and each a kit's pitch over the one under it (or higher, if that one's too tall): the colour-light kit's (colour), else
    /// the searchlight kit's. On a bridge, the bottom head's foot OverCatwalk over the catwalk, the rest a pitch apart over it as on the
    /// ground (a ladder up to them from the catwalk: Mast). A colour position light's orbit lamps go with its
    /// top target. How high its top head's top is (none drawn, 0): the mast's drawn apart (Mast), one for a pair back to back.
    private float Stack(SignalType[] heads, string[] lit, string orbit, bool onBridge, bool colour, float3 foot, float3 along,
        Dictionary<string, (List<TrackVertex>, List<uint>)> groups, List<Lamp> lamps, double2 corner)
    {
        var units = heads.Select(h => h is SignalType.PositionLight or SignalType.ColorPositionLight ? null
            : Model(h switch { SignalType.Searchlight => colour ? "head_sl_cl" : "head_sl", SignalType.ColorLightTwo => "head_cl2", SignalType.ColorLightFour => "head_cl4", _ => "head_cl" })).ToArray();
        if (units.Where((u, k) => u is null && heads[k] is not (SignalType.PositionLight or SignalType.ColorPositionLight)).Any())
            return 0f;
        var top = heads.Length > 0 && heads[0] == SignalType.ColorPositionLight;
        var heights = heads.Select((h, k) => h switch
        {
            SignalType.PositionLight => PositionRadius * 2f,
            SignalType.ColorPositionLight => ColorPositionRadius * 2f + (k == 0 ? OrbitOut * 2f : 0f),
            _ => units[k]!.Where(p => p.Light is null).SelectMany(p => p.Shape.Positions).Max(p => p.Y),
        }).ToArray();
        var bottom = onBridge ? (float)Floor + OverCatwalk : LowestHead;
        var pitch = colour ? PitchColour : PitchSearchlight;
        var feet = new float[heads.Length];
        var next = bottom;
        for (var k = heads.Length - 1; k >= 0; k--)
        {
            feet[k] = MathF.Max(bottom + pitch * (heads.Length - 1 - k), next);
            next = feet[k] + heights[k] + StackGap;
        }

        var reach = feet[0] + heights[0];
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

        return reach;
    }

    /// Whether any of a signal's heads is a colour light (its mast the colour-light kit).
    private static bool IsColour(SignalType[] heads) => heads.Any(h => h is SignalType.ColorLight or SignalType.ColorLightTwo or SignalType.ColorLightFour);

    /// A mast for heads stacked to reach so high (Stack), so many heads a face: the kit's pole (from PoleFrom in its model; a painted
    /// one as tall as any, cut at its top head's top: Cut; else a metre of it, stretched) from the footing (or, on a bridge, from the
    /// catwalk) to its top head's top, and capped; on the ground its
    /// footing and its ladder (both ways: a back-to-back mast's, the ladder at the side of the one facing along); on a bridge, a mast of
    /// two heads or more its ladder up from the catwalk. A radio's antenna on its cap if it has one (on a mast shared back to back, if
    /// either signal has). On the ground, its builder's plate on its junction box's door, numbered (Plate).
    private void Mast(float reach, int heads, bool colour, bool bothWays, bool onBridge, bool antenna, int number, float3 foot, float3 along,
        Dictionary<string, (List<TrackVertex>, List<uint>)> groups)
    {
        var kit = colour ? "cl" : "sl";
        if (reach <= 0f || Model($"kit_pole_{kit}") is not { } pole || Model($"kit_cap_{kit}") is not { } cap)
            return;
        var across = new float3(along.Z, 0f, -along.X);
        var from = onBridge ? (float)Floor : PoleFrom;
        var stretch = MathF.Max(reach - from, 0.1f);
        var tall = pole.SelectMany(p => p.Shape.Positions).Max(p => p.Y);
        foreach (var part in pole)
            if (tall >= reach - from + PoleFrom)
                Append(Cut(part.Shape, reach - from + PoleFrom), foot + new float3(0f, from - PoleFrom, 0f), across, along, new float3(1f), default, groups, part.Texture);
            else
                Append(part.Shape, foot + new float3(0f, from - PoleFrom * stretch, 0f), across, along, new float3(1f, stretch, 1f), default, groups, part.Texture);
        foreach (var part in cap)
            Append(part.Shape, foot + new float3(0f, reach, 0f), across, along, new float3(1f), default, groups, part.Texture);
        if (antenna && Model($"kit_antenna_{kit}") is { } radio)
            foreach (var part in radio)
                Append(part.Shape, foot + new float3(0f, reach, 0f), across, along, new float3(1f), default, groups, part.Texture);
        // (On a bridge, the pole's base plate bolted to the catwalk, if the kit has one, on its bracket off the truss.)
        if (onBridge && Model($"kit_plate_{kit}") is { } plate)
            foreach (var part in plate.Concat(Model("bridge_bracket") ?? []))
                Append(part.Shape, foot + new float3(0f, (float)Floor, 0f), across, along, new float3(1f), default, groups, part.Texture);
        if (onBridge && heads > 1 && Model($"{kit}_ladder_bridge_{Math.Min(heads, LadderHeads)}") is { } climb)
            foreach (var part in climb)
                Append(part.Shape, foot + new float3(0f, (float)Floor, 0f), across, along, new float3(1f), default, groups, part.Texture);
        if (onBridge || Model($"kit_footing_{kit}") is not { } footing ||
            Model($"{kit}_ladder_{(bothWays ? "both_" : "")}{Math.Clamp(heads, 1, LadderHeads)}") is not { } ladder)
            return;
        foreach (var part in footing.Concat(ladder))
            Append(part.Shape, foot, across, along, new float3(1f), default, groups, part.Texture);
        // (The junction box's door faces -x, off the pole's side (Tools/Models/blender/masts.py: footing()).)
        var door = -((colour ? PoleCl : PoleSl) + JunctionDoorOut);
        Plate(number, foot + across * door + new float3(0f, JunctionPlateHeight, 0f), -across, groups);
    }

    /// The poles' radii, how far the junction box's door is out from a pole's side, and how high its plate is on it (masts.py).
    private const float PoleCl = 0.11f, PoleSl = 0.075f, JunctionDoorOut = 0.272f, JunctionPlateHeight = 1.58f;

    /// The builder's plate's (Tools/Models/blender/builder_plate.py): its thickness, how far it stands proud of what it's fixed to (its
    /// back the rest of it into it), and its number's slots, how many, each so far along from the one before (the middle one's at x 0).
    internal const float PlateThick = 0.005f, PlateProud = 0.003f, PlateDigit = 0.006103515625f;
    internal const int PlateDigits = 5;

    /// The digits of a builder's plate's number, first to last (its last PlateDigits, a number shorter set out with noughts).
    internal static IEnumerable<int> DigitsOf(int number)
    {
        var n = Math.Abs(number);
        for (var k = PlateDigits - 1; k >= 0; k--)
            yield return n / (int)Math.Pow(10, k) % 10;
    }

    /// A builder's plate numbered, its face (where it's fixed to: the plate stands PlateProud off it) at a place, facing the way given
    /// (level), its text along that way turned right of it seen from in front; each digit's cell in its slot.
    private void Plate(int number, float3 face, float3 facing, Dictionary<string, (List<TrackVertex>, List<uint>)> groups)
    {
        if (Model("builder_plate") is not { } plate)
            return;
        var across = new float3(facing.Z, 0f, -facing.X);
        var origin = face - facing * (PlateThick - PlateProud);
        foreach (var part in plate)
            Append(part.Shape, origin, across, facing, new float3(1f), default, groups, part.Texture);
        var k = 0;
        foreach (var digit in DigitsOf(number))
        {
            if (Model($"builder_digit_{digit}") is { } cell)
                foreach (var part in cell)
                    Append(part.Shape, origin + across * ((k - PlateDigits / 2) * PlateDigit), across, facing, new float3(1f), default, groups, part.Texture);
            k++;
        }
    }

    /// How many metres of a painted pole one image's height covers (Tools/Models/blender/masts.py: its columns, each 3.5 m of the
    /// pole on half the image's height, V falling as it rises).
    private const float PoleColumn = 7f;

    /// A pole's shape cut at a height (its model's metres): what's wholly above it dropped, the corners above it of what reaches past
    /// it brought down to it, their V with them (PoleColumn), so the texture stays where it was painted.
    private static ModelFile.Shape Cut(ModelFile.Shape shape, float top)
    {
        var indices = new List<uint>(shape.Indices.Length);
        for (var t = 0; t + 2 < shape.Indices.Length; t += 3)
            if (shape.Positions[shape.Indices[t]].Y < top - 1e-4f || shape.Positions[shape.Indices[t + 1]].Y < top - 1e-4f || shape.Positions[shape.Indices[t + 2]].Y < top - 1e-4f)
                indices.AddRange([shape.Indices[t], shape.Indices[t + 1], shape.Indices[t + 2]]);
        var positions = (float3[])shape.Positions.Clone();
        var uvs = (float2[])shape.Uvs.Clone();
        for (var k = 0; k < positions.Length; k++)
            if (positions[k].Y > top)
            {
                uvs[k] = new float2(uvs[k].X, uvs[k].Y + (positions[k].Y - top) / PoleColumn);
                positions[k] = new float3(positions[k].X, top, positions[k].Z);
            }

        return new ModelFile.Shape(positions, shape.Normals, uvs, [.. indices]);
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
            lamps.Add(new Lamp(corner.X + spot.X, spot.Y, corner.Y + spot.Z, along, LensReach, light * LensPower * 0.5f, inner, edge, edge, default, Far: LensFar with { Flashes = flashing }));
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

    /// Where the tower's junction box's door is (the tower's model's: across from the bridge's start, out of its front), and how high
    /// its builder's plate is on it (bridges.py: junction()).
    private const float BridgeDoorX = 7.5936f, BridgeDoorZ = 0.5177f, BridgePlateHeight = 1.55f;

    /// Where a bridge's towers' blocks are from its tower's origin (bridges.py: its piers), as Bridge lays it out: along the truss, and before and
    /// behind its middle line.
    public const double TowerFrom = 7.215 - 1.11, TowerTo = 7.215 + 1.11, TowerBack = -1.78, TowerAhead = 0.66;

    /// A bridge's towers (one, or a span's two), as Bridge lays them out: each one's origin (the route's metres), and which way along the truss
    /// its blocks are from it (1: to the right of the way it faces).
    public static IEnumerable<((double X, double Z) Origin, int Side)> Towers(BridgePlacement bridge)
    {
        var way = TrackNetwork.WayOf(bridge.Heading);
        var side = bridge.Leg < 0 ? 1 : -1;
        var length = GantryLength + bridge.Bays * SignalGantry.Bay;
        // (Right of the way: against Bridge's across.)
        (double X, double Z) On(double x) => (bridge.X - way.Z * x, bridge.Z + way.X * x);
        yield return (On(side * (length * 0.5 - GantryEnd)), side);
        if (bridge.Tracks >= SignalGantry.SpanFrom)
            yield return (On(-side * (length * 0.5 - GantryEnd)), -side);
    }

    /// A signal bridge laid out from the kit, its middle on the bridge's (its tower at its +x end; mirrored for a bridge whose tower's at
    /// its other end): the tower; the bays from its inner face to the arm's end (or the far tower's inner face), as many as fill it
    /// nearest SignalGantry.Bay each, each stretched that little to fit; the arm's end, or the far tower turned end for end.
    private void Bridge(BridgePlacement bridge, float3 middle, Dictionary<string, (List<TrackVertex>, List<uint>)> groups)
    {
        if (Model("bridge_tower") is not { } tower || Model("bridge_bay") is not { } bay || Model("bridge_end") is not { } end)
            return;
        var way = TrackNetwork.WayOf(bridge.Heading);
        var along = new float3((float)way.X, 0f, (float)way.Z);
        var across = new float3(along.Z, 0f, -along.X);
        var side = bridge.Leg < 0 ? -1f : 1f;
        var armEnd = GantryStart - bridge.Bays * SignalGantry.Bay;
        var origin = middle - across * ((float)(armEnd + GantryEnd) * 0.5f * side);
        void Put(List<Part> parts, double x, double stretch) =>
            parts.ForEach(p => Append(p.Shape, origin + across * (float)(x * side), across, along, new float3(side * (float)stretch, 1f, 1f), default, groups, p.Texture));
        var span = bridge.Tracks >= SignalGantry.SpanFrom;
        Put(tower, 0.0, 1.0);
        // (Its builder's plate on its tower's junction box's door, facing the way the tower's front does (bridges.py: junction()).)
        Plate(bridge.Id, origin + across * (BridgeDoorX * side) + new float3(0f, BridgePlateHeight, 0f) + along * BridgeDoorZ, along, groups);
        var near = span ? armEnd + GantryEnd - TowerInner : armEnd;
        var count = Math.Max(1, (int)Math.Round((TowerInner - near) / SignalGantry.Bay));
        var pitch = (TowerInner - near) / count;
        for (var k = 0; k < count; k++)
            Put(bay, TowerInner - k * pitch, pitch / SignalGantry.Bay);
        if (span)
            Put(tower, armEnd + GantryEnd, -1.0);
        else
            Put(end, armEnd, 1.0);
    }

    /// A model's parts, its foot where given, turned to face along (its x across, z along), its lenses but those lit left out, each lit one
    /// glowing (1; 2, flashing) and a lamp.
    private static void Place(List<Part> parts, float3 foot, float3 along, Dictionary<string, int> lit, Dictionary<string, (List<TrackVertex>, List<uint>)> groups,
        List<Lamp> lamps, double2 corner)
    {
        var across = new float3(along.Z, 0f, -along.X);
        foreach (var part in parts)
        {
            if (part.Light == HouseLamp)
            {
                // (A house's light over its door: its glass glowing and lighting the ground under it, at night.)
                Append(part.Shape, foot, across, along, new float3(1f), new float2(3f, 0f), groups, part.Texture);
                if (part.Shape.Positions.Length == 0)
                    continue;
                var (bottom, top) = (part.Shape.Positions.Aggregate(float3.Min), part.Shape.Positions.Aggregate(float3.Max));
                var middle = (bottom + top) * 0.5f;
                var under = foot + across * middle.X + new float3(0f, bottom.Y, 0f) + along * middle.Z;
                var (spread, rim) = (MathF.Cos(HouseLampInner * MathF.PI / 180f), MathF.Cos(HouseLampOuter * MathF.PI / 180f));
                lamps.Add(new Lamp(corner.X + under.X, under.Y, corner.Y + under.Z, new float3(0f, -1f, 0f), HouseLampReach,
                    LocalLights.ColourOf(HouseLampKelvin) * HouseLampPower, spread, rim, rim, new float2(-along.X, -along.Z)));
                continue;
            }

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
            lamps.Add(new Lamp(corner.X + at.X, at.Y, corner.Y + at.Z, along, LensReach, colour * LensPower, inner, edge, edge, default, Far: LensFar with { Flashes = how == 2 }));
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
        var dark = !FlashLit;
        foreach (var (_, _, _, _, lamps) in _tiles.Values)
            foreach (var lamp in lamps)
                yield return lamp with { X = lamp.X - ox, Z = lamp.Z - oz, Far = dark && lamp.Far.Flashes ? default : lamp.Far };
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
        foreach (var (tile, (meshes, _, _, _, _)) in _tiles)
        {
            var (offset, drawn) = Where(tile, origin, cx, cy, cz, view.Sees);
            if (!drawn)
                continue;
            push(offset, flash);
            foreach (var (texture, mesh) in meshes)
            {
                if (texture.Bind(cmd, layout))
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
        foreach (var (_, v, i) in Build(signal.Tile, [signal], [], []).Groups)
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
        foreach (var (tile, (meshes, _, _, _, _)) in _tiles)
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
        foreach (var (meshes, _, _, _, _) in _tiles.Values)
            foreach (var (_, mesh) in meshes)
                mesh.Dispose();
        _tiles.Clear();
        _textures.Dispose();
    }
}
