
namespace Highball.World;

/// The ground under the track (World.Trackbed) kept in step with it: worked out again for the tiles any change to the track reaches
/// (and its undoing and redoing: the tiles round it, and those of the runs whose grade it changes; a grade crossing's road with it), and once a session for every tile of
/// track read, in the background, one batch after another; then laid over
/// the ground (the terrain built again where it changed, its dirt painted) and saved with the tile's edits.
///
/// The OpenStreetMap guides (World.TrackGuides) of a tile whose ground's changed (its trackbed, or its heights shaped by hand) baked
/// again from its ways: gone where they run within GuideCovered of laid track (the trackbed knows how far every metre is from it), and
/// what's left gone too if it never gets GuideKept from it (running along it, just off it), its roads' guides likewise where laid roads
/// cover them (RoadGuideCovered, RoadGuideKept); draped on the ground as it is now. Once its full heights are in, a couple of tiles a frame; its Guides.bin written in the background.
public sealed partial class RouteWorld
{
    /// The route tiles whose trackbed is to be worked out again; those with track already looked at for one; the batch being worked
    /// out.
    private readonly HashSet<Tile> _trackbedDue = [];
    private readonly HashSet<Tile> _trackbedLooked = [];
    private Task<List<(Tile Tile, EditGrid<TrackbedSample> Grid, (int X0, int Z0, int X1, int Z1)? Changed)>>? _trackbedWork;

    /// The route tiles whose guides are to be baked again; the writing of their files, one after another.
    private readonly HashSet<Tile> _guidesDue = [], _roadGuidesLooked = [];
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

    /// A tile's guides due baked again (its ground's been shaped by hand).
    public void GuidesDue(Tile tile) => _guidesDue.Add(tile);

    /// Once a frame, editing: a batch worked out taken in; tiles of track read without a trackbed marked; and, with none being worked out,
    /// the tiles due started (the track near each copied now, worked out in the background).
    private void UpdateTrackbed(TerrainSource source)
    {
        if (_trackbedWork is { IsCompleted: true } work)
        {
            _trackbedWork = null;
            if (work.IsCompletedSuccessfully)
                foreach (var (tile, grid, changed) in work.Result)
                    LayTrackbed(source, tile, grid, changed);
        }

        RebakeGuides(source);
        // (A tile held without its roads' guides (downloaded before they were baked) gets them baked, once.)
        foreach (var local in source.TilesHeld.Keys)
        {
            var tile = source.Route(local);
            if (_roadGuidesLooked.Add(tile) && File.Exists(Path.Combine(TileFiles.FolderOf(tile), "Roads.bin")) &&
                !File.Exists(Path.Combine(TileFiles.FolderOf(tile), "RoadGuides.bin")))
                _guidesDue.Add(tile);
        }

        foreach (var (tile, segments) in Track.TileSegments)
        {
            // (Worked out again once a session, the first time its track's read: what's saved always matches how it's graded now.)
            if (segments.Count > 0 && _trackbedLooked.Add(tile))
                TrackbedDue([tile]);
        }

        if (_trackbedWork is not null || _trackbedDue.Count == 0)
            return;
        var batch = new List<(Tile Tile, List<Trackbed.Piece> Pieces, List<Trackbed.Road> Roads, List<Trackbed.Area> Areas)>();
        // (Turnouts' reverse routes at their straights' heights, as the track's drawn.)
        var clipped = JunctionTrack().Clipped;
        foreach (var tile in _trackbedDue)
        {
            if (!Directory.Exists(TileFiles.FolderOf(tile)))
                continue;
            var pieces = Track.SegmentsNear(tile).Where(s => Trackbed.Near(s.Part, tile))
                .Select(s => clipped.TryGetValue(s.Id, out var c) ? c : PieceOf(s)).ToList();

            batch.Add((tile, pieces, RoadsNear(source, tile), AreasNear(tile)));
        }

        _trackbedDue.Clear();
        if (batch.Count > 0)
            _trackbedWork = Task.Run(() =>
            {
                using var working = Workers.Pool("Trackbed").Begin();
                // (Each against the tile's trackbed as it is: only one batch is worked out at a time, and only its taking in replaces
                // them. The tile's edits read here, not on the main thread.)
                return batch.Select(t =>
                {
                    var grid = Trackbed.Build(t.Tile, t.Pieces, t.Roads, t.Areas);
                    var was = TerrainSource.Edits.Find(t.Tile)?.Trackbed;
                    return (t.Tile, grid, was is null ? grid.Bounds() : was.Differs(grid));
                }).ToList();
            });
    }

    /// A tile's trackbed worked out, laid over the ground (nothing done where it's as it was): the patch where it changed built again,
    /// its dirt there painted, saved.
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

    /// The guides due baked again, a couple of tiles a frame: each once it's held with its full heights in (so they're draped on those).
    private void RebakeGuides(TerrainSource source)
    {
        if (_guidesDue.Count == 0 || Renderer is not { } renderer)
            return;
        var q = source.Quads;
        var done = 0;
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
                continue;
            _guidesDue.Remove(tile);
            var folder = TileFiles.FolderOf(tile);
            var (ox, oz) = (local.I * Tiles.Size, -local.J * Tiles.Size);
            // (Its roads' guides with them, draped on the ground as it is now: gone where a laid road covers them, as the track's are
            // where track's laid.)
            var roadWays = Path.Combine(folder, "Roads.bin");
            if (File.Exists(roadWays))
            {
                var roadLines = TileFiles.ReadWays(roadWays);
                var laid = Roads.SegmentsNear(source.ToRoute(ox + Tiles.Size * 0.5, oz - Tiles.Size * 0.5), Tiles.Size * 0.75 + 60.0);
                if (laid.Count > 0)
                {
                    float PastLaid(float x, float z)
                    {
                        var p = source.ToRoute(ox + x, oz + z);
                        return (float)laid.Min(r => r.Part.DistanceTo(p) - r.Section.Outer);
                    }

                    roadLines = TrackGuides.Cut(roadLines, PastLaid, RoadGuideCovered, RoadGuideKept);
                }

                var roads = TrackGuides.Bake(roadLines, (x, z) => source.HeightAt(ox + x, oz + z), true);
                renderer.RoadGuides.Replace(local, roads);
                var roadPath = Path.Combine(folder, "RoadGuides.bin");
                _guidesWriting = _guidesWriting.ContinueWith(_ => TrackGuides.Write(roadPath, roads), TaskScheduler.Default);
            }

            var ways = Path.Combine(folder, "Track.bin");
            if (!File.Exists(ways))
                continue;
            var bed = TerrainSource.Edits.Find(tile)?.Trackbed;
            float Distance(float x, float z) =>
                bed is { Any: true } && bed.Get((int)MathF.Round(x), (int)MathF.Round(z + q)) is { On: > 0 } s ? s.Distance : float.MaxValue;
            var baked = TrackGuides.Bake(TrackGuides.Cut(TileFiles.ReadWays(ways), Distance, GuideCovered, GuideKept), (x, z) => source.HeightAt(ox + x, oz + z));
            renderer.Guides.Replace(local, baked);
            var path = Path.Combine(folder, "Guides.bin");
            _guidesWriting = _guidesWriting.ContinueWith(_ => TrackGuides.Write(path, baked), TaskScheduler.Default);
            if (++done == 2)
                return;
        }
    }
}
