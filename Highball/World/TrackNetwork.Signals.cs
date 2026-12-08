using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Highball.World;

public enum SignalKind { Automatic, Controlled }

/// A signal head's kind: a colour light (a lamp for each colour: three, or two, ColorLightTwo); a searchlight (one lamp that changes
/// colour); a dwarf, low by the track: a searchlight (Dwarf), two searchlights one over the other (DwarfTwo), or three colour lights
/// (DwarfThree); a position light's target (PositionLight: rows of lamps through its middle, lit in a line) or a colour position
/// light's (ColorPositionLight: lamps in pairs round its middle, each pair its own colour, and orbit lamps above and below it). A dwarf's
/// a signal's only head.
public enum SignalType { ColorLight, Searchlight, Dwarf, DwarfThree, DwarfTwo, ColorLightTwo, PositionLight, ColorPositionLight }

/// A signal: a mast at a circuit joint, governing travel one way across it, into the circuit beyond. It's kept with the track by its
/// joint's node, and which way it governs is a bearing (degrees clockwise from north), so it finds its track again however that's
/// re-laid; which side of the track it stands (looking the way it governs), whether the dispatcher clears it (Controlled, at a
/// control point) or the blocks ahead do (Automatic), and its heads, top first: each a light fixture of its own (a colour light's
/// lamps, a searchlight's one lamp that changes colour, a dwarf's low one). It stands on a mast of its own, or on a signal bridge over
/// its track (Bridge: the bridge's id). Aspects: whether the track it's on is signalled for three aspects or four (four: its Clear
/// needs the next signal not at Approach, a signal before an Approach showing Advance Approach).
public sealed record TrackSignal
{
    public int Id { get; init; }

    /// The tile it's filed under: its joint's.
    public Tile Tile { get; init; }

    public int Joint { get; init; }
    public double Facing { get; init; }
    public Hand Side { get; init; }
    public SignalKind Kind { get; init; }
    public SignalType[] Heads { get; init; } = [SignalType.ColorLight];
    public int Bridge { get; init; }
    public int Aspects { get; init; } = 3;

    /// Whether a head's a dwarf (of any number of lights).
    public static bool IsDwarf(SignalType type) => type is SignalType.Dwarf or SignalType.DwarfTwo or SignalType.DwarfThree;

    /// Whether it's a dwarf.
    public bool Dwarf => Heads.Length > 0 && IsDwarf(Heads[0]);
}

/// A route a signal can clear, worked out from the track: the segments from the signal on to the next signal facing the same way
/// (or the end of the track), the junctions it needs set and how (TrackJunction.Set: 0 straight on, 1 reverse...), the signal it
/// leads to (none at the end of the track) and how long it is.
public sealed record SignalRoute(List<TrackSegment> Path, List<(TrackJunction Junction, int Set)> Switches, TrackSignal? Next, double Length);

/// The route's signals, kept with its track: streamed, saved and undone with it, a tile's signals in their own file. Only where each
/// stands is stored; its routes are worked out from the track (RoutesOf). A signal goes, as part of the change, when its joint does
/// (and moves with it when it's slid, or a junction's laid again).
///
///   <Signals Region="Midwest" Tile="Tile_+0500_+0217" Version="1">
///     <Signal Id="1" Joint="731" Facing="74.0" Side="Right" Kind="Controlled" Heads="ColorLight ColorLight" Bridge="12" />
///     <Signal Id="2" Joint="802" Facing="254.0" Side="Right" Kind="Automatic" Heads="Searchlight" Aspects="4" />   (four-aspect)
///   </Signals>
public sealed partial class TrackNetwork
{
    private readonly Dictionary<int, TrackSignal> _signals = [];
    private readonly Dictionary<Tile, Dictionary<int, TrackSignal>> _tileSignals = [];

    /// The signals at each node.
    private readonly Dictionary<int, List<TrackSignal>> _signalsAt = [];

    /// How many routes from a signal are worked out at most, and how far along the track one's followed.
    private const int MaxRoutes = 64;
    private const double MaxRouteLength = 100000.0;

    public IReadOnlyDictionary<int, TrackSignal> Signals => _signals;

    /// The signals filed in each tile taken in.
    public IReadOnlyDictionary<Tile, Dictionary<int, TrackSignal>> TileSignals => _tileSignals;

    public IReadOnlyList<TrackSignal> SignalsAt(TrackNode node) => _signalsAt.TryGetValue(node.Id, out var list) ? list : [];

    /// A bearing (degrees clockwise from north) of a way, and back (the route's metres: x east, z south).
    public static double BearingOf((double X, double Z) way) => (Math.Atan2(way.X, -way.Z) * 180.0 / Math.PI + 360.0) % 360.0;

    public static (double X, double Z) WayOf(double bearing) => (Math.Sin(bearing * Math.PI / 180.0), -Math.Cos(bearing * Math.PI / 180.0));

    /// The segment a signal governs travel onto: the one at its joint leaving nearest the way it faces (null if none leaves that way).
    public TrackSegment? FacingSegment(TrackSignal signal)
    {
        if (!_nodes.TryGetValue(signal.Joint, out var node))
            return null;
        var way = WayOf(signal.Facing);
        TrackSegment? best = null;
        var nearest = 0.0;
        foreach (var segment in node.Segments)
        {
            var (x, z) = Leaving(segment, node);
            if (x * way.X + z * way.Z is var along && along > nearest)
                (best, nearest) = (segment, along);
        }

        return best;
    }

    // --- Keeping them. ---

    private void AttachSignal(TrackSignal signal)
    {
        Version++;
        Changed.Touch(signal.Tile);
        _signals[signal.Id] = signal;
        if (!_tileSignals.TryGetValue(signal.Tile, out var inTile))
            _tileSignals[signal.Tile] = inTile = [];
        inTile[signal.Id] = signal;
        if (!_signalsAt.TryGetValue(signal.Joint, out var at))
            _signalsAt[signal.Joint] = at = [];
        at.Add(signal);
    }

    private void DetachSignal(TrackSignal signal)
    {
        Version++;
        Changed.Touch(signal.Tile);
        if (_signals.TryGetValue(signal.Id, out var known) && ReferenceEquals(known, signal))
            _signals.Remove(signal.Id);
        if (_tileSignals.TryGetValue(signal.Tile, out var inTile) && inTile.TryGetValue(signal.Id, out var there) && ReferenceEquals(there, signal))
            inTile.Remove(signal.Id);
        if (_signalsAt.TryGetValue(signal.Joint, out var at))
        {
            at.RemoveAll(s => ReferenceEquals(s, signal));
            if (at.Count == 0)
                _signalsAt.Remove(signal.Joint);
        }
    }

    public void AddSignal(TrackSignal signal)
    {
        AttachSignal(signal);
        _change?.AddedSignals.Add(signal);
    }

    public void RemoveSignal(TrackSignal signal)
    {
        DetachSignal(signal);
        if (_change is { } change && change.AddedSignals.RemoveAll(s => ReferenceEquals(s, signal)) == 0)
            change.RemovedSignals.Add(signal);
    }

    /// A signal's record changed, as part of the change being made.
    public void Replace(TrackSignal signal, TrackSignal changed)
    {
        RemoveSignal(signal);
        AddSignal(changed);
    }

    /// A signal put at a circuit joint, as part of the change being made, governing travel onto one of its segments, on a side: as
    /// the routes it'd clear call for (SignalFor). The signal.
    public TrackSignal PlaceSignal(TrackNode joint, TrackSegment onto, Hand side, SignalType type)
    {
        var signal = SignalFor(joint, onto, side, type) with { Id = _nextSignalId++ };
        AddSignal(signal);
        return signal;
    }

    /// The signal a joint calls for, governing travel onto one of its segments, on a side (its id not given yet): Controlled if the
    /// circuit it governs has a junction in it (a control point's), else Automatic; a head for each way on it can send a train (the
    /// routes it'd clear, three at most: straight on at the top, the diverging routes below), all of the type given (a dwarf, one head); a
    /// single dwarf where the track it governs is a yard's, a siding's or an industry's.
    public TrackSignal SignalFor(TrackNode joint, TrackSegment onto, Hand side, SignalType type)
    {
        var junction = CircuitOf(onto).Segments.SelectMany(s => (TrackNode[])[s.From, s.To]).Any(n => _atPoints.ContainsKey(n.Id));
        var signal = new TrackSignal
        {
            Tile = Tiles.Under((joint.X, joint.Z)), Joint = joint.Id, Facing = BearingOf(Leaving(onto, joint)), Side = side,
            Kind = junction ? SignalKind.Controlled : SignalKind.Automatic,
        };
        if (onto.TrackType is "Yard" or "Siding" or "Industry")
            return signal with { Heads = [SignalType.Dwarf] };
        if (TrackSignal.IsDwarf(type))
            return signal with { Heads = [type] };
        var routes = Math.Clamp(RoutesOf(signal).Count, 1, 3);
        return signal with { Heads = [.. Enumerable.Repeat(type, routes)] };
    }

    /// Before a change is saved: every signal it left with no joint (its node gone, or no longer a joint) taken away too.
    private void CheckSignals(TrackChange change)
    {
        foreach (var node in change.RemovedNodes.Concat(change.Joints.Keys).ToList())
            foreach (var signal in SignalsAt(node).ToList())
                if (!_nodes.ContainsKey(node.Id) || !node.CircuitJoint)
                    RemoveSignal(signal);
    }

    /// The signals at a joint moved to another node, as part of the change being made.
    private void MoveSignals(TrackNode from, TrackNode to)
    {
        foreach (var signal in SignalsAt(from).ToList())
            Replace(signal, signal with { Joint = to.Id, Tile = Tiles.Under((to.X, to.Z)) });
    }

    // --- Their routes. ---

    /// The routes a signal can clear: from its joint along the track it governs, every way on through the junctions (facing points
    /// either way, trailing points the one way they lead), each to the next signal facing the same way or the end of the track.
    public List<SignalRoute> RoutesOf(TrackSignal signal)
    {
        var routes = new List<SignalRoute>();
        if (!_nodes.TryGetValue(signal.Joint, out var start) || FacingSegment(signal) is not { } first)
            return routes;

        void Follow(TrackNode at, TrackSegment segment, List<TrackSegment> path, List<(TrackJunction, int)> switches, double length)
        {
            while (routes.Count < MaxRoutes)
            {
                if (path.Contains(segment) || length > MaxRouteLength)
                {
                    routes.Add(new SignalRoute(path, switches, null, length));
                    return;
                }

                path.Add(segment);
                length += segment.Part.Length;
                var node = Other(segment, at);
                var (ax, az) = Leaving(segment, node);
                var arriving = (X: -ax, Z: -az);
                if (SignalsAt(node).FirstOrDefault(s => WayOf(s.Facing) is var w && w.X * arriving.X + w.Z * arriving.Z > 0.0) is { } next)
                {
                    routes.Add(new SignalRoute(path, switches, next, length));
                    return;
                }

                var onward = node.Segments.Where(s => s != segment && Leaving(s, node) is var d && d.X * arriving.X + d.Z * arriving.Z > 0.2).ToList();
                if (onward.Count == 0)
                {
                    routes.Add(new SignalRoute(path, switches, null, length));
                    return;
                }

                var junction = JunctionAt(node);
                for (var k = onward.Count - 1; k >= 1; k--)
                {
                    var branch = onward[k];
                    Follow(node, branch, [.. path], Set(switches, junction, node, segment, branch), length);
                }

                (switches, at, segment) = (Set(switches, junction, node, segment, onward[0]), node, onward[0]);
            }
        }

        Follow(start, first, [], [], 0.0);
        return routes;
    }

    /// The junctions a route needs set, with the one at a node it passes through (arriving on one segment, leaving on another) added:
    /// set reverse if either's one of its legs (but a wye's left leg is its first route), else straight
    /// on. A junction already in the list isn't added again.
    private static List<(TrackJunction, int)> Set(List<(TrackJunction, int)> switches, TrackJunction? junction, TrackNode node, TrackSegment arriving,
        TrackSegment leaving)
    {
        if (junction is null || switches.Exists(s => ReferenceEquals(s.Item1, junction)))
            return switches;
        var leg = junction.Legs.Contains(arriving.Id) ? arriving : junction.Legs.Contains(leaving.Id) ? leaving : null;
        var set = leg is null ? 0
            : junction.Kind == JunctionKind.Wye
                ? node.Segments.Where(s => junction.Legs.Contains(s.Id)).OrderBy(s => Array.IndexOf(junction.Legs, s.Id)).ToList().IndexOf(leg) == 0 ? 0 : 1
            : 1;
        return [.. switches, (junction, set)];
    }

    // --- Their files. ---

    /// A tile's signals file read.
    private static List<TrackSignal> ReadSignals(Tile tile, string file)
    {
        var signals = new List<TrackSignal>();
        foreach (var e in XDocument.Load(file).Root!.Elements("Signal"))
            signals.Add(new TrackSignal
            {
                Id = (int)e.Attribute("Id")!,
                Tile = tile,
                Joint = (int)e.Attribute("Joint")!,
                Facing = (double)e.Attribute("Facing")!,
                Side = Enum.TryParse<Hand>((string?)e.Attribute("Side"), out var side) ? side : Hand.Right,
                Kind = Enum.TryParse<SignalKind>((string?)e.Attribute("Kind"), out var kind) ? kind : SignalKind.Automatic,
                Heads = [.. ((string?)e.Attribute("Heads") ?? "ColorLight").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(h => Enum.TryParse<SignalType>(h, out var head) ? head : SignalType.ColorLight)],
                Bridge = (int?)e.Attribute("Bridge") ?? 0,
                Aspects = (int?)e.Attribute("Aspects") == 4 ? 4 : 3,
            });
        return signals;
    }

    /// A tile's signals file written again with the signals filed in it, in the background (not where it has none and never had).
    private void SaveSignals(Tile tile)
    {
        var signals = _tileSignals.TryGetValue(tile, out var inTile) ? inTile.Values.OrderBy(s => s.Id).ToList() : [];
        if (_unreadable.Contains(tile) || (signals.Count == 0 && !_signalFiles.ContainsKey(tile)))
            return;
        var c = CultureInfo.InvariantCulture;
        // (Its text made as it's written, in the background: the signals are records, never changed in place.)
        var region = RegionOf(tile);
        string Text()
        {
            var text = new StringBuilder();
            text.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n");
            text.Append(c, $"<Signals Region=\"{System.Security.SecurityElement.Escape(region)}\" Tile=\"{TileFiles.NameOf(tile)}\" Version=\"1\">\r\n");
            foreach (var s in signals)
            {
                text.Append(c, $"  <Signal Id=\"{s.Id}\" Joint=\"{s.Joint}\" Facing=\"{s.Facing:0.0}\" Side=\"{s.Side}\" Kind=\"{s.Kind}\" Heads=\"{string.Join(' ', s.Heads)}\"");
                if (s.Bridge != 0)
                    text.Append(c, $" Bridge=\"{s.Bridge}\"");
                if (s.Aspects == 4)
                    text.Append(" Aspects=\"4\"");
                text.Append(" />\r\n");
            }

            text.Append("</Signals>\r\n");
            return text.ToString();
        }

        var file = FileOf(tile, SignalFolderName);
        _signalFiles[tile] = file;
        _loadedTiles.Add(tile);
        _writing.AddOrUpdate(tile, 1, (_, n) => n + 1);
        Write(file, Text, tile);
    }

    // --- Where signals stand. ---

    /// How far beside the track a signal's mast stands, metres.
    public const double MastOffset = 3.0;

    /// Where a dwarf stands: on the ballast's shoulder just past the ties' ends (from the track's middle), its foot on the ballast there
    /// (over the formation: the crib's top, down the shoulder's slope of 1 in 2 past its flat).
    private const double DwarfOffset = 1.75;
    private static readonly double DwarfRise = TrackMesh.Crib - Math.Max(DwarfOffset - TrackMesh.Shoulder, 0.0) * 0.5;

    /// Where a signal's mast stands (the route's metres), the way it governs, the height its foot's at (the ground by the track, or a
    /// bridge's deck) and whether it's on a bridge, if its joint's in.
    public ((double X, double Z) At, (double X, double Z) Way, double Y, bool OnBridge)? MastOf(TrackSignal signal)
    {
        if (!_nodes.TryGetValue(signal.Joint, out var joint))
            return null;
        var way = FacingSegment(signal) is { } onto ? Leaving(onto, joint) : WayOf(signal.Facing);
        if (signal.Bridge != 0 && Objects.TryGetValue(signal.Bridge, out var bridge))
        {
            // (On the gantry over its track, at its catwalk.)
            return (OnBridge(bridge, (joint.X, joint.Z)), way, bridge.Y + SignalMeshes.Floor, true);
        }
        // (A dwarf stands nearer the track than a mast, in the ballast.)
        var side = JunctionGeometry.SideOf(way, signal.Side);
        var (offset, rise) = signal.Dwarf ? (DwarfOffset, DwarfRise) : (MastOffset, 0.0);
        return ((joint.X + side.X * offset, joint.Z + side.Z * offset), way, joint.Y + rise, false);
    }

    /// Where a place is on a signal bridge: over it, on the line along its middle.
    public static (double X, double Z) OnBridge(RouteObject bridge, (double X, double Z) at)
    {
        var way = WayOf(bridge.Heading);
        var (ax, az) = (way.Z, -way.X);
        var t = (at.X - bridge.X) * ax + (at.Z - bridge.Z) * az;
        return (bridge.X + ax * t, bridge.Z + az * t);
    }

    /// The signals filed in some tiles as they're drawn (SignalMeshes): where each stands, its heads facing the trains coming to it
    /// (against the way it governs), lit as it shows (the interlocking's: none, at stop).
    public IEnumerable<SignalPlacement> SignalPlacements(IEnumerable<Tile> tiles, Func<TrackSignal, SignalShow>? shows = null)
    {
        foreach (var tile in tiles)
            if (_tileSignals.TryGetValue(tile, out var filed))
                foreach (var signal in filed.Values)
                    if (MastOf(signal) is { } at)
                    {
                        var show = shows?.Invoke(signal) ?? SignalShow.Stop(signal.Heads);
                        yield return new SignalPlacement(Tiles.Under(at.At), at.At.X, at.Y, at.At.Z, -at.Way.X, -at.Way.Z, string.Join(' ', signal.Heads),
                            at.OnBridge, show.Lamps, show.Orbit);
                    }
    }

    /// The signal bridges filed in some tiles as they're drawn (SignalMeshes), each as tall as the most heads a signal on it has need
    /// (of those filed in the tiles given: a bridge's signals stand by it).
    public IEnumerable<BridgePlacement> BridgePlacements(IReadOnlyCollection<Tile> tiles)
    {
        var heads = tiles.SelectMany(t => _tileSignals.TryGetValue(t, out var filed) ? filed.Values : Enumerable.Empty<TrackSignal>())
            .Where(s => s.Bridge != 0).GroupBy(s => s.Bridge).ToDictionary(g => g.Key, g => g.Max(s => s.Heads.Length));
        return tiles.SelectMany(t => _tileObjects.TryGetValue(t, out var filed) ? filed.Values : Enumerable.Empty<RouteObject>())
            .Where(o => o.Kind == ObjectKind.SignalBridge)
            .Select(o => new BridgePlacement(o.Tile, o.X, o.Y, o.Z, o.Heading, o.Leg, heads.GetValueOrDefault(o.Id, 1)));
    }
}
