namespace Highball.World;

/// A segment's grade: its heights at evenly spaced stations along its part, the first at its part's From, the last at its To (the
/// grading worker's, GradeSolver; or, till it's been graded, just its two nodes'), eased between them (Catmull-Rom: no kink at a
/// station). And where its part lies along its run (S0 at its part's From, S1 at its To; its run's length): the ties are laid evenly
/// through a whole run. Turned (S0 and S1 swapped, its part reversed), its heights are read the other way with it (they're kept by
/// where along the run they are: From0 and To0, as made).
public readonly record struct SegmentProfile(double[] Heights, double S0, double S1, double RunLength, double From0, double To0)
{
    public SegmentProfile(double[] heights, double s0, double s1, double runLength) : this(heights, s0, s1, runLength, s0, s1)
    {
    }

    /// Its run, as far as its length.
    public SegmentRun Run => new(RunLength);

    /// The track's height a share t of the way along the segment's part.
    public double HeightAt(double t)
    {
        var s = S0 + (S1 - S0) * Math.Clamp(t, 0.0, 1.0);
        var u = Math.Abs(To0 - From0) > 1e-9 ? (s - From0) / (To0 - From0) : t;
        var h = Heights;
        var n = h.Length - 1;
        if (n <= 0)
            return h.Length == 1 ? h[0] : 0.0;
        var x = Math.Clamp(u, 0.0, 1.0) * n;
        var k = Math.Min((int)Math.Floor(x), n - 1);
        var f = x - k;
        var (p1, p2) = (h[k], h[k + 1]);
        var p0 = k > 0 ? h[k - 1] : 2.0 * p1 - p2;
        var p3 = k + 2 <= n ? h[k + 2] : 2.0 * p2 - p1;
        return 0.5 * (2.0 * p1 + (p2 - p0) * f + (2.0 * p0 - 5.0 * p1 + 4.0 * p2 - p3) * f * f + (3.0 * p1 - p0 - 3.0 * p2 + p3) * f * f * f);
    }
}

/// A run of track, as long as it is.
public readonly record struct SegmentRun(double Length);

/// The track's vertical alignment: worked out by the grading worker (GradeSolver, a window of tiles at a time; TrackNetwork.Grading),
/// kept as each segment's heights at its stations and saved with its tile. Till a segment's been graded (laid just now), it runs
/// straight between its nodes' heights. A node's height is a placed node's target as laid (its Y: the ground under the trackbed there,
/// or the height of track beside it), or held exactly where it's held (set by hand).
public sealed partial class TrackNetwork
{
    /// A run: its segments in order from one laid node to the next (each with which way it's walked: from its From, or its To), their
    /// lengths, its two end nodes, and where along it each segment's part starts and ends (by segment id: SpanOf).
    private sealed record Run(List<(TrackSegment Segment, bool Forward)> Segments, TrackNode Start, TrackNode End, double Length,
        Dictionary<int, (double S0, double S1)> Spans)
    {
        /// The same run whichever of its segments it's walked from: its lowest segment's id.
        public int Key { get; } = Segments.Min(s => s.Segment.Id);
    }

    /// Each segment's run as last walked, by its id: walked again (when it's asked for) once the track's changed, or a tile round it's
    /// been read in or let go (TrackCache), the same Run for all its segments.
    private TrackCache<int, Run>? _runs;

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
    /// the one ahead: kept till the track next changes (not kept if reading tiles on the way changed it: walked again next time).
    private Run GradeRunOf(TrackSegment segment)
    {
        _runs ??= new TrackCache<int, Run>(this);
        if (_runs.TryGetValue(segment.Id, out var known))
            return known;
        var stamp = _runs.Stamp;
        var run = WalkRun(segment);
        _runs.SetAll(run.Segments.Select(r => r.Segment.Id), run, run.Segments.Select(r => r.Segment.Tile), stamp);
        return run;
    }

    private Run WalkRun(TrackSegment segment)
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

        // (Where along it each segment's part starts and ends: the part's From at the segment's From end if they match by place.)
        var spans = new Dictionary<int, (double S0, double S1)>(segments.Count);
        var s = 0.0;
        foreach (var (each, forward) in segments)
        {
            var piece = each.Part.Length;
            var partFromAtFrom = Squared(each.Part.From, each.From) <= Squared(each.Part.From, each.To);
            spans[each.Id] = partFromAtFrom == forward ? (s, s + piece) : (s + piece, s);
            s += piece;
        }

        return new Run(segments, start, node, s, spans);
    }

    /// How far a place is from a node, squared.
    public static double Squared((double X, double Z) p, TrackNode n) => (p.X - n.X) * (p.X - n.X) + (p.Z - n.Z) * (p.Z - n.Z);

    /// How near track already laid a node has to be laid (metres to the side, about two tracks' spacing) to take its height rather than
    /// the ground's: track beside track (double track, a siding, a yard's tracks) lies level with it.
    public const double NearTrack = 7.5;

    /// The height of the track already laid nearest a place (the route's metres), where it's within NearTrack: its grade's height at
    /// the point nearest; null if there's none. Not the track the change being made lays (a line being laid doesn't take its own
    /// height), though it counts track the change has only split (a turnout's lead); nor, for a node being moved, its own track (the
    /// runs it's on), nor, for a building, its own.
    public double? TrackHeightNear((double X, double Z) at, TrackNode? moving = null, int building = 0)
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
            if (own?.Contains(segment) == true || building != 0 && segment.Building == building || Laying(segment))
                continue;
            var distance = segment.Part.DistanceTo(at);
            if (distance < nearest)
                (best, nearest) = (segment, distance);
        }

        // (By paved track, the ground: its rails are level with it, its own height under it.)
        return best is null ? null : ProfileOf(best).HeightAt(best.Part.ShareOf(at)) + (best.Paved != Paving.None ? Crossings.RailTop : 0.0);
    }

    /// Whether the change being made lays a segment as new track (not where it's only split track that was there).
    private bool Laying(TrackSegment segment) =>
        _change is { } change && change.Added.Contains(segment) && !change.Removed.Any(r => r.Part.DistanceTo(segment.Part.At(0.5)) < 0.01);

    /// What a segment's grade's made from, as one number: the segment, and when its solved heights last changed (or, not solved yet,
    /// its nodes' heights). What's laid out from its grade is laid out again only when this changes.
    public int ProfileStamp(TrackSegment segment) =>
        _gradedAt.TryGetValue(segment.Id, out var at) && _solved.ContainsKey(segment.Id)
            ? HashCode.Combine(segment, at)
            : HashCode.Combine(segment, NodeHeight(segment.From), NodeHeight(segment.To));

    /// The tiles a segment's grade (ProfileOf) is worked out from: those its run's filed in.
    public IEnumerable<Tile> ProfileTiles(TrackSegment segment) => GradeRunOf(segment).Segments.Select(r => r.Segment.Tile);

    /// A segment's grade: its solved heights, or its nodes' joined straight till it's been graded.
    public SegmentProfile ProfileOf(TrackSegment segment)
    {
        var run = GradeRunOf(segment);
        var (s0, s1) = SpanOf(run, segment);
        // (A building's own track: level, as the building has it.)
        if (segment.Building == 0 && _solved.TryGetValue(segment.Id, out var solved) && solved.Length == GradeRules.Track.Intervals(segment.Part.Length) + 1)
            return new SegmentProfile(solved, s0, s1, run.Length);
        var (first, last) = EndsOf(segment);
        return new SegmentProfile([NodeHeight(first), NodeHeight(last)], s0, s1, run.Length);
    }

    /// Where along its run a segment's part starts (S0, at its From) and ends (S1).
    private static (double S0, double S1) SpanOf(Run run, TrackSegment segment) =>
        run.Spans.TryGetValue(segment.Id, out var span) ? span : (0.0, segment.Part.Length);

    /// The nodes at a segment's part's From and its To.
    private static (TrackNode First, TrackNode Last) EndsOf(TrackSegment segment) =>
        Squared(segment.Part.From, segment.From) <= Squared(segment.Part.From, segment.To) ? (segment.From, segment.To) : (segment.To, segment.From);

    /// A node's height as graded: held, its own; else the solved height of a segment from it, or its own where none's been graded.
    public double NodeHeight(TrackNode node)
    {
        if (node.Held)
            return node.Y;
        foreach (var segment in node.Segments)
            if (_solved.TryGetValue(segment.Id, out var solved) && solved.Length == GradeRules.Track.Intervals(segment.Part.Length) + 1)
                return EndsOf(segment).First == node ? solved[0] : solved[^1];
        return OnPaved(node) ? node.Y - Crossings.RailTop : node.Y;
    }
}
