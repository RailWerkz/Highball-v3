
namespace Highball.World;

/// The grade crossings laid out from the track and drawn, and the roads drawn; and both (with the surfaces) as the trackbed shapes the
/// ground under them.
public sealed partial class RouteWorld
{
    /// The crossings laid out as the network was when they were, by id (null where one has no track at its place), each as laid and as
    /// met (Crossings.MeetOne); what each was last laid out from (Crossings.Inputs); those laid before their ground was in (left out until
    /// it is, laid again then); how many times they've changed; the network's versions and the ground's they were last looked at again
    /// for; the tiles of those laid again once their ground was in, their trackbed to be worked out again.
    private readonly Dictionary<int, CrossingLayout?> _crossingsAsLaid = [], _crossingLayouts = [];
    private readonly Dictionary<int, int> _crossingInputs = [];
    private readonly HashSet<int> _crossingsWaiting = [];
    private readonly List<Tile> _crossingTilesDue = [];
    private int _crossingsLaid = -1, _crossingsChanged, _crossingsGround = -1;

    /// Each crossing's tile as last laid out, and the crossings by tile: those near a place found, and those taken away, a tile at a time.
    private readonly Dictionary<int, Tile> _crossingTileOf = [];
    private readonly Dictionary<Tile, HashSet<int>> _crossingsIn = [];

    /// The crossings' road ends as met (but islands'), filed by the cell (OnCrossingEnd a side) each's in: where it is, the way across
    /// it (the crossing's left), and the road's height there at its middle.
    private readonly Dictionary<(long, long), List<((double X, double Z) At, (double X, double Z) Across, double Height)>> _crossingEndCells = [];

    /// The tiles the track's changes have touched since the crossings were last looked at again (Track.Changed); those the roads'
    /// changes have since the crossings were last drawn (their centre lines are the roads laid on from them); the tiles of the crossings
    /// whose layouts have changed since they were last drawn, and since the roads were.
    private readonly HashSet<Tile> _crossingWatch, _crossingRoadWatch;
    private readonly HashSet<Tile> _crossingTilesToDraw = [], _crossingTilesChanged = [];

    /// Every crossing laid out from the network as it is now, each road stopped where another's runs on along it (Relay).
    public IEnumerable<CrossingLayout> CrossingLayouts(TerrainSource source)
    {
        Relay(source);
        return _crossingLayouts.Values.OfType<CrossingLayout>();
    }

    /// The crossings within so far of a place (the route's metres), as CrossingLayouts.
    public IEnumerable<CrossingLayout> CrossingLayoutsNear((double X, double Z) at, double reach, TerrainSource source)
    {
        Relay(source);
        var (low, high) = (Tiles.Under((at.X - reach, at.Z + reach)), Tiles.Under((at.X + reach, at.Z - reach)));
        for (var j = Math.Min(low.J, high.J); j <= Math.Max(low.J, high.J); j++)
            for (var i = Math.Min(low.I, high.I); i <= Math.Max(low.I, high.I); i++)
                if (_crossingsIn.TryGetValue(new Tile(i, j), out var filed))
                    foreach (var id in filed)
                        if (_crossingLayouts.GetValueOrDefault(id) is { } layout &&
                            Math.Abs(layout.At.X - at.X) <= reach + layout.RoadTo - layout.RoadFrom && Math.Abs(layout.At.Z - at.Z) <= reach + layout.RoadTo - layout.RoadFrom)
                            yield return layout;
    }

    /// The crossings laid out again where the track's changed round them: those in and round the tiles its changes (and its grading)
    /// touched, each laid out again only if what it's laid out from has (Crossings.Inputs), those taken away let go, and those round
    /// them met again. Or, with nothing changed, those laid before their ground was in at its full detail (the route just opened, its
    /// tiles still streaming in), drawn as they are but kept from shaping the trackbed (CrossingRoadsNear), laid again (only they) once
    /// their ground's in, their tiles' trackbed then worked out again: else the ground would be dug or heaped to the stand-in heights.
    private void Relay(TerrainSource source)
    {
        if (_crossingsLaid != HashCode.Combine(Track.Version, Track.GradeVersion))
        {
            _crossingsLaid = HashCode.Combine(Track.Version, Track.GradeVersion);
            var near = new HashSet<Tile>();
            var dropped = false;
            foreach (var tile in Round(_crossingWatch, 1))
            {
                // (Those filed here that aren't any more: taken away, or moved to another tile.)
                if (_crossingsIn.TryGetValue(tile, out var filed))
                    foreach (var id in filed.ToList())
                        if (!Track.Objects.TryGetValue(id, out var o) || o.Kind != ObjectKind.Crossing || o.Tile != tile)
                        {
                            UnfileCrossing(id);
                            near.Add(tile);
                            if (o is { Kind: ObjectKind.Crossing })
                                continue;
                            (_, _) = (_crossingsAsLaid.Remove(id), _crossingInputs.Remove(id));
                            _crossingsWaiting.Remove(id);
                            dropped |= SetMet(id, null, gone: true);
                        }

                if (!Track.TileObjects.TryGetValue(tile, out var objects))
                    continue;
                foreach (var o in objects.Values)
                {
                    if (o.Kind != ObjectKind.Crossing)
                        continue;
                    var inputs = Crossings.Inputs(o, Track.SegmentsNear, Track.ProfileStamp);
                    if (_crossingInputs.TryGetValue(o.Id, out var was) && was == inputs && _crossingsAsLaid.ContainsKey(o.Id) &&
                        _crossingTileOf.TryGetValue(o.Id, out var filedIn) && filedIn == tile)
                        continue;
                    var (layout, ready) = LayCrossing(o, source);
                    (_crossingsAsLaid[o.Id], _crossingInputs[o.Id]) = (layout, inputs);
                    FileCrossing(o.Id, tile);
                    near.Add(tile);
                    if (layout is not null && !ready)
                        _crossingsWaiting.Add(o.Id);
                    else if (_crossingsWaiting.Remove(o.Id))
                        _crossingTilesDue.Add(tile);
                }
            }

            _crossingWatch.Clear();
            MeetAround(near, dropped);
        }
        else if (_crossingsWaiting.Count > 0 && _crossingsGround != HashCode.Combine(source.GroundVersion, source.FullVersion))
        {
            _crossingsGround = HashCode.Combine(source.GroundVersion, source.FullVersion);
            var near = new HashSet<Tile>();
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
                _crossingsAsLaid[id] = layout;
                _crossingsWaiting.Remove(id);
                _crossingTilesDue.Add(o.Tile);
                near.Add(o.Tile);
            }

            MeetAround(near, false);
        }
    }

    private void FileCrossing(int id, Tile tile)
    {
        UnfileCrossing(id);
        _crossingTileOf[id] = tile;
        if (!_crossingsIn.TryGetValue(tile, out var filed))
            _crossingsIn[tile] = filed = [];
        filed.Add(id);
    }

    private void UnfileCrossing(int id)
    {
        if (_crossingTileOf.Remove(id, out var tile) && _crossingsIn.TryGetValue(tile, out var filed))
            filed.Remove(id);
    }

    /// The crossings in and round some tiles met again (a crossing's road met only by those near it, a tile round its own at most);
    /// counted as changed if any's come out otherwise than it was, or (dropped) one's been taken away.
    private void MeetAround(HashSet<Tile> near, bool dropped)
    {
        var changed = dropped;
        foreach (var tile in Round(near, 1))
        {
            if (!_crossingsIn.TryGetValue(tile, out var filed) || filed.Count == 0)
                continue;
            var around = new List<CrossingLayout>();
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                    if (_crossingsIn.TryGetValue(new Tile(tile.I + di, tile.J + dj), out var those))
                        around.AddRange(those.Select(id => _crossingsAsLaid.GetValueOrDefault(id)).OfType<CrossingLayout>());
            foreach (var id in filed)
                changed |= SetMet(id, _crossingsAsLaid.GetValueOrDefault(id) is { } laid ? Crossings.MeetOne(laid, around) : null);
        }

        if (changed)
            _crossingsChanged++;
    }

    /// A crossing's layout as met set (null: none; gone: it's been taken away), its road ends filed with it, and (where it's come out
    /// otherwise than it was: whether it has) its tile kept for drawing again, its own and the roads'.
    private bool SetMet(int id, CrossingLayout? met, bool gone = false)
    {
        var had = _crossingLayouts.GetValueOrDefault(id);
        if (gone)
            _crossingLayouts.Remove(id);
        else
            _crossingLayouts[id] = met;
        if (Equals(had, met))
            return false;
        foreach (var (layout, file) in (ReadOnlySpan<(CrossingLayout?, bool)>)[(had, false), (met, true)])
        {
            if (layout is null)
                continue;
            _crossingTilesToDraw.Add(layout.Crossing.Tile);
            _crossingTilesChanged.Add(layout.Crossing.Tile);
            if (layout.Island)
                continue;
            foreach (var s in (ReadOnlySpan<double>)[layout.RoadFrom, layout.RoadTo])
            {
                var end = (At: layout.Point(s, 0.0), Across: layout.Left, Height: layout.HeightAt(s, 0.0));
                var cell = EndCell(end.At.X, end.At.Z);
                if (file)
                {
                    if (!_crossingEndCells.TryGetValue(cell, out var inCell))
                        _crossingEndCells[cell] = inCell = [];
                    inCell.Add(end);
                }
                else if (_crossingEndCells.TryGetValue(cell, out var inCell))
                    inCell.RemoveAll(e => e.At == end.At);
            }
        }

        return true;
    }

    private static (long, long) EndCell(double x, double z) => ((long)Math.Floor(x / OnCrossingEnd), (long)Math.Floor(z / OnCrossingEnd));

    /// A crossing's layout as it's laid now (and met), if it has one.
    public CrossingLayout? CrossingLayoutOf(RouteObject crossing, TerrainSource source)
    {
        Relay(source);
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

    /// Whether a crossing that shapes a tile's trackbed (one filed in it or the tiles round it) is still waiting for its ground.
    private bool CrossingWaitingNear(TerrainSource source, Tile tile)
    {
        Relay(source);
        if (_crossingsWaiting.Count == 0)
            return false;
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
                if (_crossingsIn.TryGetValue(new Tile(tile.I + di, tile.J + dj), out var filed) && filed.Overlaps(_crossingsWaiting))
                    return true;
        return false;
    }

    /// The ground of the crossings waiting for it asked for (a few tiles at a time, of those held), however far off the camera is.
    private void AskForCrossingGround(TerrainSource source)
    {
        var asked = 0;
        foreach (var id in _crossingsWaiting)
        {
            if (!Track.Objects.TryGetValue(id, out var o))
                continue;
            const double Reach = Crossings.MaxApproach + 60.0;
            foreach (var (dx, dz) in (ReadOnlySpan<(double, double)>)[(-Reach, -Reach), (Reach, -Reach), (-Reach, Reach), (Reach, Reach)])
            {
                var tile = Tiles.Under(o.X + dx, o.Z + dz);
                var local = new Tile(tile.I - source.Origin.I, tile.J - source.Origin.J);
                var (x0, z0) = (local.I * source.Quads, -(local.J + 1) * source.Quads);
                if (source.FullReady(x0, z0, x0 + source.Quads - 1, z0 + source.Quads - 1))
                    continue;
                if (!source.FullAsked.Contains(local))
                    source.FullAsked.Add(local);
                if (++asked >= GapTilesAtOnce * 4)
                    return;
            }
        }
    }

    /// The crossings' roads near a tile, for its trackbed (those filed in it and the tiles round it), those still waiting for their
    /// ground left out; each end a road's laid on from kept under its pavement (not met flush with the ground).
    private List<Trackbed.Road> CrossingRoadsNear(TerrainSource source, Tile tile)
    {
        Relay(source);
        var roads = new List<Trackbed.Road>();
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
                if (_crossingsIn.TryGetValue(new Tile(tile.I + di, tile.J + dj), out var filed))
                    foreach (var id in filed)
                        if (!_crossingsWaiting.Contains(id) && _crossingLayouts.GetValueOrDefault(id) is { } l)
                            roads.Add(Crossings.RoadBed(l, RoadJoined(l, l.RoadFrom), RoadJoined(l, l.RoadTo)));
        return roads;
    }

    /// Whether a road's laid on from a crossing's road's end (one of its nodes there).
    private bool RoadJoined(CrossingLayout layout, double end) => !layout.Island && Roads.NodeAt(layout.Point(end, 0.0), OnCrossingEnd) is not null;

    /// Once a frame: the crossings drawn as they're laid, those in the tiles where that's changed (or the roads laid on from them have);
    /// those laid again once their ground was in, their tiles' trackbed worked out again.
    private void UpdateCrossings(TerrainSource source)
    {
        if (Renderer is not { } renderer)
            return;
        using (MainSteps.CrossingsLayingOut.Begin())
            Relay(source);
        if (Editing && _crossingsWaiting.Count > 0)
            AskForCrossingGround(source);
        if (_crossingTilesDue.Count > 0)
        {
            TrackbedDue(_crossingTilesDue);
            _crossingTilesDue.Clear();
        }

        _crossingTilesToDraw.UnionWith(Round(_crossingRoadWatch, 1));
        _crossingRoadWatch.Clear();
        if (_crossingTilesToDraw.Count == 0)
            return;
        // (A tile at a time, nearest first, within the frame's budget: the rest the frames after.)
        using var building = MainSteps.CrossingsBuilding.Begin();
        ReadyNearest(_crossingTilesToDraw, tile =>
        {
            var layouts = (_crossingsIn.TryGetValue(tile, out var filed) ? filed : []).Select(id => _crossingLayouts.GetValueOrDefault(id))
                .OfType<CrossingLayout>().ToList();
            renderer.Crossings.Set(layouts.Select(l => (l, CentreAt(l, l.RoadFrom, false), CentreAt(l, l.RoadTo, true))), new HashSet<Tile> { tile });
        });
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

    /// The tiles the roads' changes have touched since they were last drawn (Roads.Changed), and the track's (a stop sign put down, moved
    /// or taken away); the pieces read with no heights whose ground wasn't in yet when they were looked at.
    private readonly HashSet<Tile> _roadWatch, _roadSignWatch;
    private readonly HashSet<RoadSegment> _looseRoads = [];

    /// The tiles the track's changes have touched since the surfaces were last drawn: those near them drawn again where paved track's cut
    /// out of them otherwise now.
    private readonly HashSet<Tile> _pavedWatch;

    /// The paved track's strips near a surface, of the track read in.
    private List<PavedStrip> StripsNear(RoadArea area)
    {
        if (!Track.AnyPaved || area.Corners.Length < 3)
            return [];
        var (x0, x1, z0, z1) = (area.Corners.Min(c => c.X), area.Corners.Max(c => c.X), area.Corners.Min(c => c.Z), area.Corners.Max(c => c.Z));
        var (a, b) = (Tiles.Under((x0, z1)), Tiles.Under((x1, z0)));
        var strips = new List<(int Id, PavedStrip Strip)>();
        for (var j = Math.Min(a.J, b.J) - 1; j <= Math.Max(a.J, b.J) + 1; j++)
            for (var i = Math.Min(a.I, b.I) - 1; i <= Math.Max(a.I, b.I) + 1; i++)
                if (Track.TileSegments.TryGetValue(new Tile(i, j), out var segments))
                    foreach (var segment in segments)
                    {
                        if (segment.Paved == Paving.None)
                            continue;
                        var strip = new PavedStrip(PieceOf(segment));
                        if (strip.Rings.Max(r => r.X) + PavedStrip.Half >= x0 && strip.Rings.Min(r => r.X) - PavedStrip.Half <= x1 &&
                            strip.Rings.Max(r => r.Z) + PavedStrip.Half >= z0 && strip.Rings.Min(r => r.Z) - PavedStrip.Half <= z1)
                            strips.Add((segment.Id, strip));
                    }

        return [.. strips.OrderBy(s => s.Id).Select(s => s.Strip)];
    }

    /// Once a frame: the roads (streamed with the track) drawn again whenever they, the stop signs or the crossings have changed, only
    /// the tiles round those changes looked at.
    private void UpdateRoads(TerrainSource source)
    {
        if (Renderer is not { } renderer)
            return;
        // (The roads built off the main thread taken in; while a batch is building, what's changed waits for it.)
        using (MainSteps.RoadsTakingIn.Begin())
            renderer.Roads.TakeIn();
        if (renderer.Roads.Building)
            return;
        using var laying = MainSteps.RoadsLayingOut.Begin();
        var shown = HashCode.Combine(Roads.Version, Track.SignsVersion);
        var paved = _pavedWatch.Count == 0 || Roads.Areas.Count == 0 ? [] : Round(_pavedWatch, 1);
        _pavedWatch.Clear();
        paved.RemoveWhere(t => !Roads.TileAreas.TryGetValue(t, out var on) || on.Count == 0);
        if (_roadsShown == shown && _roadCrossingsShown == _crossingsChanged && paved.Count == 0)
            return;
        var near = new HashSet<Tile>(_crossingTilesChanged);
        near.UnionWith(paved);
        near.UnionWith(_roadWatch);
        if (Track.SignsVersion != _roadSignsShown)
            near.UnionWith(_roadSignWatch);
        var only = Round(near, 1);
        (_roadsShown, _roadCrossingsShown, _roadSignsShown) = (shown, _crossingsChanged, Track.SignsVersion);
        _crossingTilesChanged.Clear();
        _roadSignWatch.Clear();
        // (Pieces read with no heights (saved before roads were graded) graded once their ground's in, editing: grading saves them;
        // those in the tiles changed (read just now) looked at, and those found before their ground was in, again.)
        if (Editing)
        {
            foreach (var tile in _roadWatch)
                if (Roads.TileSegments.TryGetValue(tile, out var pieces))
                    _looseRoads.UnionWith(pieces.Where(p => p.Heights.Length < 2));
            _looseRoads.RemoveWhere(p => p.Heights.Length >= 2 || !Roads.Segments.ContainsKey(p.Id));
            var loose = _looseRoads.Where(p => ReadyToGrade(source, p)).ToList();
            if (loose.Count > 0)
            {
                _looseRoads.ExceptWith(loose);
                Roads.Regrade(loose, source.LoadedGroundAtRoute(), CrossingHeightAt(source), RoadBridges.RoadLeast());
            }
        }

        _roadWatch.Clear();
        var gapGround = source.LoadedGroundAtRoute();
        renderer.Roads.Set(Roads.TileSegments, Roads.TileAreas, CrossingEndAt(source), StopSignedAt, only, StripsNear, piece => RoadBridges.RoadBridged(piece, gapGround));
        renderer.SnowRoads = Roads;
    }

    /// The stop signs' version the roads were last drawn for.
    private int _roadSignsShown = -1;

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
    /// Whether a piece of road can be graded now: its ground's in, and that of every crossing near it (a crossing laid before its ground
    /// is has its road's ends at a guess, the tile's middling height, and a road graded to them would be held there).
    private bool ReadyToGrade(TerrainSource source, RoadSegment segment) => GroundIn(source, segment) && !CrossingWaitingNear(source, segment.Tile);

    private static bool GroundIn(TerrainSource source, RoadSegment segment) =>
        new[] { 0.0, 0.5, 1.0 }.All(t => source.FromRoute(segment.Part.At(t)) is var (x, z) && source.HasGround(x, z));

    /// The height a road's node is held at when roads are graded: a crossing's road's end's, or a surface's edge's, where it's on one.
    public Func<RoadNode, double?> CrossingHeightAt(TerrainSource source)
    {
        var at = CrossingEndAt(source);
        return node => at(node)?.Height ?? SurfaceEdgeHeight((node.X, node.Z));
    }

    /// The crossing's road's end a road's node is on (within OnCrossingEnd of it), if it's on one (CrossingEndNear).
    public Func<RoadNode, RoadMeshes.CrossingEnd?> CrossingEndAt(TerrainSource source)
    {
        Relay(source);
        return node => EndNear((node.X, node.Z));
    }

    /// The crossing's road's end at a place (within OnCrossingEnd of it), if one's there (EndNear).
    public RoadMeshes.CrossingEnd? CrossingEndNear((double X, double Z) at, TerrainSource source)
    {
        Relay(source);
        return EndNear(at);
    }

    /// The crossing's road's end at a place, as the crossings were last laid: only those filed in the cells round it looked at.
    private RoadMeshes.CrossingEnd? EndNear((double X, double Z) at)
    {
        var (ci, cj) = EndCell(at.X, at.Z);
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
                if (_crossingEndCells.TryGetValue((ci + di, cj + dj), out var inCell))
                    foreach (var e in inCell)
                        if (Math.Abs(e.At.X - at.X) + Math.Abs(e.At.Z - at.Z) < OnCrossingEnd)
                            return new RoadMeshes.CrossingEnd(e.Across, e.Height);
        return null;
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
        var gapGround = source.LoadedGroundAtRoute();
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
                roads.AddRange(segments.Select(s => RoadMeshes.BedOf(s, crossingEnd) with { Bridged = RoadBridges.RoadBridged(s, gapGround) }));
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
        var streets = Round([tile], 2).SelectMany(t => Roads.TileSegments.TryGetValue(t, out var on) ? on.Where(s => s.Section.Curbs) : []).ToList();
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
            {
                var round = new Tile(tile.I + di, tile.J + dj);
                Roads.EnsureLoaded(round);
                if (Roads.TileAreas.TryGetValue(round, out var filed))
                    areas.AddRange(filed.Where(a => a.Corners.Length >= 3).SelectMany(a => RoadMeshes.WalkLinks(a, streets).Prepend(a)).Select(RoadMeshes.BedOf));
            }

        return areas;
    }

    /// The ends of the drives of the buildings in the tile a place is in and those round it, that no road's laid to yet: where each is, the
    /// way on out of it, and how wide it's paved.
    public IEnumerable<((double X, double Z) At, (double X, double Z) Way, double Width)> DriveEndsNear((double X, double Z) p)
    {
        if (Renderer is not { } renderer)
            yield break;
        foreach (var building in Track.ObjectsAround(Tiles.Under(p)).Where(o => o.Kind == ObjectKind.Structure))
            foreach (var end in renderer.Buildings.RoadEndsOf(building.Model))
            {
                var (x, z) = TrackNetwork.WayOf(building.Heading);
                var at = (building.X + z * end.X + x * end.Z, building.Z - x * end.X + z * end.Z);
                var length = Math.Max(Math.Sqrt(end.WayX * end.WayX + end.WayZ * end.WayZ), 1e-6);
                if (Roads.NodeAt(at, 0.5) is null)
                    yield return (at, ((z * end.WayX + x * end.WayZ) / length, (-x * end.WayX + z * end.WayZ) / length), end.Width);
            }
    }

    /// What a building's drive that ends at either of two places is laid in (concrete, where its model draws it itself); null where none does.
    public string? DriveSurfaceAt((double X, double Z) a, (double X, double Z) b)
    {
        const double On = 0.75;
        foreach (var p in (ReadOnlySpan<(double X, double Z)>)[a, b])
            foreach (var tile in Round([Tiles.Under(p)], 1))
                if (Roads.TileAreas.TryGetValue(tile, out var filed))
                    foreach (var area in filed)
                        if (area.Corners.Length >= 3 && HasDriveEnds(area) && Outline.Nearest(area.Corners, p).Distance <= On)
                            return area.Surface == Crossings.Levelled ? "Concrete" : area.Surface;
        return null;
    }

    /// Whether a surface's a building's that says itself where a road meets it (BuildingMeshes.RoadEndsOf).
    public bool HasDriveEnds(RoadArea area) =>
        area.Building != 0 && Track.Objects.TryGetValue(area.Building, out var building) && Renderer?.Buildings.RoadEndsOf(building.Model).Count > 0;

    /// The height of a surface's edge at a road's node on it (within a few centimetres), if it's on one.
    public double? SurfaceEdgeHeight((double X, double Z) at)
    {
        foreach (var area in Roads.AreasNear(at, 1.0).Where(a => a.Corners.Length >= 3))
            if (Outline.Nearest(area.Corners, at) is { Distance: <= 0.75 } hit)
                return Outline.EdgeHeight(area.Corners, hit.Edge, hit.T);
        return null;
    }
}
