
namespace Highball.World;

/// The grade crossings laid out from the track and drawn, and the roads drawn; and both (with the surfaces) as the trackbed shapes the
/// ground under them.
public sealed partial class RouteWorld
{
    /// The crossings laid out as the network was when they were (its Version), by id (null where one has no track at its place), each
    /// as laid and as met (Crossings.Meet); those laid before their ground was in (left out until it is, laid again then); how many
    /// times they've changed and the last drawn; the ground's version they were last looked at again for; the tiles of those laid
    /// again, their trackbed to be worked out again.
    private readonly Dictionary<int, CrossingLayout?> _crossingsAsLaid = [], _crossingLayouts = [];

    /// What each crossing was last laid out from (Crossings.Inputs), by id.
    private readonly Dictionary<int, int> _crossingInputs = [];
    private readonly HashSet<int> _crossingsWaiting = [];
    private readonly List<Tile> _crossingTilesDue = [];

    /// The tiles of the crossings whose layouts have changed since the roads were last drawn (as laid and as met, before and after): the
    /// roads drawn again only round them, when nothing else has changed.
    private readonly HashSet<Tile> _crossingTilesChanged = [];
    private int _crossingsLaid = -1, _crossingsChanged, _crossingsGround = -1;
    private (int Crossings, int Roads) _crossingsShown = (-1, -1);

    /// Every crossing laid out from the network as it is now (again, once it's changed, only those whose track near has: Crossings.Inputs),
    /// each road stopped where another's runs on along it (Crossings.Meet). One laid before the ground under its road was in at its full detail (the route just opened,
    /// its tiles still streaming in) is drawn as it is but kept from shaping the trackbed (CrossingRoadsNear), and laid again (only it)
    /// once its ground's in, its tiles' trackbed then worked out again: else the ground would be dug or heaped to the stand-in heights.
    public IEnumerable<CrossingLayout> CrossingLayouts(TerrainSource source)
    {
        if (_crossingsLaid != HashCode.Combine(Track.Version, Track.GradeVersion))
        {
            _crossingsLaid = HashCode.Combine(Track.Version, Track.GradeVersion);
            var laid = false;
            var there = new HashSet<int>();
            foreach (var o in Track.Objects.Values)
            {
                if (o.Kind != ObjectKind.Crossing)
                    continue;
                there.Add(o.Id);
                var inputs = Crossings.Inputs(o, Track.SegmentsNear, Track.ProfileStamp);
                if (_crossingInputs.TryGetValue(o.Id, out var was) && was == inputs && _crossingsAsLaid.ContainsKey(o.Id))
                    continue;
                var (layout, ready) = LayCrossing(o, source);
                (_crossingsAsLaid[o.Id], _crossingInputs[o.Id], laid) = (layout, inputs, true);
                if (layout is not null && !ready)
                    _crossingsWaiting.Add(o.Id);
                else
                    _crossingsWaiting.Remove(o.Id);
            }

            // (Those taken away let go.)
            foreach (var id in _crossingsAsLaid.Keys.Where(id => !there.Contains(id)).ToList())
            {
                (_, _, laid) = (_crossingsAsLaid.Remove(id), _crossingInputs.Remove(id), true);
                _crossingsWaiting.Remove(id);
            }

            if (laid)
                MeetCrossings();
        }
        else if (_crossingsWaiting.Count > 0 && _crossingsGround != HashCode.Combine(source.GroundVersion, source.FullVersion))
        {
            _crossingsGround = HashCode.Combine(source.GroundVersion, source.FullVersion);
            var readied = false;
            foreach (var id in _crossingsWaiting.ToList())
            {
                if (!Track.Objects.TryGetValue(id, out var o))
                {
                    _crossingsWaiting.Remove(id);
                    continue;
                }

                var (layout, ready) = LayCrossing(o, source);
                if (!ready)
                    continue;
                (_crossingsAsLaid[id], readied) = (layout, true);
                _crossingsWaiting.Remove(id);
                _crossingTilesDue.Add(o.Tile);
            }

            if (readied)
                MeetCrossings();
        }

        return _crossingLayouts.Values.OfType<CrossingLayout>();
    }

    /// A crossing's layout as it's laid now (and met), if it has one.
    public CrossingLayout? CrossingLayoutOf(RouteObject crossing, TerrainSource source)
    {
        CrossingLayouts(source);
        return _crossingLayouts.GetValueOrDefault(crossing.Id);
    }

    /// A crossing laid out from the track and the ground there (World units in, the route's out), and whether every bit of ground it
    /// read was in at its full detail.
    public (CrossingLayout? Layout, bool Ready) LayCrossing(RouteObject crossing, TerrainSource source)
    {
        var ready = true;
        var layout = Crossings.Lay(crossing, Track.SegmentsNear, Track.ProfileOf, (x, z) =>
        {
            var (wx, wz) = source.FromRoute((x, z));
            ready &= source.GroundLoaded(wx, wz);
            return source.GroundAt(wx, wz);
        });
        return (layout, ready);
    }

    /// The crossings as laid met (Crossings.Meet); counted as changed, and their tiles kept, only where one's come out otherwise than it
    /// was (Meet gives back the same layout, or one equal to it, for one it leaves as it was).
    private void MeetCrossings()
    {
        var met = Crossings.Meet([.. _crossingsAsLaid.Values.OfType<CrossingLayout>()]).ToDictionary(l => l.Crossing.Id);
        var changed = false;
        foreach (var (id, was) in _crossingLayouts)
            if (!_crossingsAsLaid.ContainsKey(id) || !Equals(was, met.GetValueOrDefault(id)))
            {
                changed = true;
                if (was is not null)
                    _crossingTilesChanged.Add(was.Crossing.Tile);
            }

        foreach (var (id, layout) in met)
            if (!_crossingLayouts.TryGetValue(id, out var was) || !Equals(was, layout))
            {
                changed = true;
                _crossingTilesChanged.Add(layout.Crossing.Tile);
            }

        _crossingLayouts.Clear();
        foreach (var id in _crossingsAsLaid.Keys)
            _crossingLayouts[id] = met.GetValueOrDefault(id);
        if (changed)
            _crossingsChanged++;
    }

    /// The crossings' roads near a tile, for its trackbed (those filed in it and the tiles round it), those still waiting for their
    /// ground left out; each end a road's laid on from kept under its pavement (not met flush with the ground).
    private List<Trackbed.Road> CrossingRoadsNear(TerrainSource source, Tile tile) =>
        [.. CrossingLayouts(source).Where(l => !_crossingsWaiting.Contains(l.Crossing.Id) &&
                Math.Abs(l.Crossing.Tile.I - tile.I) <= 1 && Math.Abs(l.Crossing.Tile.J - tile.J) <= 1)
            .Select(l => Crossings.RoadBed(l, RoadJoined(l, l.RoadFrom), RoadJoined(l, l.RoadTo)))];

    /// Whether a road's laid on from a crossing's road's end (one of its nodes there).
    private bool RoadJoined(CrossingLayout layout, double end) => !layout.Island && Roads.NodeAt(layout.Point(end, 0.0), OnCrossingEnd) is not null;

    /// Once a frame: the crossings drawn as they're laid, whenever that's changed; those laid again once their ground was in,
    /// their tiles' trackbed worked out again.
    private void UpdateCrossings(TerrainSource source)
    {
        if (Renderer is not { } renderer)
            return;
        var layouts = CrossingLayouts(source).ToList();
        if (_crossingTilesDue.Count > 0)
        {
            TrackbedDue(_crossingTilesDue);
            _crossingTilesDue.Clear();
        }

        // (Drawn again as the roads change too: each side's centre line is the road's laid on from it.)
        if (_crossingsShown == (_crossingsChanged, Roads.Version))
            return;
        _crossingsShown = (_crossingsChanged, Roads.Version);
        renderer.Crossings.Set(layouts.Select(l => (l, CentreAt(l, l.RoadFrom, false), CentreAt(l, l.RoadTo, true))));
    }

    /// The centre line painted on a crossing's road between one of its ends (its To end, or its From) and the tracks: that of the road
    /// laid on from there, as the crossing's Way runs, or (none laid on) the crossing's preset's.
    private CentreLine CentreAt(CrossingLayout layout, double end, bool atTo)
    {
        if (layout.Island || Roads.NodeAt(layout.Point(end, 0.0), OnCrossingEnd) is not { Segments: [var piece, ..] } node)
            return RoadSection.Of(layout.Crossing.Preset).Centre;
        // (The piece runs as the Way does where it runs into the crossing at its From end, or on out of it at its To end.)
        var into = RoadNetwork.EndsOf(piece).Last == node;
        return into != atTo ? piece.Centre : RoadSection.Reversed(piece.Centre);
    }

    /// The roads' and the stop signs' versions, and the crossings', last drawn.
    private int _roadsShown = -1, _roadCrossingsShown = -1;

    /// How near a crossing's road's end a road's node has to be to be on it (metres).
    public const double OnCrossingEnd = 0.05;

    /// Once a frame: the roads (streamed with the track) drawn again whenever they or the crossings have changed.
    private void UpdateRoads(TerrainSource source)
    {
        if (Renderer is not { } renderer)
            return;
        var shown = HashCode.Combine(Roads.Version, Track.SignsVersion);
        if (_roadsShown == shown && _roadCrossingsShown == _crossingsChanged)
            return;
        // (Only the crossings changed: only the tiles round them looked at again.)
        HashSet<Tile>? only = null;
        if (_roadsShown == shown)
        {
            only = [];
            foreach (var tile in _crossingTilesChanged)
                for (var dj = -1; dj <= 1; dj++)
                    for (var di = -1; di <= 1; di++)
                        only.Add(new Tile(tile.I + di, tile.J + dj));
        }

        (_roadsShown, _roadCrossingsShown) = (shown, _crossingsChanged);
        _crossingTilesChanged.Clear();
        // (Pieces read with no heights (saved before roads were graded) graded once their ground's in, editing: grading saves them.)
        var loose = Editing && only is null ? Roads.TileSegments.Values.SelectMany(s => s).Where(s => s.Heights.Length < 2 && GroundIn(source, s)).ToList() : [];
        if (loose.Count > 0)
            Roads.Regrade(loose, source.LoadedGroundAtRoute(), CrossingHeightAt(source));
        renderer.Roads.Set(Roads.TileSegments, Roads.TileAreas, CrossingEndAt(source), StopSignedAt, only);
    }

    /// How near an arm's stop line's outer end its stop sign has to stand (metres), and how near the way it faces the traffic coming
    /// (degrees), to be its sign.
    private const double StopSignNear = 8.0, StopSignTurned = 45.0;

    /// Whether a stop sign stands by a place, facing a way (RoadMeshes.StopSigned): a road sign of the stop sign's model, near it and
    /// turned near that way.
    private bool StopSignedAt((double X, double Z) at, (double X, double Z) facing)
    {
        var heading = TrackNetwork.BearingOf(facing);
        foreach (var o in Track.ObjectsAround(Tiles.Under(at)))
        {
            if (o.Kind != ObjectKind.Sign || o.Model != RoadMeshes.StopSignModel)
                continue;
            var turned = Math.Abs((o.Heading - heading + 540.0) % 360.0 - 180.0);
            if ((o.X - at.X) * (o.X - at.X) + (o.Z - at.Z) * (o.Z - at.Z) <= StopSignNear * StopSignNear && turned <= StopSignTurned)
                return true;
        }

        return false;
    }

    /// Whether the ground under a piece of road is in (at its ends and its middle).
    private static bool GroundIn(TerrainSource source, RoadSegment segment) =>
        new[] { 0.0, 0.5, 1.0 }.All(t => source.FromRoute(segment.Part.At(t)) is var (x, z) && source.HasGround(x, z));

    /// The height a road's node is held at when roads are graded: a crossing's road's end's, or a surface's edge's, where it's on one.
    public Func<RoadNode, double?> CrossingHeightAt(TerrainSource source)
    {
        var at = CrossingEndAt(source);
        return node => at(node)?.Height ?? SurfaceEdgeHeight((node.X, node.Z));
    }

    /// The crossing's road's end a road's node is on (within OnCrossingEnd of it), if it's on one: the ends filed by the cell (OnCrossingEnd
    /// a side) they're in, only those in the cells round the node's looked at.
    public Func<RoadNode, RoadMeshes.CrossingEnd?> CrossingEndAt(TerrainSource source)
    {
        static (long, long) CellOf(double x, double z) => ((long)Math.Floor(x / OnCrossingEnd), (long)Math.Floor(z / OnCrossingEnd));
        var cells = new Dictionary<(long, long), List<((double X, double Z) At, (double X, double Z) Across, double Height)>>();
        foreach (var end in CrossingEnds(source))
        {
            var cell = CellOf(end.At.X, end.At.Z);
            if (!cells.TryGetValue(cell, out var inCell))
                cells[cell] = inCell = [];
            inCell.Add(end);
        }

        return node =>
        {
            var (ci, cj) = CellOf(node.X, node.Z);
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                    if (cells.TryGetValue((ci + di, cj + dj), out var inCell))
                        foreach (var e in inCell)
                            if (Math.Abs(e.At.X - node.X) + Math.Abs(e.At.Z - node.Z) < OnCrossingEnd)
                                return new RoadMeshes.CrossingEnd(e.Across, e.Height);
            return null;
        };
    }

    /// The crossings' road ends (but an island's): each where it is, the way across it (the crossing's left), and the road's height
    /// there at its middle.
    public List<((double X, double Z) At, (double X, double Z) Across, double Height)> CrossingEnds(TerrainSource source) =>
        [.. CrossingLayouts(source).Where(l => !l.Island).SelectMany(l => new[] { l.RoadFrom, l.RoadTo }.Select(s => (l.Point(s, 0.0), l.Left, l.HeightAt(s, 0.0))))];

    /// The roads near a tile as the trackbed shapes the ground under them: the laid roads' pieces in it and the tiles round it, the
    /// corners of the junctions among them and of their flares into surfaces, and the crossings' roads (those whose ground's in).
    private List<Trackbed.Road> RoadsNear(TerrainSource source, Tile tile)
    {
        var roads = CrossingRoadsNear(source, tile);
        var crossingEnd = CrossingEndAt(source);
        var junctions = new HashSet<RoadNode>();
        var ends = new HashSet<RoadNode>();
        var areas = new List<RoadArea>();
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
            {
                var round = new Tile(tile.I + di, tile.J + dj);
                Roads.EnsureLoaded(round);
                if (!Roads.TileSegments.TryGetValue(round, out var segments))
                    continue;
                roads.AddRange(segments.Select(s => RoadMeshes.BedOf(s, crossingEnd)));
                junctions.UnionWith(segments.SelectMany(s => (RoadNode[])[s.From, s.To]).Where(n => n.Segments.Count >= 3));
                ends.UnionWith(segments.SelectMany(s => (RoadNode[])[s.From, s.To]).Where(n => n.Segments.Count == 1));
                if (Roads.TileAreas.TryGetValue(round, out var filed))
                    areas.AddRange(filed);
            }

        foreach (var node in junctions)
            roads.AddRange(RoadMeshes.JunctionBeds(node, crossingEnd));
        if (areas.Count > 0)
            foreach (var node in ends)
                roads.AddRange(RoadMeshes.FlareBeds(node, areas, crossingEnd));
        return roads;
    }

    /// The surfaces near a tile as the trackbed shapes the ground under them (those filed in it and the tiles round it).
    private List<Trackbed.Area> AreasNear(Tile tile)
    {
        var areas = new List<Trackbed.Area>();
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
            {
                var round = new Tile(tile.I + di, tile.J + dj);
                Roads.EnsureLoaded(round);
                if (Roads.TileAreas.TryGetValue(round, out var filed))
                    areas.AddRange(filed.Where(a => a.Corners.Length >= 3).Select(RoadMeshes.BedOf));
            }

        return areas;
    }

    /// The height of a surface's edge at a road's node on it (within a few centimetres), if it's on one.
    public double? SurfaceEdgeHeight((double X, double Z) at)
    {
        foreach (var area in Roads.AreasNear(at, 1.0).Where(a => a.Corners.Length >= 3))
            if (Outline.Nearest(area.Corners, at) is { Distance: <= 0.75 } hit)
                return Outline.EdgeHeight(area.Corners, hit.Edge, hit.T);
        return null;
    }
}
