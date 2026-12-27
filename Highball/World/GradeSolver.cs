namespace Highball.World;

/// The track in a window of the route as the grading worker takes it (TrackNetwork.GradeWindowAt, on the main thread), or a road's round
/// a change (RoadNetwork.Regrade): every segment in the window's inner tiles, and those in its margin (within GradeSolver.Margin of them),
/// each as its stations (a point every Rules.Spacing or less along its part, from its part's From; the first and last at its nodes), the ground under the trackbed at each, the
/// heights it's graded at now (its solved ones, or its nodes' joined straight), and whether those are solved (the ground NaN where it's
/// not in yet), and where the ground over it isn't to be followed (LetGo: through a tunnel set by hand, and under a road's embankment
/// where a road crosses over it; none for a road), whether it's paved (its Ground the heights it's to lie at) and whether it's a main line; the nodes at their ends;
/// the diamonds where two of them cross; and how it's graded (Rules).
public sealed record GradeWindow(Tile Centre, int NetworkVersion, GradeWindow.Segment[] Segments, Dictionary<int, GradeWindow.Node> Nodes,
    GradeWindow.Diamond[] Diamonds, GradeRules Rules)
{
    public sealed record Segment(int Id, TrackPart Part, bool Inner, bool Leg, int From, int To, (double X, double Z)[] Points, double[] Ground,
        double[] Now, bool Solved, double[]? Fine = null, bool[]? LetGo = null, bool Paved = false, bool Main = false);

    /// How many samples of the ground a segment's Fine has to a station (Fine: the ground along it closer together than its stations, so
    /// a gap between two of them isn't missed; none for a road).
    public const int FineEach = 4;

    public readonly record struct Node(double Y, bool Placed, bool Held);

    public readonly record struct Diamond(int A, int B, (double X, double Z) At);
}

/// How a kind of way's graded (GradeSolver): its stations' spacing at most (metres); how stiffly it bends (the fourth power of the length
/// over which it follows the ground); the steepest it climbs (rising a metre in so many); how far below it the ground has to be for it to
/// carry straight across (a gap); whether way beside way is kept level with it; and how far under the ground it has
/// to be held, as steep as it can climb, for it to go on straight through (a hill, tunnelled; never, for a road).
public sealed record GradeRules(double Spacing, double Bend, double MaxGrade, double GapDrop, bool Beside, double HillDepth)
{
    /// Track: long vertical curves (about 150 m), 3% at most (Cajon's south track, its steepest: so a mountain line keeps to the ground
    /// rather than cutting under it), gaps bridged or banked, tracks side by side level, through hills it can't climb more than 15 m
    /// under them (a single track's tunnel's portal wants 9.8 m over it; the deepest a cut's dug is ~27 m).
    public static readonly GradeRules Track = new(20.0, 5e8, 0.03, 3.0, true, 10.0);

    /// Roads: shorter vertical curves (about 60 m), 8% at most, following the ground over dips and hills, each road on its own; but over
    /// a gap it can't follow down into as gently as that (the ground 3 m below it), carried across, bridged (RoadBridges.GapsOn).
    public static readonly GradeRules Roads = new(10.0, 1.3e7, 0.08, 3.0, false, double.PositiveInfinity);

    /// How many stations a part of so long has between its ends (one at least).
    public int Intervals(double length) => Math.Max(1, (int)Math.Ceiling(length / Spacing - 1e-9));
}

/// The grade worked out for a window of track at once (Solve, on the grading worker): a height at every station of every segment in
/// it, as the least of
///   - its bending: how much its grade changes, station to station along each track and through every node it runs straight through
///     (a turnout's points: from its lead to either route), so changes of grade come as long vertical curves, not kinks;
///   - its keeping to the ground under the trackbed (lightly: bumps shorter than a few hundred metres are bent past), to its placed
///     nodes' heights (as laid: the ground there, or track's beside), and exactly to held nodes' (set by hand);
///   - paved track's keeping to its own heights (its rails level with the ground), all but exactly;
///   - its tracks' coming apart where they have to meet: through a turnout its reverse route at its straight route's height, at a
///     diamond the two tracks at one height; and, more lightly, track beside track (within Beside, near level now) level with it;
///   - its steepness past its rules' MaxGrade (after a first solve, those stretches held back to it, and solved again);
/// and over a gap (after a first solve, the ground well below the line) the ground's pull nearly let go, so it carries straight over;
/// and in a hill (held back to its MaxGrade, the ground still HillDepth over it) the ground's and placed nodes' pull nearly let go too,
/// so it goes on straight through (tunnelled), not climbing early onto banks and bridges to reach the top.
/// As the window's rules have it (GradeRules: track's, or a road's).
/// Every node one height for every track through it, so they all meet. The margin's track is solved with the rest so the inner tiles
/// see past their edges, held near its own solved heights where it has them; only the inner tiles' heights are kept. Solved by
/// conjugate gradients from the heights there now, so a change near little else takes few steps.
public static class GradeSolver
{
    /// How far past a window's inner tiles its margin reaches (metres).
    public const double Margin = 1000.0;

    /// The share of the ground's pull it keeps over a gap.
    private const double GapShare = 0.05;

    /// How far along the track, each way, the ground's looked at for a gap's two sides (metres): where it stands GapDrop or more over a
    /// station both ways, the station's in a gap.
    private const double GapReach = 200.0;

    /// How far to the side track runs beside a station for the two to be kept level (metres: a yard's or double track's spacing, and a
    /// little), and how near level they have to be now (metres: further apart, it's a flyover or a line climbing past, kept apart);
    /// how near a turnout's reverse route has to be to track to be held at its height (metres).
    public const double Beside = 7.5, BesideLevel = 1.5, TurnoutNear = 2.5;

    /// The terms' weights, a metre of track each where they're along it: keeping to the ground (its rules' Bend weighs its bending); a
    /// placed node, a held one; track beside track; a turnout's reverse route and a diamond (each place); the margin held to its solved
    /// heights; steepness held back.
    private const double GroundWeight = 1.0, PlacedWeight = 10.0, HeldWeight = 1e8, BesideWeight = 5.0,
        PavedWeight = 1e4, TurnoutWeight = 1e4, DiamondWeight = 1e5, MarginWeight = 100.0, SteepWeight = 1e4;

    /// How stiffly paved track and the track within TrackNetwork.PavedReach of it bends (GradeRules.Bend: vertical curves of about 35 m,
    /// a yard lead's), so it's back at its own height within about 100 m, not dragging the line it's off down with it.
    private const double PavedBend = 1.2e6;

    /// How near its answer a window with paved track is solved (Sparse's near): nearer, by as much as PavedWeight makes what it started
    /// from more, or the track round it's left where it was.
    private const double PavedNear = 1e-20;

    /// How many times at most the line's held back to its steepest and solved again (each time where it's still steeper, held harder).
    private const int SteepRounds = 8;

    /// How many times as hard the ground pulls where held back to its steepest the line's been pushed up off it (but not over a gap).
    private const double RaisedWeight = 10.0;

    /// How far apart a turnout's reverse route is sampled to hold it to its straight route (metres).
    private const double TurnoutStep = 5.0;

    /// Every inner segment's heights, by its id, at its stations.
    public static Dictionary<int, double[]> Solve(GradeWindow window)
    {
        var (segments, rules) = (window.Segments, window.Rules);
        // (Each station's unknown: a node's one for every track through it; the rest each their own.)
        var nodeIndex = new Dictionary<int, int>();
        var index = new int[segments.Length][];
        var count = 0;
        int NodeUnknown(int id) => nodeIndex.TryGetValue(id, out var k) ? k : nodeIndex[id] = count++;
        for (var s = 0; s < segments.Length; s++)
        {
            var n = segments[s].Points.Length - 1;
            var ix = new int[n + 1];
            ix[0] = NodeUnknown(segments[s].From);
            for (var k = 1; k < n; k++)
                ix[k] = count++;
            ix[n] = NodeUnknown(segments[s].To);
            index[s] = ix;
        }

        var start = new double[count];
        var seen = new bool[count];
        for (var s = 0; s < segments.Length; s++)
            for (var k = 0; k < index[s].Length; k++)
            {
                var u = index[s][k];
                if (!seen[u] || segments[s].Solved)
                    (start[u], seen[u]) = (segments[s].Now[k], true);
            }

        // The system: the ground (hardly at all in a gap, not at all in a hill let go), each node, bending, the ties. Built again once a hill's let
        // go, so what held it back to its steepest on its way up isn't kept.
        var gaps = Gaps(window);
        for (var s = 0; s < segments.Length; s++)
            if (segments[s].Paved)
                Array.Clear(gaps[s]);
        // (Where it's near paved track: bending short, and no longer level with the tracks beside it.)
        var toPaved = NearPaved(segments);
        bool NearIt(int s, double t) => toPaved is not null && toPaved[s] is var (from, to) && segments[s].Part.Length is var length &&
            Math.Min(from + t * length, to + (1.0 - t) * length) < TrackNetwork.PavedReach;
        var (hills, raised) = (segments.Select(s => new bool[s.Points.Length]).ToArray(), segments.Select(s => new bool[s.Points.Length]).ToArray());
        var nodesIn = new HashSet<int>();
        // (A node laid in a gap was put at the gap's bottom: it hardly pulls either.)
        var inGap = new HashSet<int>();
        for (var s = 0; s < segments.Length; s++)
        {
            if (gaps[s][0])
                inGap.Add(segments[s].From);
            if (gaps[s][^1])
                inGap.Add(segments[s].To);
        }

        var system = Build();
        Sparse Build()
        {
            var system = new Sparse(count, rules.Bend, toPaved is null ? 1e-12 : PavedNear);

            // Along each segment: the ground (hardly at all in a gap, so the first solve isn't drawn down into it), the margin held, and its
            // bending.
            for (var s = 0; s < segments.Length; s++)
            {
                var (seg, ix) = (segments[s], index[s]);
                var n = ix.Length - 1;
                var step = seg.Part.Length / n;
                for (var k = 0; k <= n; k++)
                {
                    var share = step * (k == 0 || k == n ? 0.5 : 1.0);
                    // (Ground not in yet (NaN) doesn't pull: what's round it holds it.)
                    if (!double.IsNaN(seg.Ground[k]))
                        system.Fit(ix[k], seg.Ground[k], seg.Paved ? PavedWeight * share : GroundWeight * share * (gaps[s][k] ? GapShare : 1.0) * (hills[s][k] || seg.LetGo is { } letGo && letGo[k] ? 0.0 : 1.0) *
                            (raised[s][k] ? RaisedWeight : 1.0));
                    if (!seg.Inner && seg.Solved)
                        system.Fit(ix[k], seg.Now[k], MarginWeight * share);
                }

                for (var k = 1; k < n; k++)
                    system.Bend(ix[k - 1], ix[k], ix[k + 1], step, step, NearIt(s, (double)k / n) ? PavedBend / rules.Bend : 1.0);
            }

            // At each node: its height kept (placed, held), and the bending through it from each track to any other running on from it.
            var ends = new Dictionary<int, List<(int Neighbour, double Step, (double X, double Z) Way, bool Near)>>();
            for (var s = 0; s < segments.Length; s++)
            {
                var (seg, ix) = (segments[s], index[s]);
                var n = ix.Length - 1;
                var step = seg.Part.Length / n;
                Add(seg.From, ix[1], step, Way(seg.Points[0], seg.Points[1]), NearIt(s, 0.0));
                Add(seg.To, ix[n - 1], step, Way(seg.Points[n], seg.Points[n - 1]), NearIt(s, 1.0));
            }

            void Add(int node, int neighbour, double step, (double X, double Z) way, bool near)
            {
                if (!ends.TryGetValue(node, out var list))
                    ends[node] = list = [];
                list.Add((neighbour, step, way, near));
            }

            foreach (var (id, list) in ends)
            {
                var u = nodeIndex[id];
                if (window.Nodes.TryGetValue(id, out var node))
                {
                    if (node.Held)
                        system.Fit(u, node.Y, HeldWeight);
                    else if (node.Placed)
                        system.Fit(u, node.Y, PlacedWeight * (inGap.Contains(id) || nodesIn.Contains(id) ? GapShare : 1.0));
                }

                for (var a = 0; a < list.Count; a++)
                    for (var b = a + 1; b < list.Count; b++)
                        if (list[a].Way.X * list[b].Way.X + list[a].Way.Z * list[b].Way.Z < -0.7 && list[a].Neighbour != list[b].Neighbour)
                            system.Bend(list[a].Neighbour, u, list[b].Neighbour, list[a].Step, list[b].Step,
                                list[a].Near && list[b].Near ? PavedBend / rules.Bend : 1.0);
            }

            // Ties: a turnout's reverse route to the track it runs over, a diamond's two tracks, track beside track.
            var grid = new Grid(segments);
            var sharesNode = new Func<int, int, bool>((a, b) =>
                segments[a].From == segments[b].From || segments[a].From == segments[b].To || segments[a].To == segments[b].From || segments[a].To == segments[b].To);
            for (var s = 0; s < segments.Length; s++)
            {
                var seg = segments[s];
                if (seg.Leg)
                {
                    var samples = Math.Max(1, (int)Math.Ceiling(seg.Part.Length / TurnoutStep));
                    for (var k = 0; k <= samples; k++)
                    {
                        var t = (double)k / samples;
                        var p = seg.Part.At(t);
                        foreach (var (other, ot, distance) in grid.Nearest(p, TurnoutNear, s))
                            if (distance <= TurnoutNear)
                                system.Tie(At(s, t), At(other, ot), TurnoutWeight);
                    }

                    continue;
                }

                if (!rules.Beside)
                    continue;
                var n = seg.Points.Length - 1;
                var step = seg.Part.Length / n;
                for (var k = 0; k <= n; k++)
                    foreach (var (other, ot, distance) in grid.Nearest(seg.Points[k], Beside, s))
                    {
                        if (segments[other].Leg || sharesNode(s, other) || distance > Beside || NearIt(s, (double)k / n) || NearIt(other, ot))
                            continue;
                        var there = Interpolate(segments[other].Now, ot);
                        if (Math.Abs(there - seg.Now[k]) > BesideLevel)
                            continue;
                        system.Tie([(index[s][k], 1.0)], At(other, ot), BesideWeight * step * (k == 0 || k == n ? 0.5 : 1.0));
                    }
            }

            var byId = new Dictionary<int, int>();
            for (var s = 0; s < segments.Length; s++)
                byId[segments[s].Id] = s;
            foreach (var diamond in window.Diamonds)
                if (byId.TryGetValue(diamond.A, out var a) && byId.TryGetValue(diamond.B, out var b))
                    system.Tie(At(a, segments[a].Part.ShareOf(diamond.At)), At(b, segments[b].Part.ShareOf(diamond.At)), DiamondWeight);
            return system;
        }

        // (A share of the way along a segment as its two stations either side, weighted.)
        (int, double)[] At(int s, double t)
        {
            var n = index[s].Length - 1;
            var x = Math.Clamp(t, 0.0, 1.0) * n;
            var k = Math.Min((int)Math.Floor(x), n - 1);
            var f = x - k;
            return [(index[s][k], 1.0 - f), (index[s][k + 1], f)];
        }

        // Solved; then over a gap (the ground well below the line, GapDrop) the ground's pull taken down to GapShare of it and solved
        // again, so the track carries across as a railway does, banked or bridged, not down into it; then wherever it's steeper than
        // MaxGrade, held back to it and solved again.
        var heights = system.Solve(start);
        var gap = false;
        var gapsLet = new List<(int S, int K)>();
        for (var s = 0; s < segments.Length; s++)
        {
            var (seg, ix) = (segments[s], index[s]);
            var n = ix.Length - 1;
            var step = seg.Part.Length / n;
            // (Against the higher of this first solve and the heights it was last solved at, so once it's carried over a gap it stays
            // so: windows round it can't take it down into the gap and back up again, over and over.)
            for (var k = 0; k <= n; k++)
                if (!gaps[s][k] && !seg.Paved && seg.Ground[k] < Math.Max(heights[ix[k]], seg.Solved ? seg.Now[k] : double.MinValue) - rules.GapDrop)
                {
                    system.Fit(ix[k], seg.Ground[k], -GroundWeight * step * (k == 0 || k == n ? 0.5 : 1.0) * (1.0 - GapShare));
                    gapsLet.Add((s, k));
                    gap = true;
                }
        }

        if (gap)
            heights = system.Solve(heights);
        Steepen();

        // Then in a hill: where held back to its steepest the line's been pushed up off the ground by GapDrop or more (not over a gap: on
        // its way up to a hill too steep for it), held to the ground, so the hill gives way, not the ground below it; and where the
        // ground's HillDepth or more over the line and comes back down to within that of it both ways within HillReach (against the lower of that and the heights it was last solved at, so once it's
        // through a hill it stays so), or, once there's a hill, over it or near it (a metre) where it's still steeper than MaxGrade (the hill's sides
        // pulling it up), the ground's pull there let go (a placed node's, but GapShare). Built again so, the gaps let go
        // as they were, solved, and held back to its steepest again; as often as that finds more of the hill.
        var gapLet = new HashSet<(int, int)>(gapsLet);
        var sides = double.IsInfinity(rules.HillDepth) ? [] : HillSides(window);
        if (!double.IsInfinity(rules.HillDepth))
            for (var pass = 0; pass < 8; pass++)
            {
                var hill = false;
                for (var s = 0; s < segments.Length; s++)
                {
                    var (seg, ix) = (segments[s], index[s]);
                    var most = rules.MaxGrade * seg.Part.Length / (ix.Length - 1) * 1.02;
                    for (var k = 0; k < ix.Length; k++)
                    {
                        if (double.IsNaN(seg.Ground[k]) || seg.Paved)
                            continue;
                        var under = seg.Ground[k] - Math.Min(heights[ix[k]], seg.Solved ? seg.Now[k] : double.MaxValue);
                        var steep = k > 0 && Math.Abs(heights[ix[k]] - heights[ix[k - 1]]) > most || k + 1 < ix.Length && Math.Abs(heights[ix[k + 1]] - heights[ix[k]]) > most;
                        // (A hill only where the ground comes back down to near the line both ways: not on a long climb.)
                        var (back, ahead) = sides[s][k];
                        var hillside = Math.Max(back, ahead) <= heights[ix[k]] + rules.HillDepth;
                        if (!hills[s][k] && hillside && (under > rules.HillDepth || under > -1.0 && steep && hills.Any(h => h.Any(x => x))))
                            hills[s][k] = hill = true;
                        if (!raised[s][k] && !gaps[s][k] && !gapLet.Contains((s, k)) && heights[ix[k]] - seg.Ground[k] > rules.GapDrop)
                            raised[s][k] = hill = true;
                    }
                }

                foreach (var (id, node) in window.Nodes)
                    if (node.Placed && !node.Held && nodeIndex.TryGetValue(id, out var u) && !nodesIn.Contains(id) && node.Y - heights[u] > rules.HillDepth)
                        hill = nodesIn.Add(id) || hill;

                if (!hill)
                    break;
                system = Build();
                foreach (var (s, k) in gapsLet)
                {
                    // (Since let go in a hill: not pulling at all already.)
                    if (hills[s][k])
                        continue;
                    var n = index[s].Length - 1;
                    system.Fit(index[s][k], segments[s].Ground[k], -GroundWeight * segments[s].Part.Length / n * (k == 0 || k == n ? 0.5 : 1.0) * (1.0 - GapShare));
                }

                heights = system.Solve(heights);
                Steepen();
            }

        // (Wherever it's steeper than MaxGrade, held back to it and solved again, SteepRounds at most.)
        void Steepen()
        {
            for (var round = 0; round < SteepRounds; round++)
            {
                var steep = false;
                for (var s = 0; s < segments.Length; s++)
                {
                    var ix = index[s];
                    var step = segments[s].Part.Length / (ix.Length - 1);
                    for (var k = 0; k + 1 < ix.Length; k++)
                    {
                        var rise = heights[ix[k + 1]] - heights[ix[k]];
                        if (Math.Abs(rise) <= rules.MaxGrade * step * 1.02)
                            continue;
                        system.Tie([(ix[k + 1], 1.0), (ix[k], -1.0)], [], SteepWeight / step, Math.Sign(rise) * rules.MaxGrade * step);
                        steep = true;
                    }
                }

                if (!steep)
                    break;
                heights = system.Solve(heights);
            }
        }

        var result = new Dictionary<int, double[]>();
        for (var s = 0; s < segments.Length; s++)
            if (segments[s].Inner)
                result[segments[s].Id] = [.. index[s].Select(u => heights[u])];
        return result;
    }

    /// How far along the track paved track is from each segment's start and its end (metres; none: further than TrackNetwork.PavedReach;
    /// a paved one's, nothing); null where none's paved. Out from it along any track but a main line, but a main line paved itself, and
    /// only straight on along that: a main line it's off, through a switch, bends as ever (TrackNetwork.NearPaved goes the same way).
    private static (double From, double To)[]? NearPaved(GradeWindow.Segment[] segments)
    {
        if (!Array.Exists(segments, s => s.Paved))
            return null;
        var at = new Dictionary<int, List<int>>();
        for (var s = 0; s < segments.Length; s++)
            foreach (var node in (ReadOnlySpan<int>)[segments[s].From, segments[s].To])
            {
                if (!at.TryGetValue(node, out var list))
                    at[node] = list = [];
                list.Add(s);
            }

        var near = segments.Select(s => s.Paved ? (From: 0.0, To: 0.0) : (From: double.PositiveInfinity, To: double.PositiveInfinity)).ToArray();
        var due = new Queue<int>(Enumerable.Range(0, segments.Length).Where(s => segments[s].Paved));
        while (due.TryDequeue(out var s))
        {
            var (seg, length) = (segments[s], segments[s].Paved ? 0.0 : segments[s].Part.Length);
            foreach (var (node, gone) in (ReadOnlySpan<(int, double)>)[(seg.From, Math.Min(near[s].From, near[s].To + length)), (seg.To, Math.Min(near[s].To, near[s].From + length))])
                if (gone < TrackNetwork.PavedReach)
                    foreach (var next in at[node])
                    {
                        if (next == s || segments[next].Paved || segments[next].Main && (!seg.Main || at[node].Count != 2))
                            continue;
                        var start = segments[next].From == node;
                        if (gone >= (start ? near[next].From : near[next].To) - 1e-6)
                            continue;
                        near[next] = start ? near[next] with { From = gone } : near[next] with { To = gone };
                        due.Enqueue(next);
                    }
        }

        return near;
    }

    /// The way on from a segment's end in a window (its start, or its end): the straightest other segment at the node there, and whether
    /// it goes on from its start; none where none runs on.
    private static Func<int, bool, (int Segment, bool Start)?> Onward(GradeWindow.Segment[] segments)
    {
        // (Each segment's ends, the way on from them: the straightest other segment at the node.)
        var at = new Dictionary<int, List<(int Segment, bool Start, (double X, double Z) Way)>>();
        for (var s = 0; s < segments.Length; s++)
        {
            var points = segments[s].Points;
            foreach (var (node, start, way) in (ReadOnlySpan<(int, bool, (double X, double Z))>)
                     [(segments[s].From, true, Way(points[0], points[1])), (segments[s].To, false, Way(points[^1], points[^2]))])
            {
                if (!at.TryGetValue(node, out var list))
                    at[node] = list = [];
                list.Add((s, start, way));
            }
        }

        return (s, start) =>
        {
            var list = at[start ? segments[s].From : segments[s].To];
            var own = list.Find(e => e.Segment == s && e.Start == start).Way;
            (int, bool)? best = null;
            var straightest = -0.7;
            foreach (var e in list)
                if (e.Segment != s && e.Way.X * own.X + e.Way.Z * own.Z is var dot && dot < straightest)
                    (best, straightest) = ((e.Segment, e.Start), dot);
            return best;
        };
    }

    /// How far along the track, each way, the ground's looked at for a hill's two sides (metres).
    private const double HillReach = 2000.0;

    /// The lowest ground along the track within HillReach of each station, back toward its segment's start and on toward its end (each
    /// way's on along the straightest track at a node; NaN where the ground's not in).
    private static (double Back, double On)[][] HillSides(GradeWindow window)
    {
        var segments = window.Segments;
        var on = Onward(segments);
        double Lowest(int s, int k, bool forward)
        {
            var (lowest, gone) = (double.PositiveInfinity, 0.0);
            for (var hops = 0; hops < 64; hops++)
            {
                var ground = segments[s].Ground;
                var step = segments[s].Part.Length / Math.Max(ground.Length - 1, 1);
                while (true)
                {
                    lowest = Math.Min(lowest, ground[k]);
                    var next = k + (forward ? 1 : -1);
                    if (next < 0 || next >= ground.Length)
                        break;
                    gone += step;
                    if (gone > HillReach)
                        return lowest;
                    k = next;
                }

                if (on(s, !forward) is not { } onward)
                    return lowest;
                (s, forward) = (onward.Segment, onward.Start);
                k = forward ? 0 : segments[s].Ground.Length - 1;
            }

            return lowest;
        }

        return [.. segments.Select((seg, s) => Enumerable.Range(0, seg.Ground.Length).Select(k => (Lowest(s, k, false), Lowest(s, k, true))).ToArray())];
    }

    /// Which of a window's stations are in a gap, as the ground itself has it (before any track's put over it): the ground within
    /// GapReach along the track standing over them by the rules' GapDrop on both sides. On a hillside or a long grade one side's no
    /// higher, so it's none.
    private static bool[][] Gaps(GradeWindow window)
    {
        var segments = window.Segments;
        var gaps = segments.Select(s => new bool[s.Points.Length]).ToArray();
        if (double.IsInfinity(window.Rules.GapDrop))
            return gaps;

        var On = Onward(segments);

        // (The highest ground along the track within GapReach of a place, one way.)
        double Rim(int s, int j, bool forward)
        {
            var (highest, gone) = (double.NegativeInfinity, 0.0);
            for (var hops = 0; hops < 64; hops++)
            {
                var fine = segments[s].Fine;
                if (fine is null)
                    return highest;
                var step = segments[s].Part.Length / (fine.Length - 1);
                while (true)
                {
                    if (fine[j] > highest)
                        highest = fine[j];
                    var next = j + (forward ? 1 : -1);
                    if (next < 0 || next >= fine.Length)
                        break;
                    gone += step;
                    if (gone > GapReach)
                        return highest;
                    j = next;
                }

                if (On(s, !forward) is not { } on)
                    return highest;
                (s, forward) = (on.Segment, on.Start);
                j = forward ? 0 : (segments[s].Fine?.Length ?? 1) - 1;
            }

            return highest;
        }

        for (var s = 0; s < segments.Length; s++)
            if (segments[s].Fine is { } ground)
                for (var k = 0; k < gaps[s].Length; k++)
                {
                    var j = k * GradeWindow.FineEach;
                    gaps[s][k] = Math.Min(Rim(s, j, true), Rim(s, j, false)) - ground[j] > window.Rules.GapDrop;
                }

        return gaps;
    }

    /// A height a share of the way along stations.
    public static double Interpolate(double[] heights, double t)
    {
        var n = heights.Length - 1;
        if (n <= 0)
            return heights.Length == 1 ? heights[0] : 0.0;
        var x = Math.Clamp(t, 0.0, 1.0) * n;
        var k = Math.Min((int)Math.Floor(x), n - 1);
        return heights[k] + (heights[k + 1] - heights[k]) * (x - k);
    }

    private static (double X, double Z) Way((double X, double Z) from, (double X, double Z) to)
    {
        var (dx, dz) = (to.X - from.X, to.Z - from.Z);
        var length = Math.Max(Math.Sqrt(dx * dx + dz * dz), 1e-9);
        return (dx / length, dz / length);
    }

    /// The segments' station-to-station pieces filed in cells, to find the nearest point on each other segment near a place.
    private sealed class Grid
    {
        private const double Cell = 25.0;
        private readonly GradeWindow.Segment[] _segments;
        private readonly Dictionary<(int, int), List<(int Segment, int Piece)>> _cells = [];

        public Grid(GradeWindow.Segment[] segments)
        {
            _segments = segments;
            for (var s = 0; s < segments.Length; s++)
            {
                var points = segments[s].Points;
                for (var k = 0; k + 1 < points.Length; k++)
                {
                    var (a, b) = (points[k], points[k + 1]);
                    var (x0, x1) = (CellOf(Math.Min(a.X, b.X)), CellOf(Math.Max(a.X, b.X)));
                    var (z0, z1) = (CellOf(Math.Min(a.Z, b.Z)), CellOf(Math.Max(a.Z, b.Z)));
                    for (var i = x0; i <= x1; i++)
                        for (var j = z0; j <= z1; j++)
                        {
                            if (!_cells.TryGetValue((i, j), out var list))
                                _cells[(i, j)] = list = [];
                            list.Add((s, k));
                        }
                }
            }
        }

        private static int CellOf(double v) => (int)Math.Floor(v / Cell);

        /// The nearest point on each segment (but one) within so far of a place: its segment, the share of the way along it, and how far.
        public IEnumerable<(int Segment, double Share, double Distance)> Nearest((double X, double Z) p, double reach, int but)
        {
            var best = new Dictionary<int, (double Share, double Distance)>();
            for (var i = CellOf(p.X - reach); i <= CellOf(p.X + reach); i++)
                for (var j = CellOf(p.Z - reach); j <= CellOf(p.Z + reach); j++)
                {
                    if (!_cells.TryGetValue((i, j), out var list))
                        continue;
                    foreach (var (s, k) in list)
                    {
                        if (s == but)
                            continue;
                        var points = _segments[s].Points;
                        var (a, b) = (points[k], points[k + 1]);
                        var (dx, dz) = (b.X - a.X, b.Z - a.Z);
                        var l2 = dx * dx + dz * dz;
                        var f = l2 > 1e-12 ? Math.Clamp(((p.X - a.X) * dx + (p.Z - a.Z) * dz) / l2, 0.0, 1.0) : 0.0;
                        var (qx, qz) = (a.X + dx * f - p.X, a.Z + dz * f - p.Z);
                        var distance = Math.Sqrt(qx * qx + qz * qz);
                        if (distance > reach || best.TryGetValue(s, out var was) && was.Distance <= distance)
                            continue;
                        best[s] = ((k + f) / (points.Length - 1), distance);
                    }
                }

            return best.Select(b => (b.Key, b.Value.Share, b.Value.Distance));
        }
    }

    /// The least-squares system: each term a weighted sum of unknowns held to a value, its normal equations gathered row by row; solved
    /// by conjugate gradients, preconditioned by its diagonal.
    private sealed class Sparse(int count, double bendWeight, double near = 1e-12)
    {
        private readonly Dictionary<int, double>[] _rows = [.. Enumerable.Range(0, count).Select(_ => new Dictionary<int, double>())];
        private readonly double[] _b = new double[count];

        /// w (Σ c x - value)².
        private void Term(ReadOnlySpan<(int Unknown, double C)> terms, double w, double value)
        {
            foreach (var (i, ci) in terms)
            {
                var row = _rows[i];
                foreach (var (j, cj) in terms)
                    row[j] = row.GetValueOrDefault(j) + w * ci * cj;
                _b[i] += w * ci * value;
            }
        }

        public void Fit(int u, double value, double w) => Term([(u, 1.0)], w, value);

        /// The change of grade at b, between a so far behind it and c so far ahead, weighted by the track it stands for (and share).
        public void Bend(int a, int b, int c, double before, double after, double share = 1.0)
        {
            var span = (before + after) * 0.5;
            var (ca, cc) = (1.0 / (before * span), 1.0 / (after * span));
            Term([(a, ca), (b, -(ca + cc)), (c, cc)], bendWeight * share * span, 0.0);
        }

        /// One weighted sum of unknowns held to another (plus a value).
        public void Tie((int, double)[] one, (int, double)[] other, double w, double value = 0.0)
        {
            var terms = new List<(int, double)>(one);
            foreach (var (u, c) in other)
                terms.Add((u, -c));
            Term(terms.ToArray(), w, value);
        }

        public double[] Solve(double[] start)
        {
            var n = _b.Length;
            var cols = _rows.Select(r => r.Keys.ToArray()).ToArray();
            var vals = _rows.Select(r => r.Values.ToArray()).ToArray();
            var diag = new double[n];
            for (var i = 0; i < n; i++)
                diag[i] = Math.Max(_rows[i].GetValueOrDefault(i), 1e-12);

            void Multiply(double[] x, double[] into)
            {
                for (var i = 0; i < n; i++)
                {
                    var (c, v) = (cols[i], vals[i]);
                    var sum = 0.0;
                    for (var k = 0; k < c.Length; k++)
                        sum += v[k] * x[c[k]];
                    into[i] = sum;
                }
            }

            var x = (double[])start.Clone();
            var r = new double[n];
            var z = new double[n];
            var p = new double[n];
            var ap = new double[n];
            Multiply(x, ap);
            var bNorm = 0.0;
            for (var i = 0; i < n; i++)
            {
                r[i] = _b[i] - ap[i];
                z[i] = r[i] / diag[i];
                p[i] = z[i];
                bNorm += _b[i] / diag[i] * _b[i];
            }

            var rz = Dot(r, z);
            // (Till what's left is a millionth of what it started from (near: its square), or it's taken as many steps as it's worth.)
            var tolerance = near * Math.Max(bNorm, 1e-30);
            for (var iteration = 0; iteration < 4000 && rz > tolerance; iteration++)
            {
                Multiply(p, ap);
                var alpha = rz / Math.Max(Dot(p, ap), 1e-300);
                for (var i = 0; i < n; i++)
                {
                    x[i] += alpha * p[i];
                    r[i] -= alpha * ap[i];
                    z[i] = r[i] / diag[i];
                }

                var next = Dot(r, z);
                var beta = next / rz;
                rz = next;
                for (var i = 0; i < n; i++)
                    p[i] = z[i] + beta * p[i];
            }

            return x;
        }

        private static double Dot(double[] a, double[] b)
        {
            var sum = 0.0;
            for (var i = 0; i < a.Length; i++)
                sum += a[i] * b[i];
            return sum;
        }
    }
}
