using System.Globalization;
using Highball.World;

namespace Highball.Screens;

/// The dispatch board's pages laid out (the editor's Draft) from the route's own circuited track (yard track, dark, industry track and what's off
/// a hand-thrown switch aren't on it), as a CTC panel draws it: long lines straight across, distances squeezed so the control points fit,
/// every track straight in its lane, switches on the slant.
///
/// How: where subdivisions meet, all of them are one page (PagesOf). On a page the track's cut into chains (from switch to switch). The
/// longest way through them is its first line's spine, lane 0; chains that run beside it all the way are in lanes on the side of it they
/// lie on (a second main, a siding). What's left makes another line the same way, put above or below by where it lies, and so on: one
/// that crosses another on a diamond goes over it on the slant, from one side to the other. A chain from one line to another (a wye's
/// leg) is a link between their lanes. How far along the page each place is is its distance along its line, squeezed (Board) so a 5 km
/// block isn't fifty times a switch's length, with room made for each slant.
///
/// Positions are in board units along the strip (X) and lanes (Y, up the left side of the way a page's first line runs).
public sealed class BoardLayout
{
    /// A segment drawn: its points (X along, lane), in order from its From node to its To node; its circuit's key; whether each end's a
    /// joint (a gap drawn there) or the end of the track.
    public sealed record Piece(int Segment, int Circuit, float2[] Points, bool FromJoint, bool ToJoint);

    /// A control point signal: where it stands, its lane, and whether it faces the way the strip runs (east: drawn under its track).
    public sealed record SignalMark(int Signal, int Joint, float X, float Lane, bool East);

    /// A switch's points: its junction, where they are, and its two ways out from them (each a segment, and which junction route lines
    /// it: the reverse leg route 1, the straight route 0; a wye's left route 0, its right 1).
    public sealed record SwitchMark(int Junction, float X, float Lane, (int Segment, int Route)[] Ways);

    public enum LabelKind { ControlPoint, Milepost, Siding, Place }

    /// A label: its text, where (X, lane), what it is, its own key on its page (BoardItem.Key); a milepost's subdivision.
    public sealed record BoardLabel(string Text, float X, float Lane, LabelKind Kind, string Key, string Subdivision = "");

    public List<Piece> Pieces { get; } = [];
    public Dictionary<int, Piece> BySegment { get; } = [];
    public List<SignalMark> Signals { get; } = [];
    public List<SwitchMark> Switches { get; } = [];
    public List<BoardLabel> Labels { get; } = [];

    /// Each page's stretch of the strip (where it starts, how long it is), its name and the subdivision most of it is.
    public List<(float Start, float Length, string Name, string Subdivision)> Lines { get; } = [];

    /// How long the strip is (board units); the lowest and highest lanes used.
    public float Length { get; private set; }
    public int LaneLow { get; private set; }
    public int LaneHigh { get; private set; }

    /// Each circuited segment's circuit (its key), and each circuit's segments.
    public Dictionary<int, int> CircuitOf { get; private init; } = [];
    public Dictionary<int, List<int>> Circuits { get; private init; } = [];

    /// The least between two places (board units).
    private const double LeastGap = 0.25;

    /// A chain from switch to switch shorter than this is a slant between its ends' lanes (a crossover's); one to the end of the track, a
    /// spur's stub; how near two places are taken as one; how near a line's spine is beside it (metres).
    private const double Slant = 150.0, SpurMost = 400.0, Same = 12.0, Beside = 60.0;

    /// How far off a switch's points two tracks out of it are compared, for which is nearer the spine (metres).
    private const double NearSwitch = 20.0;

    /// How near two tracks' joints are drawn one over the other (metres).
    private const double Abreast = 200.0;

    /// How many lanes apart the ends of a link that turns back are at least.
    private const int TurnLanes = 3;

    /// Board units along a block, from joint to joint; from a joint to a switch's points; and, at a diamond, what a line turns in.
    private const double Block = 2.0, Inset = 0.75, Corner = 0.75;

    /// What going by a switch's diverging way counts as besides its length (metres), in finding the longest way through.
    private const double LegCost = 3000.0;

    /// How much further apart places are drawn, a try, where track runs over a signal, and how many tries; how near a signal track comes
    /// over it; how long a signal is drawn, and how far off its track (board units).
    private const double Wider = 0.25;
    private const int MostWider = 12;
    private const float SignalClear = 0.27f, SignalLong = 0.32f, SignalOff = 0.35f;

    /// How many chains that slant over other track are tried in other lanes, and how many lanes out.
    private const int MostMoved = 4, FurthestOut = 8;

    /// How far out a spur's stub goes where the lane beside's taken (board units): short of what's in it (half that, where something's there too).
    private const float StubShort = 0.5f;

    /// How long a spur's stub is drawn (board units).
    private const float SpurLength = 1.6f;

    /// A chain of segments from one node to another through plain nodes (two segments each).
    private sealed class Chain
    {
        public List<TrackSegment> Segments = [];
        public List<TrackNode> Nodes = [];
        public TrackNode Start = null!, End = null!;
        public bool Slant, Spur;
        public double Offset, Length;
        public int Lane;
    }

    public static BoardLayout Build(TrackNetwork network)
    {
        var layout = new BoardLayout();
        var circuited = Signalled(network);
        foreach (var segment in circuited)
            if (!layout.CircuitOf.ContainsKey(segment.Id))
            {
                var circuit = network.CircuitOf(segment);
                var ids = circuit.Segments.Select(s => s.Id).ToList();
                layout.Circuits[circuit.Key] = ids;
                foreach (var id in ids)
                    layout.CircuitOf[id] = circuit.Key;
            }

        // (Each segment's subdivision: its name, else the nearest named track's along the track.)
        var nameOf = new Dictionary<TrackSegment, string>();
        var queue = new PriorityQueue<(TrackSegment Segment, string Name), double>();
        foreach (var segment in circuited)
            if (segment.Name is { Length: > 0 } name)
                queue.Enqueue((segment, name), 0.0);
        while (queue.TryDequeue(out var item, out var d))
        {
            if (!nameOf.TryAdd(item.Segment, item.Name))
                continue;
            foreach (var node in (ReadOnlySpan<TrackNode>)[item.Segment.From, item.Segment.To])
                foreach (var next in node.Segments)
                    if (circuited.Contains(next) && !nameOf.ContainsKey(next) && next.Name is not { Length: > 0 })
                        queue.Enqueue((next, item.Name), d + next.Part.Length);
        }

        string NameOf(TrackSegment segment) => nameOf.GetValueOrDefault(segment, "");

        var names = circuited.GroupBy(NameOf).Where(g => g.Key.Length > 0).OrderByDescending(g => g.Sum(s => s.Part.Length)).Select(g => g.Key).ToList();
        foreach (var name in names.Count > 0 ? names : [""])
        {
            var strips = new List<BoardLayout>();
            foreach (var strip in StripsOf(network, circuited, name, NameOf))
            {
                var laid = Untangled(network, strip, NameOf, name, layout);
                strips.Add(laid);
                layout.Pieces.AddRange(laid.Pieces);
                layout.Signals.AddRange(laid.Signals);
                layout.Switches.AddRange(laid.Switches);
                layout.Labels.AddRange(laid.Labels);
                foreach (var (id, piece) in laid.BySegment)
                    layout.BySegment[id] = piece;
                (layout.LaneLow, layout.LaneHigh) = (Math.Min(layout.LaneLow, laid.LaneLow), Math.Max(layout.LaneHigh, laid.LaneHigh));
            }

            layout._strips.Add(strips);
            layout.Lines.Add((0f, strips.Sum(s => s.Length), name, name));
        }

        layout.Length = layout.Lines.Sum(l => l.Length);
        return layout;
    }

    /// A strip laid out; where a slant cuts over another track's row, what slants put in whichever other lane has least of that, if any has.
    private static BoardLayout Untangled(TrackNetwork network, List<TrackSegment> strip, Func<TrackSegment, string> nameOf, string name, BoardLayout whole)
    {
        var lanes = new Dictionary<int, int>();
        var laid = LaidOut(network, strip, nameOf, name, whole, lanes);
        for (var k = 0; k < MostMoved && laid._tangled.Count > 0; k++)
        {
            var (best, moved) = (laid, lanes);
            foreach (var (chain, (lane, from)) in laid._tangled.Take(MostMoved))
                foreach (var way in (ReadOnlySpan<int>)[lane < from ? -1 : 1, lane < from ? 1 : -1])
                    for (var far = 1; far <= FurthestOut && best._tangles > 0; far++)
                    {
                        if (from + way * far == lane)
                            continue;
                        var tried = new Dictionary<int, int>(lanes) { [chain] = from + way * far };
                        var other = LaidOut(network, strip, nameOf, name, whole, tried);
                        if (other._tangles < best._tangles)
                            (best, moved) = (other, tried);
                    }

            if (ReferenceEquals(best, laid))
                break;
            (laid, lanes) = (best, moved);
        }

        return laid;
    }

    /// The chains (by their lowest segment's id) that slant over another's track, each its lane and the one it slants from; and how many
    /// times any track's over other track or a signal.
    private readonly Dictionary<int, (int Lane, int From)> _tangled = [];
    private int _tangles;

    /// A strip laid out, again with more room wherever track runs over a signal, till none does (or more room doesn't help).
    private static BoardLayout LaidOut(TrackNetwork network, List<TrackSegment> strip, Func<TrackSegment, string> nameOf, string name, BoardLayout whole,
        Dictionary<int, int> lanes)
    {
        var wider = new Dictionary<(int, int), double>();
        var tries = new Dictionary<(int, int), int>();
        while (true)
        {
            var laid = new BoardLayout { CircuitOf = whole.CircuitOf, Circuits = whole.Circuits };
            laid.Length = (float)laid.LayOut(network, strip, nameOf, name, wider, lanes);
            var changed = false;
            foreach (var (pair, units) in laid._crowded)
            {
                var tried = tries[pair] = tries.GetValueOrDefault(pair) + 1;
                if (tried <= MostWider)
                    wider[pair] = Math.Max(wider.GetValueOrDefault(pair), units + Wider);
                else if (!wider.Remove(pair))
                    continue;
                changed = true;
            }

            if (!changed)
                return laid;
        }
    }

    /// Where track runs over a signal: the place it slants from and the signal's (each a node's id; a diamond's, below nought), and how
    /// far apart they're drawn.
    private readonly Dictionary<(int From, int Signal), double> _crowded = [];

    /// Each page's strips: each stretch of its track that's joined together, laid out.
    private readonly List<List<BoardLayout>> _strips = [];

    /// A subdivision's track for its page, each stretch that's joined together: its own; the whole of each control point and diamond it
    /// comes to, whosever track that's on; another's between two of those; and from them a block of each other line that goes off.
    private static List<List<TrackSegment>> StripsOf(TrackNetwork network, HashSet<TrackSegment> circuited, string name, Func<TrackSegment, string> nameOf)
    {
        var own = circuited.Where(s => nameOf(s) == name).ToHashSet();
        var page = new HashSet<TrackSegment>();
        List<TrackSegment> Circuit(TrackSegment segment) => [.. network.CircuitOf(segment).Segments.Where(circuited.Contains)];
        foreach (var segment in own)
            if (!page.Contains(segment))
                page.UnionWith(Circuit(segment));

        // (The control points' circuits: those with a switch's points in, or on a diamond. A control point's whole (its switches, those
        // sharing a circuit) where any of it's on the page: one whose switches are on two subdivisions' track on both their pages.)
        var points = new HashSet<int>();
        var crossed = new Dictionary<int, List<int>>();
        var ats = new List<HashSet<TrackSegment>>();
        foreach (var junction in network.Junctions.Values.OrderBy(j => j.Id))
        {
            if (!junction.Controlled && junction.Kind != JunctionKind.Diamond)
                continue;
            var at = junction.Points.Where(network.Nodes.ContainsKey).SelectMany(id => network.Nodes[id].Segments)
                .Concat(junction.Legs.Concat(junction.Crossing).Where(network.Segments.ContainsKey).Select(id => network.Segments[id])).Where(circuited.Contains).ToHashSet();
            if (junction.Kind != JunctionKind.Diamond)
                points.UnionWith(at.Select(s => network.CircuitOf(s).Key));
            else
                foreach (var id in junction.Crossing)
                    crossed[id] = [.. crossed.GetValueOrDefault(id, []), .. junction.Crossing.Where(c => c != id)];
            ats.Add(at);
        }

        // (Joined where they share a circuit.)
        var group = Enumerable.Range(0, ats.Count).ToArray();
        int Find(int k) => group[k] == k ? k : group[k] = Find(group[k]);
        var byCircuit = new Dictionary<int, int>();
        for (var k = 0; k < ats.Count; k++)
            foreach (var key in ats[k].Select(s => network.CircuitOf(s).Key))
                if (byCircuit.TryGetValue(key, out var other))
                    group[Find(k)] = Find(other);
                else
                    byCircuit[key] = k;
        void Whole(Func<TrackSegment, bool> on)
        {
            var groups = Enumerable.Range(0, ats.Count).Where(k => ats[k].Any(on)).Select(Find).ToHashSet();
            for (var k = 0; k < ats.Count; k++)
                if (groups.Contains(Find(k)))
                    foreach (var segment in ats[k])
                        page.UnionWith(Circuit(segment));
        }

        Whole(own.Contains);

        // (Off each end of those: on to where it comes back to them, or a block; and a control point reached so, whole, and off its ends
        // again.)
        Onward();
        var had = page.Count;
        Whole(page.Contains);
        if (page.Count > had)
            Onward();

        void Onward()
        {
        foreach (var first in page.OrderBy(s => s.Id).ToList())
            foreach (var node in (TrackNode[])[first.From, first.To])
                foreach (var start in node.Segments.Where(s => circuited.Contains(s) && !page.Contains(s)).ToList())
                {
                    var gone = new List<TrackSegment>();
                    var (at, reached) = (start, false);
                    for (var k = 0; k < 64 && !points.Contains(network.CircuitOf(at).Key); k++)
                    {
                        var block = Circuit(at);
                        gone.AddRange(block);
                        var beyond = block.SelectMany(s => (TrackNode[])[s.From, s.To]).Where(n => n != node).SelectMany(n => n.Segments)
                            .Where(s => circuited.Contains(s) && !gone.Contains(s)).Distinct().ToList();
                        reached = beyond.Exists(page.Contains);
                        if (reached || beyond.Count != 1)
                            break;
                        at = beyond[0];
                    }

                    if (gone.Count > 0)
                        page.UnionWith(reached ? gone : Circuit(start));
                }
        }

        // (A crossover to track that isn't on it left off.)
        foreach (var junction in network.Junctions.Values)
            if (junction.Kind == JunctionKind.Crossover && (junction.Legs.Any(id => network.Segments.TryGetValue(id, out var leg) && circuited.Contains(leg) && !page.Contains(leg)) || junction.Points.Any(id => network.Nodes.TryGetValue(id, out var node) &&
                node.Segments.Where(s => circuited.Contains(s) && !junction.Legs.Contains(s.Id)).ToList() is { Count: > 0 } there && !there.Exists(page.Contains))))
                page.RemoveWhere(s => junction.Legs.Contains(s.Id));

        var strips = new List<List<TrackSegment>>();
        var seen = new HashSet<TrackSegment>();
        foreach (var first in page.OrderBy(s => s.Id))
        {
            if (!seen.Add(first))
                continue;
            var strip = new List<TrackSegment> { first };
            for (var k = 0; k < strip.Count; k++)
            {
                foreach (var node in (TrackNode[])[strip[k].From, strip[k].To])
                    strip.AddRange(node.Segments.Where(next => page.Contains(next) && seen.Add(next)));
                foreach (var id in crossed.GetValueOrDefault(strip[k].Id, []))
                    if (network.Segments.TryGetValue(id, out var over) && page.Contains(over) && seen.Add(over))
                        strip.Add(over);
            }

            if (strip.Exists(own.Contains))
                strips.Add(strip);
        }

        // (From the west, or the north.)
        double X(List<TrackSegment> strip) => strip.Average(s => s.From.X);
        double Z(List<TrackSegment> strip) => strip.Average(s => s.From.Z);
        return strips.Count < 2 ? strips : (strips.Max(X) - strips.Min(X)) * 2.0 >= strips.Max(Z) - strips.Min(Z) ? [.. strips.OrderBy(X)] : [.. strips.OrderBy(Z)];
    }

    /// How far off a line's main track a place is, and which side: found from points along it, each with the way the line runs there.
    private sealed class Course
    {
        private const double Cell = 100.0;
        private readonly Dictionary<(int, int), List<((double X, double Z) At, (double X, double Z) Way)>> _cells = [];

        public void Add(TrackSegment segment, bool forward)
        {
            var steps = (int)Math.Max(4.0, Math.Ceiling(segment.Part.Length / 15.0));
            for (var k = 0; k <= steps; k++)
            {
                var t = (double)k / steps;
                var (p, a, b) = (segment.Part.At(t), segment.Part.At(Math.Max(0.0, t - 0.05)), segment.Part.At(Math.Min(1.0, t + 0.05)));
                var way = forward ? (b.X - a.X, b.Z - a.Z) : (a.X - b.X, a.Z - b.Z);
                var cell = ((int)Math.Floor(p.X / Cell), (int)Math.Floor(p.Z / Cell));
                if (!_cells.TryGetValue(cell, out var list))
                    _cells[cell] = list = [];
                list.Add(((p.X, p.Z), way));
            }
        }

        /// How far off it a place is (metres): to its left, more than none; to its right, less.
        public double Offset((double X, double Z) p)
        {
            var (cx, cz) = ((int)Math.Floor(p.X / Cell), (int)Math.Floor(p.Z / Cell));
            for (var reach = 1; reach <= 512; reach *= 2)
            {
                var (best, offset) = (double.MaxValue, 0.0);
                void Try(List<((double X, double Z) At, (double X, double Z) Way)> list)
                {
                    foreach (var (q, (wx, wz)) in list)
                    {
                        var (ex, ez) = (p.X - q.X, p.Z - q.Z);
                        var d = ex * ex + ez * ez;
                        if (d >= best)
                            continue;
                        best = d;
                        // (Left of the way, as north's up: z runs south.)
                        offset = Math.Sign(wz * ex - wx * ez) * Math.Sqrt(d);
                    }
                }

                if ((2 * reach + 1) * (2 * reach + 1) > _cells.Count)
                {
                    foreach (var ((x, z), list) in _cells)
                        if (Math.Abs(x - cx) <= reach && Math.Abs(z - cz) <= reach)
                            Try(list);
                }
                else
                    for (var dz = -reach; dz <= reach; dz++)
                        for (var dx = -reach; dx <= reach; dx++)
                            if (_cells.TryGetValue((cx + dx, cz + dz), out var list))
                                Try(list);
                if (best < double.MaxValue)
                    return offset;
            }

            return 0.0;
        }
    }

    /// A line: a main track (its spine) and what runs along beside it, drawn straight across the page. Where each of its nodes is along
    /// the page (metres: At), and which way the track that came to it runs on from there (Runs: a segment, and its side of the node: 1
    /// right, -1 left). The first is the page's middle; another's put a way off above or below it (Before, After), changing sides where
    /// it crosses.
    private sealed class Route
    {
        public List<Chain> Spine = [], Chains = [];
        public Dictionary<TrackNode, double> At = [];
        public Dictionary<TrackNode, (TrackSegment Segment, int Side)> Runs = [];
        public Course Course = new();
        public int Before, After;
        public double? Crossing;

        public int BaseAt(double at) => Crossing is { } crossing && at > crossing ? After : Before;
    }

    private static int SideOf(Route route, TrackNode node, TrackSegment segment)
    {
        var (on, side) = route.Runs[node];
        return segment == on || !IsStraightOn(on, segment, node) ? side : -side;
    }

    /// A page's track cut into chains, from switch to switch (or the end).
    private static List<Chain> ChainsOf(List<TrackSegment> track, Func<TrackNode, IEnumerable<TrackSegment>> outOf, Func<TrackNode, int> degree)
    {
        var chains = new List<Chain>();
        var chained = new HashSet<TrackSegment>();
        foreach (var first in track)
        {
            if (!chained.Add(first))
                continue;
            var segments = new LinkedList<TrackSegment>();
            segments.AddLast(first);
            var (head, tail) = (first.From, first.To);
            foreach (var forward in (ReadOnlySpan<bool>)[false, true])
            {
                var (node, from) = forward ? (tail, first) : (head, first);
                while (degree(node) == 2 && outOf(node).FirstOrDefault(s => s != from) is { } next && chained.Add(next))
                {
                    if (forward)
                        segments.AddLast(next);
                    else
                        segments.AddFirst(next);
                    (node, from) = (TrackNetwork.Other(next, node), next);
                }

                if (forward)
                    tail = node;
                else
                    head = node;
            }

            var chain = new Chain { Segments = [.. segments], Start = head, End = tail, Length = segments.Sum(s => s.Part.Length) };
            chain.Nodes.Add(head);
            foreach (var segment in chain.Segments)
                chain.Nodes.Add(TrackNetwork.Other(segment, chain.Nodes[^1]));
            chains.Add(chain);
        }

        return chains;
    }

    /// The longest way through some chains, never turning back on itself at a switch, the straight way taken before a diverging one: the
    /// chains in order, each with whether it's gone along from its Start.
    private static List<(Chain Chain, bool Forward)> Longest(List<Chain> chains, TrackNetwork network, Func<TrackSegment, bool> own)
    {
        var at = new Dictionary<TrackNode, List<Chain>>();
        foreach (var chain in chains)
            foreach (var node in (ReadOnlySpan<TrackNode>)[chain.Start, chain.End])
            {
                if (!at.TryGetValue(node, out var list))
                    at[node] = list = [];
                if (!list.Contains(chain))
                    list.Add(chain);
            }

        double Legs(Chain chain) => LegCost * chain.Segments.Select(s => network.JunctionOfLeg(s)?.Id).OfType<int>().Distinct().Count();
        double Cost(Chain chain) => chain.Length + Legs(chain);
        var ends = at.Where(a => a.Value.Count == 1).Select(a => a.Key).ToList();
        if (ends.Count == 0)
            ends.Add(chains[0].Start);
        List<(Chain Chain, bool Forward)> best = [];
        var longest = double.MinValue;
        foreach (var start in ends)
        {
            var cost = new Dictionary<(Chain Chain, bool Forward), (double Cost, (Chain Chain, bool Forward)? Back)>();
            var queue = new PriorityQueue<((Chain Chain, bool Forward) Step, (Chain Chain, bool Forward)? Back, double Cost), double>();
            foreach (var chain in at[start])
                queue.Enqueue(((chain, chain.Start == start), null, Cost(chain)), Cost(chain));
            while (queue.TryDequeue(out var on, out _))
            {
                if (!cost.TryAdd(on.Step, (on.Cost, on.Back)))
                    continue;
                var (chain, forward) = on.Step;
                var (node, last) = forward ? (chain.End, chain.Segments[^1]) : (chain.Start, chain.Segments[0]);
                foreach (var next in at[node])
                    foreach (var ahead in (ReadOnlySpan<bool>)[true, false])
                        if (next != chain && (ahead ? next.Start : next.End) == node && IsStraightOn(last, ahead ? next.Segments[0] : next.Segments[^1], node))
                            queue.Enqueue(((next, ahead), on.Step, on.Cost + Cost(next)), on.Cost + Cost(next));
            }

            // (The nearest way to each end; the furthest of them.)
            foreach (var group in cost.GroupBy(c => c.Key.Forward ? c.Key.Chain.End : c.Key.Chain.Start))
            {
                var nearest = group.MinBy(c => c.Value.Cost);
                if (group.Key == start)
                    continue;
                var way = new List<(Chain Chain, bool Forward)>();
                for ((Chain Chain, bool Forward)? k = nearest.Key; k is { } here; k = cost[here].Back)
                    way.Add(here);
                way.Reverse();
                var far = way.Sum(w => w.Chain.Segments.Where(own).Sum(s => s.Part.Length) + w.Chain.Length * 0.01 - Legs(w.Chain));
                if (far <= longest || way.Select(w => w.Chain).Distinct().Count() != way.Count)
                    continue;
                (longest, best) = (far, way);
            }
        }

        if (best.Count == 0)
            best = [(chains.MaxBy(c => c.Length)!, true)];

        // (From the west, or, running more north and south, the north: the page's left.)
        var (a, b) = (best[0].Forward ? best[0].Chain.Start : best[0].Chain.End, best[^1].Forward ? best[^1].Chain.End : best[^1].Chain.Start);
        var (dx, dz) = (b.X - a.X, b.Z - a.Z);
        return (Math.Abs(dx) * 2.0 >= Math.Abs(dz) ? dx : dz) >= 0.0 ? best : [.. Enumerable.Reverse(best).Select(w => (w.Chain, !w.Forward))];
    }

    /// A line made of some chains: the longest way through them its spine, and those beside it all the way; where each node is along it,
    /// from its spine's start.
    private static Route RouteOf(List<Chain> chains, TrackNetwork network, Func<TrackSegment, bool> own)
    {
        var route = new Route();
        var at = 0.0;
        foreach (var (chain, forward) in Longest(chains, network, own))
        {
            route.Spine.Add(chain);
            List<TrackNode> nodes = forward ? chain.Nodes : [.. Enumerable.Reverse(chain.Nodes)];
            List<TrackSegment> segments = forward ? chain.Segments : [.. Enumerable.Reverse(chain.Segments)];
            route.At.TryAdd(nodes[0], at);
            route.Runs.TryAdd(nodes[0], (segments[0], 1));
            for (var k = 0; k < segments.Count; k++)
            {
                at += segments[k].Part.Length;
                route.At.TryAdd(nodes[k + 1], at);
                route.Runs.TryAdd(nodes[k + 1], (segments[k], -1));
                route.Course.Add(segments[k], segments[k].From == nodes[k]);
            }
        }

        route.Chains.AddRange(route.Spine);
        bool Near(TrackSegment segment)
        {
            foreach (var t in (ReadOnlySpan<double>)[0.1, 0.5, 0.9])
            {
                var p = segment.Part.At(t);
                if (Math.Abs(route.Course.Offset((p.X, p.Z))) > Beside)
                    return false;
            }

            return true;
        }

        var beside = chains.Where(c => !route.Spine.Contains(c) && c.Start != c.End && c.Segments.All(Near)).ToList();
        for (var grown = true; grown;)
        {
            grown = false;
            if (beside.Where(c => route.At.ContainsKey(c.Start) || route.At.ContainsKey(c.End)).MinBy(c => c.Length) is not { } chain)
                break;
            Carry(route, chain);
            route.Chains.Add(chain);
            beside.Remove(chain);
            grown = true;
        }

        return route;
    }

    /// A chain's nodes put along a line it's joined to, from the end that's on it already (between the two, if both are).
    private static void Carry(Route route, Chain chain)
    {
        var fromStart = route.At.ContainsKey(chain.Start);
        List<TrackNode> nodes = fromStart ? chain.Nodes : [.. Enumerable.Reverse(chain.Nodes)];
        List<TrackSegment> segments = fromStart ? chain.Segments : [.. Enumerable.Reverse(chain.Segments)];
        var side = SideOf(route, nodes[0], segments[0]);
        var start = route.At[nodes[0]];
        var both = route.At.TryGetValue(nodes[^1], out var end);
        var gone = 0.0;
        for (var k = 0; k < segments.Count; k++)
        {
            gone += segments[k].Part.Length;
            route.At.TryAdd(nodes[k + 1], both ? start + (end - start) * gone / chain.Length : start + side * gone);
            route.Runs.TryAdd(nodes[k + 1], (segments[k], -side));
        }
    }

    /// A line's lanes beside its spine: each chain, nearest the spine first, in the nearest lane on its side free where it runs. A short
    /// one from switch to switch (a crossover's) a slant, a short one to the end of the track a spur's stub.
    private static void Lanes(Route route, TrackNetwork network, Func<TrackNode, int> degree)
    {
        var crossed = network.Junctions.Values.Where(j => j.Kind == JunctionKind.Diamond).SelectMany(j => j.Crossing).ToHashSet();
        foreach (var chain in route.Chains.Where(c => !route.Spine.Contains(c)))
        {
            var middle = chain.Segments[chain.Segments.Count / 2].Part.At(0.5);
            chain.Offset = route.Course.Offset((middle.X, middle.Z));
            if (chain.Offset == 0.0)
                chain.Offset = 1.0;
            // (One with a control point's signal along it or at its end, or over a diamond, is no stub: it has a lane.)
            var attach = degree(chain.Start) == 1 ? chain.End : chain.Start;
            chain.Spur = (degree(chain.Start) == 1) != (degree(chain.End) == 1) && chain.Length < SpurMost &&
                         !chain.Nodes.Where(n => n != attach).Any(n => network.SignalsAt(n).Any(g => g.Kind == SignalKind.Controlled)) &&
                         !chain.Segments.Exists(s => crossed.Contains(s.Id));
            chain.Slant = degree(chain.Start) >= 3 && degree(chain.End) >= 3 && chain.Length < Slant && chain.Segments.Exists(network.IsLeg);
        }

        (double Low, double High) Span(Chain c) => (Math.Min(route.At[c.Start], route.At[c.End]), Math.Max(route.At[c.Start], route.At[c.End]));
        // (Two off the same switch's points on the same side, in the order they're in just off it: the one nearer the spine there first.)
        var laned = route.Chains.Where(c => !route.Spine.Contains(c) && !c.Slant && !c.Spur).OrderBy(c => Math.Abs(c.Offset)).ToList();
        double Near(Chain chain, TrackNode node)
        {
            var first = node == chain.Start ? chain.Segments[0] : chain.Segments[^1];
            var share = Math.Min(1.0, NearSwitch / first.Part.Length);
            var at = first.Part.At(first.From == node ? share : 1.0 - share);
            return Math.Abs(route.Course.Offset((at.X, at.Z)));
        }

        for (var i = 0; i < laned.Count; i++)
            for (var k = i + 1; k < laned.Count; k++)
            {
                var (a, b) = (laned[i], laned[k]);
                if (Math.Sign(a.Offset) != Math.Sign(b.Offset))
                    continue;
                var shared = (ReadOnlySpan<TrackNode>)[a.Start, a.End];
                foreach (var node in shared)
                    if ((node == b.Start || node == b.End) && network.JunctionAt(node) is { Kind: not JunctionKind.Diamond } && Near(b, node) < Near(a, node))
                    {
                        (laned[i], laned[k]) = (b, a);
                        break;
                    }
            }

        var placed = new List<Chain>();
        foreach (var chain in laned)
        {
            var side = Math.Sign(chain.Offset);
            var (low, high) = Span(chain);
            var lane = 1;
            while (placed.Exists(o => o.Lane == lane * side && Span(o) is var at && at.High - 1.0 > low && high - 1.0 > at.Low))
                lane++;
            chain.Lane = lane * side;
            placed.Add(chain);
        }
    }

    /// Where one chain crosses another on the level: how far along it, a share of its length.
    private static double? Cross(TrackNetwork network, Chain chain, Chain other)
    {
        foreach (var junction in network.Junctions.Values)
        {
            if (junction.Kind != JunctionKind.Diamond || !other.Segments.Exists(s => junction.Crossing.Contains(s.Id)))
                continue;
            var k = chain.Segments.FindIndex(s => junction.Crossing.Contains(s.Id));
            if (k < 0)
                continue;
            var over = chain.Segments[k];
            var share = over.Part.NearestShare(junction.At);
            return (chain.Segments.Take(k).Sum(s => s.Part.Length) + (over.From == chain.Nodes[k] ? share : 1.0 - share) * over.Part.Length) / chain.Length;
        }

        return null;
    }

    /// One page laid out from a place along the strip: its pieces, signals, switches and labels added. How long it is (board units).
    private double LayOut(TrackNetwork network, List<TrackSegment> line, Func<TrackSegment, string> nameOf, string name, Dictionary<(int From, int Signal), double> wider,
        Dictionary<int, int> moved)
    {
        const double start = 0.0;
        var circuited = line.ToHashSet();
        IEnumerable<TrackSegment> Out(TrackNode node) => node.Segments.Where(circuited.Contains);

        // (A controlled switch's points count as one's where one of their ways isn't on the page, a yard's.)
        int Degree(TrackNode node) => node.Segments.Count(circuited.Contains) is var count && count == 2 && network.JunctionAt(node) is { Controlled: true } junction && junction.Kind != JunctionKind.Diamond ? 3 : count;
        var chains = ChainsOf(line, Out, Degree);
        bool Own(TrackSegment segment) => nameOf(segment) == name;

        // (A switch's way a segment is, out of its points.)
        (int Junction, int Route)? WayAt(TrackNode node, TrackSegment segment)
        {
            if (network.JunctionAt(node) is not { } junction || junction.Kind == JunctionKind.Diamond)
                return null;
            foreach (var (id, route) in WaysOf(junction, node, Out(node)))
                if (id == segment.Id)
                    return (junction.Id, route);
            return null;
        }

        // (The lines: the longest way through and what's beside it; then through what's left joined together, and so on. A chain from one
        // to another, or back to its own, is a link.)
        var routes = new List<Route>();
        var routeOf = new Dictionary<TrackNode, Route>();
        var links = new List<Chain>();
        var crossings = new List<(Chain Chain, double Own, double Lane)>();
        var left = chains.ToHashSet();
        double Along(Route route, Chain chain, double share) => route.At[chain.Start] + (route.At[chain.End] - route.At[chain.Start]) * share;

        var (outUp, outDown) = (0, 0);
        while (left.Count > 0)
        {
            foreach (var chain in left.Where(c => routeOf.ContainsKey(c.Start) && routeOf.ContainsKey(c.End)).ToList())
            {
                links.Add(chain);
                left.Remove(chain);
            }

            if (left.Count == 0)
                break;
            // (What's left joined together, the most track first; not counting what it joins on to.)
            var part = new List<Chain>();
            var seen = new HashSet<Chain>();
            foreach (var first in left.OrderBy(c => c.Segments[0].Id))
            {
                if (!seen.Add(first))
                    continue;
                var joined = new List<Chain> { first };
                for (var k = 0; k < joined.Count; k++)
                    foreach (var node in (TrackNode[])[joined[k].Start, joined[k].End])
                        if (!routeOf.ContainsKey(node))
                            joined.AddRange(left.Where(o => (o.Start == node || o.End == node) && seen.Add(o)));
                if (joined.Sum(c => c.Length) > part.Sum(c => c.Length))
                    part = joined;
            }

            var joins = part.Where(c => routeOf.ContainsKey(c.Start) || routeOf.ContainsKey(c.End)).ToList();
            var own = part.Except(joins).ToList();
            var alone = own.Count == 0;
            var route = RouteOf(alone ? part : own, network, routes.Count == 0 ? Own : _ => true);
            if (routes.Count > 0)
                Put(route, alone, joins);
            route.Chains.ForEach(c => left.Remove(c));
            Lanes(route, network, Degree);
            var lanes = route.Chains.Where(c => !c.Slant && !c.Spur).Select(c => c.Lane).ToList();
            if (routes.Count > 0)
            {
                // (A link to it that turns back round: which side its end here's on, that end's own lane and the other end's.)
                var turns = new List<(int Side, int Lane, int Other)>();
                int OwnLane(Route of, TrackNode node) => of.Chains.Where(c => !c.Slant && !c.Spur && (c.Start == node || c.End == node)).Select(c => c.Lane).MinBy(Math.Abs);
                foreach (var chain in alone ? [] : joins)
                {
                    var (from, to, here, there) = routeOf.ContainsKey(chain.Start) ? (chain.Start, chain.End, chain.Segments[0], chain.Segments[^1])
                        : (chain.End, chain.Start, chain.Segments[^1], chain.Segments[0]);
                    var other = routeOf[from];
                    if (route.At.TryGetValue(to, out var at) && SideOf(route, to, there) == SideOf(other, from, here))
                        turns.Add((Math.Sign(route.BaseAt(at)), OwnLane(route, to), other.BaseAt(other.At[from]) + OwnLane(other, from)));
                }

                // (Clear of everything out on its side, with a lane's gap, its own inner tracks counted.)
                int Clear(int side)
                {
                    var (inner, outer) = side > 0 ? (-lanes.Min(), lanes.Max()) : (lanes.Max(), -lanes.Min());
                    var clear = (side > 0 ? outUp : outDown) + 2 + inner;
                    // (Far enough off for a link that turns back to go straight up between its slants.)
                    foreach (var turn in turns.Where(t => t.Side == side))
                        clear = Math.Max(clear, TurnLanes + side * (turn.Other - turn.Lane));
                    if (side > 0)
                        outUp = clear + outer;
                    else
                        outDown = clear + outer;
                    return side * clear;
                }

                if (route.Before == route.After)
                    route.Before = route.After = Clear(route.Before);
                else
                    (route.Before, route.After) = (Clear(route.Before), Clear(route.After));
            }
            else
                (outUp, outDown) = (lanes.Max(), -lanes.Min());

            foreach (var node in route.At.Keys)
                routeOf.TryAdd(node, route);
            if (route.Crossing is not null)
                foreach (var chain in route.Chains)
                    foreach (var other in routes)
                        foreach (var crossed in other.Chains)
                            if (Cross(network, chain, crossed) is { } share && Cross(network, crossed, chain) is { } there)
                                crossings.Add((chain, Along(other, crossed, there), other.BaseAt(Along(other, crossed, there)) + crossed.Lane));
            routes.Add(route);
        }

        // (Another line put along the page: over where it crosses one that's placed, else from where it joins on; the way round that most of
        // what joins it on runs the way it should; and on the side of that line it is.)
        void Put(Route route, bool alone, List<Chain> joins)
        {
            (Route Route, double There, double Own, Chain Chain)? over = null;
            foreach (var chain in route.Spine)
                foreach (var other in routes)
                    foreach (var crossed in other.Chains)
                        if (over is null && Cross(network, chain, crossed) is { } share && Cross(network, crossed, chain) is { } there)
                            over = (other, Along(other, crossed, there), Along(route, chain, share), chain);

            // (Each link: where it's on from, and which way it'd have to run.)
            var ties = new List<(TrackNode Own, double OwnAt, int OwnSide, Route Other, double At, int Side, double Length)>();
            foreach (var chain in joins)
            {
                var (from, to, here, there) = routeOf.ContainsKey(chain.Start) ? (chain.Start, chain.End, chain.Segments[0], chain.Segments[^1])
                    : (chain.End, chain.Start, chain.Segments[^1], chain.Segments[0]);
                var other = routeOf[from];
                if (alone && route.At.TryGetValue(from, out var fromAt))
                    ties.Add((from, fromAt, -SideOf(route, from, here), other, other.At[from], SideOf(other, from, here), 0.0));
                else if (!alone && route.At.TryGetValue(to, out var toAt))
                    ties.Add((to, toAt, SideOf(route, to, there), other, other.At[from], SideOf(other, from, here), chain.Length));
            }

            var turn = ties.Sum(t => -t.Side * t.OwnSide) < 0 ? -1 : 1;
            var shift = 0.0;
            if (over is { } crossing)
                shift = crossing.There - turn * crossing.Own;
            else if (ties.Where(t => t.Side == -turn * t.OwnSide).ToList() is { Count: > 0 } right)
                shift = right.Average(t => t.At + t.Side * t.Length - turn * t.OwnAt);
            else if (ties.Count > 0)
                shift = ties[0].At - turn * ties[0].OwnAt;
            foreach (var node in route.At.Keys.ToList())
            {
                route.At[node] = shift + turn * route.At[node];
                var (segment, side) = route.Runs[node];
                route.Runs[node] = (segment, side * turn);
            }

            if (turn < 0)
            {
                route.Course = new Course();
                foreach (var segment in route.Spine.SelectMany(c => c.Segments))
                    route.Course.Add(segment, route.At[segment.From] <= route.At[segment.To]);
            }

            int Side(Route beside, TrackNode node) => beside.Course.Offset((node.X, node.Z)) < 0.0 ? -1 : 1;
            if (over is { } across)
            {
                var (a, b) = route.At[across.Chain.Start] <= route.At[across.Chain.End] ? (across.Chain.Start, across.Chain.End) : (across.Chain.End, across.Chain.Start);
                (route.Before, route.After) = (Side(across.Route, a), Side(across.Route, b));
                if (across.Route.BaseAt(across.There) is var out_ && out_ != 0)
                    route.Before = route.After = Math.Sign(out_);
                else if (route.Before != route.After)
                    route.Crossing = across.There;
                return;
            }

            route.Before = route.After = 1;
            if (ties.Count == 0)
                return;
            var tie = ties[0];
            var far = alone ? route.At.Keys.MaxBy(n => Math.Abs(tie.Other.Course.Offset((n.X, n.Z))))! : tie.Own;
            route.Before = route.After = tie.Other.BaseAt(tie.At) is var off && off != 0 ? Math.Sign(off) : Side(tie.Other, far);
        }

        // (Single tracks that cross the same line on diamonds side by side, each its own line: the one that crosses first nearest that line
        // on the side it comes from, and furthest on the side it goes to, so none crosses another.)
        var abreast = routes.Where(r => r.Crossing is not null && r.Before != r.After && r.Chains.TrueForAll(c => c.Slant || c.Spur || c.Lane == 0)).ToList();
        foreach (var group in abreast.GroupBy(r => (r.Before > 0, r.After > 0)))
        {
            var sorted = group.OrderBy(r => r.Crossing!.Value).ToList();
            for (var k = 0; k < sorted.Count;)
            {
                var n = k + 1;
                while (n < sorted.Count && sorted[n].Crossing!.Value - sorted[n - 1].Crossing!.Value < Abreast)
                    n++;
                var run = sorted.GetRange(k, n - k);
                var befores = run.Select(r => r.Before).OrderBy(Math.Abs).ToList();
                var afters = run.Select(r => r.After).OrderBy(Math.Abs).ToList();
                for (var i = 0; i < run.Count; i++)
                    (run[i].Before, run[i].After) = (befores[i], afters[run.Count - 1 - i]);
                k = n;
            }
        }

        // (Each node's lane: the one nearest its line's spine of the chains it ends.)
        var laneOf = new Dictionary<TrackNode, int>();
        foreach (var route in routes)
        {
            var own = new Dictionary<TrackNode, int>();
            foreach (var chain in route.Chains.Where(c => !c.Slant && !c.Spur))
                foreach (var node in (ReadOnlySpan<TrackNode>)[chain.Start, chain.End])
                    if (!own.TryGetValue(node, out var known) || Math.Abs(chain.Lane) < Math.Abs(known))
                        own[node] = chain.Lane;
            foreach (var node in route.At.Keys)
                if (routeOf[node] == route)
                    laneOf[node] = route.BaseAt(route.At[node]) + own.GetValueOrDefault(node);
        }

        int NodeLane(TrackNode node) => laneOf.GetValueOrDefault(node);
        foreach (var route in routes)
            foreach (var chain in route.Chains)
                chain.Lane += route.BaseAt((route.At[chain.Start] + route.At[chain.End]) * 0.5);

        // (The leads: off straight on from a switch, where all else there slants off it, to an end: on in the lane they're off.)
        var leads = new List<(Chain Chain, TrackNode Off, TrackNode End)>();
        foreach (var chain in chains)
        {
            if (chain.Slant || links.Contains(chain) || crossings.Exists(c => c.Chain == chain) || (Degree(chain.Start) == 1) == (Degree(chain.End) == 1))
                continue;
            var (off, end) = Degree(chain.End) == 1 ? (chain.Start, chain.End) : (chain.End, chain.Start);
            if (WayAt(off, off == chain.Start ? chain.Segments[0] : chain.Segments[^1]) is not { Route: 0 } way || network.Junctions[way.Junction].Kind == JunctionKind.Wye ||
                routes[0].Spine.Contains(chain) || NodeLane(off) == 0 || chains.Count(c => c != chain && !c.Slant && (c.Start == off || c.End == off)) != 1)
                continue;
            (chain.Spur, chain.Lane, laneOf[end]) = (false, NodeLane(off), NodeLane(off));
            leads.Add((chain, off, end));
        }

        // (The links: in the lane of whichever of its ends is further out, a lane in from it if there's track along there already; or,
        // both its ends running off the same way, turning back round between them.)
        var turned = new HashSet<Chain>();
        foreach (var chain in links)
        {
            var (one, two) = (routeOf[chain.Start], routeOf[chain.End]);
            var (sideA, sideB) = (SideOf(one, chain.Start, chain.Segments[0]), SideOf(two, chain.End, chain.Segments[^1]));
            if (sideA == sideB && chain.Start != chain.End)
                turned.Add(chain);
            var (la, lb) = (NodeLane(chain.Start), NodeLane(chain.End));
            var (outer, side) = Math.Abs(la) >= Math.Abs(lb) ? (chain.Start, sideA) : (chain.End, sideB);
            chain.Lane = NodeLane(outer);
            var taken = routes.SelectMany(r => r.Chains).Any(c => !crossings.Exists(x => x.Chain == c) && !c.Slant && !c.Spur && (c.Start == outer || c.End == outer) &&
                c.Lane == chain.Lane && SideOf(routeOf[outer], outer, c.Start == outer ? c.Segments[0] : c.Segments[^1]) == side);
            var across = crossings.Exists(x => (x.Chain.Start == outer || x.Chain.End == outer) && SideOf(routeOf[outer], outer, x.Chain.Start == outer ? x.Chain.Segments[0] : x.Chain.Segments[^1]) == side);
            if (across && chain.Lane != 0)
                chain.Lane += Math.Sign(chain.Lane);
            else if (la != lb && taken)
                chain.Lane -= Math.Sign(chain.Lane);
            else if (la == lb && one == two)
                chain.Lane += chain.Lane >= 0 ? 1 : -1;
        }

        // (Those put in a lane: Untangled.)
        static int KeyOf(Chain chain) => chain.Segments.Min(s => s.Id);
        bool Movable(Chain chain) => !chain.Spur && !chain.Slant && !turned.Contains(chain) && !crossings.Exists(c => c.Chain == chain) && !routes[0].Spine.Contains(chain) &&
                                     ((Degree(chain.Start) == 1) != (Degree(chain.End) == 1) || links.Contains(chain));
        foreach (var chain in chains)
            if (moved.TryGetValue(KeyOf(chain), out var given) && Movable(chain))
            {
                chain.Lane = given;
                foreach (var node in (ReadOnlySpan<TrackNode>)[chain.Start, chain.End])
                    if (Degree(node) == 1)
                        laneOf[node] = given;
            }

        // (The places that matter, squeezed: switches, ends, joints, signals, where lines cross.)
        var spurNodes = chains.Where(c => c.Spur).SelectMany(c => c.Nodes).Where(n => Degree(n) <= 2).ToHashSet();
        var linkAt = new Dictionary<TrackNode, double>();
        foreach (var chain in links)
        {
            var (from, to) = (routeOf[chain.Start].At[chain.Start], routeOf[chain.End].At[chain.End]);
            var gone = 0.0;
            for (var k = 0; k + 1 < chain.Segments.Count; k++)
            {
                gone += chain.Segments[k].Part.Length;
                linkAt[chain.Nodes[k + 1]] = from + (to - from) * gone / chain.Length;
            }
        }

        double Raw(TrackNode node) => routeOf.TryGetValue(node, out var route) ? route.At[node] : linkAt.GetValueOrDefault(node);
        bool Switched(TrackNode node) => Degree(node) > 2;
        bool Stops(TrackNode node) => Degree(node) != 2 || node.CircuitJoint || network.SignalsAt(node).Any();

        // (Each place's mark: joints abreast on tracks beside each other, one.)
        var chainsAt = new Dictionary<TrackNode, List<Chain>>();
        foreach (var chain in chains)
            foreach (var node in chain.Nodes.Distinct())
            {
                if (!chainsAt.TryGetValue(node, out var list))
                    chainsAt[node] = list = [];
                list.Add(chain);
            }

        var marks = new List<(double Raw, double Board)>();
        var held = new List<List<TrackNode>>();
        var markOf = new Dictionary<TrackNode, int>();
        var keys = chains.SelectMany(c => c.Nodes).Distinct().Where(n => !spurNodes.Contains(n) && Stops(n) && !leads.Exists(l => l.End == n)).Select(n => (Raw: Raw(n), Node: (TrackNode?)n)).ToList();
        keys.AddRange(crossings.Select(c => (c.Own, (TrackNode?)null)));
        var crossedAt = new Dictionary<double, int>();
        foreach (var (raw, node) in keys.OrderBy(k => k.Raw).ThenBy(k => k.Node?.Id ?? 0))
        {
            var into = -1;
            if (node is not null)
                for (var k = marks.Count - 1; k >= 0 && raw - marks[k].Raw < Abreast; k--)
                {
                    // (Never past another on its own track.)
                    if (held[k].Exists(o => chainsAt[o].Intersect(chainsAt[node]).Any()))
                        break;
                    if (held[k].Count > 0 && held[k].TrueForAll(o => Switched(o) == Switched(node)) && raw - marks[k].Raw < (Switched(node) ? Same : Abreast))
                    {
                        into = k;
                        break;
                    }
                }

            if (into < 0)
            {
                into = marks.Count;
                marks.Add((raw, 0.0));
                held.Add([]);
            }

            if (node is null)
                crossedAt[raw] = into;
            else
            {
                held[into].Add(node);
                markOf[node] = into;
            }
        }

        // (A link that turns back has its ends one over the other, where neither'd pass another on its own track.)
        foreach (var chain in turned)
        {
            if (!markOf.TryGetValue(chain.Start, out var first) || !markOf.TryGetValue(chain.End, out var second) || first == second)
                continue;
            foreach (var (node, from, into) in ((TrackNode, int, int)[])[(chain.End, second, first), (chain.Start, first, second)])
            {
                var between = Enumerable.Range(Math.Min(from, into), Math.Abs(from - into) + 1).SelectMany(k => held[k]).Where(o => o != node);
                if (between.Any(o => chainsAt[o].Intersect(chainsAt[node]).Any(c => c != chain)))
                    continue;
                held[from].Remove(node);
                held[into].Add(node);
                markOf[node] = into;
                break;
            }
        }

        // (Room between each two places along a chain: a block's between joints; its slants'.)
        var rooms = new List<(int From, int To, double Units)>();
        void Room(int i, int j, double units)
        {
            if (i != j)
                rooms.Add((Math.Min(i, j), Math.Max(i, j), units));
        }

        // (Where a chain's slants go: off its ends, or, where it runs on straight from a switch, past the joint there.)
        (List<TrackNode> Along, int From, int To) Slopes(Chain chain)
        {
            var along = chain.Nodes.Where(markOf.ContainsKey).ToList();
            bool Leaves(TrackNode node, TrackSegment segment) => WayAt(node, segment) is { } way && (way.Route != 0 || network.Junctions[way.Junction].Kind == JunctionKind.Wye);
            var from = along.Count > 2 && Degree(chain.Start) > 2 && NodeLane(chain.Start) != chain.Lane && !Leaves(chain.Start, chain.Segments[0]) ? 1 : 0;
            var to = along.Count > 2 && Degree(chain.End) > 2 && NodeLane(chain.End) != chain.Lane && !Leaves(chain.End, chain.Segments[^1]) ? along.Count - 2 : along.Count - 1;
            return from < to ? (along, from, to) : (along, 0, along.Count - 1);
        }

        // (Past a joint, a slant's a short straight off it.)
        (double From, double To) Straights(Chain chain, List<TrackNode> along, int from, int to) =>
            (from > 0 && NodeLane(chain.Start) != chain.Lane ? Inset : 0.0, to < along.Count - 1 && NodeLane(chain.End) != chain.Lane ? Inset : 0.0);

        bool Turns(TrackNode node) => turned.Any(t => t.Start == node || t.End == node);
        foreach (var chain in chains.Where(c => !c.Spur && !turned.Contains(c)))
        {
            var (la, lb) = (NodeLane(chain.Start), NodeLane(chain.End));
            var (along, slopeFrom, slopeTo) = Slopes(chain);
            var (straightFrom, straightTo) = Straights(chain, along, slopeFrom, slopeTo);
            var over = crossings.Where(c => c.Chain == chain).OrderBy(c => c.Own).ToList();
            if (over.Count > 0)
            {
                // (And for the joints on the level either side.)
                int Between(TrackNode end, double own) => along.Count(n => n != chain.Start && n != chain.End && (Raw(n) < own) == (Raw(end) < own));
                foreach (var crossing in over)
                {
                    Room(markOf[chain.Start], crossedAt[crossing.Own], Corner + Inset * (1 + Between(chain.Start, crossing.Own)));
                    Room(crossedAt[crossing.Own], markOf[chain.End], Corner + Inset * (1 + Between(chain.End, crossing.Own)));
                }

                continue;
            }

            for (var k = 1; k < along.Count; k++)
            {
                var (p, q) = (along[k - 1], along[k]);
                var units = Switched(p) || Switched(q) ? Inset : Block;
                if (chain.Slant)
                    units = Math.Abs(la - lb) / (double)(along.Count - 1);
                else
                    units += (k == slopeFrom + 1 ? Math.Abs(la - chain.Lane) + straightFrom : 0) + (k == slopeTo ? Math.Abs(lb - chain.Lane) + straightTo : 0);
                Room(markOf[p], markOf[q], units);
            }

            // (Its slants clear of what goes straight up or down between its ends, across the lanes they do.)
            foreach (var crossing in crossings)
            {
                var at = crossedAt[crossing.Own];
                var (ma, mb) = (markOf[along[slopeFrom]], markOf[along[slopeTo]]);
                if (chain.Slant || at <= Math.Min(ma, mb) || at >= Math.Max(ma, mb))
                    continue;
                var (up, down) = (NodeLane(crossing.Chain.Start), NodeLane(crossing.Chain.End));
                foreach (var (mark, lane, straight) in (ReadOnlySpan<(int, int, double)>)[(ma, la, straightFrom), (mb, lb, straightTo)])
                    if (lane != chain.Lane && Math.Max(Math.Min(up, down), Math.Min(lane, chain.Lane)) < Math.Min(Math.Max(up, down), Math.Max(lane, chain.Lane)))
                        Room(mark, at, Math.Abs(lane - chain.Lane) + Corner + straight);
            }
        }

        // (A place's mark: a node's, by its id; a diamond's, below nought, by which it is.)
        int MarkAt(int place) => place < 0 ? crossedAt[crossings[-1 - place].Own] : network.Nodes.TryGetValue(place, out var node) && markOf.TryGetValue(node, out var k) ? k : -1;
        foreach (var ((from, to), units) in wider)
            if (MarkAt(from) is >= 0 and var i && MarkAt(to) is >= 0 and var j)
                Room(i, j, units);

        for (var k = 1; k < marks.Count; k++)
        {
            var place = marks[k - 1].Board + (held[k].Count == 0 || held[k - 1].Count == 0 ? Inset : LeastGap);
            foreach (var room in rooms.Where(r => r.To == k))
                place = Math.Max(place, marks[room.From].Board + room.Units);
            marks[k] = (marks[k].Raw, Math.Ceiling(place * 4.0 - 1e-6) / 4.0);
        }

        double Board(double raw)
        {
            if (marks.Count == 0)
                return start;
            if (raw <= marks[0].Raw)
                return start + marks[0].Board;
            var (lo, hi) = (0, marks.Count - 1);
            if (raw >= marks[hi].Raw)
                return start + marks[hi].Board;
            while (hi - lo > 1)
            {
                var mid = (lo + hi) / 2;
                if (marks[mid].Raw <= raw)
                    lo = mid;
                else
                    hi = mid;
            }

            var share = (raw - marks[lo].Raw) / Math.Max(marks[hi].Raw - marks[lo].Raw, 1e-6);
            return start + marks[lo].Board + share * (marks[hi].Board - marks[lo].Board);
        }

        var put = new Dictionary<TrackNode, float>();
        float X(TrackNode node) => put.TryGetValue(node, out var x) ? x : markOf.TryGetValue(node, out var k) ? (float)(start + marks[k].Board) : (float)Board(Raw(node));

        // (A lead's end a block past its last joint, the way its switch faces.)
        foreach (var (chain, off, end) in leads)
        {
            var side = routeOf.TryGetValue(off, out var along) && along.At.ContainsKey(off) ? SideOf(along, off, off == chain.Start ? chain.Segments[0] : chain.Segments[^1]) : 1;
            var last = off == chain.Start ? chain.Nodes.Last(markOf.ContainsKey) : chain.Nodes.First(markOf.ContainsKey);
            put[end] = X(last) + side * (float)Block;
        }

        // (A crossover at 45°, in the middle of the room it has.)
        foreach (var chain in chains.Where(c => c.Slant && !c.Spur))
        {
            var (xa, xb) = (X(chain.Start), X(chain.End));
            var wide = Math.Abs(NodeLane(chain.Start) - NodeLane(chain.End));
            if (wide == 0 || Math.Abs(xb - xa) <= wide || put.ContainsKey(chain.Start) || put.ContainsKey(chain.End))
                continue;
            var from = MathF.Floor((xa + xb - wide) * 0.5f * 4f + 0.5f) / 4f;
            (put[chain.Start], put[chain.End]) = xa < xb ? (from, from + wide) : (from + wide, from);
        }

        // (Each chain's pieces: straight in its lane, slanting to its ends' lanes. Spurs last, clear of the rest.)
        var slantsFrom = new Dictionary<int, List<int>>();
        foreach (var chain in chains.OrderBy(c => c.Spur))
        {
            var (xa, xb) = (X(chain.Start), X(chain.End));
            var (la, lb) = (NodeLane(chain.Start), NodeLane(chain.End));
            var xs = chain.Nodes.Select(X).ToList();
            var over = crossings.Where(c => c.Chain == chain).ToList();

            // (Between two places: by how far along it they are.)
            var fixedAt = Enumerable.Range(0, xs.Count).Where(i => i == 0 || i == xs.Count - 1 || markOf.ContainsKey(chain.Nodes[i])).ToList();
            for (var k = 1; k < fixedAt.Count; k++)
            {
                var (from, to, gone) = (fixedAt[k - 1], fixedAt[k], 0.0);
                var all = Enumerable.Range(from, to - from).Sum(i => chain.Segments[i].Part.Length);
                for (var i = from + 1; i < to; i++)
                {
                    gone += chain.Segments[i - 1].Part.Length;
                    xs[i] = xs[from] + (xs[to] - xs[from]) * (float)(gone / all);
                }
            }

            float2[] path;
            float2[]? stub = null;
            if (chain.Spur)
            {
                // (From its switch, so far along as its share of the stub's length, the way it runs.)
                var attachAtStart = Degree(chain.Start) != 1;
                var (attach, end) = attachAtStart ? (chain.Start, chain.End) : (chain.End, chain.Start);
                var dir = Raw(end) >= Raw(attach) ? 1f : -1f;
                var x0 = X(attach);
                var gone = 0.0;
                var cumulative = new List<double> { 0.0 };
                foreach (var segment in chain.Segments)
                    cumulative.Add(gone += segment.Part.Length);
                xs = [.. cumulative.Select(c => x0 + dir * SpurLength * (float)(attachAtStart ? c / gone : (gone - c) / gone))];
                var lane = NodeLane(attach);
                chain.Lane = lane + (chain.Offset >= 0.0 ? 1 : -1);
                (xa, xb, la, lb) = attachAtStart ? (x0, x0 + dir * SpurLength, lane, chain.Lane) : (x0 + dir * SpurLength, x0, chain.Lane, lane);
                // (In the lane beside, if it's clear along there; else short of it.)
                float2 Tip(float far) => new(x0 + dir * far, lane + Math.Sign(chain.Lane - lane) * far);
                bool Over(float2 a, float2 b) => Pieces.Exists(p => Enumerable.Range(1, p.Points.Length - 1).Any(i => Near(a, b, p.Points[i - 1], p.Points[i]) < SignalClear));
                if (Over(Tip(StubShort), Tip(1f)) || Over(Tip(1f), new float2(x0 + dir * SpurLength, chain.Lane)))
                {
                    var far = Over(Tip(StubShort), Tip(StubShort)) ? StubShort * 0.5f : StubShort;
                    xs = [.. xs.Select(x => x0 + (x - x0) * far / SpurLength)];
                    stub = [new float2(x0, lane), Tip(far)];
                    if (!attachAtStart)
                        Array.Reverse(stub);
                }
            }

            if (stub is not null)
                path = stub;
            else if (chain.Slant)
                path = [new float2(xa, la), new float2(xb, lb)];
            else if (turned.Contains(chain))
            {
                // (Off one end the way it runs, over, and back to the other.)
                var side = SideOf(routeOf[chain.Start], chain.Start, chain.Segments[0]);
                var toward = Math.Sign(lb - la);
                var back = Math.Abs(xa + side - xb);
                path = side * (xa + side - xb) > 0f && back <= Math.Abs(lb - la) - 1f
                    ? [new float2(xa, la), new float2(xa + side, la + toward), new float2(xa + side, lb - toward * back), new float2(xb, lb)]
                    : Math.Abs(lb - la) >= 2
                    ? [new float2(xa, la), new float2(xa + side, la + toward), new float2(xb + side, lb - toward), new float2(xb, lb)]
                    : [new float2(xa, la), new float2((side > 0 ? Math.Max(xa, xb) : Math.Min(xa, xb)) + side, (la + lb) * 0.5f), new float2(xb, lb)];
            }
            else if (over.Count > 0)
            {
                var flip = xb < xa;
                var (x0, y0, x1, y1, first, last) = flip ? (xb, lb, xa, la, chain.End, chain.Start) : (xa, la, xb, lb, chain.Start, chain.End);
                var middle = (float)over.Average(c => start + marks[crossedAt[c.Own]].Board);
                var lane = (float)over.Average(c => c.Lane);
                // (Up to it, straight across at a right angle, and away: 45° at the corners.)
                var (upA, upB) = (Math.Sign(lane - y0), Math.Sign(y1 - lane));
                var corner = (float)Corner;
                List<float2> points = upA != 0 && upA == upB
                    ? [new float2(x0, y0), new float2(middle - corner, y0), new float2(middle, y0 + upA * corner), new float2(middle, y1 - upB * corner),
                        new float2(middle + corner, y1), new float2(x1, y1)]
                    : [new float2(x0, y0), new float2(middle - Math.Abs(lane - y0), y0), new float2(middle, lane), new float2(middle + Math.Abs(y1 - lane), y1), new float2(x1, y1)];
                if (flip)
                    points.Reverse();
                path = [.. points];
            }
            else
            {
                var (along, slopeFrom, slopeTo) = Slopes(chain);
                var (straightFrom, straightTo) = Straights(chain, along, slopeFrom, slopeTo);
                var way = xb >= xa ? 1f : -1f;
                var (sa, sb) = (slopeFrom > 0 ? X(along[slopeFrom]) : xa, slopeTo < along.Count - 1 ? X(along[slopeTo]) : xb);
                (sa, sb) = (sa + way * (float)straightFrom, sb - way * (float)straightTo);
                var span = Math.Abs(sb - sa);
                var (da, db) = ((float)Math.Abs(chain.Lane - la), (float)Math.Abs(chain.Lane - lb));
                if (da + db > span && da + db > 0f)
                {
                    var scale = span / (da + db);
                    (da, db) = (da * scale, db * scale);
                }

                path = [new float2(xa, la), new float2(sa, la), new float2(sa + way * da, chain.Lane), new float2(sb - way * db, chain.Lane), new float2(sb, lb), new float2(xb, lb)];
            }

            // (Where its slants go from.)
            var slants = new List<int> { chain.Start.Id, chain.End.Id };
            if (over.Count > 0)
                slants.AddRange(over.Select(c => -1 - crossings.IndexOf(c)));
            else if (!chain.Spur && !chain.Slant && Slopes(chain) is var (on, one, two) && on.Count > 0)
                slants.AddRange([on[one].Id, on[two].Id]);
            foreach (var segment in chain.Segments)
                slantsFrom[segment.Id] = slants;

            // (Its segments along it: by where their nodes are, or, not all the one way, by their share of its length.)
            var rising = path[^1].X >= path[0].X;
            var monotonic = !turned.Contains(chain) && over.Count == 0 && Math.Abs(path[^1].X - path[0].X) > 1e-3f &&
                            Enumerable.Range(1, xs.Count - 1).All(i => rising ? xs[i] >= xs[i - 1] - 1e-4f : xs[i] <= xs[i - 1] + 1e-4f);
            var run = new List<(int Segment, float2[] Points)>();
            var shares = new List<float> { 0f };
            var walked = 0.0;
            foreach (var segment in chain.Segments)
                shares.Add((float)((walked += segment.Part.Length) / chain.Length));

            // (Over a diamond: its joints on the level either side.)
            if (over.Count > 0)
            {
                var total = Enumerable.Range(1, path.Length - 1).Sum(i => Long(path[i - 1], path[i]));
                var (first, last) = (Long(path[0], path[1]) / total, Long(path[^2], path[^1]) / total);
                var own = over.Average(c => c.Own);
                var sides = fixedAt.Where(i => i > 0 && i < xs.Count - 1).ToLookup(i => (Raw(chain.Nodes[i]) < own) == (Raw(chain.Start) < own));
                var (near, far) = (sides[true].ToList(), sides[false].ToList());
                for (var k = 0; k < near.Count; k++)
                    shares[near[k]] = first * (k + 1) / (near.Count + 1);
                for (var k = 0; k < far.Count; k++)
                    shares[far[k]] = 1f - last * (far.Count - k) / (far.Count + 1);
                for (var k = 1; k < fixedAt.Count; k++)
                {
                    var (from, to, gone) = (fixedAt[k - 1], fixedAt[k], 0.0);
                    var all = Enumerable.Range(from, to - from).Sum(i => chain.Segments[i].Part.Length);
                    for (var i = from + 1; i < to; i++)
                    {
                        gone += chain.Segments[i - 1].Part.Length;
                        shares[i] = shares[from] + (shares[to] - shares[from]) * (float)(gone / all);
                    }
                }
            }

            for (var i = 0; i < chain.Segments.Count; i++)
            {
                var segment = chain.Segments[i];
                var points = monotonic ? Clip(path, xs[i], xs[i + 1]) : Share(path, shares[i], shares[i + 1]);

                run.Add((segment.Id, [.. points]));

                // (In order from the segment's From.)
                if (chain.Nodes[i] != segment.From)
                    Array.Reverse(points);
                bool Joint(TrackNode node) => node.CircuitJoint || Degree(node) == 1;
                var piece = new Piece(segment.Id, CircuitOf[segment.Id], points, Joint(segment.From), Joint(segment.To));
                Pieces.Add(piece);
                BySegment[segment.Id] = piece;
                LaneLow = Math.Min(LaneLow, (int)Math.Floor(points.Min(p => p.Y)));
                LaneHigh = Math.Max(LaneHigh, (int)Math.Ceiling(points.Max(p => p.Y)));
            }

            _runs.Add((run, chain.Slant, WayAt(chain.Start, chain.Segments[0]), WayAt(chain.End, chain.Segments[^1])));
        }

        // (The control point signals.)
        var lineNodes = line.SelectMany(s => (TrackNode[])[s.From, s.To]).ToHashSet();
        foreach (var node in lineNodes)
            foreach (var signal in network.SignalsAt(node))
            {
                if (signal.Kind != SignalKind.Controlled || network.FacingSegment(signal) is not { } onto || !circuited.Contains(onto) || !BySegment.TryGetValue(onto.Id, out var piece))
                    continue;
                var (here, there) = onto.From == node ? (piece.Points[0], piece.Points[^1]) : (piece.Points[^1], piece.Points[0]);
                Signals.Add(new SignalMark(signal.Id, node.Id, here.X, here.Y, there.X >= here.X));
            }

        // (The signals track runs over: the nearest place it slants from, to be further off.)
        foreach (var signal in Signals)
        {
            var (x, y) = (Snap(signal.X), signal.Lane + (signal.East ? -SignalOff : SignalOff));
            var head = new float2(x + (signal.East ? SignalLong : -SignalLong), y);
            if (MarkAt(signal.Joint) is not (>= 0 and var at))
                continue;
            foreach (var piece in Pieces)
            {
                if (!Enumerable.Range(1, piece.Points.Length - 1).Any(i => Near(new float2(x, y), head, piece.Points[i - 1], piece.Points[i]) < SignalClear))
                    continue;
                var from = slantsFrom[piece.Segment].Where(p => MarkAt(p) is >= 0 and var m && m != at).OrderBy(p => Math.Abs(marks[MarkAt(p)].Board - marks[at].Board)).ToList();
                if (from.Count > 0)
                    _crowded[(from[0], signal.Joint)] = Math.Abs(marks[MarkAt(from[0])].Board - marks[at].Board);
            }
        }

        // (Where a chain's track is over another's: cutting across it, not at a diamond; up against it, not joined to it; or along the same row.)
        var tracks = chains.SelectMany(c => c.Segments.Select(s => (Chain: c, BySegment[s.Id].Points))).SelectMany(t => Enumerable.Range(1, t.Points.Length - 1)
            .Select(i => (t.Chain, A: t.Points[i - 1], B: t.Points[i]))).ToList();
        bool Diamond((Chain Chain, float2 A, float2 B) over, float2 at) => Math.Abs(over.A.X - over.B.X) < 1e-3f && crossings.Exists(c => c.Chain == over.Chain && Math.Abs(c.Lane - at.Y) < 0.1);
        for (var i = 0; i < tracks.Count; i++)
            for (var k = i + 1; k < tracks.Count; k++)
            {
                var (one, two) = (tracks[i], tracks[k]);
                if (one.Chain == two.Chain)
                    continue;
                var (flat, flat2) = (Math.Abs(one.A.Y - one.B.Y) < 1e-3f, Math.Abs(two.A.Y - two.B.Y) < 1e-3f);
                var along = flat && flat2 && Math.Abs(one.A.Y - two.A.Y) < 0.1f &&
                            Math.Min(Math.Max(one.A.X, one.B.X), Math.Max(two.A.X, two.B.X)) - Math.Max(Math.Min(one.A.X, one.B.X), Math.Min(two.A.X, two.B.X)) > 0.3f;
                var joined = one.Chain.Start == two.Chain.Start || one.Chain.Start == two.Chain.End || one.Chain.End == two.Chain.Start || one.Chain.End == two.Chain.End;
                var over = joined ? Cuts(one.A, one.B, two.A, two.B) : Near(one.A, one.B, two.A, two.B) < SignalClear;
                if (!along && (!over || (flat2 && Diamond(one, two.A)) || (flat && Diamond(two, one.A))))
                    continue;
                _tangles++;
                foreach (var chain in (ReadOnlySpan<Chain>)[one.Chain, two.Chain])
                    if (Movable(chain))
                        _tangled[KeyOf(chain)] = (chain.Lane, NodeLane(Degree(chain.Start) == 1 ? chain.End : chain.Start));
            }

        _tangles += _crowded.Count;

        // (The switches: at each one's points, its ways out.)
        foreach (var junction in network.Junctions.Values)
        {
            if (junction.Kind == JunctionKind.Diamond)
                continue;
            foreach (var id in junction.Points)
            {
                if (!network.Nodes.TryGetValue(id, out var points) || !lineNodes.Contains(points))
                    continue;
                var ways = WaysOf(junction, points, Out(points));
                if (ways.Count == 0 || !BySegment.TryGetValue(ways[0].Segment, out var piece))
                    continue;
                var at = network.Segments[ways[0].Segment].From == points ? piece.Points[0] : piece.Points[^1];
                Switches.Add(new SwitchMark(junction.Id, at.X, at.Y, [.. ways]));
            }
        }

        Label(network, routes, routeOf, crossings.Select(c => c.Chain).ToHashSet(), lineNodes, Board, nameOf, name, Degree, X);
        return marks.Count == 0 ? 0.0 : marks[^1].Board;
    }

    /// A page's labels: each control point (its controlled switches together) and its milepost; each siding's length; the places; where
    /// another subdivision's line goes off, whose that is.
    private void Label(TrackNetwork network, List<Route> routes, Dictionary<TrackNode, Route> routeOf, HashSet<Chain> crossing, HashSet<TrackNode> lineNodes,
        Func<double, double> board, Func<TrackSegment, string> nameOf, string own, Func<TrackNode, int> degree, Func<TrackNode, float> xOf)
    {
        // (Each line's mileposts and places: the signs nearest its own track.)
        var places = new List<(Route Route, double Raw, string Name)>();
        var signs = new Dictionary<Route, List<(double Raw, double Mile)>>();
        var routeOfSegment = new Dictionary<TrackSegment, Route>();
        foreach (var route in routes)
            foreach (var segment in route.Chains.SelectMany(c => c.Segments))
                routeOfSegment[segment] = route;
        foreach (var routeObject in network.Objects.Values)
        {
            if (routeObject.Kind != ObjectKind.Sign || routeObject.Model is not (SignMeshes.Milepost or SignMeshes.StationSign))
                continue;
            if (NearestAlong(network, routeOfSegment, (routeObject.X, routeObject.Z), 120.0) is not { } on)
                continue;
            var words = routeObject.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (routeObject.Model == SignMeshes.StationSign)
            {
                if (words.Length > 0)
                    places.Add((on.Route, on.Raw, string.Join(' ', words)));
            }
            else if (words.Length > 0 && double.TryParse(words[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var mile))
            {
                if (!signs.TryGetValue(on.Route, out var list))
                    signs[on.Route] = list = [];
                list.Add((on.Raw, mile));
            }
        }

        // (The line data's named locations (but control points, labelled from their switches) and milepost anchors, as signs are.)
        var lines = LineData.Load(network.RouteFolder);
        foreach (var location in lines.Locations)
            if (location.Kind is not (LocationKind.ControlPoint or LocationKind.Beyond) && NearestAlong(network, routeOfSegment, location.At, 30.0) is { } at &&
                !places.Exists(p => string.Equals(p.Name, location.Name, StringComparison.OrdinalIgnoreCase)))
                places.Add((at.Route, at.Raw, location.Name));
        foreach (var anchor in lines.Anchors)
            if (NearestAlong(network, routeOfSegment, (anchor.X, anchor.Z), 30.0) is { } at)
            {
                if (!signs.TryGetValue(at.Route, out var list))
                    signs[at.Route] = list = [];
                list.Add((at.Raw, anchor.Mile));
            }

        // (Only those that run in order, a mile to the mile: another line's, seen across a junction, left out.)
        foreach (var (route, list) in signs.ToList())
        {
            List<(double Raw, double Mile)> kept = [];
            foreach (var way in (double[])[1.0, -1.0])
                foreach (var sign in list)
                {
                    var agree = list.Where(s => Math.Abs(s.Mile - sign.Mile - way * (s.Raw - sign.Raw) / 1609.344) < 0.15 + 0.1 * Math.Abs(s.Mile - sign.Mile)).ToList();
                    if (agree.Count > kept.Count)
                        kept = agree;
                }

            signs[route] = [.. kept.OrderBy(s => s.Raw)];
        }

        double? MileAt(Route route, double raw)
        {
            if (!signs.TryGetValue(route, out var list) || list.Count < 2 || raw < list[0].Raw || raw > list[^1].Raw)
                return null;
            var k = Math.Clamp(list.FindLastIndex(m => m.Raw <= raw), 0, list.Count - 2);
            var (p, q) = (list[k], list[k + 1]);
            return q.Raw - p.Raw < 1.0 ? p.Mile : p.Mile + (raw - p.Raw) / (q.Raw - p.Raw) * (q.Mile - p.Mile);
        }

        // (How far out a line's track comes at a place, on the side its labels go: over it, or under a line that's under the others.)
        (float Lane, int Out) Edge(Route route, double raw, float x)
        {
            var way = route.BaseAt(raw) < 0 ? -1 : 1;
            var edge = (float)route.BaseAt(raw);
            foreach (var chain in route.Chains)
                if (!crossing.Contains(chain))
                    foreach (var segment in chain.Segments)
                        foreach (var p in BySegment[segment.Id].Points)
                            if (Math.Abs(p.X - x) < 1.2f)
                                edge = way > 0 ? Math.Max(edge, p.Y) : Math.Min(edge, p.Y);
            return (edge, way);
        }

        // (The subdivision a line's spine is at a place.)
        string NameAt(Route route, double raw)
        {
            var (best, nearest) = ("", double.MaxValue);
            foreach (var segment in route.Spine.SelectMany(c => c.Segments))
            {
                var (a, b) = (route.At[segment.From], route.At[segment.To]);
                var far = Math.Max(0.0, Math.Max(Math.Min(a, b) - raw, raw - Math.Max(a, b)));
                if (far < nearest && nameOf(segment) is { Length: > 0 } name)
                    (best, nearest) = (name, far);
            }

            return best;
        }

        foreach (var route in routes)
        {
            double Raw((TrackJunction Junction, TrackNode Node) j) => route.At[j.Node];
            var controlled = new List<(TrackJunction Junction, TrackNode Node)>();
            foreach (var junction in network.Junctions.Values)
                if (junction.Controlled && junction.Kind != JunctionKind.Diamond)
                    foreach (var id in junction.Points)
                        if (network.Nodes.TryGetValue(id, out var node) && lineNodes.Contains(node) && routeOf.GetValueOrDefault(node) == route)
                        {
                            controlled.Add((junction, node));
                            break;
                        }

            controlled.Sort((p, q) => Raw(p).CompareTo(Raw(q)));
            for (var k = 0; k < controlled.Count;)
            {
                var group = new List<(TrackJunction Junction, TrackNode Node)> { controlled[k++] };
                while (k < controlled.Count && board(Raw(controlled[k])) - board(Raw(group[^1])) < 2.5 && route.BaseAt(Raw(controlled[k])) == route.BaseAt(Raw(group[0])))
                    group.Add(controlled[k++]);
                var middle = (Raw(group[0]) + Raw(group[^1])) * 0.5;
                var x = (float)((board(Raw(group[0])) + board(Raw(group[^1]))) * 0.5);
                var id = group.Min(g => g.Junction.Id);
                var name = group.Select(g => g.Junction.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? $"CP {id}";
                var (edge, way) = Edge(route, middle, x);
                Labels.Add(new BoardLabel(name.ToUpperInvariant(), x, edge + way, LabelKind.ControlPoint, $"cp{id}"));
                if (MileAt(route, middle) is { } mile)
                    Labels.Add(new BoardLabel(mile.ToString("0.0", CultureInfo.InvariantCulture), x, edge + way * 1.6f, LabelKind.Milepost, $"mp{id}", NameAt(route, middle)));
            }

            foreach (var chain in route.Chains)
            {
                if (route.Spine.Contains(chain) || chain.Slant || chain.Spur || chain.Length < 300.0 || chain.Segments.Count(s => s.TrackType == "Siding") * 2 < chain.Segments.Count)
                    continue;
                var feet = Math.Round(chain.Length / 0.3048 / 10.0) * 10.0;
                Labels.Add(new BoardLabel(feet.ToString("0", CultureInfo.InvariantCulture), (float)((board(route.At[chain.Start]) + board(route.At[chain.End])) * 0.5),
                    chain.Lane + (chain.Lane < route.BaseAt(route.At[chain.Start]) ? -0.6f : 0.6f), LabelKind.Siding, $"sd{chain.Segments.Min(s => s.Id)}"));
            }

        }

        // (Where another's goes off the page: whose, by its end.)
        var told = new List<(string Name, float X, float Y)>();
        foreach (var node in lineNodes.Where(n => degree(n) == 1).OrderBy(n => n.Id))
        {
            var segment = node.Segments.First(s => BySegment.ContainsKey(s.Id));
            var name = nameOf(segment);
            if (network.JunctionAt(node) is not null)
                continue;
            if (name.Length == 0 || name == own)
                continue;
            var points = BySegment[segment.Id].Points;
            var (x, y, far) = (xOf(node), points[segment.From == node ? 0 : ^1].Y, 0f);
            foreach (var p in points)
                far = Math.Abs(p.X - x) > Math.Abs(far) ? p.X - x : far;
            if (told.Exists(t => t.Name == name && Math.Abs(t.X - x) < 1.5f && Math.Abs(t.Y - y) < 2.5f))
                continue;
            told.Add((name, x, y));
            var text = TagOf(name);
            Labels.Add(new BoardLabel(far > 0f ? $"<< {text}" : $"{text} >>", x + (far > 0f ? 1f : -1f), y + (y < 0f ? -0.6f : 0.6f), LabelKind.Place, $"off{node.Id}"));
        }

        foreach (var (route, raw, name) in places)
        {
            var x = (float)board(raw);
            var (edge, way) = Edge(route, raw, x);
            Labels.Add(new BoardLabel(name.ToUpperInvariant(), x, edge + way * 2.2f, LabelKind.Place, $"pl{name.Replace(' ', '_')}"));
        }
    }

    /// The part of a path between two shares of its length.
    private static float2[] Share(float2[] path, float from, float to)
    {
        var total = 0f;
        for (var i = 1; i < path.Length; i++)
            total += Long(path[i - 1], path[i]);
        float2 At(float d)
        {
            for (var i = 1; i < path.Length; i++)
            {
                var length = Long(path[i - 1], path[i]);
                if (d <= length || i == path.Length - 1)
                    return length < 1e-5f ? path[i] : path[i - 1] + (path[i] - path[i - 1]) * Math.Clamp(d / length, 0f, 1f);
                d -= length;
            }

            return path[^1];
        }

        var points = new List<float2> { At(from * total) };
        var gone = 0f;
        for (var i = 1; i + 1 < path.Length; i++)
        {
            gone += Long(path[i - 1], path[i]);
            if (gone > from * total + 1e-3f && gone < to * total - 1e-3f)
                points.Add(path[i]);
        }

        points.Add(At(to * total));
        return [.. points];
    }

    /// The chains as drawn: each one's segments along it, in order from its start, with their points; whether it's a crossover's slant; and
    /// the switch's way it leaves each end by, where it does (its junction, and the route that lines it).
    private readonly List<(List<(int Segment, float2[] Points)> Run, bool Slant, (int Junction, int Route)? First, (int Junction, int Route)? Last)> _runs = [];

    /// How wide a page's rows are at most (board units), and the gap between one and the next.
    private const float RowWidth = 48f, RowGap = 1.5f;

    /// The layout as board pages (the editor's draft), one for each subdivision: each's track as items on the grid (Y down), its control
    /// point signals and its labels, in rows one under another, broken at joints. One of them, or all.
    public List<BoardPage> Pages(TrackNetwork network, string? only = null, IReadOnlyDictionary<string, SubdivisionInfo>? subdivisions = null)
    {
        var pages = new List<BoardPage>();
        for (var k = 0; k < Lines.Count; k++)
        {
            var name = Lines[k].Name;
            if (only is not null && name != only)
                continue;
            var items = new List<BoardItem>();
            var bottom = 0f;
            foreach (var row in _strips[k].SelectMany(s => RowsOf(s.Items(network, subdivisions))))
            {
                var top = row.Min(i => i.Kind == BoardItemKind.Track ? Math.Min(i.Y0, i.Y1) : i.Y0 - 0.25f);
                var down = items.Count == 0 ? 0f : MathF.Ceiling(bottom + RowGap - top);
                items.AddRange(row.Select(i => i with { Y0 = i.Y0 + down, Y1 = i.Kind == BoardItemKind.Track ? i.Y1 + down : i.Y1 }));
                bottom = items.Max(i => i.Kind == BoardItemKind.Track ? Math.Max(i.Y0, i.Y1) : i.Y0 + 0.25f);
            }

            const string kind = " Subdivision";
            var title = name.EndsWith(kind, StringComparison.OrdinalIgnoreCase) ? name[..^kind.Length] : name;
            if (subdivisions is not null && subdivisions.TryGetValue(name, out var info) && info.Railroad.Length > 0)
                title = $"{info.Railroad} {title}";
            pages.Add(BoardPages.Drafted(new BoardPage(title.Length > 0 ? title : "Line", items, name)));
        }

        return pages;
    }

    /// A strip's items.
    private List<BoardItem> Items(TrackNetwork network, IReadOnlyDictionary<string, SubdivisionInfo>? subdivisions)
    {
        var items = TrackItems(network);
        foreach (var mark in Signals)
            items.Add(new BoardItem
            {
                Kind = BoardItemKind.Signal, X0 = Snap(mark.X), Y0 = -(mark.Lane + (mark.East ? -SignalOff : SignalOff)), Signal = mark.Signal, Flip = !mark.East,
                Middles = network.Nodes.TryGetValue(mark.Joint, out var joint) ? [(joint.X, joint.Z)] : [], Key = $"s{mark.Signal}",
            });
        foreach (var label in Labels)
            items.Add(new BoardItem
            {
                Kind = BoardItemKind.Label, X0 = label.X, Y0 = -label.Lane, Key = label.Key,
                Text = label.Kind == LabelKind.Milepost && subdivisions is not null ? Subdivisions.Milepost(subdivisions, label.Subdivision, label.Text) : label.Text,
                Style = label.Kind switch
                {
                    LabelKind.ControlPoint => BoardLabelStyle.ControlPoint,
                    LabelKind.Milepost => BoardLabelStyle.Milepost,
                    LabelKind.Siding => BoardLabelStyle.Siding,
                    _ => BoardLabelStyle.Place,
                },
            });
        Spread(items);
        return items;
    }

    /// A strip's items in rows, each from the left: broken where all its track there ends at joints, else (if it'd be too long) where what
    /// doesn't runs straight across; never in a control point.
    private static List<List<BoardItem>> RowsOf(List<BoardItem> items)
    {
        var track = items.Where(i => i.Kind == BoardItemKind.Track).ToList();
        if (track.Count == 0)
            return [];
        static (float Low, float High) Span(BoardItem i) => (Math.Min(i.X0, i.X1), Math.Max(i.X0, i.X1));
        var rows = new List<List<BoardItem>>();
        var (start, end) = (track.Min(i => Span(i).Low), track.Max(i => Span(i).High));
        var places = track.SelectMany(i => (float[])[i.X0, i.X1]).Distinct().Order().ToList();
        while (true)
        {
            var at = end;
            if (end - start > RowWidth)
            {
                bool Clear(float x) => track.TrueForAll(i => Span(i) is var (low, high) && (x < low || x > high || (i.Y0 == i.Y1 && (i.Junction < 0 || x == low || x == high)))) &&
                                       !items.Exists(i => i.Kind == BoardItemKind.Signal && (i.Flip ? i.X0 > x && i.X0 - x < 3f : i.X0 < x && x - i.X0 < 3f));
                bool Ends(float x) => track.TrueForAll(i => Span(i) is var (low, high) && (x <= low || x >= high));
                var fits = places.Where(x => x - start > RowWidth * 0.5f && x - start <= RowWidth && end - x > 4f && Clear(x)).ToList();
                at = fits.Any(Ends) ? fits.Last(Ends) : fits.Count > 0 ? fits[^1] : end;
            }

            var row = new List<BoardItem>();
            foreach (var item in items)
            {
                if (item.Kind != BoardItemKind.Track)
                {
                    // (A signal at the break's on the side its head is.)
                    var mine = item.Kind == BoardItemKind.Signal ? item.X0 + (item.Flip ? -0.1f : 0.1f) : item.X0;
                    if ((mine >= start || rows.Count == 0) && (mine < at || at == end))
                        row.Add(item with { X0 = item.X0 - start });
                    continue;
                }

                var (low, high) = Span(item);
                if (high < start || low > at || (low < high && (high == start || low == at)))
                    continue;
                row.Add(item with { X0 = Math.Clamp(item.X0, start, at) - start, X1 = Math.Clamp(item.X1, start, at) - start });
            }

            rows.Add(row);
            if (at == end)
                return rows;
            start = at;
        }
    }

    private static float Snap(float v) => MathF.Floor(v * 4f + 0.5f) / 4f;

    /// A strip's track as a page's items: each circuit's straight runs end to end one piece each, however many segments are under it. Past
    /// a switch's points each way out, as far as its next joint, is that switch's way (Junction, Route); between two switches, half each's.
    private List<BoardItem> TrackItems(TrackNetwork network)
    {
        var items = new List<BoardItem>();
        var slivers = new List<(float2 At, List<int> Segments)>();
        void Add(IEnumerable<float2> path, List<int> segments, (int Junction, int Route)? way)
        {
            // (Its straights, then on the grid: an end part way along a slant still on it.)
            static List<float2> Straight(IEnumerable<float2> path)
            {
                var points = new List<float2>();
                foreach (var p in path)
                {
                    if (points.Count > 0 && Long(points[^1], p) < 1e-3f)
                        continue;
                    if (points.Count > 1 && points[^1] - points[^2] is var a && p - points[^1] is var b && Math.Abs(a.X * b.Y - a.Y * b.X) < 1e-3f && a.X * b.X + a.Y * b.Y > 0f)
                        points[^1] = p;
                    else
                        points.Add(p);
                }

                return points;
            }

            var bare = Straight(path.Select(p => new float2(p.X, -p.Y)));
            float2 OnGrid(int k, int corner)
            {
                var (at, off) = (new float2(Snap(bare[k].X), Snap(bare[k].Y)), bare[k] - bare[corner]);
                return bare.Count < 3 || Math.Abs(Math.Abs(off.X) - Math.Abs(off.Y)) > 1e-3f ? at
                    : new float2(at.X, Snap(bare[corner].Y) + Math.Sign(off.Y) * Math.Abs(at.X - Snap(bare[corner].X)));
            }

            var points = Straight(Enumerable.Range(0, bare.Count).Select(k => OnGrid(k, k == 0 ? Math.Min(1, bare.Count - 1) : k == bare.Count - 1 ? k - 1 : k)));

            segments = [.. segments.Distinct().Where(network.Segments.ContainsKey)];
            if (segments.Count == 0)
                return;
            if (points.Count == 1)
                slivers.Add((points[0], segments));
            for (var k = 1; k < points.Count; k++)
            {
                var item = new BoardItem
                {
                    Kind = BoardItemKind.Track, X0 = points[k - 1].X, Y0 = points[k - 1].Y, X1 = points[k].X, Y1 = points[k].Y, Segments = [.. segments],
                    Middles = [.. segments.Select(id => BoardPages.MiddleOf(network.Segments[id]))], Junction = way?.Junction ?? -1, Route = way?.Route ?? 0,
                };
                items.Add(item.X1 < item.X0 ? Turned(item) : item);
            }
        }

        foreach (var (run, slant, first, last) in _runs)
        {
            // (Each circuit's part of it.)
            var parts = new List<(int Circuit, List<float2> Path, List<int> Segments)>();
            foreach (var (segment, points) in run)
            {
                var circuit = CircuitOf[segment];
                if (parts.Count == 0 || parts[^1].Circuit != circuit)
                    parts.Add((circuit, [], []));
                parts[^1].Path.AddRange(points);
                parts[^1].Segments.Add(segment);
            }

            // (Between two switches with no joint, or a crossover: half and half.)
            if ((first is not null && last is not null && parts.Count == 1) || (slant && parts.Count == 2))
            {
                float2[] whole = [.. parts.SelectMany(p => p.Path)];
                Add(Share(whole, 0f, 0.5f), parts[0].Segments, first);
                Add(Share(whole, 0.5f, 1f), parts[^1].Segments, last);
                continue;
            }

            for (var k = 0; k < parts.Count; k++)
                Add(parts[k].Path, parts[k].Segments, k == 0 && first is not null ? first : k == parts.Count - 1 ? last : null);
        }

        // (Straight runs of one circuit end to end, one.)
        for (var i = 0; i < items.Count; i++)
            for (var k = items.Count - 1; k > i; k--)
            {
                var (one, two) = (items[i], items[k]);
                if (one.Junction != two.Junction || one.Route != two.Route || one.Y0 != one.Y1 || two.Y0 != two.Y1 || one.Y0 != two.Y0 || one.X1 < two.X0 || two.X1 < one.X0 ||
                    CircuitOf[one.Segments[0]] != CircuitOf[two.Segments[0]])
                    continue;
                var ids = one.Segments.Concat(two.Segments).Distinct().ToArray();
                items[i] = one with
                {
                    X0 = Math.Min(one.X0, two.X0), X1 = Math.Max(one.X1, two.X1), Segments = ids, Middles = [.. ids.Select(id => BoardPages.MiddleOf(network.Segments[id]))],
                };
                items.RemoveAt(k);
                k = items.Count;
            }

        foreach (var (at, segments) in slivers)
        {
            var beside = items.FindIndex(i => CircuitOf[i.Segments[0]] == CircuitOf[segments[0]] && (Long(new float2(i.X0, i.Y0), at) < 0.6f || Long(new float2(i.X1, i.Y1), at) < 0.6f));
            if (beside < 0)
                continue;
            var ids = items[beside].Segments.Concat(segments).Distinct().ToArray();
            items[beside] = items[beside] with { Segments = ids, Middles = [.. ids.Select(id => BoardPages.MiddleOf(network.Segments[id]))] };
        }

        // (A slant with nothing but a straight of its own circuit on from its end, as a crossover into a siding with no joint at its
        // points: the straight's last bit its switch's too, so it's on the flat that it's lit otherwise.)
        for (var i = 0; i < items.Count; i++)
        {
            var slant = items[i];
            if (slant.Junction < 0 || slant.X0 == slant.X1 || slant.Y0 == slant.Y1)
                continue;
            foreach (var end in (ReadOnlySpan<float2>)[new float2(slant.X0, slant.Y0), new float2(slant.X1, slant.Y1)])
            {
                var on = Enumerable.Range(0, items.Count).Where(k => k != i && (BoardCanvas.Near(items[k].X0, items[k].Y0, end) || BoardCanvas.Near(items[k].X1, items[k].Y1, end))).ToList();
                if (on.Count != 1 || items[on[0]] is not { Junction: < 0 } flat || flat.Y0 != flat.Y1 || flat.X1 - flat.X0 < Inset + LeastGap ||
                    CircuitOf[flat.Segments[0]] != CircuitOf[slant.Segments[0]])
                    continue;
                var right = BoardCanvas.Near(flat.X1, flat.Y1, end);
                var cut = right ? flat.X1 - (float)Inset : flat.X0 + (float)Inset;
                items[on[0]] = right ? flat with { X1 = cut } : flat with { X0 = cut };
                items.Add(slant with { X0 = right ? cut : flat.X0, Y0 = flat.Y0, X1 = right ? flat.X1 : cut, Y1 = flat.Y1 });
            }
        }

        return items;
    }

    /// How near one straight comes to another.
    private static float Near(float2 a, float2 b, float2 p, float2 q)
    {
        static float Off(float2 at, float2 p, float2 q)
        {
            var (x, y) = (q.X - p.X, q.Y - p.Y);
            var long2 = x * x + y * y;
            var t = long2 < 1e-9f ? 0f : Math.Clamp(((at.X - p.X) * x + (at.Y - p.Y) * y) / long2, 0f, 1f);
            return Long(at, new float2(p.X + x * t, p.Y + y * t));
        }

        if (Cuts(a, b, p, q))
            return 0f;
        return Math.Min(Math.Min(Off(a, p, q), Off(b, p, q)), Math.Min(Off(p, a, b), Off(q, a, b)));
    }

    /// Whether one straight cuts across another (not only meets it).
    private static bool Cuts(float2 a, float2 b, float2 p, float2 q)
    {
        static float Side(float2 a, float2 b, float2 at) => ((b.X - a.X) * (at.Y - a.Y) - (b.Y - a.Y) * (at.X - a.X)) / Math.Max(Long(a, b), 1e-6f);
        static bool Either(float one, float other) => Math.Min(one, other) < -0.02f && Math.Max(one, other) > 0.02f;
        return Either(Side(a, b, p), Side(a, b, q)) && Either(Side(p, q, a), Side(p, q, b));
    }

    private static float Long(float2 a, float2 b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// A track item the other way round.
    private static BoardItem Turned(BoardItem item) => item with { X0 = item.X1, Y0 = item.Y1, X1 = item.X0, Y1 = item.Y0 };

    /// A page's labels moved up (or down, whichever's nearer) clear of its track, its signals and each other.
    private static void Spread(List<BoardItem> items)
    {
        static (float L, float T, float R, float B) Box(BoardItem i) => i.Kind switch
        {
            BoardItemKind.Signal => (i.X0 - 0.45f, i.Y0 - 0.15f, i.X0 + 0.45f, i.Y0 + 0.15f),
            _ => (i.X0 - i.Text.Length * 0.085f, i.Y0 - 0.19f, i.X0 + i.Text.Length * 0.085f, i.Y0 + 0.19f),
        };
        static bool Meets((float L, float T, float R, float B) box, BoardItem item)
        {
            if (item.Kind != BoardItemKind.Track)
                return Box(item) is var o && box.L < o.R && o.L < box.R && box.T < o.B && o.T < box.B;
            for (var t = 0; t <= 20; t++)
            {
                var (x, y) = (item.X0 + (item.X1 - item.X0) * t / 20f, item.Y0 + (item.Y1 - item.Y0) * t / 20f);
                if (x > box.L - 0.1f && x < box.R + 0.1f && y > box.T - 0.1f && y < box.B + 0.1f)
                    return true;
            }

            return false;
        }

        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].Kind != BoardItemKind.Label)
                continue;
            foreach (var move in (ReadOnlySpan<float>)[0f, -0.4f, 0.4f, -0.8f, 0.8f, -1.2f, 1.2f, -1.6f, 1.6f, -2f, 2f])
            {
                var tried = items[i] with { Y0 = items[i].Y0 + move };
                var box = Box(tried);
                var clear = true;
                for (var k = 0; k < items.Count && clear; k++)
                    clear = k == i || (items[k].Kind == BoardItemKind.Label && k > i) || !Meets(box, items[k]);
                if (!clear)
                    continue;
                items[i] = tried;
                break;
            }
        }
    }

    /// A subdivision as a page's label to it has it: PLYMOUTH SUB.
    public static string TagOf(string subdivision)
    {
        const string kind = " Subdivision";
        return (subdivision.EndsWith(kind, StringComparison.OrdinalIgnoreCase) ? subdivision[..^kind.Length] + " Sub" : subdivision).ToUpperInvariant();
    }

    /// A switch's ways out of its points (of the segments given there), each a segment and the junction route that lines it: a
    /// turnout's leg route 1, its straight route 0; a wye's left route 0, its right 1. None if no leg's among them.
    public static List<(int Segment, int Route)> WaysOf(TrackJunction junction, TrackNode points, IEnumerable<TrackSegment> segments)
    {
        // (Worked out from all its track, so a way that's not among them's never taken for another.)
        var given = segments.Select(s => s.Id).ToHashSet();
        var legs = points.Segments.Where(s => junction.Legs.Contains(s.Id)).OrderBy(s => Array.IndexOf(junction.Legs, s.Id)).ToList();
        if (!legs.Exists(s => given.Contains(s.Id)))
            return [];
        List<(int Segment, int Route)> ways;
        if (junction.Kind == JunctionKind.Wye && legs.Count >= 2)
            ways = [(legs[0].Id, 0), (legs[1].Id, 1)];
        else
        {
            var leg = legs[0];
            var (lx, lz) = TrackNetwork.Leaving(leg, points);
            ways = [(leg.Id, 1)];
            // (Straight on: the other way out the same way as the leg.)
            var straight = points.Segments.Where(s => !legs.Contains(s)).Select(s => (Segment: s, Way: TrackNetwork.Leaving(s, points)))
                .Select(s => (s.Segment, Along: s.Way.X * lx + s.Way.Z * lz)).OrderByDescending(s => s.Along).FirstOrDefault();
            if (straight is { Segment: { } on, Along: > 0.0 })
                ways.Add((on.Id, 0));
        }

        return [.. ways.Where(w => given.Contains(w.Segment))];
    }

    /// Whether a segment's never on the board: a yard's, or an industry's.
    public static bool IsOff(TrackSegment segment) => TrackCircuit.IsDark(segment) || segment.TrackType == "Industry";

    /// The track the signals govern: from each signal on, the way it faces, to the next signal facing the same way (or the end of the
    /// track, or a yard's or an industry's): through a controlled switch both ways, through a hand-thrown one only straight on. Yards and industry tracks laid off the main by hand aren't on the board.
    private static HashSet<TrackSegment> Signalled(TrackNetwork network)
    {
        var junctionAt = new Dictionary<int, TrackJunction>();
        foreach (var junction in network.Junctions.Values)
            if (junction.Kind != JunctionKind.Diamond)
                foreach (var id in junction.Points)
                    junctionAt[id] = junction;
        var signalled = new HashSet<TrackSegment>();
        var walked = new HashSet<(int Segment, int Node)>();
        var stack = new Stack<(TrackSegment Segment, TrackNode Toward)>();
        foreach (var signal in network.Signals.Values)
        {
            if (!network.Nodes.TryGetValue(signal.Joint, out var joint) || network.FacingSegment(signal) is not { } onto || IsOff(onto))
                continue;
            stack.Push((onto, TrackNetwork.Other(onto, joint)));
        }

        while (stack.TryPop(out var at))
        {
            var (segment, node) = at;
            if (!walked.Add((segment.Id, node.Id)))
                continue;
            signalled.Add(segment);
            // (The next signal facing on the same way: its block ends here.)
            // (On the way it's going, never back the way it came: a switch's leg isn't onward from its straight route.)
            var onward = node.Segments.Where(s => s != segment && !IsOff(s) && IsStraightOn(segment, s, node)).ToList();
            if (network.SignalsAt(node).Any(g => network.FacingSegment(g) is { } facing && onward.Contains(facing)))
                continue;
            if (junctionAt.TryGetValue(node.Id, out var junction))
            {
                var legs = onward.Where(s => junction.Legs.Contains(s.Id)).ToList();
                var arrivedOnLeg = junction.Legs.Contains(segment.Id);
                // (From the points' toe: the straight way and the legs (a controlled switch's), or the straight way and the leg alone.)
                var straight = onward.Where(s => !junction.Legs.Contains(s.Id)).ToList();
                var fromToe = legs.Count > 0 && (junction.Kind == JunctionKind.Wye ? straight.Count == 0 : straight.Count == 1 && !arrivedOnLeg && IsStraightOn(segment, straight[0], node));
                if (fromToe)
                {
                    var follow = junction.Kind == JunctionKind.Wye ? [legs.OrderBy(s => Array.IndexOf(junction.Legs, s.Id)).First()] : straight;
                    foreach (var next in follow)
                        stack.Push((next, TrackNetwork.Other(next, node)));
                    foreach (var leg in legs.Except(follow))
                        if (junction.Controlled)
                            stack.Push((leg, TrackNetwork.Other(leg, node)));
                    continue;
                }
            }

            foreach (var next in onward)
                stack.Push((next, TrackNetwork.Other(next, node)));
        }

        return signalled;
    }

    /// Whether one segment runs on straight from another through a node (the two the most nearly opposite ways out of it).
    private static bool IsStraightOn(TrackSegment arriving, TrackSegment leaving, TrackNode node)
    {
        var (ax, az) = TrackNetwork.Leaving(arriving, node);
        var (lx, lz) = TrackNetwork.Leaving(leaving, node);
        return ax * lx + az * lz < 0.0;
    }

    /// The line a place is nearest a track of, if any's within reach of it (metres), and how far along it.
    private static (Route Route, double Raw)? NearestAlong(TrackNetwork network, Dictionary<TrackSegment, Route> routeOf, (double X, double Z) p, double reach)
    {
        (Route, double)? best = null;
        var nearest = reach * reach;
        foreach (var segment in network.SegmentsNear(p, reach))
        {
            if (!routeOf.TryGetValue(segment, out var route))
                continue;
            var t = segment.Part.NearestShare(p);
            var q = segment.Part.At(t);
            var d = (q.X - p.X) * (q.X - p.X) + (q.Z - p.Z) * (q.Z - p.Z);
            if (d < nearest)
                (nearest, best) = (d, (route, route.At[segment.From] + (route.At[segment.To] - route.At[segment.From]) * t));
        }

        return best;
    }

    /// The part of a path (rising or falling along X) between two places along it, in the order given.
    private static float2[] Clip(float2[] path, float x0, float x1)
    {
        var (lo, hi) = (Math.Min(x0, x1), Math.Max(x0, x1));
        var rising = path[^1].X >= path[0].X;
        var ordered = rising ? path : [.. path.Reverse()];
        float YAt(float x)
        {
            for (var i = 1; i < ordered.Length; i++)
                if (x <= ordered[i].X || i == ordered.Length - 1)
                {
                    var (p, q) = (ordered[i - 1], ordered[i]);
                    return q.X - p.X < 1e-5f ? q.Y : p.Y + (Math.Clamp(x, p.X, q.X) - p.X) / (q.X - p.X) * (q.Y - p.Y);
                }

            return ordered[^1].Y;
        }

        var points = new List<float2> { new(lo, YAt(lo)) };
        foreach (var p in ordered)
            if (p.X > lo + 1e-5f && p.X < hi - 1e-5f)
                points.Add(p);
        points.Add(new float2(hi, YAt(hi)));
        if (x0 > x1)
            points.Reverse();
        return [.. points];
    }
}
