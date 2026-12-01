namespace Highball.World;

/// A bridge carrying the track over a gap: the run it's on (its segments in order, each where along the run its part starts and ends:
/// S0 at its part's From, S1 at its To), how far along the run it starts and ends (metres), and its piers as set by hand (shares of the
/// way from From to To; null where they're set evenly).
public sealed record TrackBridge(List<(TrackSegment Segment, double S0, double S1)> Run, double From, double To, double[]? Piers = null)
{
    /// A place on it, so far along its run: where its middle is, the way the run goes there, and the track's height.
    public ((double X, double Z) At, (double X, double Z) Way, double Height) Point(TrackNetwork network, double s)
    {
        foreach (var (segment, s0, s1) in Run)
        {
            if (s < Math.Min(s0, s1) - 1e-6 || s > Math.Max(s0, s1) + 1e-6)
                continue;
            var t = Math.Clamp((s - s0) / (s1 - s0), 0.0, 1.0);
            var way = segment.Part.DirectionAt(t);
            if (s1 < s0)
                way = (-way.X, -way.Z);
            return (segment.Part.At(t), way, network.ProfileOf(segment).HeightAt(t));
        }

        var (last, l0, l1) = Run[^1];
        return (last.Part.At(l1 > l0 ? 1.0 : 0.0), last.Part.DirectionAt(l1 > l0 ? 1.0 : 0.0), network.ProfileOf(last).HeightAt(l1 > l0 ? 1.0 : 0.0));
    }

    /// Its middle, where it's filed (the tile it's built in).
    public Tile Tile(TrackNetwork network) => Tiles.Under(Point(network, (From + To) * 0.5).At);

    /// The same bridge whichever tile it's looked at from: its run's first segment, and where along it it starts.
    public (TrackSegment, double) Key => (Run[0].Segment, From);

    /// The place on its run nearest a place: how far along the run, how far from it, and how far to its left.
    public (double S, double Distance, double Left) Nearest((double X, double Z) p)
    {
        var best = (S: 0.0, Distance: double.MaxValue, Left: 0.0);
        foreach (var (segment, s0, s1) in Run)
        {
            var t = segment.Part.NearestShare(p);
            var foot = segment.Part.At(t);
            var (dx, dz) = (p.X - foot.X, p.Z - foot.Z);
            var distance = Math.Sqrt(dx * dx + dz * dz);
            if (distance >= best.Distance)
                continue;
            var way = segment.Part.DirectionAt(t);
            if (s1 < s0)
                way = (-way.X, -way.Z);
            var left = JunctionGeometry.LeftOf(way);
            best = (s0 + (s1 - s0) * t, distance, dx * left.X + dz * left.Z);
        }

        return best;
    }
}

/// A bridge carrying tracks side by side (TrackNetwork.Groups): the bridges of its tracks (Members), one of them it's built along (Along:
/// the same one whichever tile it's gathered in), the stretch along Along's run they span together, each member's offset to Along's left
/// (Offsets, in Members' order), and its piers (shares of the way from From to To): Along's as set by hand, else evenly, no more than
/// TrackNetwork.BridgeSpanMost apart.
public sealed record BridgeGroup(TrackBridge Along, double From, double To, double[] Offsets, List<TrackBridge> Members)
{
    public double[] Piers => Along.Piers ?? Even(To - From);

    /// Piers set evenly across a length.
    public static double[] Even(double length)
    {
        var spans = Math.Max(1, (int)Math.Ceiling(length / TrackNetwork.BridgeSpanMost));
        return [.. Enumerable.Range(1, spans - 1).Select(i => (double)i / spans)];
    }

    /// Its middle's offset to Along's left (between its outer tracks).
    public double Middle => (Offsets.Max() + Offsets.Min()) * 0.5;
}

/// Where the track's carried over gaps (BridgesOf): along each run, every stretch where the track as graded stands more than BridgeAbove
/// over the ground under the trackbed for at least BridgeLeast (dips back under it shorter than BridgeGap bridged over with the rest);
/// and where a bridge's ends are set by hand (a Bridge object, both its ends on the run), that stretch, in place of those it overlaps.
/// The trackbed builds nothing under a bridge (BridgedOf); BridgeMeshes builds it. Worked out for a run the first time it's asked for, and
/// kept while what it's worked out from is the same (RunStamp: the run's segments, their heights, the bridges set by hand on it): after a
/// change, each run's checked once, and only those it touched looked for again.
public sealed partial class TrackNetwork
{
    /// How high over the ground the track has to stand to be bridged, for how far at least, and how short a stretch nearer it can be
    /// within a bridge (metres); how far apart along the run it's looked at.
    public const double BridgeAbove = 6.0, BridgeLeast = 15.0, BridgeGap = 10.0, BridgeStep = 2.0;

    /// How near its run a bridge's end set by hand has to be to be on it (metres); the most a span between piers reaches when they're set
    /// evenly (metres); how near each other two tracks' bridges have to be to be one (metres).
    private const double BridgeOnRun = 3.0, BridgeTogether = 7.0;
    public const double BridgeSpanMost = 22.0;

    private readonly Dictionary<(int, int), (List<TrackBridge> Bridges, int Stamp)> _bridges = [];

    /// Goes up when a run's bridges, looked for again, aren't what they were (what lists them is told by it, not by every grading).
    public int BridgesVersion { get; private set; }

    /// The runs checked against their stamps since the track, its grading or its objects last changed (and when that was).
    private readonly HashSet<(int, int)> _bridgesChecked = [];
    private (int Track, int Grade, int Objects) _bridgesOf = (-1, -1, -1);

    /// The runs whose bridges were looked for before all the ground under them was in, each as the tiles it runs through
    /// (TakeBridgesWaiting).
    private readonly Dictionary<(int, int), Tile[]> _bridgesWaiting = [];

    /// The tiles of the runs whose bridges were looked for before their ground was in and all of whose tiles' ground is in now (ready),
    /// to be looked for again; those runs forgotten here (the rest kept waiting).
    public HashSet<Tile> TakeBridgesWaiting(Func<Tile, bool> ready)
    {
        var taken = new HashSet<Tile>();
        foreach (var (run, tiles) in _bridgesWaiting.ToList())
            if (tiles.All(ready))
            {
                taken.UnionWith(tiles);
                _bridgesWaiting.Remove(run);
            }

        return taken;
    }

    /// The run a segment's on, each of its segments with where along the run its part starts and ends.
    public List<(TrackSegment Segment, double S0, double S1)> RunPieces(TrackSegment segment)
    {
        var run = GradeRunOf(segment);
        return [.. run.Segments.Select(r => (r.Segment, SpanOf(run, r.Segment).S0, SpanOf(run, r.Segment).S1))];
    }

    /// The bridges on the run a segment's on (groundAt: the ground under the trackbed, the route's metres; NaN where it's not in yet,
    /// none found there, and what's found not kept but the run's tiles marked waiting).
    public List<TrackBridge> BridgesOf(TrackSegment segment, Func<double, double, double> groundAt)
    {
        if (_bridgesOf != (Version, GradeVersion, ObjectsVersion))
        {
            _bridgesChecked.Clear();
            _bridgesOf = (Version, GradeVersion, ObjectsVersion);
        }

        var run = GradeRunOf(segment);
        var key = (Math.Min(run.Start.Id, run.End.Id), Math.Max(run.Start.Id, run.End.Id));
        if (_bridges.TryGetValue(key, out var known) && (_bridgesChecked.Contains(key) || known.Stamp == RunStamp(run)))
        {
            _bridgesChecked.Add(key);
            return known.Bridges;
        }

        var pieces = RunPieces(segment);
        var length = run.Length;
        var found = new List<TrackBridge>();
        var stretches = new List<(double From, double To)>();
        var probe = new TrackBridge(pieces, 0.0, length);
        double? start = null;
        var complete = true;
        var steps = Math.Max(1, (int)Math.Ceiling(length / BridgeStep));
        for (var k = 0; k <= steps; k++)
        {
            var s = length * k / steps;
            var (at, _, height) = probe.Point(this, s);
            var ground = groundAt(at.X, at.Z);
            complete &= !double.IsNaN(ground);
            var over = height - ground > BridgeAbove;
            if (over && start is null)
                start = s;
            else if (!over && start is { } from)
            {
                stretches.Add((from, s));
                start = null;
            }
        }

        if (start is { } open)
            stretches.Add((open, length));
        // (Joined across short dips; kept where long enough.)
        var joined = new List<(double From, double To)>();
        foreach (var stretch in stretches)
            if (joined.Count > 0 && stretch.From - joined[^1].To < BridgeGap)
                joined[^1] = (joined[^1].From, stretch.To);
            else
                joined.Add(stretch);
        var set = BridgeObjectsOn(probe);
        found.AddRange(joined.Where(j => j.To - j.From >= BridgeLeast && !set.Any(o => j.From < o.Stretch.To && j.To > o.Stretch.From))
            .Select(j => new TrackBridge(pieces, j.From, j.To)));
        found.AddRange(set.Select(o => new TrackBridge(pieces, o.Stretch.From, o.Stretch.To, o.Bridge.Piers)));
        found.Sort((a, b) => a.From.CompareTo(b.From));
        if (complete)
        {
            if (known.Bridges is { } had && !SameBridges(had, found))
                BridgesVersion++;
            _bridges[key] = (found, RunStamp(run));
            _bridgesChecked.Add(key);
            _bridgesWaiting.Remove(key);
        }
        else
            _bridgesWaiting[key] = [.. pieces.Select(p => p.Segment.Tile).Distinct()];
        return found;
    }

    /// Whether two runs' bridges are the same: as many, each over the same stretch with the same piers.
    private static bool SameBridges(List<TrackBridge> a, List<TrackBridge> b) =>
        a.Count == b.Count && a.Zip(b).All(p => Math.Abs(p.First.From - p.Second.From) < 0.01 && Math.Abs(p.First.To - p.Second.To) < 0.01 &&
            (p.First.Piers ?? []).SequenceEqual(p.Second.Piers ?? []));

    /// What a run's bridges are worked out from, as one number: its segments (the same ones, in order), each one's heights (when they
    /// were solved; or, not solved yet, its nodes' heights), and the bridges set by hand round it (their places).
    private int RunStamp(Run run)
    {
        var stamp = new HashCode();
        var tiles = new HashSet<Tile>();
        foreach (var (segment, _) in run.Segments)
        {
            stamp.Add(ProfileStamp(segment));
            tiles.Add(segment.Tile);
        }

        foreach (var tile in tiles)
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                    if (_tileObjects.TryGetValue(new Tile(tile.I + di, tile.J + dj), out var objects))
                        foreach (var o in objects.Values)
                            if (o.Kind == ObjectKind.Bridge)
                            {
                                stamp.Add((o.Id, o.X, o.Z, o.EndX, o.EndZ));
                                foreach (var pier in o.Piers ?? [])
                                    stamp.Add(pier);
                            }
        return stamp.ToHashCode();
    }

    /// The bridges set by hand on a bridge's run (both their ends on it), each with the stretch of the run it sets.
    private List<(RouteObject Bridge, (double From, double To) Stretch)> BridgeObjectsOn(TrackBridge run)
    {
        var tiles = new HashSet<Tile>();
        foreach (var (segment, _, _) in run.Run)
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                    tiles.Add(new Tile(segment.Tile.I + di, segment.Tile.J + dj));
        var on = new List<(RouteObject, (double, double))>();
        foreach (var tile in tiles)
        {
            if (!_tileObjects.TryGetValue(tile, out var objects))
                continue;
            foreach (var o in objects.Values)
                if (o.Kind == ObjectKind.Bridge && run.Nearest((o.X, o.Z)) is { Distance: <= BridgeOnRun } a &&
                    run.Nearest((o.EndX, o.EndZ)) is { Distance: <= BridgeOnRun } b && Math.Abs(b.S - a.S) > 1.0)
                    on.Add((o, (Math.Min(a.S, b.S), Math.Max(a.S, b.S))));
        }

        return on;
    }

    /// The bridge set by hand that sets a bridge (on its run, overlapping it), if there's one.
    public RouteObject? BridgeObjectOf(TrackBridge bridge) =>
        BridgeObjectsOn(bridge).Where(o => o.Stretch.From < bridge.To && o.Stretch.To > bridge.From).Select(o => o.Bridge).FirstOrDefault();

    /// Bridges gathered into ones that carry tracks side by side: running the same way (within a few degrees), each within BridgeTogether
    /// of another of them at its middle, spanning the same gap.
    public static List<BridgeGroup> Groups(List<TrackBridge> bridges, TrackNetwork network)
    {
        var groups = new List<List<TrackBridge>>();
        foreach (var bridge in bridges)
        {
            var (middle, way, _) = bridge.Point(network, (bridge.From + bridge.To) * 0.5);
            bool Beside(TrackBridge other)
            {
                var n = other.Nearest(middle);
                var there = other.Point(network, n.S).Way;
                return Math.Abs(n.Left) < BridgeTogether && Math.Abs(way.X * there.X + way.Z * there.Z) > 0.99 && n.S > other.From - 5.0 && n.S < other.To + 5.0;
            }

            var group = groups.Find(g => g.Exists(Beside));
            if (group is not null)
                group.Add(bridge);
            else
                groups.Add([bridge]);
        }

        var gathered = new List<BridgeGroup>();
        foreach (var group in groups)
        {
            // (Along the same track whichever tile it's gathered in: its first segment's lowest number.)
            var along = group.MinBy(g => (g.Run[0].Segment.Id, g.From))!;
            var (from, to) = (along.From, along.To);
            var offsets = new List<double>();
            foreach (var member in group)
            {
                offsets.Add(member == along ? 0.0 : along.Nearest(member.Point(network, (member.From + member.To) * 0.5).At).Left);
                foreach (var end in (ReadOnlySpan<double>)[member.From, member.To])
                {
                    var s = along.Nearest(member.Point(network, end).At).S;
                    (from, to) = (Math.Min(from, s), Math.Max(to, s));
                }
            }

            gathered.Add(new BridgeGroup(along, from, to, [.. offsets], group));
        }

        return gathered;
    }

    /// The stretches of a segment's part its run's bridges carry (shares of the way along it), or null where there are none.
    public (double From, double To)[]? BridgedOf(TrackSegment segment, Func<double, double, double> groundAt)
    {
        var bridges = BridgesOf(segment, groundAt);
        if (bridges.Count == 0)
            return null;
        var run = GradeRunOf(segment);
        var (s0, s1) = SpanOf(run, segment);
        var shares = new List<(double, double)>();
        foreach (var bridge in bridges)
        {
            var (a, b) = ((bridge.From - s0) / (s1 - s0), (bridge.To - s0) / (s1 - s0));
            var (from, to) = (Math.Clamp(Math.Min(a, b), 0.0, 1.0), Math.Clamp(Math.Max(a, b), 0.0, 1.0));
            if (to > from)
                shares.Add((from, to));
        }

        return shares.Count > 0 ? [.. shares] : null;
    }
}
