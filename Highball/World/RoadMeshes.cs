using Brutal.VulkanApi;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The route's roads (RoadNetwork), drawn: each piece as its preset has it (RoadSection) along its part, over the Road textures (its
/// surface's variant) with the track's pipeline, as a crossing's road is: one carriageway crowned in its middle, or a divided road's two,
/// each falling to its outer edge (Crossings.Crossfall), the median left to the ground between; its edges skirted down to the ground; and painted
/// (the MUTCD's lines): white edge lines (yellow inside a divided road's), white dashes between lanes, a dashed or double yellow down the
/// middle. Its height along it its own (RoadSegment.Heights, as laid); the ground shaped under it with the trackbed (BedOf). Each end
/// cut along the line it meets what's there on (Joint): a crossing's road's end line where it's on one, the line halfway between the two
/// pieces' ways where two meet, else square; so edges and paint meet with no gap or overlap; and an end on a crossing's road's end at
/// that road's height there (Met), whatever its node's.
///
/// Where three or more pieces meet, a junction (JunctionOf): each piece (an arm) stopped short of the node, as far as its kerbs' corners
/// need, and the space between them paved (Pad): a fan from the node out to each arm's end and round each corner between two arms, a
/// kerb curving from one's edge to the next's (RoadSection.Corner, the smaller road's), straight across where they open past a straight
/// line; its edges skirted; the arms' edge lines carried round the corners, and a stop line across the lanes coming in on each arm but
/// those of the road running through (the straightest pair, the bigger road's), an arm signed with a stop sign of itself (SignedStops)
/// only while its sign stands (StopSigned: taken away, its line goes with it). The ground under its corners shaped too (JunctionBeds).
/// A tile's pieces, and the junctions whose nodes are in it, one mesh, built again when they change: what's to be built worked out on
/// the main thread (everything that reads the network: each piece's shape, the junctions, which arms are stop-lined), its geometry built
/// off it (Set), and the meshes made once it's done (TakeIn); the old mesh drawn till then.
public sealed class RoadMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres).
    private const float DrawReach = 2500f;

    /// How far apart a piece's rows are along it (metres). How much a carriageway falls a metre out from its crown, how far its edges'
    /// skirts fall, the pavement's depth over the ground shaped under it and how far past its edges that's flat are a crossing's road's
    /// (Crossings.Crossfall, CrossingMeshes.Skirt, Crossings.Pavement, Crossings.Shoulder), so the two meet; its paint's as RoadSection
    /// measures it.
    private const double RowStep = 2.0;

    /// A junction's: how far from the node an arm stops at least, and at most (a share of its length); how far apart its kerbs' points are
    /// round a corner; how much short of a straight line two arms have to open for a curved kerb between them (radians); and how far into
    /// an arm its stop line stands (metres).
    private const double LeastSetback = 0.5, MostSetback = 0.45, KerbStep = 1.0, Straight = 0.05, StopIn = 1.0;

    private readonly Dictionary<Tile, (Mesh? Mesh, int Signature)> _tiles = [];

    /// The tiles being built off the main thread (their signatures, and their geometry), one batch at a time.
    private Task<List<(Tile Tile, int Signature, TrackVertex[] Vertices, uint[] Indices)>>? _work;

    /// Whether a batch is being built (Set waits till it's taken in).
    public bool Building => _work is not null;

    /// The batch built taken in once it's done: each tile's mesh made (copied to the GPU at the next frame's start), its old one let go.
    public void TakeIn()
    {
        if (_work is not { IsCompleted: true } work)
            return;
        _work = null;
        if (!work.IsCompletedSuccessfully)
        {
            RailWerkz.Core.Logging.Log.Warn($"Road meshes: {work.Exception?.GetBaseException()}");
            return;
        }

        foreach (var (tile, signature, vertices, indices) in work.Result)
        {
            if (_tiles.TryGetValue(tile, out var was))
                was.Mesh?.Dispose();
            _tiles[tile] = (indices.Length == 0 ? null : Mesh.Create<TrackVertex>(vertices, TrackVertex.Layout, indices, later: true, name: "track.roads"), signature);
        }
    }

    /// A crossing's road's end a road's node is on: the way across it (the crossing's left), and the crossing's road's height there at its
    /// middle.
    public readonly record struct CrossingEnd((double X, double Z) Across, double Height);

    /// A piece's heights (RoadNetwork.HeightsFor), an end on a crossing's road's end brought to that road's height there, the difference
    /// spread evenly along the piece (so the crossing's what it meets, whatever height its node was laid at).
    private static double[] Met(RoadSegment segment, Func<RoadNode, CrossingEnd?> crossingEnd)
    {
        var heights = RoadNetwork.HeightsFor(segment);
        var (first, last) = RoadNetwork.EndsOf(segment);
        var (d0, d1) = (crossingEnd(first) is { } a ? a.Height - heights[0] : 0.0, crossingEnd(last) is { } b ? b.Height - heights[^1] : 0.0);
        if (d0 == 0.0 && d1 == 0.0)
            return heights;
        var n = heights.Length - 1;
        return [.. heights.Select((h, k) => h + d0 + (d1 - d0) * k / Math.Max(n, 1))];
    }

    private static double HeightAt(double[] heights, double t)
    {
        var x = Math.Clamp(t, 0.0, 1.0) * (heights.Length - 1);
        var k = Math.Min((int)x, heights.Length - 2);
        return heights[k] + (heights[k + 1] - heights[k]) * (x - k);
    }

    /// How far a carriageway's surface is under its crown, so far from the road's middle (left of its part). A one-way road's has none:
    /// it falls from its traffic's left edge to its right (way: 1 its traffic along its part, -1 against it), its middle at its height.
    private static double Fall(RoadSection section, double left, double way = 1.0) =>
        section.OneWay ? -Crossings.Crossfall * left * way
        : Crossings.Crossfall * (section.Divided ? Math.Max(Math.Abs(left) - section.Inner, 0.0) : Math.Abs(left));

    /// A piece as the trackbed shapes the ground under it: its middle, the ground Crossings.Pavement under its edges' surface, flat as
    /// far as Crossings.Shoulder past its outer edges (as a crossing's road's is), eased in with them where it narrows (Narrowing).
    public static Trackbed.Road BedOf(RoadSegment segment, Func<RoadNode, CrossingEnd?> crossingEnd)
    {
        var section = segment.Section;
        var heights = Met(segment, crossingEnd);
        var edge = Math.Max(Fall(section, section.Outer), Fall(section, -section.Outer)) + Crossings.Pavement;
        // (Where it narrows, its edge eased in with it: each height's place its own half width.)
        float[]? halves = null;
        if (Narrowing.Of(segment) is { } narrows && heights.Length > 1)
        {
            var length = Math.Max(segment.Part.Length, 1e-6);
            halves = [.. Enumerable.Range(0, heights.Length).Select(k =>
                (float)(narrows.Across(length * k / (heights.Length - 1), length, section.Outer) + Crossings.Shoulder))];
        }

        return new Trackbed.Road(segment.Part, [.. heights.Select(h => (float)(h - edge))], section.Outer + Crossings.Shoulder, Halves: halves);
    }

    /// The presets whose arms get a stop sign where they stop at a junction (StopsOf): the local streets, service roads and dirt roads.
    /// (A bigger road stopping is left to be signed by hand: a four-way stop of arterials is signals' work.)
    private static readonly RoadType[] SignedStops = [RoadType.Local, RoadType.Service, RoadType.Dirt];

    /// The road sign a junction's stopping arms are signed with (the revamped pack's US stop sign).
    public const string StopSignModel = "Stop Sign";

    /// Whether a stop sign stands by a place (an arm's stop line's outer end), facing a way (towards the traffic coming in on it).
    public delegate bool StopSigned((double X, double Z) at, (double X, double Z) facing);

    /// Whether an arm of a junction has its stop line painted: it stops (and isn't a driveway, nor too short for one); and, one signed of
    /// itself (SignedStops), while its stop sign stands.
    private static bool StopLined(Junction junction, int k, StopSigned signed)
    {
        var arm = junction.Arms[k];
        var s = arm.Setback + StopIn + CrossingMeshes.StopWidth * 0.5;
        if (!junction.Stops[k] || s > arm.Shape.Length * 0.5 || arm.Shape.Segment.Type == RoadType.Driveway)
            return false;
        if (!SignedStops.Contains(arm.Shape.Segment.Type))
            return true;
        var edge = arm.Shape.FromNode(junction.Node, s, arm.Half);
        return signed((edge.X, edge.Z), arm.Shape.WayOut(junction.Node, s));
    }

    /// Where a junction's stop signs go: on each arm that stops and is one of SignedStops, beside its stop line on the side its traffic
    /// comes in on (the arm's left, as its way out of the node runs), so far past its paved edge, facing the traffic coming; none where
    /// the node's no junction.
    public static List<((double X, double Z) At, (double X, double Z) Facing)> StopSigns(RoadNode node, Func<RoadNode, CrossingEnd?> crossingEnd,
        double pastEdge)
    {
        var signs = new List<((double X, double Z), (double X, double Z))>();
        if (JunctionOf(node, crossingEnd) is not { } junction)
            return signs;
        for (var k = 0; k < junction.Arms.Length; k++)
        {
            var arm = junction.Arms[k];
            var s = arm.Setback + StopIn + CrossingMeshes.StopWidth * 0.5;
            if (!junction.Stops[k] || s > arm.Shape.Length * 0.5 || !SignedStops.Contains(arm.Shape.Segment.Type))
                continue;
            var at = arm.Shape.FromNode(node, s, arm.Half + pastEdge);
            signs.Add(((at.X, at.Z), arm.Shape.WayOut(node, s)));
        }

        return signs;
    }

    /// The ground under a junction's corners as the trackbed shapes it: for each curved corner, a strip from the node out past its kerb's
    /// middle (by Crossings.Shoulder), as wide as the corner and its shoulders, Crossings.Pavement under the pavement's edge; none where
    /// the node's no junction.
    public static List<Trackbed.Road> JunctionBeds(RoadNode node, Func<RoadNode, CrossingEnd?> crossingEnd)
    {
        if (JunctionOf(node, crossingEnd) is not { } junction)
            return [];
        var edge = junction.Arms.Average(a => a.Shape.FromNode(node, 0.0, a.Half).Y) - Crossings.Pavement;
        var beds = new List<Trackbed.Road>();
        foreach (var corner in junction.Corners)
        {
            if (corner.Centre is null)
                continue;
            var middle = corner.Kerb[corner.Kerb.Count / 2].At;
            var (vx, vz) = (middle.X - node.X, middle.Z - node.Z);
            var length = Math.Sqrt(vx * vx + vz * vz);
            if (length < 0.5)
                continue;
            var reach = (length + Crossings.Shoulder) / length;
            var (first, last) = (corner.Kerb[0].At, corner.Kerb[^1].At);
            var chord = Math.Sqrt((last.X - first.X) * (last.X - first.X) + (last.Z - first.Z) * (last.Z - first.Z));
            beds.Add(new Trackbed.Road(TrackPart.Straight((node.X, node.Z), (node.X + vx * reach, node.Z + vz * reach)),
                [(float)edge, (float)(middle.Y - Crossings.Pavement)], chord * 0.5 + Crossings.Shoulder));
        }

        return beds;
    }

    /// The roads to draw: each tile of the pieces given, and of the junctions among them (by their nodes' tiles), whose pieces (their
    /// ids, looks, nodes' heights, and how their ends are cut or set back) or junctions (their arms, and which have their stop lines)
    /// have changed built again (off the main thread, one batch at a time: not while Building), and those with none let go. crossingEnd: the crossing's road's end a node's on, or null where there's
    /// none; signed: whether a stop sign stands by an arm. only: just those tiles looked at (the rest as they are), their junctions and
    /// mouths from the pieces in them and the tiles round them (a piece's ends lie in its tile or the next). stripsNear: the paved track's strips
    /// near a surface, cut out of it.
    public void Set(IReadOnlyDictionary<Tile, HashSet<RoadSegment>> byTile, IReadOnlyDictionary<Tile, HashSet<RoadArea>> areasByTile,
        Func<RoadNode, CrossingEnd?> crossingEnd, StopSigned signed, IReadOnlySet<Tile>? only = null,
        Func<RoadArea, List<PavedStrip>>? stripsNear = null)
    {
        var junctions = new Dictionary<RoadNode, Junction>();
        var mouths = new Dictionary<RoadNode, Mouth>();
        var near = only is null ? null : only.SelectMany(t => Enumerable.Range(-1, 3).SelectMany(dj => Enumerable.Range(-1, 3).Select(di => new Tile(t.I + di, t.J + dj))))
            .ToHashSet();
        // (The surfaces a road's end may flare into: those filed near the tiles looked at.)
        var areas = areasByTile.Where(t => near is null || near.Contains(t.Key)).SelectMany(t => t.Value).ToList();
        foreach (var (tile, segments) in byTile)
            if (near is null || near.Contains(tile))
                foreach (var segment in segments)
                foreach (var node in (ReadOnlySpan<RoadNode>)[segment.From, segment.To])
                    if (node.Segments.Count >= 3 && !junctions.ContainsKey(node) && JunctionOf(node, crossingEnd) is { } junction)
                        junctions[node] = junction;
                    else if (node.Segments.Count == 1 && !mouths.ContainsKey(node) && MouthOf(node, areas, crossingEnd) is { } mouth)
                        mouths[node] = mouth;
        var pads = junctions.Values.GroupBy(j => Tiles.Under((j.Node.X, j.Node.Z))).ToDictionary(g => g.Key, g => g.OrderBy(j => j.Node.Id).ToList());
        var flares = mouths.Values.GroupBy(m => Tiles.Under((m.Node.X, m.Node.Z))).ToDictionary(g => g.Key, g => g.OrderBy(m => m.Node.Id).ToList());
        var wanted = byTile.Where(t => t.Value.Count > 0).Select(t => t.Key).Concat(pads.Keys).Concat(flares.Keys)
            .Concat(areasByTile.Where(t => t.Value.Count > 0).Select(t => t.Key)).Where(t => only is null || only.Contains(t)).ToHashSet();
        foreach (var tile in _tiles.Keys.Where(t => !wanted.Contains(t) && (only is null || only.Contains(t))).ToList())
        {
            _tiles[tile].Mesh?.Dispose();
            _tiles.Remove(tile);
        }

        var batch = new List<(Tile Tile, int Signature, List<(Shape Shape, double From, double To)> Pieces, List<(Junction, bool[])> Pads,
            List<(RoadArea Area, List<PavedStrip> Strips)> Areas, List<Mouth> Joins)>();
        foreach (var tile in wanted)
        {
            var segments = byTile.TryGetValue(tile, out var filed) ? filed : new HashSet<RoadSegment>();
            var here = pads.TryGetValue(tile, out var found) ? found : new List<Junction>();
            var lots = areasByTile.TryGetValue(tile, out var filedAreas) ? filedAreas.OrderBy(a => a.Id).Select(a => (Area: a, Strips: stripsNear?.Invoke(a) ?? [])).ToList() : [];
            var joins = flares.TryGetValue(tile, out var flared) ? flared : [];
            var signature = segments.Aggregate(segments.Count, (h, s) => HashCode.Combine(
                HashCode.Combine(h, s.Id, s.Look, s.From.Y, s.To.Y, s.Heights, RailsAround(s)),
                Joint(s, s.From, crossingEnd), Joint(s, s.To, crossingEnd), crossingEnd(s.From)?.Height, crossingEnd(s.To)?.Height,
                SetbackOf(junctions, mouths, s, s.From), SetbackOf(junctions, mouths, s, s.To), Narrowing.Of(s)));
            signature = here.Aggregate(signature, (h, j) => HashCode.Combine(h, j.Node.Id, j.Node.Y,
                j.Arms.Aggregate(0, (g, a) => HashCode.Combine(g, a.Shape.Segment.Id, a.Shape.Segment.Look,
                    a.Shape.Segment.Heights, a.Setback)),
                Enumerable.Range(0, j.Arms.Length).Aggregate(0, (g, k) => g * 2 + (StopLined(j, k, signed) ? 1 : 0))));
            signature = lots.Aggregate(signature, (h, a) => a.Strips.Aggregate(HashCode.Combine(h, a.Area.Id, a.Area.Look), (g, s) => HashCode.Combine(g, s.Stamp)));
            signature = joins.Aggregate(signature, (h, m) => HashCode.Combine(h, m.Node.Id, m.Node.X, m.Node.Z, m.Shape.Segment.Heights,
                m.Shape.Segment.Look, m.Area.Look));
            if (_tiles.TryGetValue(tile, out var was) && was.Signature == signature)
                continue;
            var pieces = segments.Select(s => new Shape(s, crossingEnd)).Select(shape => (Shape: shape,
                From: SetbackOf(junctions, mouths, shape.Segment, RoadNetwork.EndsOf(shape.Segment).First),
                To: shape.Length - SetbackOf(junctions, mouths, shape.Segment, RoadNetwork.EndsOf(shape.Segment).Last))).ToList();
            var lined = here.Select(j => (j, Enumerable.Range(0, j.Arms.Length).Select(k => StopLined(j, k, signed)).ToArray())).ToList();
            batch.Add((tile, signature, pieces, lined, lots, joins));
        }

        if (batch.Count > 0)
            _work = Task.Run(() =>
            {
                using var working = Workers.Pool("Road meshes").Begin();
                return batch.Select(t => Build(t.Tile, t.Signature, t.Pieces, t.Pads, t.Areas, t.Joins)).ToList();
            });
    }

    /// What a piece's guard rails meet, for its signature: its own, and those of the pieces at its nodes.
    private static int RailsAround(RoadSegment segment) =>
        HashCode.Combine(segment.Rails, segment.From.Segments.Aggregate(0, (h, o) => HashCode.Combine(h, o.Id, o.Rails)),
            segment.To.Segments.Aggregate(0, (h, o) => HashCode.Combine(h, o.Id, o.Rails)));

    /// Whether a piece's guard rail on a side (as its part runs) carries on into the piece beyond a node: two pieces meet there and that
    /// one has a rail on the same side of the road (its own left or right as its part runs, turned where it runs the other way).
    private static bool RailGoesOn(RoadSegment segment, RoadNode node, GuardRails side)
    {
        if (node.Segments.Count != 2 || node.Segments.FirstOrDefault(o => o != segment) is not { } other)
            return false;
        var (first, _) = RoadNetwork.EndsOf(segment);
        var (otherFirst, _) = RoadNetwork.EndsOf(other);
        var same = (first == node) != (otherFirst == node);
        var theirs = same ? side : side == GuardRails.Left ? GuardRails.Right : GuardRails.Left;
        return (other.Rails & theirs) != 0;
    }

    /// The way across a piece's end at one of its nodes, as it's cut (its left, as the piece's part runs, to go so far out from its
    /// middle): along a crossing's road's end line where the node's on one; along the line halfway between the two pieces' ways where two
    /// meet there, stretched so its edges stay its width from its middle; null (square) where it meets nothing, or at a junction.
    private static (double X, double Z)? Joint(RoadSegment segment, RoadNode node, Func<RoadNode, CrossingEnd?> crossingEnd)
    {
        var own = AcrossAt(segment, node);
        if (crossingEnd(node) is { Across: var end })
            return end.X * own.X + end.Z * own.Z < 0.0 ? (-end.X, -end.Z) : end;
        if (node.Segments.Count != 2)
            return null;
        var other = AcrossAt(node.Segments[0] == segment ? node.Segments[1] : node.Segments[0], node);
        if (other.X * own.X + other.Z * own.Z < 0.0)
            other = (-other.X, -other.Z);
        var (mx, mz) = (own.X + other.X, own.Z + other.Z);
        var length = Math.Sqrt(mx * mx + mz * mz);
        if (length < 1e-9)
            return null;
        (mx, mz) = (mx / length, mz / length);
        var stretch = 1.0 / Math.Max(mx * own.X + mz * own.Z, 0.5);
        return (mx * stretch, mz * stretch);
    }

    /// A piece's way across (its left, as its part runs) at one of its nodes.
    private static (double X, double Z) AcrossAt(RoadSegment segment, RoadNode node) =>
        JunctionGeometry.LeftOf(segment.Part.DirectionAt(RoadNetwork.EndsOf(segment).First == node ? 0.0 : 1.0));

    // --- A piece's shape. ---

    /// How a piece narrows to a narrower one it meets where only the two meet (both one carriageway both ways): over a taper at that
    /// end, the MUTCD's lane-drop taper at its design speed (RoadSection.Mph: W·S at 45 mph and over, W·S²/60 under, W the width it
    /// narrows by on each side), no longer than TaperShare of it (half where it narrows at both ends), its edges eased in on a cosine
    /// (no kink where the taper starts or where it meets the other) to the other's. Its lanes it has more of than the other drop off the
    /// outside of each way, its through lanes and shoulders eased to the other's; the lane lines of those dropped left out over it.
    /// Null at an end where it doesn't narrow.
    private sealed record Narrowing(RoadSection Wide, RoadSection? StartTo, double StartLength, RoadSection? EndTo, double EndLength)
    {
        private const double TaperShare = 0.9;

        public static Narrowing? Of(RoadSegment segment)
        {
            var wide = segment.Section;
            if (wide.Divided || wide.OneWay)
                return null;
            var (first, last) = RoadNetwork.EndsOf(segment);
            RoadSection? To(RoadNode node) =>
                node.Segments.Count == 2 && node.Segments.Find(s => s != segment) is { } other && other.Section is { Divided: false, OneWay: false } narrow &&
                narrow.Outer < wide.Outer - 0.05
                    ? narrow
                    : null;
            var (start, end) = (To(first), To(last));
            if (start is null && end is null)
                return null;
            var share = start is not null && end is not null ? 0.5 : TaperShare;
            double Taper(RoadSection narrow)
            {
                var shift = wide.Outer - narrow.Outer;
                var length = wide.Mph >= 45.0 ? shift * wide.Mph : shift * wide.Mph * wide.Mph / 60.0;
                return Math.Min(length, segment.Part.Length * share);
            }

            return new Narrowing(wide, start, start is { } s ? Taper(s) : 0.0, end, end is { } e ? Taper(e) : 0.0);
        }

        /// How far into its taper a place so far along the piece (of so long) is (1 at its end, 0 where it starts: eased), and the
        /// section it narrows to there; none past its tapers.
        public (double Weight, RoadSection To)? At(double s, double length)
        {
            if (StartTo is { } a && s < StartLength)
                return (0.5 * (1.0 + Math.Cos(Math.PI * Math.Max(s, 0.0) / StartLength)), a);
            if (EndTo is { } b && length - s < EndLength)
                return (0.5 * (1.0 + Math.Cos(Math.PI * Math.Max(length - s, 0.0) / EndLength)), b);
            return null;
        }

        /// Whether a place so far along is in a taper.
        public bool Tapering(double s, double length) => StartTo is not null && s < StartLength || EndTo is not null && length - s < EndLength;

        /// How many of its lanes each way go on into the narrower road (the rest dropped).
        public static int Through(RoadSection wide, RoadSection narrow) => Math.Min(wide.LanesEach, narrow.LanesEach);

        /// Where a place so far left of its middle is, so far along it: its through lanes, dropped lanes and shoulder each eased from its
        /// own widths to the other's (the dropped lanes to nothing), anything past its edge moved out with it.
        public double Across(double s, double length, double left)
        {
            if (At(s, length) is not var (weight, narrow))
                return left;
            var n = Through(Wide, narrow);
            var (a1, a2, a3) = (Wide.InnerShoulder + n * Wide.Lane, Wide.EdgeLine, Wide.Outer);
            var (b1, b2, b3) = (narrow.InnerShoulder + n * narrow.Lane, narrow.EdgeLine, narrow.Outer);
            var x = Math.Abs(left);
            static double Span(double x, double a0, double a1, double b0, double b1) => a1 - a0 < 1e-9 ? b1 : b0 + (x - a0) * (b1 - b0) / (a1 - a0);
            var to = x <= a1 ? Span(x, 0.0, a1, 0.0, b1) : x <= a2 ? Span(x, a1, a2, b1, b2) : x <= a3 ? Span(x, a2, a3, b2, b3) : b3 + (x - a3);
            return Math.Sign(left) * (x + (to - x) * weight);
        }
    }

    /// A piece as it's laid: its preset, its part, its heights (Met) and how its ends are cut (Joint); the surface at any place on it.
    private sealed class Shape
    {
        public readonly RoadSegment Segment;
        public readonly RoadSection Section;
        public readonly TrackPart Part;
        public readonly double Length;
        private readonly double[] _heights;
        private readonly (double X, double Z)? _startCut, _endCut;

        /// How it narrows to a narrower piece it meets (none if it doesn't).
        public readonly Narrowing? Narrows;

        /// Whether its guard rail on each side (left, right) carries on past its start and its end (RailGoesOn).
        public readonly (bool Start, bool End) LeftRailGoesOn, RightRailGoesOn;

        public Shape(RoadSegment segment, Func<RoadNode, CrossingEnd?> crossingEnd)
        {
            Segment = segment;
            Section = segment.Section;
            Part = segment.Part;
            Length = Math.Max(Part.Length, 1e-6);
            _heights = Met(segment, crossingEnd);
            var (first, last) = RoadNetwork.EndsOf(segment);
            (_startCut, _endCut) = (Joint(segment, first, crossingEnd), Joint(segment, last, crossingEnd));
            LeftRailGoesOn = (RailGoesOn(segment, first, GuardRails.Left), RailGoesOn(segment, last, GuardRails.Left));
            RightRailGoesOn = (RailGoesOn(segment, first, GuardRails.Right), RailGoesOn(segment, last, GuardRails.Right));
            Narrows = Narrowing.Of(segment);
        }

        /// Its surface so far along its part and so far left of its middle (and so far under it): over its first and last RowStep (or
        /// half its length) its way across turned from its own to the line its end's cut along; where it narrows (Narrows), so far left
        /// of its middle as it would be eased in there.
        public double3 At(double s, double left, double down = 0.0)
        {
            var outer = Section.Outer;
            if (Narrows is { } narrows)
                (left, outer) = (narrows.Across(s, Length, left), narrows.Across(s, Length, outer));
            var t = s / Length;
            var (x, z) = Part.At(t);
            var side = JunctionGeometry.LeftOf(Part.DirectionAt(t));
            var turn = Math.Min(RowStep, Length * 0.5);
            if (_startCut is { } a && s < turn)
                side = (a.X + (side.X - a.X) * (s / turn), a.Z + (side.Z - a.Z) * (s / turn));
            else if (_endCut is { } e && s > Length - turn)
                side = (e.X + (side.X - e.X) * ((Length - s) / turn), e.Z + (side.Z - e.Z) * ((Length - s) / turn));
            var paved = Math.Clamp(Math.Abs(left), Section.Inner, outer) * Math.Sign(left);
            return new double3(x + side.X * left, HeightAt(_heights, t) - Fall(Section, paved, Way) - down, z + side.Z * left);
        }

        /// Whether its part starts at a node.
        public bool StartsAt(RoadNode node) => RoadNetwork.EndsOf(Segment).First == node;

        /// Its surface seen from one of its nodes: so far along it from there, so far left of the way out of the node along it.
        public double3 FromNode(RoadNode node, double s, double left, double down = 0.0) =>
            StartsAt(node) ? At(s, left, down) : At(Length - s, -left, down);

        /// The way along it out of one of its nodes, so far along it from there.
        public (double X, double Z) WayOut(RoadNode node, double s)
        {
            if (StartsAt(node))
                return Part.DirectionAt(Math.Clamp(s / Length, 0.0, 1.0));
            var d = Part.DirectionAt(Math.Clamp(1.0 - s / Length, 0.0, 1.0));
            return (-d.X, -d.Z);
        }

        /// Where across it a carriageway's edges, crown or lanes are (left of its middle, from its left edge to its right): its rows'
        /// points across.
        public double[] Across() => Section.Divided
            ? [Section.Outer, (Section.Outer + Section.Inner) * 0.5, Section.Inner, -Section.Inner, -(Section.Outer + Section.Inner) * 0.5, -Section.Outer]
            : [Section.Outer, Section.Outer * 0.5, 0.0, -Section.Outer * 0.5, -Section.Outer];

        /// How far its edge lines are from its middle, and the inner edge of its lanes (a divided road's carriageway's).
        public double EdgeLine => LaneFrom + Section.LanesEach * Section.Lane;
        public double LaneFrom => Section.Inner + Section.InnerShoulder;

        /// Which way a one-way road's traffic runs: 1 along its part, -1 against it.
        public double Way => Segment.Against ? -1.0 : 1.0;

        /// A one-way road's edge lines, left of its part: its traffic's left (yellow) and its right (white).
        public double LeftEdge => Way * (Section.Outer - Section.InnerShoulder);
        public double RightEdge => -Way * (Section.Outer - Section.Shoulder);

        /// How far its edge line is from its middle on one side of the way out of one of its nodes (1 its left, -1 its right).
        public double EdgeFrom(RoadNode node, double side)
        {
            if (!Section.OneWay)
                return EdgeLine;
            var yellow = StartsAt(node) ? LeftEdge : -LeftEdge;
            return Math.Sign(yellow) == Math.Sign(side) ? Math.Abs(LeftEdge) : Math.Abs(RightEdge);
        }
    }

    // --- Junctions. ---

    /// A junction's arm: a piece meeting it, its half width (to its pavement's edge), and how far from the node its own mesh starts.
    private sealed record Arm(Shape Shape, double Half, double Setback);

    /// A kerb's corner between one arm and the next round (clockwise, seen from above): its points from the first's right edge to the
    /// next's left edge, each with the way off the road there; its curve's centre and radius (no centre: straight across), and the ways
    /// off the road across the first arm's edge and the next's.
    private sealed record Corner(List<(double3 At, (double X, double Z) Out)> Kerb, (double X, double Z)? Centre, double Radius,
        (double X, double Z) OffA, (double X, double Z) OffB);

    /// A junction: its node, its arms round it (clockwise, seen from above), the corners between each and the next, and which arms stop.
    private sealed record Junction(RoadNode Node, Arm[] Arms, Corner[] Corners, bool[] Stops);

    /// How far from its node a piece's mesh starts, at a junction or a surface's edge there (0 where there's neither).
    private static double SetbackOf(Dictionary<RoadNode, Junction> junctions, Dictionary<RoadNode, Mouth> mouths, RoadSegment segment, RoadNode node) =>
        junctions.TryGetValue(node, out var junction) && Array.Find(junction.Arms, a => a.Shape.Segment == segment) is { } arm ? arm.Setback
        : mouths.TryGetValue(node, out var mouth) && mouth.Shape.Segment == segment ? mouth.Setback : 0.0;

    private static double Dot((double X, double Z) a, (double X, double Z) b) => a.X * b.X + a.Z * b.Z;

    /// A way turned a right angle to its right (clockwise, seen from above).
    private static (double X, double Z) Right((double X, double Z) d) => (-d.Z, d.X);

    /// The kerb's curve of a radius between two edges, each a place on it, the way along it out of the junction and the way off the road
    /// across it: its centre, and how far along each edge from its place it touches it (null where they're parallel).
    private static ((double X, double Z) Centre, double A, double B)? Fillet((double X, double Z) pa, (double X, double Z) da, (double X, double Z) na,
        (double X, double Z) pb, (double X, double Z) db, (double X, double Z) nb, double radius)
    {
        var (ca, cb) = (Dot(na, pa) + radius, Dot(nb, pb) + radius);
        var det = na.X * nb.Z - na.Z * nb.X;
        if (Math.Abs(det) < 1e-9)
            return null;
        var c = ((ca * nb.Z - na.Z * cb) / det, (na.X * cb - ca * nb.X) / det);
        var ta = (c.Item1 - na.X * radius - pa.X, c.Item2 - na.Z * radius - pa.Z);
        var tb = (c.Item1 - nb.X * radius - pb.X, c.Item2 - nb.Z * radius - pb.Z);
        return (c, Dot(ta, da), Dot(tb, db));
    }

    /// A unit way a share of the way round from one to another (the shorter way round).
    private static (double X, double Z) Slerp((double X, double Z) u, (double X, double Z) v, double t)
    {
        var angle = Math.Acos(Math.Clamp(Dot(u, v), -1.0, 1.0));
        if (angle < 1e-6)
            return u;
        var (a, b) = (Math.Sin((1.0 - t) * angle) / Math.Sin(angle), Math.Sin(t * angle) / Math.Sin(angle));
        return (u.X * a + v.X * b, u.Z * a + v.Z * b);
    }

    /// The junction at a node (null where fewer than three pieces meet). Its arms round it; each corner's kerb curved at the smaller road's
    /// radius where two arms open less than a straight line, worked out first from the node along each arm's way out (how far each arm
    /// has to stop short: the furthest its corners touch it, at most MostSetback of its length, the radius brought down to keep within
    /// that), then again from each arm's end as it's laid (its edges' places there and its way there, so a curved arm meets its kerb
    /// exactly).
    private static Junction? JunctionOf(RoadNode node, Func<RoadNode, CrossingEnd?> crossingEnd)
    {
        if (node.Segments.Count < 3)
            return null;
        var shapes = node.Segments.Where(s => s.From != s.To).Select(s => new Shape(s, crossingEnd))
            .OrderBy(s => s.WayOut(node, 0.0) is var d ? Math.Atan2(d.Z, d.X) : 0.0).ToArray();
        var n = shapes.Length;
        if (n < 3)
            return null;
        var ways = shapes.Select(s => s.WayOut(node, 0.0)).ToArray();
        var halves = shapes.Select(s => s.Section.Outer).ToArray();
        var setbacks = Enumerable.Repeat(LeastSetback, n).ToArray();
        var radii = new double[n];

        // (Each corner from the node: its radius, and how far along each arm it touches.)
        for (var i = 0; i < n; i++)
        {
            var j = (i + 1) % n;
            var (da, db) = (ways[i], ways[j]);
            var opening = Math.Atan2(db.Z, db.X) - Math.Atan2(da.Z, da.X);
            if (opening <= 0.0)
                opening += Math.PI * 2.0;
            if (opening >= Math.PI - Straight || opening < Straight)
                continue;
            var (na, nb) = (Right(da), JunctionGeometry.LeftOf(db));
            var (pa, pb) = ((na.X * halves[i], na.Z * halves[i]), (nb.X * halves[j], nb.Z * halves[j]));
            var radius = Math.Min(shapes[i].Section.Corner, shapes[j].Section.Corner);
            if (Fillet(pa, da, na, pb, db, nb, radius) is not { } full || Fillet(pa, da, na, pb, db, nb, 0.0) is not { } none)
                continue;
            var (limitA, limitB) = (shapes[i].Length * MostSetback, shapes[j].Length * MostSetback);
            var scale = 1.0;
            if (full.A > limitA)
                scale = Math.Min(scale, (limitA - none.A) / Math.Max(full.A - none.A, 1e-9));
            if (full.B > limitB)
                scale = Math.Min(scale, (limitB - none.B) / Math.Max(full.B - none.B, 1e-9));
            radius *= Math.Clamp(scale, 0.0, 1.0);
            if (Fillet(pa, da, na, pb, db, nb, radius) is not { } fit)
                continue;
            radii[i] = radius;
            setbacks[i] = Math.Max(setbacks[i], fit.A);
            setbacks[j] = Math.Max(setbacks[j], fit.B);
        }

        for (var k = 0; k < n; k++)
            setbacks[k] = Math.Min(setbacks[k], shapes[k].Length * MostSetback);
        var arms = shapes.Select((s, k) => new Arm(s, halves[k], setbacks[k])).ToArray();

        // (Each corner again from the arms' ends as laid: its kerb from one's right edge, round its curve, to the next's left edge.)
        var corners = new Corner[n];
        for (var i = 0; i < n; i++)
        {
            var j = (i + 1) % n;
            var (a, b) = (arms[i], arms[j]);
            var (da, db) = (a.Shape.WayOut(node, a.Setback), b.Shape.WayOut(node, b.Setback));
            var (na, nb) = (Right(da), JunctionGeometry.LeftOf(db));
            var (endA, endB) = (a.Shape.FromNode(node, a.Setback, -a.Half), b.Shape.FromNode(node, b.Setback, b.Half));
            var kerb = new List<(double3, (double X, double Z))> { (endA, na) };
            (double X, double Z)? centre = null;
            if (radii[i] > 0.0 && Fillet((endA.X, endA.Z), da, na, (endB.X, endB.Z), db, nb, radii[i]) is { A: <= 0.01, B: <= 0.01 } fit)
            {
                var r = radii[i];
                centre = fit.Centre;
                var c = fit.Centre;
                var hA = a.Shape.FromNode(node, Math.Max(a.Setback + fit.A, 0.0), -a.Half).Y;
                var hB = b.Shape.FromNode(node, Math.Max(b.Setback + fit.B, 0.0), b.Half).Y;
                if (fit.A < -0.01)
                    kerb.Add((new double3(endA.X + da.X * fit.A, hA, endA.Z + da.Z * fit.A), na));
                var (u, v) = ((-na.X, -na.Z), (-nb.X, -nb.Z));
                var sweep = Math.Acos(Math.Clamp(Dot(u, v), -1.0, 1.0));
                var steps = Math.Max(2, (int)Math.Ceiling(sweep * r / KerbStep));
                for (var k = 1; k < steps; k++)
                {
                    var t = (double)k / steps;
                    var w = Slerp(u, v, t);
                    kerb.Add((new double3(c.X + w.X * r, hA + (hB - hA) * t, c.Z + w.Z * r), (-w.X, -w.Z)));
                }

                if (fit.B < -0.01)
                    kerb.Add((new double3(endB.X + db.X * fit.B, hB, endB.Z + db.Z * fit.B), nb));
            }

            kerb.Add((endB, nb));
            corners[i] = new Corner(kerb, centre, radii[i], na, nb);
        }

        return new Junction(node, arms, corners, StopsOf(shapes, ways));
    }

    /// Which of a junction's arms stop: all but the two the road runs straight through on, where there's a pair within 30° of a straight
    /// line (the bigger road's pair, or the straightest of the biggest); all, where two pairs tie (a four-way stop), or five or more
    /// meet.
    private static bool[] StopsOf(Shape[] shapes, (double X, double Z)[] ways)
    {
        var n = shapes.Length;
        var stops = Enumerable.Repeat(true, n).ToArray();
        if (n > 4)
            return stops;
        var pairs = new List<(int I, int J, int Class, double Straightness)>();
        for (var i = 0; i < n; i++)
            for (var j = i + 1; j < n; j++)
                if (Dot(ways[i], ways[j]) is var dot && dot < -Math.Cos(Math.PI / 6.0))
                    pairs.Add((i, j, Math.Max((int)shapes[i].Segment.Type, (int)shapes[j].Segment.Type), dot));
        if (pairs.Count == 0)
            return stops;
        var best = pairs.OrderBy(p => p.Class).ThenBy(p => p.Straightness).First();
        if (pairs.Count(p => p.Class == best.Class) > 1 && n == 4)
            return stops;
        (stops[best.I], stops[best.J]) = (false, false);
        return stops;
    }

    /// A junction's ring: each arm's end across it (left edge to right), then its corner's kerb to the next's; with the pad's middle (its
    /// node, at its arms' crowns' height there).
    private static (List<double3> Ring, double3 Middle) RingOf(Junction junction)
    {
        var node = junction.Node;
        var ring = new List<double3>();
        for (var k = 0; k < junction.Arms.Length; k++)
        {
            var arm = junction.Arms[k];
            foreach (var left in arm.Shape.Across())
                ring.Add(arm.Shape.FromNode(node, arm.Setback, left));
            var kerb = junction.Corners[k].Kerb;
            for (var p = 1; p + 1 < kerb.Count; p++)
                ring.Add(kerb[p].At);
        }

        var middle = junction.Arms.Average(a => a.Shape.FromNode(node, 0.0, 0.0).Y);
        return (ring, new double3(node.X, middle, node.Z));
    }

    /// The pad's surface over a place: on the fan from its middle to its ring, where a line out from its middle through the place meets
    /// the ring (its middle's height where it meets none).
    private static double PadHeight(List<double3> ring, double3 middle, (double X, double Z) p)
    {
        var (rx, rz) = (p.X - middle.X, p.Z - middle.Z);
        var best = double.MaxValue;
        var height = middle.Y;
        for (var k = 0; k < ring.Count; k++)
        {
            var (a, b) = (ring[k], ring[(k + 1) % ring.Count]);
            var (ex, ez) = (b.X - a.X, b.Z - a.Z);
            var det = rx * ez - rz * ex;
            if (Math.Abs(det) < 1e-12)
                continue;
            var (ax, az) = (a.X - middle.X, a.Z - middle.Z);
            var t = (ax * ez - az * ex) / det;
            var u = (ax * rz - az * rx) / det;
            if (t <= 1e-9 || u < -1e-6 || u > 1.0 + 1e-6 || t >= best)
                continue;
            best = t;
            var edge = a.Y + (b.Y - a.Y) * Math.Clamp(u, 0.0, 1.0);
            height = middle.Y + (edge - middle.Y) * Math.Min(1.0 / t, 1.0);
        }

        return height;
    }

    /// A line of paint along points on the road (their heights the paint's), so wide: its texture along it in metres and across it from
    /// its left edge to its right, as a road's lines have it.
    private static void Strip(MeshBuilder b, List<double3> points, double width, float2 material)
    {
        var along = 0.0;
        for (var k = 0; k + 1 < points.Count; k++)
        {
            var (p, q) = (points[k], points[k + 1]);
            var (dx, dz) = (q.X - p.X, q.Z - p.Z);
            var length = Math.Sqrt(dx * dx + dz * dz);
            if (length < 1e-6)
                continue;
            var side = JunctionGeometry.LeftOf((dx / length, dz / length));
            var o = new double3(side.X * width * 0.5, 0.0, side.Z * width * 0.5);
            b.Quad(p + o, q + o, q - o, p - o, MeshBuilder.Up, new float2((float)along, 0f), new float2((float)(along + length), 0f),
                new float2((float)(along + length), 1f), new float2((float)along, 1f), material);
            along += length;
        }
    }

    /// A junction's pad: its surface (the biggest arm's), a fan from its middle round its ring; its kerbs' skirts sloping out and down;
    /// and (but where the biggest arm's dirt) its paint: each corner's edge line where both its arms have them, round the kerb's curve
    /// (or straight across), and each stopping arm's stop line (lined: which arms have theirs, StopLined).
    private static void Pad(MeshBuilder b, Junction junction, bool[] lined)
    {
        var node = junction.Node;
        var major = junction.Arms.MinBy(a => (int)a.Shape.Segment.Type)!.Shape.Segment;
        var material = new float2(Crossings.RoadCode(major.Surface), Crossings.RoadSeed(node.Id));
        var (ring, middle) = RingOf(junction);
        float2 Uv(double3 p) => new((float)(p.X - node.X), (float)(p.Z - node.Z));
        for (var k = 0; k < ring.Count; k++)
        {
            var (p, q) = (ring[k], ring[(k + 1) % ring.Count]);
            b.Triangle(middle, p, q, MeshBuilder.Up, Uv(middle), Uv(p), Uv(q), material);
        }

        var skirt = CrossingMeshes.Skirt;
        foreach (var corner in junction.Corners)
            for (var k = 0; k + 1 < corner.Kerb.Count; k++)
            {
                var ((p, op), (q, oq)) = (corner.Kerb[k], corner.Kerb[k + 1]);
                var (po, qo) = (new double3(p.X + op.X * skirt * 1.5, p.Y - skirt, p.Z + op.Z * skirt * 1.5),
                    new double3(q.X + oq.X * skirt * 1.5, q.Y - skirt, q.Z + oq.Z * skirt * 1.5));
                b.Quad(p, q, qo, po, MeshBuilder.Up, Uv(p), Uv(q), Uv(qo), Uv(po), material);
            }

        if (major.Surface == "Dirt")
            return;
        double3 Painted((double X, double Z) p) => new(p.X, PadHeight(ring, middle, p) + RoadSection.PaintLift, p.Z);
        for (var i = 0; i < junction.Arms.Length; i++)
        {
            var (a, c) = (junction.Arms[i], junction.Arms[(i + 1) % junction.Arms.Length]);
            if (!a.Shape.Section.EdgeLines || !c.Shape.Section.EdgeLines)
                continue;
            var corner = junction.Corners[i];
            var (ea, ec) = (a.Shape.EdgeFrom(node, -1.0), c.Shape.EdgeFrom(node, 1.0));
            var from = a.Shape.FromNode(node, a.Setback, -ea);
            var to = c.Shape.FromNode(node, c.Setback, ec);
            var line = new List<(double X, double Z)> { (from.X, from.Z) };
            if (corner.Centre is { } centre)
            {
                var (ia, ic) = (a.Half - ea, c.Half - ec);
                var (u, v) = ((-corner.OffA.X, -corner.OffA.Z), (-corner.OffB.X, -corner.OffB.Z));
                var sweep = Math.Acos(Math.Clamp(Dot(u, v), -1.0, 1.0));
                var steps = Math.Max(2, (int)Math.Ceiling(sweep * corner.Radius / KerbStep));
                for (var k = 0; k <= steps; k++)
                {
                    var t = (double)k / steps;
                    var w = Slerp(u, v, t);
                    var r = corner.Radius + ia + (ic - ia) * t;
                    line.Add((centre.X + w.X * r, centre.Z + w.Z * r));
                }
            }

            line.Add((to.X, to.Z));
            Strip(b, [.. line.Select(Painted)], RoadSection.LineWidth, RoadSection.LineMaterial(false, node.Id * 7 + i));
        }

        // (The traffic coming in on an arm keeps to its right: the arm's left, as its way out of the node runs.)
        for (var k = 0; k < junction.Arms.Length; k++)
        {
            if (!lined[k])
                continue;
            var arm = junction.Arms[k];
            var s = arm.Setback + StopIn + CrossingMeshes.StopWidth * 0.5;
            var shape = arm.Shape;
            // (A one-way road's coming in: across all its lanes, edge to edge; going out, none.)
            if (shape.Section.OneWay)
            {
                if (shape.StartsAt(node) != shape.Segment.Against)
                    continue;
                var (yellow, white) = shape.StartsAt(node) ? (shape.LeftEdge, shape.RightEdge) : (-shape.LeftEdge, -shape.RightEdge);
                Strip(b, [.. new[] { yellow, (yellow + white) * 0.5, white }.Select(l => shape.FromNode(node, s, l, -RoadSection.PaintLift))],
                    CrossingMeshes.StopWidth, RoadSection.LineMaterial(false, node.Id * 7 + junction.Arms.Length + k));
                continue;
            }

            var middleOf = shape.Section.Divided ? shape.LaneFrom
                : shape.Segment.Centre != CentreLine.None ? RoadSection.DoubleOffset + RoadSection.LineWidth * 0.5 : 0.0;
            var edge = shape.EdgeLine;
            Strip(b, [.. new[] { middleOf, (middleOf + edge) * 0.5, edge }.Select(l => shape.FromNode(node, s, l, -RoadSection.PaintLift))],
                CrossingMeshes.StopWidth, RoadSection.LineMaterial(false, node.Id * 7 + junction.Arms.Length + k));
        }
    }

    // --- Surfaces. ---

    /// How near a surface's edge a road's end has to be to meet it (metres).
    private const double OnSurface = 0.75;

    /// A road's end meeting a surface's edge: its node, its piece's shape, the surface, how far from the node the road's own mesh starts,
    /// and the flare filling between them: its rim (from the road's end's right edge, round the right kerb, along the surface's edge,
    /// round the left kerb, to the road's end's left edge), the middle of the road's end it's fanned from (its crown), and each kerb's
    /// curve (its points, each with the way off the pavement there) and its centre.
    private sealed record Mouth(RoadNode Node, Shape Shape, RoadArea Area, double Setback, List<double3> Rim, double3 Crown,
        List<(List<(double3 At, (double X, double Z) Out)> Kerb, (double X, double Z) Centre)> Kerbs);

    /// Where a road's end (a node with one piece) meets a surface's edge, if it does (within OnSurface of one, its road running off it):
    /// its kerbs curved at its preset's radius from its edges into the surface's edge each side (the radius brought down to keep within
    /// MostSetback of the road and within that edge), the road set back to where they touch it, worked out from the node and then
    /// again from the road's end as laid (as a junction's corners are).
    private static Mouth? MouthOf(RoadNode node, List<RoadArea> areas, Func<RoadNode, CrossingEnd?> crossingEnd)
    {
        var p = (node.X, node.Z);
        if (areas.Where(a => a.Corners.Length >= 3).Select(a => (Area: a, Hit: Outline.Nearest(a.Corners, p))).Where(h => h.Hit.Distance <= OnSurface)
                .OrderBy(h => h.Hit.Distance).FirstOrDefault() is not { Area: { } area } found)
            return null;
        var (edge, t, _, _) = found.Hit;
        var shape = new Shape(node.Segments[0], crossingEnd);
        var off = Outline.Off(area.Corners, edge);
        var way = shape.WayOut(node, 0.0);
        if (Dot(way, off) < 0.2)
            return null;
        var (a0, a1) = (area.Corners[edge], area.Corners[(edge + 1) % area.Corners.Length]);
        var along = (a1.X - a0.X, a1.Z - a0.Z);
        var edgeLength = Math.Sqrt(along.Item1 * along.Item1 + along.Item2 * along.Item2);
        along = (along.Item1 / edgeLength, along.Item2 / edgeLength);
        var half = shape.Section.Outer;

        // (Each side's kerb from the node: its radius, how far along the road and the surface's edge it touches.)
        var sides = new List<(double Sign, (double X, double Z) Across, (double X, double Z) Edge, double Room, double Radius, double A)>();
        foreach (var sign in (ReadOnlySpan<double>)[1.0, -1.0])
        {
            var across = sign > 0.0 ? Right(way) : JunctionGeometry.LeftOf(way);
            var edgeWay = Dot(along, across) >= 0.0 ? along : (-along.Item1, -along.Item2);
            var room = Dot(edgeWay, along) > 0.0 ? (1.0 - t) * edgeLength : t * edgeLength;
            var pa = (node.X + across.X * half, node.Z + across.Z * half);
            var radius = shape.Section.Corner;
            if (Fillet(pa, way, across, p, edgeWay, off, radius) is not { } full || Fillet(pa, way, across, p, edgeWay, off, 0.0) is not { } none)
            {
                sides.Add((sign, across, edgeWay, room, 0.0, 0.0));
                continue;
            }

            var (limitA, limitB) = (shape.Length * MostSetback, room);
            var scale = 1.0;
            if (full.A > limitA)
                scale = Math.Min(scale, (limitA - none.A) / Math.Max(full.A - none.A, 1e-9));
            if (full.B > limitB)
                scale = Math.Min(scale, (limitB - none.B) / Math.Max(full.B - none.B, 1e-9));
            radius *= Math.Clamp(scale, 0.0, 1.0);
            var fit = Fillet(pa, way, across, p, edgeWay, off, radius);
            sides.Add(fit is { A: >= 0.0, B: >= 0.0 } f ? (sign, across, edgeWay, room, radius, f.A) : (sign, across, edgeWay, room, 0.0, 0.0));
        }

        var setback = Math.Min(Math.Max(LeastSetback, sides.Max(sd => sd.A)), shape.Length * MostSetback);
        double EdgeHeightAt((double X, double Z) q)
        {
            var hit = Outline.Nearest(area.Corners, q);
            return Outline.EdgeHeight(area.Corners, hit.Edge, hit.T);
        }

        // (Each side again from the road's end as laid: from its edge there, round its kerb, to the surface's edge.)
        var ringSides = new List<List<double3>>();
        var kerbs = new List<(List<(double3, (double X, double Z))>, (double X, double Z))>();
        foreach (var (sign, _, edgeWay, _, radius, _) in sides)
        {
            var end = shape.FromNode(node, setback, -sign * half);
            var d = shape.WayOut(node, setback);
            var across = sign > 0.0 ? Right(d) : JunctionGeometry.LeftOf(d);
            var points = new List<double3> { end };
            if (radius > 0.0 && Fillet((end.X, end.Z), d, across, p, edgeWay, off, radius) is { A: <= 0.01 } fit && fit.B >= 0.0)
            {
                var c = fit.Centre;
                var touch = shape.FromNode(node, Math.Max(setback + fit.A, 0.0), -sign * half);
                var onRoad = (end.X + d.X * fit.A, end.Z + d.Z * fit.A);
                var onEdge = (node.X + edgeWay.X * fit.B, node.Z + edgeWay.Z * fit.B);
                var (u, v) = (((onRoad.Item1 - c.X) / radius, (onRoad.Item2 - c.Z) / radius), ((onEdge.Item1 - c.X) / radius, (onEdge.Item2 - c.Z) / radius));
                var sweep = Math.Acos(Math.Clamp(Dot(u, v), -1.0, 1.0));
                var steps = Math.Max(2, (int)Math.Ceiling(sweep * radius / KerbStep));
                var (h0, h1) = (touch.Y, EdgeHeightAt(onEdge));
                var kerb = new List<(double3, (double X, double Z))>();
                for (var k = 0; k <= steps; k++)
                {
                    var w = Slerp(u, v, (double)k / steps);
                    var at = new double3(c.X + w.X * radius, h0 + (h1 - h0) * k / steps, c.Z + w.Z * radius);
                    kerb.Add((at, (-w.X, -w.Z)));
                    points.Add(at);
                }

                kerbs.Add((kerb, c));
            }
            else
            {
                var q = (node.X + edgeWay.X * half, node.Z + edgeWay.Z * half);
                points.Add(new double3(q.Item1, EdgeHeightAt(q), q.Item2));
            }

            ringSides.Add(points);
        }

        // (Round its rim: the right side out to the edge, along the edge by the node, the left side back in.)
        var rim = new List<double3>(ringSides[0]) { new(node.X, EdgeHeightAt(p), node.Z) };
        rim.AddRange(Enumerable.Reverse(ringSides[1]));
        return new Mouth(node, shape, area, setback, rim, shape.FromNode(node, setback, 0.0), kerbs);
    }

    /// A surface drawn: its outline's triangles at its corners' heights, its edges' skirts sloping out and down, in its surface's Road
    /// texture (metres from its first corner); then its parking bays' lines (BayRow.Lines), in the roads' white paint, on it where
    /// they're over it (none on dirt). Paved track's strips through it are cut out of it (PavedStrip.Cut).
    private static void Surface(MeshBuilder b, RoadArea area, List<PavedStrip> strips)
    {
        var ring = area.Corners;
        if (ring.Length < 3)
            return;
        var material = new float2(Crossings.RoadCode(area.Surface), Crossings.RoadSeed(area.Id));
        var origin = ring[0];
        float2 Uv(double3 p) => new((float)(p.X - origin.X), (float)(p.Z - origin.Z));
        double3 At(int k) => new(ring[k].X, ring[k].Y, ring[k].Z);
        var triangles = Outline.Triangles(ring);
        var cut = PavedStrip.Cut(ring, triangles, strips);
        if (cut is null)
            foreach (var (a, c, d) in triangles)
                b.Triangle(At(a), At(c), At(d), MeshBuilder.Up, Uv(At(a)), Uv(At(c)), Uv(At(d)), material);
        else
            foreach (var (a, c, d) in cut.Triangles)
            {
                var (pa, pc, pd) = (new double3(a.X, a.Y, a.Z), new double3(c.X, c.Y, c.Z), new double3(d.X, d.Y, d.Z));
                b.Triangle(pa, pc, pd, MeshBuilder.Up, Uv(pa), Uv(pc), Uv(pd), material);
            }

        var skirt = CrossingMeshes.Skirt;
        for (var k = 0; k < ring.Length; k++)
        {
            var off = Outline.Off(area.Corners, k);
            var (from, to) = (At(k), At((k + 1) % ring.Length));
            foreach (var (t0, t1) in cut?.Clear(ring[k], ring[(k + 1) % ring.Length], (off.X, off.Z)) ?? [(0.0, 1.0)])
            {
                var (p, q) = (t0 == 0.0 ? from : from + (to - from) * t0, t1 == 1.0 ? to : from + (to - from) * t1);
                var (po, qo) = (new double3(p.X + off.X * skirt * 1.5, p.Y - skirt, p.Z + off.Z * skirt * 1.5),
                    new double3(q.X + off.X * skirt * 1.5, q.Y - skirt, q.Z + off.Z * skirt * 1.5));
                b.Quad(p, q, qo, po, MeshBuilder.Up, Uv(p), Uv(q), Uv(qo), Uv(po), material);
            }
        }

        if (area.Surface == "Dirt")
            return;
        var lines = 0;
        foreach (var row in area.Bays)
            foreach (var (from, to) in row.Lines())
            {
                // (Along it in steps of half a metre or so, each run of steps over the surface a stroke of its own.)
                var (dx, dz) = (to.X - from.X, to.Z - from.Z);
                var steps = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(dx * dx + dz * dz) / BayStep));
                var run = new List<double3>();
                for (var k = 0; k <= steps + 1; k++)
                {
                    var over = k <= steps && cut?.OnStrip((from.X + dx * k / steps, from.Z + dz * k / steps)) != true && Outline.HeightAt(ring, triangles, (from.X + dx * k / steps, from.Z + dz * k / steps)) is { } height
                        ? new double3(from.X + dx * k / steps, height + RoadSection.PaintLift, from.Z + dz * k / steps)
                        : (double3?)null;
                    if (over is { } point)
                    {
                        run.Add(point);
                        continue;
                    }

                    if (run.Count >= 2)
                        Strip(b, run, RoadSection.LineWidth, RoadSection.LineMaterial(false, area.Id * 7 + lines));
                    run = [];
                }

                lines++;
            }
    }

    /// How far apart a bay's line is followed over its surface (metres).
    private const double BayStep = 1.0;

    /// A road's flare into a surface drawn: fanned from the middle of the road's end to its rim, its kerbs' skirts, in the road's surface.
    private static void Flare(MeshBuilder b, Mouth mouth)
    {
        var material = new float2(Crossings.RoadCode(mouth.Shape.Segment.Surface), Crossings.RoadSeed(mouth.Node.Id));
        var node = mouth.Node;
        float2 Uv(double3 p) => new((float)(p.X - node.X), (float)(p.Z - node.Z));
        for (var k = 0; k + 1 < mouth.Rim.Count; k++)
            b.Triangle(mouth.Crown, mouth.Rim[k], mouth.Rim[k + 1], MeshBuilder.Up, Uv(mouth.Crown), Uv(mouth.Rim[k]), Uv(mouth.Rim[k + 1]), material);
        var skirt = CrossingMeshes.Skirt;
        foreach (var (kerb, _) in mouth.Kerbs)
            for (var k = 0; k + 1 < kerb.Count; k++)
            {
                var ((p, op), (q, oq)) = (kerb[k], kerb[k + 1]);
                var (po, qo) = (new double3(p.X + op.X * skirt * 1.5, p.Y - skirt, p.Z + op.Z * skirt * 1.5),
                    new double3(q.X + oq.X * skirt * 1.5, q.Y - skirt, q.Z + oq.Z * skirt * 1.5));
                b.Quad(p, q, qo, po, MeshBuilder.Up, Uv(p), Uv(q), Uv(qo), Uv(po), material);
            }
    }

    /// A surface as the trackbed shapes the ground under it (Trackbed.Area): its corners Crossings.Pavement under its surface, flat as
    /// far as Crossings.Shoulder past its edges.
    public static Trackbed.Area BedOf(RoadArea area)
    {
        var ring = area.Corners.Select(c => (c.X, c.Y - Crossings.Pavement, c.Z)).ToArray();
        return new Trackbed.Area(ring, Outline.Triangles(ring), Crossings.Shoulder);
    }

    /// The ground under a road's flare into a surface as the trackbed shapes it: for each kerb, a strip from the node out past its middle
    /// (by Crossings.Shoulder), as wide as it and its shoulders, Crossings.Pavement under it; none where the node meets no surface.
    public static List<Trackbed.Road> FlareBeds(RoadNode node, List<RoadArea> areas, Func<RoadNode, CrossingEnd?> crossingEnd)
    {
        if (node.Segments.Count != 1 || MouthOf(node, areas, crossingEnd) is not { } mouth)
            return [];
        var beds = new List<Trackbed.Road>();
        foreach (var (kerb, _) in mouth.Kerbs)
        {
            var middle = kerb[kerb.Count / 2].At;
            var (vx, vz) = (middle.X - node.X, middle.Z - node.Z);
            var length = Math.Sqrt(vx * vx + vz * vz);
            if (length < 0.5)
                continue;
            var reach = (length + Crossings.Shoulder) / length;
            var (first, last) = (kerb[0].At, kerb[^1].At);
            var chord = Math.Sqrt((last.X - first.X) * (last.X - first.X) + (last.Z - first.Z) * (last.Z - first.Z));
            beds.Add(new Trackbed.Road(TrackPart.Straight((node.X, node.Z), (node.X + vx * reach, node.Z + vz * reach)),
                [(float)(mouth.Rim[0].Y - Crossings.Pavement), (float)(middle.Y - Crossings.Pavement)], chord * 0.5 + Crossings.Shoulder));
        }

        return beds;
    }

    // --- Building. ---

    /// A tile's pieces and junctions built (metres from its corner), off the main thread from what Set worked out: each piece from where
    /// a junction or a surface at either end has it start to where one at the other has it end.
    /// The Midwest Guardrail System (MwRSF; MASH TL-3), metres: its W-beam's top 31 in. above the ground, 12.25 in. tall and 3.25 in.
    /// deep, 12 gauge; W6x8.5 steel posts (5.83 in. deep across the rail, 3.94 in. flange along it) every 75 in., standing 32 in. out of
    /// the ground; blockouts of the same section, 14.25 in. tall, holding the rail its depth off them; the rail's face so far out from the paved
    /// edge (2 ft, the usual offset to the face of rail).
    private const double RailTop = 0.787, RailTall = 0.311, RailDeep = 0.083, RailThick = 0.00266, PostSpacing = 1.905, PostTop = 0.813,
        PostDeep = 0.148, PostWide = 0.100, PostWeb = 0.006, BlockTall = 0.362, RailOffset = 0.61,
        PostSunk = 0.3, RailStep = 1.0, EndRadius = 0.3;

    /// The W-beam's section, from its foot up: (how far back from its face toward the posts, how far up from its foot); its two ridges
    /// to the traffic, its valley bolted to the blockouts.
    private static readonly (double Back, double Up)[] WBeam =
    [
        (0.050, 0.000), (0.012, 0.030), (0.0, 0.075), (0.012, 0.118), (RailDeep, 0.145), (RailDeep, 0.166), (0.012, 0.193), (0.0, 0.236),
        (0.012, 0.281), (0.050, RailTall),
    ];

    /// A guard rail along one side of a piece (side: 1 its left, -1 its right, as its part runs), from so far along it to so far, standing
    /// on the ground shaped beside it (Crossings.Pavement under its edge, flat past it): the W-beam along it at its height (both its
    /// faces), on blockouts on posts every PostSpacing; where it doesn't carry on into the next piece (goesOn), the rail curved back to
    /// the post line (a rounded end section) past an end post.
    private static void GuardRail(MeshBuilder b, Shape shape, double from, double to, double side, (bool Start, bool End) goesOn)
    {
        var length = to - from;
        if (length < PostSpacing)
            return;
        var rail = new float2(MaterialLibrary.Code(8, MaterialLibrary.Look("GuardRail.Rail")), 0.5f);
        var posts = new float2(MaterialLibrary.Code(8, MaterialLibrary.Look("GuardRail.Posts")), 0.5f);
        var blocks = new float2(MaterialLibrary.Code(8, MaterialLibrary.Look("GuardRail.Blockouts")), 0.5f);
        var face = side * (shape.Section.Outer + RailOffset);
        double Ground(double s) => shape.At(s, face).Y - Crossings.Pavement;
        (double X, double Z) Out(double s)
        {
            var (a, c) = (shape.At(s, face), shape.At(s, face + side));
            return (c.X - a.X, c.Z - a.Z);
        }

        // (The rail's line, its face's foot: so far along, so far back from its face; past an end that stops, the rounded end section,
        // an arc EndRadius round from the rail's run to back across it.)
        var points = new List<(double3 At, float Along)>();
        void Add(double s, double back, double along)
        {
            var a = shape.At(s, face + side * back);
            points.Add((new double3(a.X, Ground(s), a.Z), (float)along));
        }

        var (s0, s1) = (from + (goesOn.Start ? 0.0 : EndRadius), to - (goesOn.End ? 0.0 : EndRadius));
        const int Arc = 4;
        if (!goesOn.Start)
            for (var k = Arc; k >= 1; k--)
            {
                var angle = Math.PI * 0.5 * k / Arc;
                Add(s0 - Math.Sin(angle) * EndRadius, (1.0 - Math.Cos(angle)) * EndRadius, s0 - angle * EndRadius);
            }

        var steps = Math.Max(1, (int)Math.Ceiling((s1 - s0) / RailStep));
        for (var k = 0; k <= steps; k++)
            Add(s0 + (s1 - s0) * k / steps, 0.0, s0 + (s1 - s0) * k / steps);
        if (!goesOn.End)
            for (var k = 1; k <= Arc; k++)
            {
                var angle = Math.PI * 0.5 * k / Arc;
                Add(s1 + Math.Sin(angle) * EndRadius, (1.0 - Math.Cos(angle)) * EndRadius, s1 + angle * EndRadius);
            }

        // (Each point's way back from the rail's face: square to the line there, away from the road.)
        var outward = Out((s0 + s1) * 0.5);
        var line = new List<(double3 At, (double X, double Z) Back, double Ground, float Along)>();
        for (var k = 0; k < points.Count; k++)
        {
            var (before, after) = (points[Math.Max(k - 1, 0)].At, points[Math.Min(k + 1, points.Count - 1)].At);
            var (tx, tz) = (after.X - before.X, after.Z - before.Z);
            var n = Math.Sqrt(tx * tx + tz * tz);
            var back = n < 1e-9 ? outward : (tz / n, -tx / n);
            line.Add((points[k].At, back, points[k].At.Y, points[k].Along));
        }

        // (The same way round all along: whichever turn of the line's way points away from the road at its middle.)
        var m = line.Count / 2;
        if (line[m].Back.X * outward.X + line[m].Back.Z * outward.Z < 0.0)
            for (var k = 0; k < line.Count; k++)
                line[k] = line[k] with { Back = (-line[k].Back.X, -line[k].Back.Z) };

        // (The W-beam: each piece of its section along the line, its front facing the road and its back the posts.)
        var bottom = RailTop - RailTall;
        for (var k = 0; k + 1 < line.Count; k++)
        {
            var (p, q) = (line[k], line[k + 1]);
            for (var w = 0; w + 1 < WBeam.Length; w++)
            {
                var (c0, c1) = (WBeam[w], WBeam[w + 1]);
                double3 At((double3 At, (double X, double Z) Back, double Ground, float Along) l, (double Back, double Up) c, double inset) =>
                    new(l.At.X + l.Back.X * (c.Back + inset), l.Ground + bottom + c.Up, l.At.Z + l.Back.Z * (c.Back + inset));
                var (dBack, dUp) = (c1.Back - c0.Back, c1.Up - c0.Up);
                var mid = ((p.Back.X + q.Back.X) * 0.5, (p.Back.Z + q.Back.Z) * 0.5);
                // (Its face's normal, toward the road: back from the rail's run, tipped as the section's piece is.)
                var toRoad = new double3(-mid.Item1 * dUp, dBack, -mid.Item2 * dUp);
                var (v0, v1) = ((float)(bottom + c0.Up), (float)(bottom + c1.Up));
                b.Quad(At(p, c0, 0.0), At(q, c0, 0.0), At(q, c1, 0.0), At(p, c1, 0.0), toRoad,
                    new float2(p.Along, v0), new float2(q.Along, v0), new float2(q.Along, v1), new float2(p.Along, v1), rail);
                b.Quad(At(p, c0, RailThick), At(q, c0, RailThick), At(q, c1, RailThick), At(p, c1, RailThick), new double3(-toRoad.X, -toRoad.Y, -toRoad.Z),
                    new float2(p.Along, v0), new float2(q.Along, v0), new float2(q.Along, v1), new float2(p.Along, v1), rail);
            }
        }

        // (The posts and their blockouts: evenly along it, no more than PostSpacing apart, one at each end the rail stops at.)
        var count = Math.Max(1, (int)Math.Round((s1 - s0) / PostSpacing));
        for (var k = goesOn.Start ? 1 : 0; k <= (goesOn.End ? count - 1 : count); k++)
        {
            var s = s0 + (s1 - s0) * k / count;
            var ground = Ground(s);
            var back = Out(s);
            var along = shape.Part.DirectionAt(Math.Clamp(s / shape.Length, 0.0, 1.0));
            var face0 = shape.At(s, face);
            (double X, double Z) Back(double d) => (face0.X + back.X * d, face0.Z + back.Z * d);
            // (A W section: its two flanges across the rail and its web between.)
            void Beam(double near, double low, double high, float2 look)
            {
                b.Box(Back(near + PostWeb * 0.5), along, PostWide * 0.5, PostWeb * 0.5, low, high, look);
                b.Box(Back(near + PostDeep - PostWeb * 0.5), along, PostWide * 0.5, PostWeb * 0.5, low, high, look);
                b.Box(Back(near + PostDeep * 0.5), along, PostWeb * 0.5, PostDeep * 0.5 - PostWeb, low, high, look);
            }

            var post = RailDeep + RailThick + PostDeep;
            var middle = ground + RailTop - RailTall * 0.5;
            Beam(RailDeep + RailThick, middle - BlockTall * 0.5, middle + BlockTall * 0.5, blocks);
            Beam(post, ground - PostSunk, ground + PostTop, posts);

            // (Its bolt: a button head in the rail's valley, through the blockout and the post's flange, its nut behind the flange beside
            // the web.)
            var bolt = ground + bottom + PostBoltUp;
            var toRoad = new double3(-back.X, 0.0, -back.Z);
            var head = Back(RailDeep);
            b.Stud(new double3(head.X, bolt, head.Z), toRoad, BoltHead, BoltHigh, 8, 0.6, rail);
            var nut = Back(post + PostWeb);
            b.Stud(new double3(nut.X + along.X * NutAside, bolt, nut.Z + along.Z * NutAside), new double3(back.X, 0.0, back.Z), NutHalf, NutHigh, 6, 1.0, posts);
        }

        // (The rail's splices: its 12 ft 6 in. lengths lapped mid-span between every other pair of posts, each held by eight button-head
        // bolts, two rows of four.)
        for (var k = goesOn.Start ? 1 : 0; k < count; k += 2)
        {
            var s = s0 + (s1 - s0) * (k + 0.5) / count;
            var back = Out(s);
            var along = shape.Part.DirectionAt(Math.Clamp(s / shape.Length, 0.0, 1.0));
            var face0 = shape.At(s, face);
            var ground = Ground(s);
            foreach (var up in (ReadOnlySpan<double>)[PostBoltUp - SpliceRows, PostBoltUp + SpliceRows])
            {
                var (inset, dBack, dUp) = SectionAt(up);
                var normal = new double3(-back.X * dUp, dBack, -back.Z * dUp);
                var size = Math.Sqrt(normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z);
                normal = normal * (1.0 / size);
                foreach (var a in (ReadOnlySpan<double>)[-1.5, -0.5, 0.5, 1.5])
                {
                    var (x, z) = (face0.X + back.X * inset + along.X * a * SplicePitch, face0.Z + back.Z * inset + along.Z * a * SplicePitch);
                    b.Stud(new double3(x, ground + bottom + up, z), normal, BoltHead, BoltHigh, 8, 0.6, rail);
                }
            }
        }
    }

    /// The guard rail's bolts (AASHTO M180's, 5/8 in.: button heads 1 1/8 in. across, 5/16 in. high; nuts 1 1/16 in. across the flats,
    /// 9/16 in. thick), metres: the post bolt's height up the rail (its valley's middle), the splice rows either side of it (2 1/4 in.) and
    /// their bolts' pitch along it (3 3/4 in.); how far beside the post's web its nut sits.
    private const double BoltHead = 0.0143, BoltHigh = 0.008, NutHalf = 0.0155, NutHigh = 0.014, PostBoltUp = 0.1555, SpliceRows = 0.057,
        SplicePitch = 0.095, NutAside = 0.03;

    /// The W-beam's section at a height up it: how far back its face is there, and which way its piece there runs (back, up).
    private static (double Back, double DBack, double DUp) SectionAt(double up)
    {
        for (var w = 0; w + 1 < WBeam.Length; w++)
        {
            var (c0, c1) = (WBeam[w], WBeam[w + 1]);
            if (up < c0.Up || up > c1.Up)
                continue;
            var t = (up - c0.Up) / Math.Max(c1.Up - c0.Up, 1e-9);
            return (c0.Back + (c1.Back - c0.Back) * t, c1.Back - c0.Back, c1.Up - c0.Up);
        }

        return (0.0, 0.0, 1.0);
    }

    private static (Tile Tile, int Signature, TrackVertex[] Vertices, uint[] Indices) Build(Tile tile, int signature,
        List<(Shape Shape, double From, double To)> pieces, List<(Junction Junction, bool[] Lined)> pads, List<(RoadArea Area, List<PavedStrip> Strips)> areas, List<Mouth> joins)
    {
        var b = new MeshBuilder((tile.I * Tiles.Size, -tile.J * Tiles.Size));
        foreach (var (shape, from, to) in pieces)
        {
            var segment = shape.Segment;
            var section = shape.Section;
            if (to - from < 0.25)
                continue;
            var rows = Math.Max(1, (int)Math.Ceiling((to - from) / RowStep));
            var material = new float2(Crossings.RoadCode(segment.Surface), Crossings.RoadSeed(segment.Id));
            double S(int k) => from + (to - from) * k / rows;

            // (Across each carriageway: its edges, and a crown or its lanes between.)
            var across = shape.Across();
            var carriageways = section.Divided ? new[] { across[..3], across[3..] } : [across];
            for (var k = 0; k < rows; k++)
            {
                var (s0, s1) = (S(k), S(k + 1));
                foreach (var row in carriageways)
                {
                    for (var c = 0; c + 1 < row.Length; c++)
                        b.Quad(shape.At(s0, row[c]), shape.At(s1, row[c]), shape.At(s1, row[c + 1]), shape.At(s0, row[c + 1]), MeshBuilder.Up,
                            new float2((float)s0, (float)row[c]), new float2((float)s1, (float)row[c]), new float2((float)s1, (float)row[c + 1]),
                            new float2((float)s0, (float)row[c + 1]), material);

                    // (Its edges' skirts, sloping out and down.)
                    foreach (var edge in (ReadOnlySpan<double>)[row[0], row[^1]])
                    {
                        var out_ = edge + Math.Sign(edge) * CrossingMeshes.Skirt * 1.5;
                        b.Quad(shape.At(s0, edge), shape.At(s1, edge), shape.At(s1, out_, CrossingMeshes.Skirt), shape.At(s0, out_, CrossingMeshes.Skirt),
                            MeshBuilder.Up, new float2((float)s0, (float)edge), new float2((float)s1, (float)edge), new float2((float)s1, (float)out_),
                            new float2((float)s0, (float)out_), material);
                    }
                }
            }

            if (segment.Rails.HasFlag(GuardRails.Left))
                GuardRail(b, shape, from, to, 1.0, shape.LeftRailGoesOn);
            if (segment.Rails.HasFlag(GuardRails.Right))
                GuardRail(b, shape, from, to, -1.0, shape.RightRailGoesOn);

            // (A dirt road's not painted, as a crossing's isn't.)
            if (segment.Surface == "Dirt")
                continue;

            // (A line of paint so far from the middle, yellow or white, solid or dashed: each line its own worn stripe of the paint's
            // texture, along it in metres and across it from its left edge to its right.)
            var lines = 0;
            void Line(double left, bool yellow, bool dashed, bool dropped = false)
            {
                var paint = RoadSection.LineMaterial(yellow, segment.Id * 7 + lines++);
                for (var k = 0; k < rows; k++)
                {
                    var (s0, s1) = (S(k), S(k + 1));
                    if (dropped && shape.Narrows is { } narrows && (narrows.Tapering(s0, shape.Length) || narrows.Tapering(s1, shape.Length)))
                        continue;
                    if (dashed)
                    {
                        var period = RoadSection.Dash + RoadSection.Gap;
                        var start = Math.Floor(s0 / period) * period;
                        (s0, s1) = (Math.Max(s0, start), Math.Min(s1, start + RoadSection.Dash));
                        if (s1 <= s0)
                            continue;
                    }

                    var w = RoadSection.LineWidth * 0.5;
                    b.Quad(shape.At(s0, left + w, -RoadSection.PaintLift), shape.At(s1, left + w, -RoadSection.PaintLift),
                        shape.At(s1, left - w, -RoadSection.PaintLift), shape.At(s0, left - w, -RoadSection.PaintLift), MeshBuilder.Up,
                        new float2((float)s0, 0f), new float2((float)s1, 0f), new float2((float)s1, 1f), new float2((float)s0, 1f), paint);
                }
            }

            // (A one-way road: its traffic's left edge yellow, its right white, its lanes dashed white between.)
            if (section.OneWay)
            {
                Line(shape.LeftEdge, true, false);
                Line(shape.RightEdge, false, false);
                for (var lane = 1; lane < section.LanesEach; lane++)
                    Line(shape.LeftEdge - shape.Way * lane * section.Lane, false, true);
                continue;
            }

            foreach (var sign in (ReadOnlySpan<double>)[1.0, -1.0])
            {
                if (section.EdgeLines)
                {
                    Line(sign * shape.EdgeLine, false, false);
                    if (section.Divided)
                        Line(sign * shape.LaneFrom, true, false);
                }

                // (A lane line beside a lane dropped where it narrows left out over its taper.)
                for (var lane = 1; lane < section.LanesEach; lane++)
                    Line(sign * (shape.LaneFrom + lane * section.Lane), false, true, shape.Narrows is { } n &&
                        lane >= Math.Min(n.StartTo is { } fromTo ? Narrowing.Through(section, fromTo) : section.LanesEach, n.EndTo is { } endTo ? Narrowing.Through(section, endTo) : section.LanesEach));
            }

            if (!section.Divided)
                foreach (var (left, dashed) in RoadSection.CentreLines(segment.Centre))
                    Line(left, true, dashed);
        }

        foreach (var (junction, lined) in pads)
            Pad(b, junction, lined);
        foreach (var (area, strips) in areas)
            Surface(b, area, strips);
        foreach (var mouth in joins)
            Flare(b, mouth);
        var (vertices, indices) = b.Arrays();
        return (tile, signature, vertices, indices);
    }

    /// The offset of a tile's corner from the camera, and whether it's near enough (and, as sees says, where it's wanted) to draw.
    private static (float3 Offset, bool Drawn) Where(Tile tile, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> sees)
    {
        var offset = new float3((float)((tile.I - origin.I) * Tiles.Size - cx), (float)-cy, (float)(-(tile.J - origin.J) * Tiles.Size - cz));
        var centre = offset + new float3((float)Tiles.Size * 0.5f, 0f, (float)-Tiles.Size * 0.5f);
        var far = MathF.Sqrt(centre.X * centre.X + centre.Z * centre.Z) - (float)Tiles.Size * 0.75f;
        return (offset, far <= DrawReach && sees(centre, (float)Tiles.Size * 0.75f + 60f));
    }

    /// Draws them in view within DrawReach, with the track's pipeline and textures bound (push each tile's offset).
    public void Draw(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        foreach (var (tile, (mesh, _)) in _tiles)
        {
            if (mesh is null || Where(tile, origin, cx, cy, cz, view.Sees) is not { Drawn: true } at)
                continue;
            push(at.Offset);
            mesh.Draw(cmd);
        }
    }

    public void Dispose()
    {
        foreach (var (mesh, _) in _tiles.Values)
            mesh?.Dispose();
        _tiles.Clear();
    }
}
