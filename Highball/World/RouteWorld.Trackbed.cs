
namespace Highball.World;

/// The ground under the track (World.Trackbed) kept in step with it: worked out again for the tiles any change to the track reaches
/// (and its undoing and redoing: the tiles round it, and those of the runs whose grade it changes; a grade crossing's road with it), and once a session for every tile of
/// track read, in the background, one batch after another; then laid over
/// the ground (the terrain built again where it changed, its dirt painted) and saved with the tile's edits.
///
/// The OpenStreetMap guides (World.TrackGuides) of a tile whose ground's changed (its trackbed, or its heights shaped by hand) baked
/// again from its ways: gone where they run within GuideCovered of laid track (the trackbed knows how far every metre is from it), and
/// what's left gone too if it never gets GuideKept from it (running along it, just off it), its roads' guides likewise where laid roads
/// cover them (RoadGuideCovered, RoadGuideKept); draped on the ground as it is now. Once its full heights are in, baked in the background
/// (a batch at a time), taken in and its Guides.bin written after.
public sealed partial class RouteWorld
{
    /// The route tiles whose trackbed is to be worked out again; those with track already looked at for one; the batch being worked
    /// out.
    private readonly HashSet<Tile> _trackbedDue = [];
    private readonly HashSet<Tile> _trackbedLooked = [];

    /// The tiles the network's changes have touched since the trackbed last looked for tiles of track read (Track.Changed).
    private readonly HashSet<Tile> _trackbedTileWatch;

    /// The tiles where signals or signal bridges have changed since the trackbed was last looked at: those round them due again, for their pads.
    private readonly HashSet<Tile> _padWatch;
    private Task<List<(Tile Tile, EditGrid<TrackbedSample> Grid, (int X0, int Z0, int X1, int Z1)? Changed)>>? _trackbedWork;

    /// What each tile's trackbed was last worked out from (Trackbed.StampOf), and the trackbed that was: one due again with neither changed
    /// (a tile beside one whose track changed, mostly) isn't worked out again.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Tile, (int Stamp, EditGrid<TrackbedSample>? Grid)> _trackbedBuilt = new();

    /// The route tiles whose guides are to be baked again; the batch being baked (each tile's roads', track's and utility lines' guides,
    /// none where it has no such ways); the writing of their files, one after another.
    private readonly HashSet<Tile> _guidesDue = [], _roadGuidesLooked = [], _utilityGuidesLooked = [];
    private Task<List<(Tile Tile, TrackGuides.Baked? Roads, TrackGuides.Baked? Track, TrackGuides.Baked? Utilities)>>? _guidesWork;
    private Task _guidesWriting = Task.CompletedTask;

    /// How near laid track a guide's middle is gone (metres): track laid on a guide is snapped to its middle, so lies well within this
    /// of it; a crossover's guide not laid yet, between tracks side by side, comes this near them only in its last few metres at each
    /// end, where it's all but on them.
    private const float GuideCovered = 1f;

    /// How far from laid track what's left of a guide has to get somewhere to be kept (metres): a crossover's guide not laid yet gets
    /// about 2 m from the tracks it joins at its middle, even 13 ft apart; a guide just off laid track, running along it, doesn't.
    private const float GuideKept = 1.75f;

    /// A road's guide: gone where it runs within RoadGuideCovered past a laid road's paved edge (or on it), and what's left gone too if it
    /// never gets RoadGuideKept past it (running along it, just off it).
    private const float RoadGuideCovered = 0.5f, RoadGuideKept = 3f;

    /// How many tiles' full heights the guides due ask for at once (RebakeGuides), at most.
    private const int GuideTilesAsked = 8;

    /// Each tile given built again, and (editing) the tiles round it (their track's trackbed reaches into the tiles beside them) marked to
    /// be worked out again.
    public void TrackbedDue(IEnumerable<Tile> tiles)
    {
        foreach (var tile in tiles)
        {
            _meshDue.Add(tile);
            if (!Editing)
                continue;
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                    _trackbedDue.Add(new Tile(tile.I + di, tile.J + dj));
        }
    }

    /// A tile's utility lines fetched (Utilities.bin written): its guides due baked again, if it's held.
    public void UtilitiesArrived(Tile tile) => _guidesDue.Add(tile);

    /// A tile's guides due baked again (its ground's been shaped by hand).
    public void GuidesDue(Tile tile)
    {
        _guidesDue.Add(tile);
        // (And the gaps under its track looked for again: one may have been dug, or filled.)
        Track.GroundShaped(tile);
        _bridgeLook.UnionWith(Round([tile], 1));
    }

    /// Once a frame, editing: a batch worked out taken in; tiles of track read without a trackbed marked; and, with none being worked out,
    /// the tiles due started (the track near each copied now, worked out in the background).
    private void UpdateTrackbed(TerrainSource source)
    {
        if (_trackbedWork is { IsCompleted: true } work)
        {
            using var timed = MainSteps.TrackbedTakingIn.Begin();
            _trackbedWork = null;
            if (work.IsCompletedSuccessfully)
                foreach (var (tile, grid, changed) in work.Result)
                    LayTrackbed(source, tile, grid, changed);
        }

        using (MainSteps.TrackbedFindingDue.Begin())
        {
            // (A tile held without its roads' guides (downloaded before they were baked) gets them baked, once.)
            foreach (var local in source.TilesHeld.Keys)
            {
                var tile = source.Route(local);
                if (_roadGuidesLooked.Add(tile) && File.Exists(Path.Combine(TileFiles.FolderOf(tile), "Roads.bin")) &&
                    !File.Exists(Path.Combine(TileFiles.FolderOf(tile), "RoadGuides.bin")))
                    _guidesDue.Add(tile);
                // (And one with its utility lines but not their guides (fetched while it wasn't held) the same.)
                if (Editing && _utilityGuidesLooked.Add(tile) && File.Exists(Path.Combine(TileFiles.FolderOf(tile), UtilityTile.FileName)) &&
                    !File.Exists(Path.Combine(TileFiles.FolderOf(tile), UtilityTile.GuidesFileName)))
                    _guidesDue.Add(tile);
            }

            // (Worked out again once a session, the first time its track's read (a tile read touches it: Track.Changed): what's saved
            // always matches how it's graded now.)
            foreach (var tile in _trackbedTileWatch)
                if (Track.TileSegments.TryGetValue(tile, out var segments) && segments.Count > 0 && _trackbedLooked.Add(tile))
                    TrackbedDue([tile]);
            _trackbedTileWatch.Clear();
            _trackbedDue.UnionWith(Round(_padWatch, 1));
            _padWatch.Clear();
        }

        if (_trackbedWork is not null || _trackbedDue.Count == 0)
            return;
        if (Editing)
            RoadsOverTunnelsGraded(source);
        using var copying = MainSteps.TrackbedGettingReady.Begin();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // (The nearest within the budget, this batch; the rest in the batches after.)
        var due = TakeNearest(_trackbedDue, ref _trackbedPerTile);
        var batch = new List<(Tile Tile, List<(int Id, Trackbed.Piece Piece)> Pieces, List<Trackbed.Road> Roads, List<Trackbed.Area> Areas, List<WallLine> Walls, List<OutlineDeck> Decks, List<Trackbed.Pad> Pads)>();
        // (Turnouts' reverse routes at their straights' heights, as the track's drawn: the junctions read now, their track worked out
        // in the background.)
        var gathered = GatherJunctions(Round(due, 2));
        foreach (var tile in due)
        {
            if (!Directory.Exists(TileFiles.FolderOf(tile)))
                continue;
            // (A turntable's own shapes no ground: its pit's under it.)
            var pieces = Track.SegmentsNear(tile).Where(s => Trackbed.Near(s.Part, tile) && Track.MovingOf(s) is not { Model.Turntable: true })
                .Select(s => (s.Id, gathered.Pieces.TryGetValue(s.Id, out var p) ? p : PieceOf(s))).ToList();
            // (A crossing near it whose ground isn't in: its road's heights, and those of the roads laid on from it, are only a guess,
            // and the ground would be saved dug or heaped to it. Left as it was: marked again once the crossing's laid.)
            if (CrossingWaitingNear(source, tile))
                continue;
            batch.Add((tile, pieces, RoadsNear(source, tile), AreasNear(tile), WallsNear(tile), DecksNear(tile), Track.PadsNear(tile, source.LoadedGroundAtRoute())));
        }

        Took(ref _trackbedPerTile, clock, due.Count);
        if (batch.Count > 0)
            _trackbedWork = Task.Run(() =>
            {
                using var working = Workers.Pool("Trackbed").Begin();
                var clipped = JunctionTrack(gathered).Clipped;
                // (Each against the tile's trackbed as it is: only one batch is worked out at a time, and only its taking in replaces
                // them. The tile's edits read here, not on the main thread.)
                var built = new System.Collections.Concurrent.ConcurrentBag<(Tile, EditGrid<TrackbedSample>, (int, int, int, int)?)>();
                Parallel.ForEach(batch, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, t =>
                {
                    List<Trackbed.Piece> pieces = [.. t.Pieces.Select(s => clipped.TryGetValue(s.Id, out var c) ? c : s.Piece)];
                    var was = TerrainSource.Edits.Find(t.Tile)?.Trackbed;
                    var stamp = Trackbed.StampOf(pieces, t.Roads, t.Areas, t.Walls, t.Decks, t.Pads);
                    if (_trackbedBuilt.TryGetValue(t.Tile, out var last) && last.Stamp == stamp && ReferenceEquals(last.Grid, was))
                        return;
                    var grid = Trackbed.Build(t.Tile, pieces, t.Roads, t.Areas, t.Walls, t.Decks, t.Pads);
                    var changed = was is null ? grid.Bounds() : was.Differs(grid);
                    _trackbedBuilt[t.Tile] = (stamp, changed is null ? was : grid);
                    if (changed is not null)
                        built.Add((t.Tile, grid, changed));
                });
                return built.ToList();
            });
    }

    /// A tile's trackbed worked out, laid over the ground (nothing done where it's as it was): the patch where it changed built again,
    /// its dirt there painted, saved.
    /// The least heights over the tunnels under them the roads over tunnels were last graded to (RoadsOverTunnelsGraded).
    private readonly Dictionary<RoadSegment, double[]> _gradedOverTunnels = [];

    /// How far a piece of road's graded ends can be from its nodes' heights before it's taken to have been graded wrong (to a crossing's
    /// road's ends laid before their ground was in) and is graded again.
    private const double OffItsNodes = 5.0;

    /// The roads graded again this session for being off their nodes (once each: one held up by a road bridge stays so).
    private readonly HashSet<RoadSegment> _gradedOffNodes = [];

    /// The roads in the tiles due graded again (once they and the crossings near them can be: ReadyToGrade): those over a tunnel the
    /// first time they're seen this session and whenever the least heights the tunnels and track under them hold them at have changed
    /// since (RoadBridges.HeldLeast: a tunnel set, found, moved or graded again under them, track passed over, or how they're held
    /// changed), and any whose ends
    /// are more than OffItsNodes from its nodes; their tiles due too.
    private void RoadsOverTunnelsGraded(TerrainSource source)
    {
        var due = new HashSet<RoadSegment>();
        foreach (var tile in _trackbedDue)
            if (Roads.TileSegments.TryGetValue(tile, out var near))
                foreach (var road in near)
                {
                    if (road.Heights is not { Length: > 1 } heights || !ReadyToGrade(source, road))
                        continue;
                    var (first, last) = RoadNetwork.EndsOf(road);
                    if ((Math.Abs(heights[0] - first.Y) > OffItsNodes || Math.Abs(heights[^1] - last.Y) > OffItsNodes) && _gradedOffNodes.Add(road))
                    {
                        due.Add(road);
                        continue;
                    }

                    if (RoadBridges.HeldLeast(road, heights.Length) is not { } least)
                        continue;
                    if (_gradedOverTunnels.TryGetValue(road, out var was) && was.Length == least.Length && was.Zip(least).All(p => Math.Abs(p.First - p.Second) < 0.01))
                        continue;
                    _gradedOverTunnels[road] = least;
                    due.Add(road);
                }

        if (due.Count == 0)
            return;
        Roads.Regrade(due, source.LoadedGroundAtRoute(), CrossingHeightAt(source), RoadBridges.RoadLeast());
        TrackbedDue(due.Select(r => r.Tile).Distinct());
    }

    private void LayTrackbed(TerrainSource source, Tile tile, EditGrid<TrackbedSample> grid, (int X0, int Z0, int X1, int Z1)? changed)
    {
        if (changed is not { } c)
            return;
        var edits = TerrainSource.Edits.Open(tile);
        edits.Trackbed = grid;
        var local = new Tile(tile.I - source.Origin.I, tile.J - source.Origin.J);
        source.EditsOf(local);
        var (x0, z0) = (local.I * source.Quads, -(local.J + 1) * source.Quads);
        source.HeightsEdited(x0 + c.X0 - 1, z0 + c.Z0 - 1, x0 + c.X1 + 1, z0 + c.Z1 + 1);
        source.GroundEdited();
        // (A ground cell's dirt read from the sample at its middle: cell z from sample 2z + 1.)
        edits.Painted(Math.Max(c.Z0 / 2 - 1, 0), Math.Min(c.Z1 / 2 + 1, TileEdits.GroundCells - 1));
        TerrainSource.Edits.PaintChanged();
        TerrainSource.Edits.Save(edits);
        _guidesDue.Add(tile);
    }

    /// Once a frame, editing: a batch of guides baked taken in (and their files written); and, with none being baked, those due started,
    /// each once it's held with its full heights in (so they're draped on those): the laid roads near each copied now, the rest (its
    /// ways read, cut, draped) in the background. A tile due again while it's being baked is baked again after.
    private void RebakeGuides(TerrainSource source)
    {
        if (Renderer is not { } renderer)
            return;
        if (_guidesWork is { IsCompleted: true } work)
        {
            _guidesWork = null;
            if (work.IsCompletedSuccessfully)
                foreach (var (tile, roads, track, utilities) in work.Result)
                {
                    var local = new Tile(tile.I - source.Origin.I, tile.J - source.Origin.J);
                    var folder = TileFiles.FolderOf(tile);
                    if (roads is not null)
                    {
                        renderer.RoadGuides.Replace(local, roads);
                        var roadPath = Path.Combine(folder, "RoadGuides.bin");
                        _guidesWriting = _guidesWriting.ContinueWith(_ => TrackGuides.Write(roadPath, roads), TaskScheduler.Default);
                    }

                    if (track is not null)
                    {
                        renderer.Guides.Replace(local, track);
                        var path = Path.Combine(folder, "Guides.bin");
                        _guidesWriting = _guidesWriting.ContinueWith(_ => TrackGuides.Write(path, track), TaskScheduler.Default);
                    }

                    if (utilities is not null)
                    {
                        renderer.UtilityGuides.Replace(local, utilities);
                        var path = Path.Combine(folder, UtilityTile.GuidesFileName);
                        _guidesWriting = _guidesWriting.ContinueWith(_ => TrackGuides.Write(path, utilities), TaskScheduler.Default);
                    }
                }
            else
                RailWerkz.Core.Logging.Log.Warn($"Guides: {work.Exception?.GetBaseException()}");
        }

        if (_guidesWork is not null || _guidesDue.Count == 0)
            return;
        var q = source.Quads;
        var batch = new List<(Tile Tile, Tile Local, List<(TrackPart Part, double Outer)> Laid)>();
        var asked = 0;
        foreach (var tile in _guidesDue.ToList())
        {
            var local = new Tile(tile.I - source.Origin.I, tile.J - source.Origin.J);
            if (!source.TilesHeld.ContainsKey(local))
            {
                _guidesDue.Remove(tile);
                continue;
            }

            var (x0, z0) = (local.I * q, -(local.J + 1) * q);
            if (!source.FullReady(x0, z0, x0 + q, z0 + q))
            {
                // (Its full heights, and those of the tiles east and south it's draped to the edges of, asked for however far off the
                // camera is: it'd wait for the camera to come near them otherwise, its old guides shown till then.)
                foreach (var (di, dj) in (ReadOnlySpan<(int, int)>)[(0, 0), (1, 0), (0, -1), (1, -1)])
                    if (asked < GuideTilesAsked && new Tile(local.I + di, local.J + dj) is var near && !source.FullAsked.Contains(near))
                    {
                        source.FullAsked.Add(near);
                        asked++;
                    }

                continue;
            }

            _guidesDue.Remove(tile);
            var (ox, oz) = (local.I * Tiles.Size, -local.J * Tiles.Size);
            var laid = Roads.SegmentsNear(source.ToRoute(ox + Tiles.Size * 0.5, oz - Tiles.Size * 0.5), Tiles.Size * 0.75 + 60.0)
                .Select(r => (r.Part, r.Section.Full)).ToList();
            batch.Add((tile, local, laid));
        }

        if (batch.Count > 0)
            _guidesWork = Task.Run(() =>
            {
                using var working = Workers.Pool("Guides").Begin();
                return batch.Select(t => BakeGuides(source, t.Tile, t.Local, t.Laid)).ToList();
            });
    }

    /// A tile's guides baked (on a worker): its roads' (where it has them), gone where a laid road covers them; its track's (where it has
    /// them), gone where its trackbed says laid track covers them; both draped on the ground as it is now. The terrain's heights and the
    /// tile's trackbed (replaced whole when it's worked out again, never changed in place) are read as they are.
    private static (Tile Tile, TrackGuides.Baked? Roads, TrackGuides.Baked? Track, TrackGuides.Baked? Utilities) BakeGuides(TerrainSource source, Tile tile, Tile local,
        List<(TrackPart Part, double Outer)> laid)
    {
        var q = source.Quads;
        var folder = TileFiles.FolderOf(tile);
        var (ox, oz) = (local.I * Tiles.Size, -local.J * Tiles.Size);
        float HeightAt(float x, float z) => source.HeightAt(ox + x, oz + z);
        TrackGuides.Baked? roads = null, track = null;
        var roadWays = Path.Combine(folder, "Roads.bin");
        if (File.Exists(roadWays))
        {
            var roadLines = TileFiles.ReadWays(roadWays);
            if (laid.Count > 0)
            {
                float PastLaid(float x, float z)
                {
                    var p = source.ToRoute(ox + x, oz + z);
                    return (float)laid.Min(r => r.Part.DistanceTo(p) - r.Outer);
                }

                roadLines = TrackGuides.Cut(roadLines, PastLaid, RoadGuideCovered, RoadGuideKept);
            }

            roads = TrackGuides.Bake(roadLines, HeightAt, true);
        }

        var ways = Path.Combine(folder, "Track.bin");
        if (File.Exists(ways))
        {
            var bed = TerrainSource.Edits.Find(tile)?.Trackbed;
            float Distance(float x, float z) =>
                bed is { Any: true } && bed.Get((int)MathF.Round(x), (int)MathF.Round(z + q)) is { On: > 0 } s ? s.Distance : float.MaxValue;
            track = TrackGuides.Bake(TrackGuides.Cut(TileFiles.ReadWays(ways), Distance, GuideCovered, GuideKept), HeightAt);
        }

        // (The utility lines' guides draped as they are: laid track doesn't hide them.)
        TrackGuides.Baked? utilities = null;
        var utilityLines = Path.Combine(folder, UtilityTile.FileName);
        if (File.Exists(utilityLines))
            utilities = TrackGuides.Bake(UtilityTile.Read(utilityLines).Guides(tile), HeightAt);

        return (tile, roads, track, utilities);
    }
}
