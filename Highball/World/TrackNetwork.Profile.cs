namespace Highball.World;

/// A run of track's grade, along it from one end (s, metres, 0 to Length): starting at YA rising GA a metre, easing over CA into a
/// steady GM, and over the last CB into GB at its end, so that it comes out at the other end's height. The slope's continuous along
/// it, and the same either side of the nodes at its ends (both runs ease to the slope there), so the track has no kink anywhere.
public readonly record struct GradeProfile(double Length, double YA, double GA, double GM, double GB, double CA, double CB)
{
    public double HeightAt(double s)
    {
        s = Math.Clamp(s, 0.0, Length);
        if (s <= CA)
            return YA + GA * s + (CA > 0.0 ? (GM - GA) * s * s / (2.0 * CA) : 0.0);
        var eased = YA + (GA + GM) * 0.5 * CA;
        var steady = Length - CB;
        if (s <= steady)
            return eased + GM * (s - CA);
        var u = s - steady;
        return eased + GM * (steady - CA) + GM * u + (GB - GM) * u * u / (2.0 * CB);
    }
}

/// A segment's share of its run's grade: where along the run its part starts (S0, at the part's From) and ends (S1).
public readonly record struct SegmentProfile(GradeProfile Run, double S0, double S1)
{
    /// The track's height a share t of the way along the segment's part.
    public double HeightAt(double t) => Run.HeightAt(S0 + (S1 - S0) * t);
}

/// The track's vertical alignment. Only the nodes laid set it: a run of track between two of them (or a junction or an end) is one
/// grade, straight through the nodes made on the way (where it crosses a tile's edge, or between the pieces of a curve), whatever their
/// own heights. At a node laid between two runs both ease to the same slope there (the mean of their grades), over up to VerticalCurve
/// either side of it, so a change of grade is a vertical curve, not a kink; at a junction a run pairs with the run most nearly straight
/// on from it there; at an end it keeps its own grade. Worked out from the track as it is, for whatever draws or shapes the ground to it.
///
/// A node laid keeps the height it was laid at (its Y: the ground's there, or track's beside it) as its target; the track's graded
/// through it at its graded height (GradedY): the targets round it along the track smoothed, so the ground's bumps don't become humps
/// in the track, and kept to MaxGrade, so it climbs and falls only as track does. Each node's graded height is worked out only from
/// the track within GradeReach of it (twice that for what it's kept to), so an edit regrades only the track near it.
public sealed partial class TrackNetwork
{
    /// How far either side of a node a change of grade eases over at most (metres; no more than half a run).
    public const double VerticalCurve = 100.0;

    /// How far along the track the targets round a node are smoothed from (metres), and over how far their weight falls away (a
    /// Gaussian's width: bumps shorter than a few of these smooth out).
    public const double GradeReach = 300.0, GradeSpread = 100.0;

    /// The steepest the track's graded (rising or falling a metre in so many): 1.5%.
    public const double MaxGrade = 0.015;

    /// The nodes' smoothed targets and graded heights worked out (by their ids), for the network as it was (its Version): worked out
    /// again as they're asked for once it's changed.
    private readonly Dictionary<int, double> _smoothed = [], _graded = [];
    private int _gradedVersion = -1;

    /// A node laid's graded height: its own and the nodes round it's smoothed targets (Smoothed) kept to MaxGrade, as the mean of the
    /// highest and lowest they allow (each, the smoothed height of a node within GradeReach climbing or falling MaxGrade the way along
    /// the track to it). Where the smoothed heights already keep to it, it's this node's own.
    public double GradedY(TrackNode node)
    {
        Fresh();
        if (_graded.TryGetValue(node.Id, out var known))
            return known;
        var (highest, lowest) = (double.MaxValue, double.MinValue);
        foreach (var (other, along) in Within(node, GradeReach))
        {
            var smoothed = Smoothed(other);
            highest = Math.Min(highest, smoothed + MaxGrade * along);
            lowest = Math.Max(lowest, smoothed - MaxGrade * along);
        }

        return _graded[node.Id] = (highest + lowest) * 0.5;
    }

    /// The grade the track's graded at between two nodes laid, so far apart along it (rising from the first).
    public double GradeBetween(TrackNode a, TrackNode b, double length) => length > 1e-6 ? (GradedY(b) - GradedY(a)) / length : 0.0;

    private void Fresh()
    {
        if (_gradedVersion == Version)
            return;
        _smoothed.Clear();
        _graded.Clear();
        _gradedVersion = Version;
    }

    /// A node laid's target smoothed: the targets of the nodes laid within GradeReach of it along the track (itself among them), each
    /// weighted by how much track it stands for (half of every run from it) and by how near it is (a Gaussian of GradeSpread).
    private double Smoothed(TrackNode node)
    {
        if (_smoothed.TryGetValue(node.Id, out var known))
            return known;
        var (sum, weight) = (0.0, 0.0);
        foreach (var (other, along) in Within(node, GradeReach))
        {
            var share = Math.Max(GradeRuns(other).Sum(r => Math.Min(r.Length, GradeReach)) * 0.5, 1.0);
            var w = share * Math.Exp(-(along / GradeSpread) * (along / GradeSpread));
            (sum, weight) = (sum + other.Y * w, weight + w);
        }

        return _smoothed[node.Id] = weight > 0.0 ? sum / weight : node.Y;
    }

    /// The runs from a node laid, each as its far end and its length.
    private List<(TrackNode Far, double Length)> GradeRuns(TrackNode node)
    {
        var runs = new List<(TrackNode, double)>();
        var seen = new HashSet<TrackSegment>();
        foreach (var segment in node.Segments)
        {
            if (seen.Contains(segment))
                continue;
            var run = GradeRunOf(segment);
            seen.UnionWith(run.Segments.Select(s => s.Segment));
            runs.Add((run.Start == node ? run.End : run.Start, run.Length));
        }

        return runs;
    }

    /// The nodes laid within so far of a node along the track (itself first, at nothing), each at its nearest along it: from run to run
    /// through every node laid, junctions too.
    private List<(TrackNode Node, double Along)> Within(TrackNode start, double reach)
    {
        var best = new Dictionary<TrackNode, double> { [start] = 0.0 };
        var queue = new PriorityQueue<TrackNode, double>();
        queue.Enqueue(start, 0.0);
        var found = new List<(TrackNode, double)>();
        while (queue.TryDequeue(out var node, out var along))
        {
            if (along > best[node])
                continue;
            found.Add((node, along));
            foreach (var (far, length) in GradeRuns(node))
            {
                var next = along + length;
                if (next > reach || best.TryGetValue(far, out var was) && was <= next)
                    continue;
                best[far] = next;
                queue.Enqueue(far, next);
            }
        }

        return found;
    }

    /// A run: its segments in order from one laid node to the next (each with which way it's walked: from its From, or its To), their
    /// lengths, and its two end nodes.
    private sealed record Run(List<(TrackSegment Segment, bool Forward)> Segments, TrackNode Start, TrackNode End, double Length);

    /// Whether a node's made (a tile's edge, a curve's joint) and the track runs straight through it: the tiles round it read first, so
    /// one at a tile's edge has both its segments.
    private bool Through(TrackNode node)
    {
        if (!node.Made)
            return false;
        if (node.Kind == NodeKind.TileEdge && node.Segments.Count < 2)
            foreach (var (dx, dz) in (ReadOnlySpan<(double, double)>)[(-1.0, -1.0), (1.0, -1.0), (-1.0, 1.0), (1.0, 1.0)])
                EnsureLoaded(Tiles.Under(node.X + dx, node.Z + dz));
        return node.Segments.Count == 2;
    }

    /// The run a segment's in (as RunOf, the tiles a tile-edge node leads into read on the way), walked from its laid node behind it to
    /// the one ahead.
    private Run GradeRunOf(TrackSegment segment)
    {
        var behind = new List<(TrackSegment Segment, bool Forward)>();
        var node = segment.From;
        var from = segment;
        while (Through(node))
        {
            var next = node.Segments[0] == from ? node.Segments[1] : node.Segments[0];
            if (next == segment)
                break;
            var forward = next.To == node;
            behind.Add((next, forward));
            node = forward ? next.From : next.To;
            from = next;
        }

        var start = node;
        // (Found nearest first, each marked forward if it runs toward the segment: in order from the start.)
        behind.Reverse();
        var segments = behind.ToList();
        segments.Add((segment, true));
        node = segment.To;
        from = segment;
        while (Through(node))
        {
            var next = node.Segments[0] == from ? node.Segments[1] : node.Segments[0];
            if (next == segment)
                break;
            var forward = next.From == node;
            segments.Add((next, forward));
            node = forward ? next.To : next.From;
            from = next;
        }

        return new Run(segments, start, node, segments.Sum(s => s.Segment.Part.Length));
    }

    /// The node at a run's far end from a node, and its mean grade going away from it (as graded).
    private (TrackNode Far, double Grade) Away(Run run, TrackNode from)
    {
        var far = run.Start == from ? run.End : run.Start;
        return (far, GradeBetween(from, far, run.Length));
    }

    private static double Squared((double X, double Z) p, TrackNode n) => (p.X - n.X) * (p.X - n.X) + (p.Z - n.Z) * (p.Z - n.Z);

    /// The slope a run has at one of its end nodes, going away from the node into it: the mean of its own grade and the grade of the
    /// run straight on from it there (coming in), or its own where there's none.
    private double SlopeAt(Run run, TrackNode node, TrackSegment first)
    {
        var own = Away(run, node).Grade;
        var leaving = Leaving(first, node);
        TrackSegment? straightOn = null;
        var best = 0.0;
        foreach (var other in node.Segments)
        {
            if (other == first)
                continue;
            var way = Leaving(other, node);
            var against = -(way.X * leaving.X + way.Z * leaving.Z);
            if (against > best)
                (best, straightOn) = (against, other);
        }

        if (straightOn is null)
            return own;
        var coming = -Away(GradeRunOf(straightOn), node).Grade;
        return (own + coming) * 0.5;
    }

    /// The tiles whose track's grade a change reaches: those of every run it touched, and of the runs on from their ends (whose ease
    /// into them changes with them); and of every run within twice GradeReach of them (and a vertical curve more), whose nodes' graded
    /// heights the change's nodes are smoothed and kept to grade with.
    public HashSet<Tile> GradedTiles(TrackChange change)
    {
        var tiles = Touched(change);
        var ends = new HashSet<TrackNode>();
        foreach (var node in change.Moved.Keys.Concat(change.Added.Where(s => _segments.ContainsKey(s.Id)).SelectMany(s => (TrackNode[])[s.From, s.To]))
                     .Concat(change.Removed.SelectMany(s => (TrackNode[])[s.From, s.To])))
            foreach (var segment in node.Segments.Where(s => _segments.ContainsKey(s.Id)))
            {
                var run = GradeRunOf(segment);
                ends.Add(run.Start);
                ends.Add(run.End);
            }

        foreach (var end in ends)
            foreach (var (near, _) in Within(end, GradeReach * 2.0 + VerticalCurve))
                foreach (var segment in near.Segments)
                    tiles.UnionWith(GradeRunOf(segment).Segments.Select(s => s.Segment.Tile));
        return tiles;
    }

    /// The tiles of every run a change touched, and of the runs on from their ends.
    private HashSet<Tile> Touched(TrackChange change)
    {
        var tiles = new HashSet<Tile>();
        var touched = change.Added.Where(s => _segments.ContainsKey(s.Id)).ToList();
        foreach (var node in change.Moved.Keys.Concat(change.Removed.SelectMany(s => (TrackNode[])[s.From, s.To])))
            touched.AddRange(node.Segments.Where(s => _segments.ContainsKey(s.Id)));
        var seen = new HashSet<TrackSegment>();
        foreach (var segment in touched)
        {
            if (!seen.Add(segment))
                continue;
            var run = GradeRunOf(segment);
            seen.UnionWith(run.Segments.Select(s => s.Segment));
            tiles.UnionWith(run.Segments.Select(s => s.Segment.Tile));
            foreach (var end in (ReadOnlySpan<TrackNode>)[run.Start, run.End])
                foreach (var beside in end.Segments)
                    if (seen.Add(beside))
                        tiles.UnionWith(GradeRunOf(beside).Segments.Select(s => s.Segment.Tile));
        }

        return tiles;
    }

    /// How near track already laid a node has to be laid (metres to the side, about two tracks' spacing) to take its height rather than
    /// the ground's: track beside track (double track, a siding, a yard's tracks) lies level with it.
    public const double NearTrack = 7.5;

    /// The height of the track already laid nearest a place (the route's metres), where it's within NearTrack: its grade's height at
    /// the point nearest; null if there's none. Not the track the change being made lays (a line being laid doesn't take its own
    /// height), though it counts track the change has only split (a turnout's lead); nor, for a node being moved, its own track (the
    /// runs it's on).
    public double? TrackHeightNear((double X, double Z) at, TrackNode? moving = null)
    {
        HashSet<TrackSegment>? own = null;
        if (moving is not null)
        {
            own = [];
            foreach (var segment in moving.Segments)
                own.UnionWith(GradeRunOf(segment).Segments.Select(r => r.Segment));
        }

        TrackSegment? best = null;
        var nearest = NearTrack;
        foreach (var segment in SegmentsNear(at, NearTrack))
        {
            if (own?.Contains(segment) == true || Laying(segment))
                continue;
            var distance = segment.Part.DistanceTo(at);
            if (distance < nearest)
                (best, nearest) = (segment, distance);
        }

        return best is null ? null : ProfileOf(best).HeightAt(best.Part.ShareOf(at));
    }

    /// Whether the change being made lays a segment as new track (not where it's only split track that was there).
    private bool Laying(TrackSegment segment) =>
        _change is { } change && change.Added.Contains(segment) && !change.Removed.Any(r => r.Part.DistanceTo(segment.Part.At(0.5)) < 0.01);

    /// A segment's grade: its run's (easing at its ends into the runs on from them) and where along it the segment's part lies.
    public SegmentProfile ProfileOf(TrackSegment segment)
    {
        var run = GradeRunOf(segment);
        var (firstSegment, firstForward) = run.Segments[0];
        var (lastSegment, lastForward) = run.Segments[^1];
        var length = run.Length;
        var ga = SlopeAt(run, run.Start, firstSegment);
        var gb = -SlopeAt(run, run.End, lastSegment);
        var (ca, cb) = (Math.Min(VerticalCurve, length * 0.5), Math.Min(VerticalCurve, length * 0.5));
        var (ya, yb) = (GradedY(run.Start), GradedY(run.End));
        var gm = length - (ca + cb) * 0.5 > 1e-6 ? (yb - ya - ga * ca * 0.5 - gb * cb * 0.5) / (length - (ca + cb) * 0.5) : 0.0;
        var grade = new GradeProfile(length, ya, ga, gm, gb, ca, cb);

        // (Where the segment lies along the run, and which of its part's ends comes first.)
        var s = 0.0;
        foreach (var (each, forward) in run.Segments)
        {
            var piece = each.Part.Length;
            if (each == segment)
            {
                // The part's From is at the segment's From end if they match by place.
                var partFromAtFrom = Squared(each.Part.From, each.From) <= Squared(each.Part.From, each.To);
                var partFromFirst = partFromAtFrom == forward;
                return partFromFirst ? new SegmentProfile(grade, s, s + piece) : new SegmentProfile(grade, s + piece, s);
            }

            s += piece;
        }

        return new SegmentProfile(grade, 0.0, segment.Part.Length);
    }
}
