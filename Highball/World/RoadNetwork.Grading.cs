namespace Highball.World;

/// The roads' grade, worked out as the track's is (GradeSolver), on the roads' rules (GradeRules.Roads: shorter vertical curves, 8% at
/// most, following the ground over dips): round a change, every piece within RegradeReach of what it laid or moved solved again, those a
/// little further (to RegradeMargin) solved with them but held near their own heights so the solved stretch eases into them; nodes on a
/// crossing's road's end held at that road's height there, other nodes kept near the heights they were laid at. Each piece's heights kept
/// on it (RoadSegment.Heights) and saved with it, as part of the change (so undone with it), or, a piece read with none (saved before they
/// were kept), saved at once.
public sealed partial class RoadNetwork
{
    /// How far from what a change touched the roads are solved again, and how far past that they're solved with them but held (metres).
    private const double RegradeReach = 500.0, RegradeMargin = 800.0;

    /// The pieces the change being made laid, or moved an end of (still there).
    public List<RoadSegment> Touched()
    {
        if (_change is not { } change)
            return [];
        var touched = change.Added.Where(s => _segments.ContainsKey(s.Id)).ToHashSet();
        foreach (var node in change.Moved.Keys)
            touched.UnionWith(node.Segments);
        return [.. touched];
    }

    /// A piece's heights at its stations, as part of the change being made (or at once, with none being made).
    public void SetHeights(RoadSegment segment, double[] heights)
    {
        if (_change is { } change)
            change.Regraded[segment] = (change.Regraded.TryGetValue(segment, out var known) ? known.Before : segment.Heights, heights);
        segment.Heights = heights;
        Changed.Touch(segment.Tile);
        Version++;
    }

    /// The roads round some pieces graded again (groundAt: the ground under the trackbed, the route's metres, NaN where it's not in;
    /// heldAt: the height a node's held at, a crossing's road's end's, or null; least: the least heights a piece's to be at, so many
    /// evenly along it, for a bridge on its road, or null). Made with no change being made (pieces read with no heights), the tiles whose
    /// pieces changed saved.
    public void Regrade(IReadOnlyCollection<RoadSegment> around, Func<double, double, double> groundAt, Func<RoadNode, double?> heldAt,
        Func<RoadSegment, int, double[]?>? least = null)
    {
        if (around.Count == 0)
            return;
        // (Every piece near what's touched: inner within RegradeReach of it, the rest to RegradeMargin.)
        var probes = around.SelectMany(s => Enumerable.Range(0, Math.Max(1, (int)Math.Ceiling(s.Part.Length / 50.0)) + 1)
            .Select(k => s.Part.At(Math.Min(1.0, k * 50.0 / Math.Max(s.Part.Length, 1e-9))))).ToList();
        var near = new Dictionary<RoadSegment, double>();
        foreach (var p in probes)
            foreach (var segment in SegmentsNear(p, RegradeMargin))
            {
                var distance = segment.Part.DistanceTo(p);
                near[segment] = near.TryGetValue(segment, out var was) ? Math.Min(was, distance) : distance;
            }

        var rules = GradeRules.Roads;
        var segments = new List<GradeWindow.Segment>();
        var nodes = new Dictionary<int, GradeWindow.Node>();
        foreach (var (segment, distance) in near)
        {
            var part = segment.Part;
            var n = rules.Intervals(part.Length);
            var points = new (double X, double Z)[n + 1];
            var ground = new double[n + 1];
            var now = new double[n + 1];
            var heights = HeightsFor(segment);
            for (var k = 0; k <= n; k++)
            {
                points[k] = part.At((double)k / n);
                ground[k] = groundAt(points[k].X, points[k].Z);
                now[k] = Interpolate(heights, (double)k / n);
            }

            var (first, last) = EndsOf(segment);
            foreach (var node in (ReadOnlySpan<RoadNode>)[first, last])
                nodes[node.Id] = heldAt(node) is { } held ? new GradeWindow.Node(held, true, true) : new GradeWindow.Node(node.Y, true, false);
            segments.Add(new GradeWindow.Segment(segment.Id, part, distance <= RegradeReach, false, first.Id, last.Id, points, ground, now,
                segment.Heights.Length > 1));
        }

        var solved = GradeSolver.Solve(new GradeWindow(Tiles.Under(probes[0]), Version, [.. segments], nodes, [], rules));
        var changed = new HashSet<Tile>();
        foreach (var (id, heights) in solved)
            if (_segments.TryGetValue(id, out var segment))
            {
                // (Up to a bridge on its road, and graded down from it.)
                if (least?.Invoke(segment, heights.Length) is { } lifted)
                    for (var k = 0; k < heights.Length; k++)
                        heights[k] = Math.Max(heights[k], lifted[k]);
                SetHeights(segment, heights);
                changed.Add(segment.Tile);
            }

        if (_change is null && changed.Count > 0)
            Save(changed);
    }

    /// A piece's heights: its own, or (none kept yet) its nodes' joined straight.
    public static double[] HeightsFor(RoadSegment segment)
    {
        if (segment.Heights.Length > 1)
            return segment.Heights;
        var (first, last) = EndsOf(segment);
        return [first.Y, last.Y];
    }

    /// A piece's nodes at its part's From and its To.
    public static (RoadNode First, RoadNode Last) EndsOf(RoadSegment segment) =>
        Squared(segment.Part.From, segment.From) <= Squared(segment.Part.From, segment.To) ? (segment.From, segment.To) : (segment.To, segment.From);

    /// A height a share of the way along evenly spaced heights (a piece's, HeightsFor).
    public static double HeightAlong(double[] heights, double t) => Interpolate(heights, t);

    /// A height a share of the way along evenly spaced heights.
    private static double Interpolate(double[] heights, double t)
    {
        var x = Math.Clamp(t, 0.0, 1.0) * (heights.Length - 1);
        var k = Math.Min((int)x, heights.Length - 2);
        return heights[k] + (heights[k + 1] - heights[k]) * (x - k);
    }
}
