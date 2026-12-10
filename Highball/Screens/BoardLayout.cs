using System.Globalization;
using Highball.World;

namespace Highball.Screens;

/// The dispatch board's diagram (DispatchBoard), laid out from the route's own circuited track (yard track, dark, isn't on it), as a
/// CTC panel draws it: each line one long strip, its places in order along it, distances squeezed so the control points fit, every
/// track straight in its lane, switches on the slant.
///
/// How: each piece of connected circuited track is a line. Its ends are the two places furthest apart along its track (A, B), and
/// how far along it each node is is its distance from A (so double track and sidings line up beside the main). The track's cut into
/// chains (from switch to switch); the chains of the shortest way from A to B (the spine) are lane 0; every other is put in a lane
/// on the side of the spine it lies on, the nearest free one where it runs (a second main lane 1, a siding beyond it lane 2); a short
/// chain from switch to switch (a crossover's) is a slant between the lanes of its ends. The distance between the places that matter
/// (switches, joints, signals) is squeezed (BoardUnits) so a 5 km block isn't fifty times a switch's length.
///
/// Positions are in board units along the strip (X) and lanes (Y, up the left side of the way from A to B); the board wraps the strip
/// into rows as wide as it has room for.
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

    public enum LabelKind { ControlPoint, Milepost, Siding, Place, Line, Joins }

    /// A label: its text, where (X, lane), what it is.
    public sealed record Label(string Text, float X, float Lane, LabelKind Kind);

    public List<Piece> Pieces { get; } = [];
    public Dictionary<int, Piece> BySegment { get; } = [];
    public List<SignalMark> Signals { get; } = [];
    public List<SwitchMark> Switches { get; } = [];
    public List<Label> Labels { get; } = [];

    /// Each line's stretch of the strip (where it starts, how long it is), in order: each starts a row of its own on the board.
    public List<(float Start, float Length, string Name)> Lines { get; } = [];

    /// How long the strip is (board units); the lowest and highest lanes used.
    public float Length { get; private set; }
    public int LaneLow { get; private set; }
    public int LaneHigh { get; private set; }

    /// Each circuited segment's circuit (its key), and each circuit's segments.
    public Dictionary<int, int> CircuitOf { get; } = [];
    public Dictionary<int, List<int>> Circuits { get; } = [];

    /// Metres a board unit is between the places that matter, at most and at least (board units) between two of them; the gap between
    /// one line and the next.
    private const double MetresPerUnit = 140.0, LeastGap = 0.5, MostGap = 2.4, LineGap = 3.0;

    /// How far apart tracks are taken to be (metres), for nodes on no lane of their own; a chain from switch to switch shorter than this
    /// is a slant between its ends' lanes (a crossover's); how near two places are taken as one (metres).
    private const double TrackSpacing = 4.6, Slant = 150.0, Same = 5.0;

    /// How long a spur's stub is drawn (board units).
    private const float SpurLength = 1.6f;

    /// A chain of segments from one node to another through plain nodes (two segments each).
    private sealed class Chain
    {
        public List<TrackSegment> Segments = [];
        public TrackNode Start = null!, End = null!;
        public bool Spine, Slant, Spur;
        public double Offset, Low, High, Length;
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

        // (Each segment's line: its name (a subdivision's), else the nearest named track's along the track.)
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

        string LineOf(TrackSegment segment) => nameOf.GetValueOrDefault(segment, "");

        // (Each line: the circuited track of one name connected, largest first; and where it meets another, and which.)
        var lines = new List<(List<TrackSegment> Segments, List<(TrackNode Node, string Other)> Joins)>();
        var seen = new HashSet<TrackSegment>();
        foreach (var first in circuited.OrderBy(s => s.Id))
        {
            if (!seen.Add(first))
                continue;
            var name = LineOf(first);
            var line = new List<TrackSegment> { first };
            var joins = new List<(TrackNode, string)>();
            for (var k = 0; k < line.Count; k++)
                foreach (var node in (ReadOnlySpan<TrackNode>)[line[k].From, line[k].To])
                    foreach (var next in node.Segments)
                    {
                        if (!circuited.Contains(next))
                            continue;
                        if (LineOf(next) != name)
                        {
                            if (!joins.Exists(j => j.Item1 == node))
                                joins.Add((node, LineOf(next)));
                        }
                        else if (seen.Add(next))
                            line.Add(next);
                    }
            lines.Add((line, joins));
        }

        var inLine = new HashSet<TrackSegment>();
        var at = 0.0;
        foreach (var (line, joins) in lines.OrderByDescending(l => l.Segments.Sum(s => s.Part.Length)))
        {
            inLine.Clear();
            inLine.UnionWith(line);
            var length = layout.LayOut(network, line, inLine, (float)at, joins);
            layout.Lines.Add(((float)at, (float)length, LineOf(line[0])));
            at += length + LineGap;
        }

        layout.Length = (float)Math.Max(0.0, at - LineGap);
        return layout;
    }

    /// One line laid out from a place along the strip: its pieces, signals, switches and labels added. How long it is (board units).
    private double LayOut(TrackNetwork network, List<TrackSegment> line, HashSet<TrackSegment> circuited, float start, List<(TrackNode Node, string Other)> joins)
    {
        IEnumerable<TrackSegment> Out(TrackNode node) => node.Segments.Where(circuited.Contains);
        int Degree(TrackNode node) => node.Segments.Count(circuited.Contains);

        // (Its ends: the furthest from anywhere, then the furthest from that; each node's distance from the first.)
        var (a, _, _) = Furthest(line[0].From, Out);
        var (b, along, back) = Furthest(a, Out);
        var spine = new HashSet<TrackSegment>();
        for (var node = b; back.TryGetValue(node, out var via); node = TrackNetwork.Other(via, node))
            spine.Add(via);

        // (Its chains.)
        var chains = new List<Chain>();
        var chained = new HashSet<TrackSegment>();
        foreach (var first in line)
        {
            if (chained.Contains(first))
                continue;
            var chain = new Chain();
            var segments = new LinkedList<TrackSegment>();
            segments.AddLast(first);
            chained.Add(first);
            var (head, tail) = (first.From, first.To);
            foreach (var forward in (ReadOnlySpan<bool>)[false, true])
            {
                var (node, from) = forward ? (tail, first) : (head, first);
                while (Degree(node) == 2 && Out(node).FirstOrDefault(s => s != from) is { } next && chained.Add(next))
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

            chain.Segments = [.. segments];
            (chain.Start, chain.End) = (head, tail);
            chain.Length = chain.Segments.Sum(s => s.Part.Length);
            chain.Spine = chain.Segments.Exists(spine.Contains);
            chain.Slant = !chain.Spine && Degree(head) >= 3 && Degree(tail) >= 3 && chain.Length < Slant && head != tail;
            // (A spur: off a switch to the end of the track, drawn a short stub beside its switch.)
            chain.Spur = !chain.Spine && (Degree(head) == 1) != (Degree(tail) == 1);
            var raw = chain.Segments.SelectMany(s => (TrackNode[])[s.From, s.To]).Select(n => along.GetValueOrDefault(n)).ToList();
            (chain.Low, chain.High) = (raw.Min(), raw.Max());
            chains.Add(chain);
        }

        // (Which side of the spine each chain lies, and how far: from the nearest of the spine's points, its way from A to B.)
        var samples = new Dictionary<(int, int), List<((double X, double Z) At, (double X, double Z) Way)>>();
        foreach (var segment in spine)
        {
            var (near, far) = along.GetValueOrDefault(segment.From) <= along.GetValueOrDefault(segment.To) ? (segment.From, segment.To) : (segment.To, segment.From);
            var way = (far.X - near.X, far.Z - near.Z);
            for (var t = 0.0; t <= 1.0; t += 0.25)
            {
                var p = segment.Part.At(t);
                var cell = ((int)Math.Floor(p.X / 100.0), (int)Math.Floor(p.Z / 100.0));
                if (!samples.TryGetValue(cell, out var list))
                    samples[cell] = list = [];
                list.Add((p, way));
            }
        }

        double OffsetAt((double X, double Z) p)
        {
            var (cx, cz) = ((int)Math.Floor(p.X / 100.0), (int)Math.Floor(p.Z / 100.0));
            for (var reach = 1; reach <= 40; reach *= 2)
            {
                var best = double.MaxValue;
                var offset = 0.0;
                for (var dz = -reach; dz <= reach; dz++)
                    for (var dx = -reach; dx <= reach; dx++)
                        if (samples.TryGetValue((cx + dx, cz + dz), out var list))
                            foreach (var (q, (wx, wz)) in list)
                            {
                                var (ex, ez) = (p.X - q.X, p.Z - q.Z);
                                var d = ex * ex + ez * ez;
                                if (d >= best)
                                    continue;
                                best = d;
                                // (Left of the way, as north's up: z runs south.)
                                var cross = wz * ex - wx * ez;
                                offset = Math.Sign(cross) * Math.Sqrt(d);
                            }

                if (best < double.MaxValue)
                    return offset;
            }

            return 0.0;
        }

        foreach (var chain in chains.Where(c => !c.Spine))
        {
            var middle = chain.Segments[chain.Segments.Count / 2];
            chain.Offset = OffsetAt(middle.Part.At(0.5));
            if (chain.Offset == 0.0)
                chain.Offset = TrackSpacing;
        }

        // (Lanes: each chain, nearest the spine first, in the nearest lane on its side free where it runs.)
        var placed = new List<Chain>();
        foreach (var chain in chains.Where(c => !c.Spine && !c.Slant && !c.Spur).OrderBy(c => Math.Abs(c.Offset)))
        {
            var side = Math.Sign(chain.Offset);
            var lane = 1;
            while (placed.Exists(o => Math.Sign(o.Offset) == side && o.Lane == lane * side && o.High + 30.0 > chain.Low && chain.High + 30.0 > o.Low))
                lane++;
            chain.Lane = lane * side;
            placed.Add(chain);
        }

        // (Each node's lane: the one nearest the spine of the chains it ends, or by its own offset.)
        var laneOf = new Dictionary<TrackNode, int>();
        foreach (var chain in chains.Where(c => !c.Slant && !c.Spur))
            foreach (var node in (ReadOnlySpan<TrackNode>)[chain.Start, chain.End])
                if (!laneOf.TryGetValue(node, out var known) || Math.Abs(chain.Lane) < Math.Abs(known))
                    laneOf[node] = chain.Lane;
        int NodeLane(TrackNode node) => laneOf.TryGetValue(node, out var lane) ? lane : (int)Math.Clamp(Math.Round(OffsetAt((node.X, node.Z)) / TrackSpacing), -2.0, 2.0);

        // (The places that matter, squeezed: switches, ends, joints, signals.)
        var spurNodes = new HashSet<TrackNode>();
        foreach (var chain in chains.Where(c => c.Spur))
            foreach (var segment in chain.Segments)
                foreach (var node in (ReadOnlySpan<TrackNode>)[segment.From, segment.To])
                    if (Degree(node) <= 2)
                        spurNodes.Add(node);
        var keys = new List<double>();
        foreach (var node in line.SelectMany(s => (TrackNode[])[s.From, s.To]).Distinct())
            if (!spurNodes.Contains(node) && (Degree(node) != 2 || node.CircuitJoint || network.SignalsAt(node).Any()))
                keys.Add(along.GetValueOrDefault(node));
        keys.Sort();
        var marks = new List<(double Raw, double Board)>();
        foreach (var key in keys)
        {
            if (marks.Count == 0)
                marks.Add((key, 0.0));
            else if (key - marks[^1].Raw > Same)
                marks.Add((key, marks[^1].Board + Math.Ceiling(Math.Clamp((key - marks[^1].Raw) / MetresPerUnit, LeastGap, MostGap) * 2.0) / 2.0));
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

        float X(TrackNode node) => (float)Board(along.GetValueOrDefault(node));

        // (Each chain's pieces: straight in its lane, slanting to its ends' lanes a lane's width from each.)
        foreach (var chain in chains)
        {
            var (xa, xb) = (X(chain.Start), X(chain.End));
            var (la, lb) = (NodeLane(chain.Start), NodeLane(chain.End));
            var nodes = new List<TrackNode> { chain.Start };
            foreach (var segment in chain.Segments)
                nodes.Add(TrackNetwork.Other(segment, nodes[^1]));
            var xs = nodes.Select(X).ToList();
            if (chain.Spur)
            {
                // (From its switch, so far along as its share of the stub's length, the way it runs.)
                var attachAtStart = Degree(chain.Start) != 1;
                var attach = attachAtStart ? chain.Start : chain.End;
                var end = attachAtStart ? chain.End : chain.Start;
                var dir = along.GetValueOrDefault(end) >= along.GetValueOrDefault(attach) ? 1f : -1f;
                var x0 = X(attach);
                var walked = 0.0;
                var cumulative = new List<double> { 0.0 };
                foreach (var segment in chain.Segments)
                    cumulative.Add(walked += segment.Part.Length);
                xs = [.. cumulative.Select(c => x0 + dir * SpurLength * (float)(attachAtStart ? c / walked : (walked - c) / walked))];
                var attachLane = NodeLane(attach);
                var side = chain.Offset >= 0.0 ? 1 : -1;
                chain.Lane = attachLane + side;
                if (attachAtStart)
                    (xa, xb, la, lb) = (x0, x0 + dir * SpurLength, attachLane, chain.Lane);
                else
                    (xa, xb, la, lb) = (x0 + dir * SpurLength, x0, chain.Lane, attachLane);
            }

            var rising = xb >= xa;
            var monotonic = Enumerable.Range(1, xs.Count - 1).All(i => rising ? xs[i] >= xs[i - 1] - 1e-4f : xs[i] <= xs[i - 1] + 1e-4f);
            float2[] path;
            if (chain.Slant)
                path = [new float2(xa, la), new float2(xb, lb)];
            else
            {
                var span = Math.Abs(xb - xa);
                var (da, db) = ((float)Math.Abs(chain.Lane - la), (float)Math.Abs(chain.Lane - lb));
                if (da + db > span * 0.9f && da + db > 0f)
                {
                    var scale = span * 0.9f / (da + db);
                    (da, db) = (da * scale, db * scale);
                }

                var way = rising ? 1f : -1f;
                path = [new float2(xa, la), new float2(xa + way * da, chain.Lane), new float2(xb - way * db, chain.Lane), new float2(xb, lb)];
            }

            for (var i = 0; i < chain.Segments.Count; i++)
            {
                var segment = chain.Segments[i];
                float2[] points;
                if (monotonic)
                    points = Clip(path, xs[i], xs[i + 1]);
                else
                {
                    var y0 = i == 0 ? la : chain.Slant ? lb : chain.Lane;
                    var y1 = i == chain.Segments.Count - 1 ? lb : chain.Slant ? lb : chain.Lane;
                    points = [new float2(xs[i], y0), new float2(xs[i + 1], y1)];
                }

                // (In order from the segment's From.)
                if (nodes[i] != segment.From)
                    Array.Reverse(points);
                bool Joint(TrackNode node) => node.CircuitJoint || Degree(node) == 1;
                var piece = new Piece(segment.Id, CircuitOf[segment.Id], points, Joint(segment.From), Joint(segment.To));
                Pieces.Add(piece);
                BySegment[segment.Id] = piece;
                LaneLow = Math.Min(LaneLow, (int)Math.Floor(points.Min(p => p.Y)));
                LaneHigh = Math.Max(LaneHigh, (int)Math.Ceiling(points.Max(p => p.Y)));
            }
        }

        // (The control point signals.)
        foreach (var node in line.SelectMany(s => (TrackNode[])[s.From, s.To]).Distinct())
            foreach (var signal in network.SignalsAt(node))
            {
                if (signal.Kind != SignalKind.Controlled || network.FacingSegment(signal) is not { } onto || !BySegment.TryGetValue(onto.Id, out var piece))
                    continue;
                var lane = onto.From == node ? piece.Points[0].Y : piece.Points[^1].Y;
                Signals.Add(new SignalMark(signal.Id, node.Id, X(node), lane, X(TrackNetwork.Other(onto, node)) >= X(node)));
            }

        // (The switches: at each one's points, its ways out.)
        var lineNodes = line.SelectMany(s => (TrackNode[])[s.From, s.To]).ToHashSet();
        foreach (var junction in network.Junctions.Values)
        {
            if (junction.Kind == JunctionKind.Diamond)
                continue;
            foreach (var id in junction.Points)
            {
                if (!network.Nodes.TryGetValue(id, out var points) || !lineNodes.Contains(points))
                    continue;
                var ways = WaysOf(junction, points, Out(points));
                if (ways.Count == 0)
                    continue;
                Switches.Add(new SwitchMark(junction.Id, X(points), NodeLane(points), [.. ways]));
            }
        }

        // (Labels: each control point (its controlled switches together), its milepost; each siding's length; the places; the line.)
        var mileposts = new List<(double Raw, double Mile)>();
        var places = new List<(double Raw, string Name)>();
        foreach (var routeObject in network.Objects.Values)
        {
            if (routeObject.Kind != ObjectKind.Sign || routeObject.Model is not (SignMeshes.Milepost or SignMeshes.StationSign))
                continue;
            if (NearestAlong(network, line, along, (routeObject.X, routeObject.Z), 120.0) is not { } raw)
                continue;
            var lines = routeObject.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (routeObject.Model == SignMeshes.Milepost)
            {
                if (lines.Length > 0 && double.TryParse(lines[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var mile))
                    mileposts.Add((raw, mile));
            }
            else if (lines.Length > 0)
                places.Add((raw, string.Join(' ', lines)));
        }

        mileposts.Sort((p, q) => p.Raw.CompareTo(q.Raw));
        double? MileAt(double raw)
        {
            if (mileposts.Count < 2)
                return null;
            var k = Math.Clamp(mileposts.FindLastIndex(m => m.Raw <= raw), 0, mileposts.Count - 2);
            var (p, q) = (mileposts[k], mileposts[k + 1]);
            if (q.Raw - p.Raw < 1.0)
                return p.Mile;
            return p.Mile + (raw - p.Raw) / (q.Raw - p.Raw) * (q.Mile - p.Mile);
        }

        var controlled = network.Junctions.Values.Where(j => j.Controlled && j.Kind != JunctionKind.Diamond)
            .Select(j => (Junction: j, Node: j.Points.Select(id => network.Nodes.GetValueOrDefault(id)).FirstOrDefault(n => n is not null && lineNodes.Contains(n))))
            .Where(j => j.Node is not null).OrderBy(j => along.GetValueOrDefault(j.Node!)).ToList();
        for (var k = 0; k < controlled.Count;)
        {
            var group = new List<(TrackJunction Junction, TrackNode? Node)> { controlled[k] };
            while (k + group.Count < controlled.Count && X(controlled[k + group.Count].Node!) - X(group[^1].Node!) < 2.5f)
                group.Add(controlled[k + group.Count]);
            k += group.Count;
            var raws = group.Select(g => along.GetValueOrDefault(g.Node!)).ToList();
            var middle = (raws.Min() + raws.Max()) * 0.5;
            var name = group.Select(g => g.Junction.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? $"CP {group.Min(g => g.Junction.Id)}";
            var top = group.Max(g => laneOf.GetValueOrDefault(g.Node!)) ;
            Labels.Add(new Label(name.ToUpperInvariant(), (float)Board(middle), top + 1.6f, LabelKind.ControlPoint));
            if (MileAt(middle) is { } mile)
                Labels.Add(new Label(mile.ToString("0.0", CultureInfo.InvariantCulture), (float)Board(middle), top + 2.2f, LabelKind.Milepost));
        }

        foreach (var chain in chains.Where(c => !c.Spine && !c.Slant && c.Length > 300.0))
        {
            var (la, lb) = (NodeLane(chain.Start), NodeLane(chain.End));
            if (la == chain.Lane || lb == chain.Lane || Degree(chain.Start) < 3 || Degree(chain.End) < 3)
                continue;
            var feet = Math.Round(chain.Length / 0.3048 / 10.0) * 10.0;
            Labels.Add(new Label(feet.ToString("0", CultureInfo.InvariantCulture), (X(chain.Start) + X(chain.End)) * 0.5f, chain.Lane + 0.6f * Math.Sign(chain.Lane), LabelKind.Siding));
        }

        foreach (var (raw, name) in places)
            Labels.Add(new Label(name.ToUpperInvariant(), (float)Board(raw), -1.2f, LabelKind.Place));
        if ((line.Find(s => spine.Contains(s) && s.Name is { Length: > 0 }) ?? line.Find(s => s.Name is { Length: > 0 }))?.Name is { } lineName)
            Labels.Add(new Label(lineName, start, -1.2f, LabelKind.Line));

        // (Where another line joins: its name, pointing the way it goes off.)
        var middleX = marks.Count == 0 ? start : start + marks[^1].Board * 0.5;
        var told = new List<(float X, string Other)>();
        foreach (var (node, other) in joins.OrderBy(j => X(j.Node)))
        {
            var x = X(node);
            if (other.Length == 0 || told.Exists(t => t.Other == other && Math.Abs(t.X - x) < 4f))
                continue;
            told.Add((x, other));
            Labels.Add(new Label(x < middleX ? $"<< {other}" : $"{other} >>", x, NodeLane(node) - 0.6f, LabelKind.Joins));
        }

        // (Each control point's name and milepost over the highest track under it.)
        for (var k = 0; k < Labels.Count; k++)
        {
            var label = Labels[k];
            if (label.Kind is not (LabelKind.ControlPoint or LabelKind.Milepost) || label.X < start)
                continue;
            var top = 0f;
            foreach (var piece in Pieces)
                foreach (var p in piece.Points)
                    if (Math.Abs(p.X - label.X) < 1.2f)
                        top = Math.Max(top, p.Y);
            Labels[k] = label with { Lane = top + (label.Kind == LabelKind.ControlPoint ? 1.0f : 1.6f) };
        }

        return marks.Count == 0 ? 0.0 : marks[^1].Board;
    }

    /// The layout as board pages, a page for each line (its subdivision; the editor's draft, the game's pages for a route with none
    /// drawn): its track as items on the grid (Y down), a circuit's each straight run one piece; its control point signals; its labels. Only
    /// lines with a name, unless none has.
    public List<BoardPage> Pages(TrackNetwork network, string? only = null, IReadOnlyDictionary<string, SubdivisionInfo>? subdivisions = null)
    {
        var pages = new List<BoardPage>();
        var named = Lines.Exists(l => l.Name.Length > 0);
        foreach (var (start, length, name) in Lines)
        {
            if ((named && name.Length == 0) || (only is not null && name != only))
                continue;
            bool In(float x) => x >= start - 0.01f && x <= start + length + 0.01f;
            var items = TrackItems(network, start, In);
            foreach (var mark in Signals.Where(m => In(m.X)))
                items.Add(new BoardItem
                {
                    Kind = BoardItemKind.Signal, X0 = Snap(mark.X - start), Y0 = -(mark.Lane + (mark.East ? -0.42f : 0.42f)), Signal = mark.Signal, Flip = !mark.East,
                    Middles = network.Nodes.TryGetValue(mark.Joint, out var joint) ? [(joint.X, joint.Z)] : [],
                });
            foreach (var label in Labels.Where(l => In(l.X) && l.Kind != LabelKind.Line))
                items.Add(new BoardItem
                {
                    Kind = BoardItemKind.Label, X0 = label.X - start, Y0 = -label.Lane,
                    Text = label.Kind == LabelKind.Milepost && subdivisions is not null ? Subdivisions.Milepost(subdivisions, name, label.Text) : label.Text,
                    Style = label.Kind switch
                    {
                        LabelKind.ControlPoint => BoardLabelStyle.ControlPoint,
                        LabelKind.Milepost => BoardLabelStyle.Milepost,
                        LabelKind.Siding => BoardLabelStyle.Siding,
                        _ => BoardLabelStyle.Place,
                    },
                });
            Spread(items);
            pages.Add(new BoardPage(name.Length > 0 ? name : "Line", items, name));
        }

        return pages;
    }

    private static float Snap(float v) => MathF.Floor(v * 2f + 0.5f) / 2f;

    /// A line's track as a page's items, on its half squares: each circuit's straight runs end to end one piece each, however many
    /// segments are under it; a slanting run off a switch's points that switch's way, its first end at the points (a crossover, between
    /// two switches, halved between them). A run too short to show goes with the piece beside it.
    private List<BoardItem> TrackItems(TrackNetwork network, float start, Func<float, bool> within)
    {
        var edges = new Dictionary<int, List<(float2 P, float2 Q, int Segment)>>();
        foreach (var piece in Pieces)
        {
            if (!within(piece.Points[0].X) || !network.Segments.ContainsKey(piece.Segment))
                continue;
            if (!edges.TryGetValue(piece.Circuit, out var list))
                edges[piece.Circuit] = list = [];
            for (var i = 1; i < piece.Points.Length; i++)
                list.Add((piece.Points[i - 1], piece.Points[i], piece.Segment));
        }

        var items = new List<BoardItem>();
        var slivers = new List<(float2 At, List<int> Segments)>();
        foreach (var list in edges.Values)
        {
            var left = list.OrderByDescending(e => Long(e.P, e.Q)).ToList();
            while (left.Count > 0)
            {
                var (p, q, first) = left[0];
                left.RemoveAt(0);
                var segments = new List<int> { first };
                var length = Long(p, q);
                if (length > 1e-3f)
                {
                    // (Along it: from its first end, so far; and how far off it.)
                    var way = (q - p) / length;
                    var from = p;
                    float Along(float2 r) => (r.X - from.X) * way.X + (r.Y - from.Y) * way.Y;
                    float Off(float2 r) => Math.Abs((r.X - from.X) * way.Y - (r.Y - from.Y) * way.X);
                    var (low, high) = (0f, length);
                    for (var grown = true; grown;)
                    {
                        grown = false;
                        for (var k = left.Count - 1; k >= 0; k--)
                        {
                            var e = left[k];
                            var (a, b) = (Math.Min(Along(e.P), Along(e.Q)), Math.Max(Along(e.P), Along(e.Q)));
                            if (Off(e.P) > 0.03f || Off(e.Q) > 0.03f || a > high + 0.03f || b < low - 0.03f)
                                continue;
                            (low, high) = (Math.Min(low, a), Math.Max(high, b));
                            segments.Add(e.Segment);
                            left.RemoveAt(k);
                            grown = true;
                        }
                    }

                    (p, q) = (from + way * low, from + way * high);
                }

                segments = [.. segments.Distinct()];
                var (x0, y0, x1, y1) = (Snap(p.X - start), Snap(-p.Y), Snap(q.X - start), Snap(-q.Y));
                if (x0 == x1 && y0 == y1)
                {
                    slivers.Add((new float2(x0, y0), segments));
                    continue;
                }

                var item = new BoardItem
                {
                    Kind = BoardItemKind.Track, X0 = x0, Y0 = y0, X1 = x1, Y1 = y1, Segments = [.. segments],
                    Middles = [.. segments.Select(id => BoardPages.MiddleOf(network.Segments[id]))],
                };
                if (y0 == y1)
                {
                    items.Add(x0 < x1 ? item : Turned(item));
                    continue;
                }

                (int Junction, int Route)? SwitchAt(float2 end)
                {
                    foreach (var mark in Switches)
                        if (Math.Abs(mark.X - end.X) < 0.3f && Math.Abs(mark.Lane - end.Y) < 0.3f)
                            foreach (var (segment, route) in mark.Ways)
                                if (segments.Contains(segment))
                                    return (mark.Junction, route);
                    return null;
                }

                var (atP, atQ) = (SwitchAt(p), SwitchAt(q));
                if (atP is { } one && atQ is { } two)
                {
                    var (mx, my) = ((x0 + x1) * 0.5f, (y0 + y1) * 0.5f);
                    items.Add(item with { X1 = mx, Y1 = my, Junction = one.Junction, Route = one.Route });
                    items.Add(Turned(item) with { X1 = mx, Y1 = my, Junction = two.Junction, Route = two.Route });
                }
                else if (atP is { } here)
                    items.Add(item with { Junction = here.Junction, Route = here.Route });
                else if (atQ is { } there)
                    items.Add(Turned(item) with { Junction = there.Junction, Route = there.Route });
                else
                    items.Add(item);
            }
        }

        // (Ones brought together by the grid, one.)
        for (var i = 0; i < items.Count; i++)
            for (var k = items.Count - 1; k > i; k--)
            {
                var (one, two) = (items[i], items[k]);
                if (one.Junction >= 0 || two.Junction >= 0 || one.Y0 != one.Y1 || two.Y0 != two.Y1 || one.Y0 != two.Y0 || one.X1 < two.X0 || two.X1 < one.X0 ||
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

        // (A switch with no slanting way: its leg's track, for a square from the points.)
        foreach (var mark in Switches)
        {
            if (!within(mark.X) || items.Exists(i => i.Junction == mark.Junction))
                continue;
            var (x, y) = (Snap(mark.X - start), Snap(-mark.Lane));
            foreach (var (segment, route) in mark.Ways.OrderByDescending(w => w.Route))
            {
                var k = items.FindIndex(i => i.Junction < 0 && i.Segments.Contains(segment) && i.Y0 == y && i.Y1 == y && i.X0 <= x && i.X1 >= x);
                if (k < 0 || !BySegment.TryGetValue(segment, out var piece))
                    continue;
                var item = items[k];
                var ahead = (piece.Points[0].X + piece.Points[^1].X) * 0.5f - start > x;
                var far = ahead ? item.X1 : item.X0;
                if (far == x)
                    continue;
                if (ahead ? item.X0 < x : item.X1 > x)
                    items.Add(ahead ? item with { X1 = x } : item with { X0 = x });
                // (A square of it at most: the rest is plain track.)
                var near = ahead ? Math.Min(far, x + 1f) : Math.Max(far, x - 1f);
                if (near != far)
                    items.Add(ahead ? item with { X0 = near } : item with { X1 = near });
                items[k] = item with { X0 = x, X1 = near, Junction = mark.Junction, Route = route };
                break;
            }
        }

        foreach (var (at, segments) in slivers)
        {
            var beside = items.FindIndex(i => Long(new float2(i.X0, i.Y0), at) < 0.6f || Long(new float2(i.X1, i.Y1), at) < 0.6f);
            if (beside < 0)
                continue;
            var ids = items[beside].Segments.Concat(segments).Distinct().ToArray();
            items[beside] = items[beside] with { Segments = ids, Middles = [.. ids.Select(id => BoardPages.MiddleOf(network.Segments[id]))] };
        }

        return items;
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

    /// A switch's ways out of its points (of the segments given there), each a segment and the junction route that lines it: a
    /// turnout's leg route 1, its straight route 0; a wye's left route 0, its right 1. None if no leg's among them.
    public static List<(int Segment, int Route)> WaysOf(TrackJunction junction, TrackNode points, IEnumerable<TrackSegment> segments)
    {
        var all = segments.ToList();
        var legs = all.Where(s => junction.Legs.Contains(s.Id)).ToList();
        var ways = new List<(int, int)>();
        if (legs.Count == 0)
            return ways;
        if (junction.Kind == JunctionKind.Wye && legs.Count >= 2)
        {
            var ordered = legs.OrderBy(s => Array.IndexOf(junction.Legs, s.Id)).ToList();
            ways.Add((ordered[0].Id, 0));
            ways.Add((ordered[1].Id, 1));
            return ways;
        }

        var leg = legs[0];
        var (lx, lz) = TrackNetwork.Leaving(leg, points);
        // (Straight on: the other way out the same way as the leg.)
        var straight = all.Where(s => s != leg && !junction.Legs.Contains(s.Id))
            .Select(s => (Segment: s, Way: TrackNetwork.Leaving(s, points))).OrderByDescending(s => s.Way.X * lx + s.Way.Z * lz).FirstOrDefault();
        ways.Add((leg.Id, 1));
        if (straight.Segment is { } on)
            ways.Add((on.Id, 0));
        return ways;
    }

    /// The track the signals govern: from each signal on, the way it faces, to the next signal facing the same way (or the end of the
    /// track, or yard track): through a controlled switch both ways, through a hand-thrown one only straight on (its leg kept alone, a
    /// spur's stub). Yards and industry tracks laid off the main by hand aren't on the board.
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
            if (!network.Nodes.TryGetValue(signal.Joint, out var joint) || network.FacingSegment(signal) is not { } onto || TrackCircuit.IsDark(onto))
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
            var onward = node.Segments.Where(s => s != segment && !TrackCircuit.IsDark(s) && IsStraightOn(segment, s, node)).ToList();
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
                        else
                            signalled.Add(leg);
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

    /// How far along a line (from its A) the place on it nearest a point is, if any's within reach (metres).
    private static double? NearestAlong(TrackNetwork network, List<TrackSegment> line, Dictionary<TrackNode, double> along, (double X, double Z) p, double reach)
    {
        double? best = null;
        var nearest = reach * reach;
        foreach (var segment in network.SegmentsNear(p, reach))
        {
            if (!along.TryGetValue(segment.From, out var from) || !along.TryGetValue(segment.To, out var to) || !line.Contains(segment))
                continue;
            var t = segment.Part.NearestShare(p);
            var q = segment.Part.At(t);
            var d = (q.X - p.X) * (q.X - p.X) + (q.Z - p.Z) * (q.Z - p.Z);
            if (d < nearest)
                (nearest, best) = (d, from + (to - from) * t);
        }

        return best;
    }

    /// The node furthest along the track from one (by length), how far each is from it, and the segment each was reached by.
    private static (TrackNode Far, Dictionary<TrackNode, double> Along, Dictionary<TrackNode, TrackSegment> Back) Furthest(TrackNode from,
        Func<TrackNode, IEnumerable<TrackSegment>> segments)
    {
        var along = new Dictionary<TrackNode, double> { [from] = 0.0 };
        var back = new Dictionary<TrackNode, TrackSegment>();
        var queue = new PriorityQueue<TrackNode, double>();
        queue.Enqueue(from, 0.0);
        var far = from;
        while (queue.TryDequeue(out var node, out var d))
        {
            if (d > along[node])
                continue;
            if (d > along[far])
                far = node;
            foreach (var segment in segments(node))
            {
                var other = TrackNetwork.Other(segment, node);
                var to = d + segment.Part.Length;
                if (!along.TryGetValue(other, out var known) || to < known)
                {
                    along[other] = to;
                    back[other] = segment;
                    queue.Enqueue(other, to);
                }
            }
        }

        return (far, along, back);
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
