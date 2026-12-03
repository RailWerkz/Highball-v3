using System.Collections.Concurrent;
using Brutal.VulkanApi;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// Where a signal stands, as it's drawn: its foot (a mast's, at the track's height beside it; a bridge's signal's, on the bridge's
/// catwalk over its track, Floor over the track), the way its heads face (toward the trains it speaks to), its heads top first
/// (SignalType names, by spaces), whether it's on a bridge, and whether it shows clear (its top head green) or stop.
public sealed record SignalPlacement(Tile Tile, double X, double Y, double Z, double FaceX, double FaceZ, string Heads, bool OnBridge, bool Clear);

/// Where a signal bridge stands, as it's drawn: the middle of it (y the track's height there), the way the tracks under it run (degrees
/// clockwise from north: its front, the catwalk behind), the end its leg's at (-1, +1), and the most heads a signal on it has.
public sealed record BridgePlacement(Tile Tile, double X, double Y, double Z, double Heading, int Leg, int Heads);

/// The route's signals and signal bridges, drawn from the Trainz packs' models (Content/Meshes/Signals, their textures in its Textures; made by
/// Tools/Trainz/import_signals.py): a colour light's (cl_1h, cl_2h, cl_3h: Safetran's), a searchlight's (sl_1h..3: the H-style pack's),
/// a dwarf's (dwarf_sl, a searchlight; dwarf_sl2, two; dwarf_cl, three colour lights), each standing on its own footing beside the
/// track, a model a signal by its kind and its heads; on a bridge, its gantry heads over its track (cl_1h_gantry..., or a
/// searchlight's: sl_1h_gantry..., its heads on a mast cut to stand on the catwalk). A signal whose heads aren't all of one kind, or
/// that has a two-light colour light, is stacked a head at a time (head_cl, head_cl2, head_sl) on the kit's mast (mast), stretched to
/// them, or on its pole on a gantry's catwalk. A
/// bridge is one of the signal kit's two gantries as it is (an L over two tracks, its leg at one end: gantry_2h, or gantry_3h for three
/// heads), mirrored if its leg's at its other end. Each part drawn with its own texture (model.frag: lit by the sun, the sky and the lamps, shadowed, in the
/// haze); a head's lenses lit as its aspect has it (a model's Light parts: glowing in their colour), and each lens lit a lamp too
/// (Lamps). A tile's at a time, grouped by texture, built again only where what stands in it has changed, in the background
/// (BackgroundBuilds: a tile drawn as it was until it's done, TakeIn); they cast shadows (DrawCasters).
public sealed class SignalMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres).
    private const float DrawReach = 2500f;

    /// The gantry (the kit's): its catwalk over the track (where a bridge's heads stand), its top, its length (its model's x, from its
    /// arm's end to its own: every bridge's), its front and back (out from its middle), and where its leg stands along it.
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
        ["red"] = new(1f, 0.07f, 0.03f), ["yellow"] = new(1f, 0.62f, 0.05f), ["green"] = new(0.1f, 1f, 0.45f), ["lunar"] = new(0.75f, 0.85f, 1f),
    };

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

    /// A texture's binding (white where there's none, or it won't load), made the first time it's wanted.
    private TextureBinding TextureOf(string name)
    {
        if (_textures.TryGetValue(name, out var known))
            return known;
        Texture2D image;
        var path = ContentPath.Get($"Meshes/Signals/Textures/{name}");
        try
        {
            image = name.Length > 0 && File.Exists(path) ? Texture2D.LoadFile(path, true, true, srgb: true) : Texture2D.Solid(new byte4(255, 255, 255, 255));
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
            return heads[0] switch { SignalType.DwarfThree => "dwarf_cl", SignalType.DwarfTwo => "dwarf_sl2", _ => "dwarf_sl" };
        var kind = heads.Length > 0 && heads[0] == SignalType.Searchlight ? "sl" : "cl";
        return onBridge ? $"{kind}_{count}h_gantry" : $"{kind}_{count}h";
    }

    /// The lenses an aspect lights: stop, every head's red (a second head's lred, a third's bred); clear, the top head's green (a dwarf's
    /// yellow), the rest red.
    private static HashSet<string> LitLenses(SignalType[] heads, bool clear)
    {
        if (heads.Length > 0 && TrackSignal.IsDwarf(heads[0]))
            return heads[0] == SignalType.DwarfTwo ? [clear ? "yellow" : "red", "lred"] : [clear ? "yellow" : "red"];
        string[] prefix = ["", "l", "b"];
        var lit = new HashSet<string>();
        for (var k = 0; k < Math.Clamp(heads.Length, 1, 3); k++)
            lit.Add(prefix[k] + (k == 0 && clear ? "green" : "red"));
        return lit;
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
        var lamps = new List<Lamp>();
        var (x0, z0) = (tile.I * Tiles.Size, -tile.J * Tiles.Size);
        var groups = new Dictionary<string, (List<TrackVertex> Vertices, List<uint> Indices)>(StringComparer.OrdinalIgnoreCase);
        foreach (var signal in signals)
        {
            var heads = signal.Heads.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Enum.Parse<SignalType>).ToArray();
            var along = new float3((float)signal.FaceX, 0f, (float)signal.FaceZ);
            var foot = new float3((float)(signal.X - x0), (float)(signal.Y - (signal.OnBridge ? Floor : 0.0)), (float)(signal.Z - z0));
            if (signal.OnBridge)
                foot += along * GantryHeadsAhead;
            if (!TrackSignal.IsDwarf(heads[0]) && (heads.Any(h => h != heads[0]) || heads.Contains(SignalType.ColorLightTwo)))
                Stack(heads, signal.Clear, signal.OnBridge, foot, along, groups, lamps, new double2(x0, z0));
            else if (Model(ModelOf(heads, signal.OnBridge)) is { } parts)
                Place(parts, foot, along, LitLenses(heads, signal.Clear), groups, lamps, new double2(x0, z0));
        }

        foreach (var bridge in bridges)
            Bridge(bridge, new float3((float)(bridge.X - x0), (float)bridge.Y, (float)(bridge.Z - z0)), groups);

        return new Built(tile, signals, bridges, [.. groups.Where(g => g.Value.Vertices.Count > 0).Select(g => (g.Key, g.Value.Vertices.ToArray(), g.Value.Indices.ToArray()))],
            lamps);
    }

    /// A mast's: where its pole starts (its footing's top), how high its bottom head's foot is (a gantry's catwalk's, OverCatwalk over
    /// it), and the gap between heads.
    private const float PoleFrom = 0.19f, LowestHead = 3.8f, OverCatwalk = 0.25f, StackGap = 0.15f;

    /// A signal of heads of both kinds (or with a two-light colour light), a head at a time (a colour light's head_cl, two-light head_cl2,
    /// a searchlight's head_sl), its top one's lenses lit as
    /// its aspect has it (clear, green; else red), the rest red: up a mast (the kit's, its pole stretched to the top head's top) from
    /// LowestHead; on a bridge, up a pole (the mast's, without its footing) from the catwalk.
    private void Stack(SignalType[] heads, bool clear, bool onBridge, float3 foot, float3 along, Dictionary<string, (List<TrackVertex>, List<uint>)> groups,
        List<Lamp> lamps, double2 corner)
    {
        var units = heads.Select(h => Model(h switch { SignalType.Searchlight => "head_sl", SignalType.ColorLightTwo => "head_cl2", _ => "head_cl" })).ToArray();
        if (units.Any(u => u is null) || Model("mast") is not { } mast)
            return;
        var heights = units.Select(u => u!.Where(p => p.Light is null).SelectMany(p => p.Shape.Positions).Max(p => p.Y)).ToArray();
        var at = onBridge ? (float)Floor + OverCatwalk : LowestHead;
        var feet = new float[heads.Length];
        for (var k = heads.Length - 1; k >= 0; k--)
        {
            feet[k] = at;
            at += heights[k] + StackGap;
        }

        var top = at - StackGap;
        for (var k = 0; k < heads.Length; k++)
            Place(units[k]!, foot + new float3(0f, feet[k], 0f), along, [k == 0 && clear ? "green" : "red"], groups, lamps, corner);

        // (The mast's pole stretched from its footing (or, on a bridge, from the catwalk) to the top head's top.)
        var across = new float3(along.Z, 0f, -along.X);
        var poleTop = mast.Where(p => p.Light is null).SelectMany(p => p.Shape.Positions).Max(p => p.Y);
        var from = onBridge ? (float)Floor : PoleFrom;
        var stretch = (top - from) / (poleTop - PoleFrom);
        foreach (var part in mast)
        {
            var footing = part.Shape.Positions.All(p => p.Y <= PoleFrom + 1e-3f);
            if (footing && onBridge)
                continue;
            if (footing)
                Append(part.Shape, foot, across, along, new float3(1f), 0f, groups, part.Texture);
            else
                Append(part.Shape, foot + new float3(0f, from - PoleFrom * stretch, 0f), across, along, new float3(1f, stretch, 1f), 0f, groups, part.Texture);
        }
    }

    /// A signal bridge: the kit's gantry as it is, its middle on the bridge's (its leg at its +x end; mirrored for a bridge whose leg's at
    /// its other end).
    private void Bridge(BridgePlacement bridge, float3 middle, Dictionary<string, (List<TrackVertex>, List<uint>)> groups)
    {
        if (Model(bridge.Heads >= 3 ? "gantry_3h" : "gantry_2h") is not { } parts)
            return;
        var way = TrackNetwork.WayOf(bridge.Heading);
        var along = new float3((float)way.X, 0f, (float)way.Z);
        var across = new float3(along.Z, 0f, -along.X);
        var side = bridge.Leg < 0 ? -1f : 1f;
        var origin = middle - across * ((float)(GantryStart + GantryEnd) * 0.5f * side);
        foreach (var part in parts)
            Append(part.Shape, origin, across, along, new float3(side, 1f, 1f), 0f, groups, part.Texture);
    }

    /// A model's parts, its foot where given, turned to face along (its x across, z along), its lenses but those lit left out, each lit one
    /// glowing and a lamp.
    private static void Place(List<Part> parts, float3 foot, float3 along, HashSet<string> lit, Dictionary<string, (List<TrackVertex>, List<uint>)> groups,
        List<Lamp> lamps, double2 corner)
    {
        var across = new float3(along.Z, 0f, -along.X);
        foreach (var part in parts)
        {
            if (part.Light is { } light && !lit.Contains(light))
                continue;
            Append(part.Shape, part.Light is null ? foot : foot + along * LitAhead, across, along, new float3(1f), part.Light is null ? 0f : 1f, groups, part.Texture);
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
    /// glow 1 for a lit lens.
    private static void Append(ModelFile.Shape part, float3 origin, float3 across, float3 along, float3 scale, float glow,
        Dictionary<string, (List<TrackVertex> Vertices, List<uint> Indices)> groups, string texture)
    {
        if (!groups.TryGetValue(texture, out var group))
            groups[texture] = group = ([], []);
        var (vertices, indices) = group;
        var material = new float2(glow, 0f);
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

    /// Draws them in view within DrawReach, with the models' pipeline bound (its layout's set 0 each texture; push as the track's).
    public void Draw(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        foreach (var (tile, (meshes, _, _, _)) in _tiles)
        {
            var (offset, drawn) = Where(tile, origin, cx, cy, cz, view.Sees);
            if (!drawn)
                continue;
            push(offset);
            foreach (var (texture, mesh) in meshes)
            {
                texture.Bind(cmd, layout);
                mesh.Draw(cmd);
            }
        }
    }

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
