using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Highball.World;

public enum SignalKind { Automatic, Controlled }

/// A signal head's kind: a colour light (a lamp for each colour: three, or two, ColorLightTwo, or four with a lunar, ColorLightFour); a searchlight (one lamp that changes
/// colour); a dwarf, low by the track: a searchlight (Dwarf), two searchlights one over the other (DwarfTwo; DwarfTwoLunar, its lower
/// one with a lunar too), or three colour lights (DwarfThree; DwarfFour, a lunar over them); a position light's target (PositionLight: rows of lamps through its middle, lit in a line) or a colour position
/// light's (ColorPositionLight: lamps in pairs round its middle, each pair its own colour, and orbit lamps above and below it). A dwarf's
/// a signal's only head.
public enum SignalType { ColorLight, Searchlight, Dwarf, DwarfThree, DwarfTwo, ColorLightTwo, PositionLight, ColorPositionLight, ColorLightFour, DwarfFour, DwarfTwoLunar }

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

    /// Where its mast's been moved to by hand (on the ground, not a bridge): how far out from the track's middle (none: the usual, MastOffset
    /// or a dwarf's), and how far along the track from its joint (plus: the way it governs).
    public double Out { get; init; }
    public double Along { get; init; }

    /// Whether its number of heads was set by hand (the Inspector's), kept as it is; else worked out from its routes again whenever the
    /// track or signals round it change (HeadsAround).
    public bool HeadsSet { get; init; }

    /// Whether its mast carries a radio's antenna on its cap, as set by hand (the Inspector's); none set, one of AntennaHeads heads or more
    /// does (HasAntenna).
    public bool? Antenna { get; init; }

    /// How many heads a mast has for it to carry an antenna, if it's not set by hand.
    public const int AntennaHeads = 3;

    /// Whether its mast carries a radio's antenna (a dwarf's never does).
    public bool HasAntenna => !Dwarf && (Antenna ?? Heads.Length >= AntennaHeads);

    /// How the AI dispatcher may use its routes (none set: as any other), each by where it goes (RouteRule.KeyOf).
    public RouteRule[] Rules { get; init; } = [];

    /// The rule set for a route of it (none: Normal, for every symbol).
    public RouteRule? RuleOf(SignalRoute route) => Rules.FirstOrDefault(r => r.To == RouteRule.KeyOf(route));

    /// Whether a head's a dwarf (of any number of lights).
    public static bool IsDwarf(SignalType type) => type is SignalType.Dwarf or SignalType.DwarfTwo or SignalType.DwarfThree or SignalType.DwarfFour or SignalType.DwarfTwoLunar;

    /// A dwarf's kind without its lunar (DwarfFour's three lights, DwarfTwoLunar's two heads), and with it (none for a one-head dwarf).
    public static SignalType Plain(SignalType type) => type switch { SignalType.DwarfFour => SignalType.DwarfThree, SignalType.DwarfTwoLunar => SignalType.DwarfTwo, _ => type };
    public static SignalType? Lunar(SignalType type) => Plain(type) switch { SignalType.DwarfThree => SignalType.DwarfFour, SignalType.DwarfTwo => SignalType.DwarfTwoLunar, _ => null };

    /// A mast's heads as a railroad has them: a colour position light's always its one head (its orbit lamps show the diverging routes;
    /// no rule set's aspect has two), any other's as given.
    public static SignalType[] MastOf(SignalType[] heads) =>
        heads.Contains(SignalType.ColorPositionLight) ? [SignalType.ColorPositionLight] : heads;

    /// Whether it's a dwarf.
    public bool Dwarf => Heads.Length > 0 && IsDwarf(Heads[0]);
}

/// How the AI dispatcher uses a route: as any other, before others, only when no other will do, or never.
public enum RouteUse : byte { Normal, Preferred, LastResort, Never }

/// How the AI dispatcher uses one of a signal's routes, by where it goes (To: the next signal's id; a route to no signal, minus one
/// less its last segment's id): its use, and the symbols it's for (each a symbol or the start of one, Q1 for Q1xx: Only, no other
/// symbol takes it; else they take it before others).
public sealed record RouteRule(int To, RouteUse Use, string[] Symbols, bool Only)
{
    /// Where a route goes, as a rule keys it.
    public static int KeyOf(SignalRoute route) => route.Next?.Id ?? -1 - route.Path[^1].Id;

    /// Whether a symbol's one of its symbols.
    public bool For(string symbol) => symbol.Length > 0 && Symbols.Any(s => symbol.StartsWith(s, StringComparison.OrdinalIgnoreCase));
}

/// A route a signal can clear, worked out from the track: the segments from the signal on to the next signal facing the same way
/// (or the end of the track), the junctions it needs set and how (TrackJunction.Set: 0 straight on, 1 reverse...), the signal it
/// leads to (none at the end of the track) and how long it is.
/// IntoDark: it runs from circuited track into dark track (a yard's: TrackCircuit.Dark), and ends there, its first segment in it the last.
public sealed record SignalRoute(List<TrackSegment> Path, List<(TrackJunction Junction, int Set)> Switches, TrackSignal? Next, double Length,
    bool IntoDark = false);

/// The route's signals, kept with its track: streamed, saved and undone with it, a tile's signals in their own file. Only where each
/// stands is stored; its routes are worked out from the track (RoutesOf). A signal goes, as part of the change, when its joint does
/// (and moves with it when it's slid, or a junction's laid again).
///
///   <Signals Region="Midwest" Tile="Tile_+0500_+0217" Version="1">
///     <Signal Id="1" Joint="731" Facing="74.0" Side="Right" Kind="Controlled" Heads="ColorLight ColorLight" Bridge="12" />
///     <Signal Id="2" Joint="802" Facing="254.0" Side="Right" Kind="Automatic" Heads="Searchlight" Aspects="4" />   (four-aspect)
///     <Signal Id="3" Joint="815" Facing="74.0" Side="Right" Kind="Automatic" Heads="ColorLight" Antenna="true" />   (antenna set by hand)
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

    /// How far back along the track from a change signals have their heads worked out again (metres: past any block's length).
    private const double HeadsReach = 25000.0;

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
        Bump();
        Changed.Touch(signal.Tile);
        PadChanged(signal.Tile);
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
        Bump();
        Changed.Touch(signal.Tile);
        PadChanged(signal.Tile);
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
    /// Which side of its track a signal governing from a joint onto a segment stands (as the trains it governs go): its right, unless a
    /// track of the same kind runs alongside on its right and none on its left (double track: each track's signals on its field side,
    /// the outside, so the two ways stand back to back at one place and none between the tracks). Three or more alongside, the right.
    public Hand FieldSide(TrackNode joint, TrackSegment onto)
    {
        var way = Leaving(onto, joint);
        bool Beside(Hand hand)
        {
            var side = JunctionGeometry.SideOf(way, hand);
            var at = (joint.X + side.X * BesideAt, joint.Z + side.Z * BesideAt);
            return SegmentsNear(at, BesideReach).Any(s => s.TrackType == onto.TrackType && !joint.Segments.Contains(s));
        }

        return Beside(Hand.Right) && !Beside(Hand.Left) ? Hand.Left : Hand.Right;
    }

    /// How far to a side a track alongside is looked for (metres, from the track's centre line), and how far either side of that it may
    /// be: track centres of about 3 to 8 m.
    private const double BesideAt = 5.5, BesideReach = 2.5;

    public TrackSignal PlaceSignal(TrackNode joint, TrackSegment onto, Hand side, SignalType type, bool shareMast = true)
    {
        var signal = SignalFor(joint, onto, side, type, shareMast) with { Id = _nextSignalId++ };
        AddSignal(signal);
        return signal;
    }

    /// The signal a joint calls for, governing travel onto one of its segments, on a side (its id not given yet): Controlled if the
    /// circuit it governs has a junction in it (a control point's), else Automatic; a head for each way on it can send a train (the
    /// routes it'd clear, three at most: straight on at the top, the diverging routes below; more where the aspects it'll need take them:
    /// HeadsOf), all of the type given (a dwarf or a colour position light, one head); a control point's a single dwarf where the track it
    /// governs is a yard's, a siding's or an industry's (an automatic block signal's never a dwarf: a single dwarf can't show Approach or
    /// Stop and Proceed).
    public TrackSignal SignalFor(TrackNode joint, TrackSegment onto, Hand side, SignalType type, bool shareMast = true)
    {
        // (One facing the other way at the joint already, on the ground: on its side, so the two share its mast, heads back to back; but
        // where it's put by hand, on the side it's put.)
        if (shareMast && SignalsAt(joint).FirstOrDefault(s => FacingSegment(s) is { } other && other != onto && !s.Dwarf && s.Bridge == 0) is { } opposite)
            side = opposite.Side == Hand.Right ? Hand.Left : Hand.Right;
        var junction = CircuitOf(onto).Segments.SelectMany(s => (TrackNode[])[s.From, s.To]).Any(n => _atPoints.ContainsKey(n.Id));
        var signal = new TrackSignal
        {
            Tile = Tiles.Under((joint.X, joint.Z)), Joint = joint.Id, Facing = BearingOf(Leaving(onto, joint)), Side = side,
            Kind = junction ? SignalKind.Controlled : SignalKind.Automatic,
        };
        if (signal.Kind == SignalKind.Controlled && onto.TrackType is "Yard" or "Controlled Yard" or "Siding" or "Industry")
            return signal with { Heads = [SignalType.Dwarf] };
        return signal with { Heads = HeadsOf(signal, onto, type) };
    }

    /// The heads a signal (a colour light's, searchlight's or position light's) governing onto a segment is given, of a type: one for
    /// each route it'd clear (three at most), and as many as the aspects it'll need take in its rule set: a diverging route slower than
    /// Medium, Slow aspects (a third head: R R G, R R Y); four-aspect (it, or the next signal on), Advance Approach (CSX's Y Y); a route
    /// to the end of the track or into dark track, Restricting (a lunar lens: R L): where heads of the type have none (a searchlight's,
    /// a two-light's), the bottom head a four-light colour light (the rest kept, two heads at least: R over L). A dwarf or a colour
    /// position light, one head: a dwarf's with its lunar (DwarfFour, DwarfTwoLunar) where its routes need Restricting and it shows
    /// it only so, else without.
    public SignalType[] HeadsOf(TrackSignal signal, TrackSegment onto, SignalType type)
    {
        if (TrackSignal.IsDwarf(type))
        {
            var plain = TrackSignal.Plain(type);
            var book = RuleSets.Of(onto.RuleSet) ?? RuleSets.Default;
            static bool Restricting(SignalAspect a) => a.Here == HereIndication.Restricted;
            return TrackSignal.Lunar(plain) is { } lunar && RoutesOf(signal).Exists(r => r.IntoDark || EndsAtTrackEnd(signal, r))
                && !Sim.Interlocking.CanShow(book, [plain], Restricting, dwarf: true) && Sim.Interlocking.CanShow(book, [lunar], Restricting, dwarf: true)
                ? [lunar] : [plain];
        }

        if (type == SignalType.ColorPositionLight)
            return [type];
        var rules = RuleSets.Of(onto.RuleSet) ?? RuleSets.Default;
        var routes = RoutesOf(signal);
        var heads = Math.Clamp(routes.Count, 1, 3);
        if (heads == 2 && routes.Exists(r => Sim.Interlocking.RouteSpeed(r) < rules.SpeedOf("Medium")))
            heads = 3;
        if (signal.Aspects >= 4 || routes.Exists(r => r.Next is { Aspects: >= 4 }))
            heads = Math.Max(heads, Sim.Interlocking.HeadsToShow(rules, type, a => a.Here == HereIndication.Normal && a.Next == NextIndication.Second));
        static bool Restricted(SignalAspect a) => a.Here == HereIndication.Restricted;
        if (!routes.Exists(r => r.IntoDark || EndsAtTrackEnd(signal, r)))
            return [.. Enumerable.Repeat(type, heads)];
        // (The fewest heads that show it: of the type, or (two at least) with a four-light at the bottom.)
        for (var n = heads; n <= 3; n++)
        {
            SignalType[] same = [.. Enumerable.Repeat(type, n)];
            if (Sim.Interlocking.CanShow(rules, same, Restricted))
                return same;
            SignalType[] four = [.. Enumerable.Repeat(type, n - 1), SignalType.ColorLightFour];
            if (n >= 2 && type != SignalType.ColorLightFour && Sim.Interlocking.CanShow(rules, four, Restricted))
                return four;
        }

        return [.. Enumerable.Repeat(type, heads)];
    }

    /// Whether a signal's route runs to the end of the track: no signal past it, its last segment ending at a free end.
    public bool EndsAtTrackEnd(TrackSignal signal, SignalRoute route)
    {
        if (route.Next is not null || route.Path.Count == 0 || !_nodes.TryGetValue(signal.Joint, out var at))
            return false;
        foreach (var segment in route.Path)
        {
            if (segment.From != at && segment.To != at)
                return false;
            at = Other(segment, at);
        }

        return IsFreeEnd(at);
    }

    /// Before a change is saved: every signal it left with no joint (its node gone, or no longer a joint) taken away too.
    private void CheckSignals(TrackChange change)
    {
        foreach (var node in change.RemovedNodes.Concat(change.Joints.Keys).ToList())
            foreach (var signal in SignalsAt(node).ToList())
                if (!_nodes.ContainsKey(node.Id) || !node.CircuitJoint)
                    RemoveSignal(signal);
    }

    /// Before a change is saved: the heads of every signal it could have changed the routes of worked out again (HeadsOf), those not
    /// set by hand: the signals it put down, moved or changed, and those behind the track it touched, back along every way to a signal
    /// governing toward it (whose routes end there), HeadsReach at most. Only as many heads as it needs: their types kept.
    private void HeadsAround(TrackChange change)
    {
        var seeds = new HashSet<TrackNode>();
        void Seed(TrackNode node)
        {
            if (_nodes.TryGetValue(node.Id, out var live))
                seeds.Add(live);
        }

        foreach (var segment in change.Added.Concat(change.Removed).Concat(change.Speeds.Keys).Concat(change.RuleSets.Keys).Concat(change.Types.Keys))
        {
            Seed(segment.From);
            Seed(segment.To);
        }
        foreach (var node in change.AddedNodes.Concat(change.RemovedNodes).Concat(change.Moved.Keys).Concat(change.Joints.Keys))
            Seed(node);
        foreach (var junction in change.AddedJunctions.Concat(change.RemovedJunctions))
            foreach (var id in junction.Points)
                if (_nodes.TryGetValue(id, out var points))
                    seeds.Add(points);
        foreach (var signal in change.AddedSignals.Concat(change.RemovedSignals))
            if (_nodes.TryGetValue(signal.Joint, out var joint))
                seeds.Add(joint);
        if (seeds.Count == 0)
            return;

        // (Back from each along every segment, each walked once, stopping past a signal governing onto the segment walked back along.)
        var found = new HashSet<int>();
        var walked = new HashSet<TrackSegment>();
        var queue = new Queue<(TrackNode Node, double Gone)>();
        foreach (var seed in seeds)
        {
            found.UnionWith(SignalsAt(seed).Select(s => s.Id));
            queue.Enqueue((seed, 0.0));
        }

        while (queue.Count > 0)
        {
            var (node, gone) = queue.Dequeue();
            foreach (var segment in node.Segments)
            {
                if (!walked.Add(segment))
                    continue;
                // (A signal there governing onto it, toward the change: its routes run through it, and none behind it does (they end at
                // it). One facing the other way: walked on past.)
                var far = Other(segment, node);
                var toward = SignalsAt(far).Where(s => FacingSegment(s) == segment).ToList();
                found.UnionWith(toward.Select(s => s.Id));
                var length = gone + segment.Part.Length;
                if (length < HeadsReach && toward.Count == 0)
                    queue.Enqueue((far, length));
            }
        }

        foreach (var id in found)
        {
            if (!_signals.TryGetValue(id, out var signal) || signal.HeadsSet || signal.Heads.Length == 0 || FacingSegment(signal) is not { } onto)
                continue;
            // (A dwarf's kind kept, with its lunar or without as its routes need.)
            if (signal.Dwarf)
            {
                if (HeadsOf(signal, onto, signal.Heads[0]) is var dwarf && !dwarf.SequenceEqual(signal.Heads))
                    Replace(signal, signal with { Heads = dwarf });
                continue;
            }

            // (Their types kept, but for a bottom four-light given for Restricting, or taken back to the mast's type where it's not
            // needed now.)
            var type = signal.Heads.FirstOrDefault(h => h != SignalType.ColorLightFour, SignalType.ColorLight);
            var heads = HeadsOf(signal, onto, type);
            var mast = signal.Heads.Where(h => h != SignalType.ColorLightFour).DefaultIfEmpty(type).ToArray();
            SignalType[] kept = [.. heads.Select((h, k) => h == SignalType.ColorLightFour ? h : k < mast.Length ? mast[k] : mast[^1])];
            if (!kept.SequenceEqual(signal.Heads))
                Replace(signal, signal with { Heads = kept });
        }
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

                // (Into dark track from circuited: it ends there, nothing past it known.)
                if (TrackCircuit.IsDark(segment) && !TrackCircuit.IsDark(first))
                {
                    path.Add(segment);
                    routes.Add(new SignalRoute(path, switches, null, length + segment.Part.Length, IntoDark: true));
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
                Heads = TrackSignal.MastOf([.. ((string?)e.Attribute("Heads") ?? "ColorLight").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(h => Enum.TryParse<SignalType>(h, out var head) ? head : SignalType.ColorLight)]),
                Bridge = (int?)e.Attribute("Bridge") ?? 0,
                Aspects = (int?)e.Attribute("Aspects") == 4 ? 4 : 3,
                HeadsSet = (bool?)e.Attribute("HeadsSet") ?? false,
                Antenna = (bool?)e.Attribute("Antenna"),
                Out = (double?)e.Attribute("Out") ?? 0.0,
                Along = (double?)e.Attribute("Along") ?? 0.0,
                Rules = [.. e.Elements("Rule").Select(r => new RouteRule((int?)r.Attribute("To") ?? 0,
                    Enum.TryParse<RouteUse>((string?)r.Attribute("Use"), out var use) ? use : RouteUse.Normal,
                    ((string?)r.Attribute("Symbols") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries), (bool?)r.Attribute("Only") ?? false))],
            });
        // (Heads of more than one kind were styled by hand, before that was kept: kept as set.)
        for (var k = 0; k < signals.Count; k++)
            if (!signals[k].HeadsSet && signals[k].Heads.Distinct().Count() > 1)
                signals[k] = signals[k] with { HeadsSet = true };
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
                if (s.HeadsSet)
                    text.Append(" HeadsSet=\"true\"");
                if (s.Antenna is { } antenna)
                    text.Append(antenna ? " Antenna=\"true\"" : " Antenna=\"false\"");
                if (s.Out > 0.0)
                    text.Append(c, $" Out=\"{s.Out:0.###}\"");
                if (s.Along != 0.0)
                    text.Append(c, $" Along=\"{s.Along:0.###}\"");
                var rules = s.Rules.Where(r => r.Use != RouteUse.Normal || r.Symbols.Length > 0).ToList();
                if (rules.Count == 0)
                {
                    text.Append(" />\r\n");
                    continue;
                }

                text.Append(">\r\n");
                foreach (var r in rules)
                    text.Append(c, $"    <Rule To=\"{r.To}\" Use=\"{r.Use}\" Symbols=\"{System.Security.SecurityElement.Escape(string.Join(' ', r.Symbols))}\" Only=\"{(r.Only ? "true" : "false")}\" />\r\n");
                text.Append("  </Signal>\r\n");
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

    /// How far beside the track's middle a signal's mast stands unless it's moved, metres: 12 ft, about where Run8's routes put theirs
    /// (their colour lights' heads most often 3.75 to 4 m out, their searchlights' 3.25 to 3.5 m), its heads well clear of the 8 ft 6 in
    /// the clearance rules ask of anything beside a main track.
    public const double MastOffset = 3.6576;

    /// Where a dwarf stands unless it's moved: 7 ft from the track's middle (Run8's routes' most often 2 to 2.25 m), on the ballast's shoulder
    /// past the ties' ends; its foot on the ballast there (over the formation: the crib's top, down the shoulder's slope of 1 in 2 past
    /// its flat).
    public const double DwarfOffset = 2.1336;
    private static double DwarfRise(double offset) => Math.Max(TrackMesh.Crib - Math.Max(offset - TrackMesh.Shoulder, 0.0) * 0.5, 0.0);

    /// How near the track's middle and how far out a mast can be moved, and how far along from its joint either way (metres).
    public const double LeastOut = 1.5, MostOut = 15.0, MostAlong = 30.0;

    /// Where a signal's mast stands (the route's metres), the way it governs, the height its foot's at (the ground by the track, or a
    /// bridge's deck) and whether it's on a bridge, if its joint's in.
    public ((double X, double Z) At, (double X, double Z) Way, double Y, bool OnBridge)? MastOf(TrackSignal signal)
    {
        if (!_nodes.TryGetValue(signal.Joint, out var joint))
            return null;
        var way = FacingSegment(signal) is { } onto ? Leaving(onto, joint) : WayOf(signal.Facing);
        if (signal.Bridge != 0 && Objects.TryGetValue(signal.Bridge, out var bridge))
        {
            // (On the gantry over its track, at its catwalk: on its front; one facing the other way, on its back, the catwalk's that much
            // deeper behind its middle than before it.)
            var on = OnBridge(bridge, (joint.X, joint.Z));
            var front = WayOf(bridge.Heading);
            if (-way.X * front.X - way.Z * front.Z < 0.0)
            {
                var back = SignalMeshes.GantryBack - SignalMeshes.GantryFront;
                on = (on.X - way.X * back, on.Z - way.Z * back);
            }

            return (on, way, bridge.Y + SignalMeshes.Floor, true);
        }
        // (A dwarf stands nearer the track than a mast, in the ballast.)
        var side = JunctionGeometry.SideOf(way, signal.Side);
        var offset = signal.Out > 0.0 ? signal.Out : signal.Dwarf ? DwarfOffset : MastOffset;
        var rise = signal.Dwarf ? DwarfRise(offset) : 0.0;
        return ((joint.X + side.X * offset + way.X * signal.Along, joint.Z + side.Z * offset + way.Z * signal.Along), way, joint.Y + rise, false);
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
                            at.OnBridge, show.Lamps, show.Orbit, signal.HasAntenna, signal.Id);
                    }
    }

    /// One signal as it's drawn, at stop (for its outline: SignalMeshes.Outline), if its joint's in.
    public SignalPlacement? PlacementOf(TrackSignal signal)
    {
        if (MastOf(signal) is not { } at)
            return null;
        var show = SignalShow.Stop(signal.Heads);
        return new SignalPlacement(Tiles.Under(at.At), at.At.X, at.Y, at.At.Z, -at.Way.X, -at.Way.Z, string.Join(' ', signal.Heads),
            at.OnBridge, show.Lamps, show.Orbit, signal.HasAntenna, signal.Id);
    }

    /// The signal houses, relay cases and propane tanks filed in some tiles as they're drawn (SignalMeshes).
    public IEnumerable<HousePlacement> HousePlacements(IReadOnlyCollection<Tile> tiles) =>
        tiles.SelectMany(t => _tileObjects.TryGetValue(t, out var filed) ? filed.Values : Enumerable.Empty<RouteObject>())
            .Where(o => o.Kind == ObjectKind.SignalHouse)
            .Select(o => new HousePlacement(o.Tile, o.X, o.Y, o.Z, o.Heading, o.Model))
            .Concat(tiles.SelectMany(t => _tileSegments.TryGetValue(t, out var filed) ? filed : Enumerable.Empty<TrackSegment>()).SelectMany(BufferStopsOn));

    /// How far back along its track from its end a buffer stop's striking face stands (metres): its back legs' saddles (bumper.py,
    /// 2.24 m behind it) a little short of the rails' ends.
    private const double BufferStopBack = 2.45;

    /// The buffer stops at a segment's ends (TrackNode.BufferStop, where it's still a free end), as they're drawn (SignalMeshes): on the
    /// rail tops, facing back along it, leaning with its grade.
    private IEnumerable<HousePlacement> BufferStopsOn(TrackSegment segment)
    {
        foreach (var node in (TrackNode[])[segment.From, segment.To])
        {
            if (!node.BufferStop || !TakesBufferStop(node) || node.Segments[0] != segment)
                continue;
            // (Back along the track from its end, on past where it's cut at a tile's edge or joined between parts, as far as it reaches.)
            var (on, from, left) = (segment, node, BufferStopBack);
            while (left > on.Part.Length && Other(on, from) is { Made: true, Segments.Count: 2 } next)
            {
                left -= on.Part.Length;
                from = next;
                on = next.Segments[0] == on ? next.Segments[1] : next.Segments[0];
            }

            var length = Math.Max(on.Part.Length, 1e-6);
            // (Its share along that segment from its From, and which way along it it faces: away from the end.)
            var way = from == on.From ? 1.0 : -1.0;
            var share = Math.Min(left / length, 1.0);
            var t = way > 0 ? share : 1.0 - share;
            var at = on.Part.At(t);
            var (dx, dz) = on.Part.DirectionAt(t);
            (dx, dz) = (dx * way, dz * way);
            var profile = ProfileOf(on);
            var step = Math.Min(0.5 / length, 0.5);
            var (back, ahead) = (Math.Clamp(t - way * step, 0.0, 1.0), Math.Clamp(t + way * step, 0.0, 1.0));
            var rise = Math.Abs(ahead - back) > 1e-9 ? (profile.HeightAt(ahead) - profile.HeightAt(back)) / (Math.Abs(ahead - back) * length) : 0.0;
            yield return new HousePlacement(Tiles.Under(at), at.X, profile.HeightAt(t) + TrackMesh.RailTop, at.Z, Math.Atan2(dx, -dz) * 180.0 / Math.PI,
                "bumper", rise);
        }
    }

    /// The signal bridges filed in some tiles as they're drawn (SignalMeshes), each as tall as the most heads a signal on it has need,
    /// and how many tracks it has signals over (their joints: one each way on a track share it) (of those filed in the tiles given: a
    /// bridge's signals stand by it).
    public IEnumerable<BridgePlacement> BridgePlacements(IReadOnlyCollection<Tile> tiles)
    {
        var on = tiles.SelectMany(t => _tileSignals.TryGetValue(t, out var filed) ? filed.Values : Enumerable.Empty<TrackSignal>())
            .Where(s => s.Bridge != 0).GroupBy(s => s.Bridge).ToDictionary(g => g.Key, g => (Heads: g.Max(s => s.Heads.Length), Tracks: g.Select(s => s.Joint).Distinct().Count()));
        return tiles.SelectMany(t => _tileObjects.TryGetValue(t, out var filed) ? filed.Values : Enumerable.Empty<RouteObject>())
            .Where(o => o.Kind == ObjectKind.SignalBridge)
            .Select(o => on.TryGetValue(o.Id, out var its)
                ? new BridgePlacement(o.Tile, o.X, o.Y, o.Z, o.Heading, o.Leg, its.Heads, SignalGantry.BaysOf(o.Span), its.Tracks, o.Id)
                : new BridgePlacement(o.Tile, o.X, o.Y, o.Z, o.Heading, o.Leg, 1, SignalGantry.BaysOf(o.Span), 0, o.Id));
    }
}
