using Highball.World;

namespace Highball.Editor;

/// The ground under the track (World.Trackbed) kept in step with it: worked out again for the tiles round any change to the track (and
/// its undoing and redoing), and for any tile of track read without one, in the background, one batch after another; then laid over
/// the ground (the terrain built again where it changed, its dirt painted) and saved with the tile's edits.
///
/// The OpenStreetMap guides (World.TrackGuides) of a tile whose ground's changed (its trackbed, or its heights shaped by hand) baked
/// again from its ways: gone where they run within GuideCovered of laid track (the trackbed knows how far every metre is from it), and
/// what's left gone too if it never gets GuideKept from it (running along it, just off it); draped on the ground as it is now. Once its full heights are in, a couple of tiles a frame; its Guides.bin written in the background.
public sealed partial class EditorScreen
{
    /// The route tiles whose trackbed is to be worked out again; those with track already looked at for one; the batch being worked
    /// out.
    private readonly HashSet<Tile> _trackbedDue = [];
    private readonly HashSet<Tile> _trackbedLooked = [];
    private Task<List<(Tile Tile, EditGrid<TrackbedSample> Grid)>>? _trackbedWork;

    /// The route tiles whose guides are to be baked again; the writing of their files, one after another.
    private readonly HashSet<Tile> _guidesDue = [];
    private Task _guidesWriting = Task.CompletedTask;

    /// How near laid track a guide's middle is gone (metres): track laid on a guide is snapped to its middle, so lies well within this
    /// of it; a crossover's guide not laid yet, between tracks side by side, comes this near them only in its last few metres at each
    /// end, where it's all but on them.
    private const float GuideCovered = 1f;

    /// How far from laid track what's left of a guide has to get somewhere to be kept (metres): a crossover's guide not laid yet gets
    /// about 2 m from the tracks it joins at its middle, even 13 ft apart; a guide just off laid track, running along it, doesn't.
    private const float GuideKept = 1.75f;

    /// The tiles round each tile given (their track's trackbed reaches into the tiles beside them) marked to be worked out again.
    private void TrackbedDue(IEnumerable<Tile> tiles)
    {
        foreach (var tile in tiles)
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                    _trackbedDue.Add(new Tile(tile.I + di, tile.J + dj));
    }

    /// Once a frame in 3D: a batch worked out taken in; tiles of track read without a trackbed marked; and, with none being worked out,
    /// the tiles due started (the track near each copied now, worked out in the background).
    private void UpdateTrackbed(TerrainSource source)
    {
        if (_trackbedWork is { IsCompleted: true } work)
        {
            _trackbedWork = null;
            if (work.IsCompletedSuccessfully)
                foreach (var (tile, grid) in work.Result)
                    LayTrackbed(source, tile, grid);
        }

        RebakeGuides(source);
        foreach (var (tile, segments) in _network.TileSegments)
        {
            if (segments.Count == 0 || !_trackbedLooked.Add(tile))
                continue;
            if (TerrainSource.Edits.Find(tile) is not { Trackbed.Any: true })
                TrackbedDue([tile]);
            else if (GuidesStale(tile))
                _guidesDue.Add(tile);
        }

        if (_trackbedWork is not null || _trackbedDue.Count == 0)
            return;
        var batch = new List<(Tile Tile, List<Trackbed.Piece> Pieces)>();
        foreach (var tile in _trackbedDue)
        {
            if (!Directory.Exists(TileFiles.FolderOf(tile)))
                continue;
            var pieces = new List<Trackbed.Piece>();
            foreach (var segment in _network.SegmentsNear(tile))
            {
                if (!Trackbed.Near(segment.Part, tile))
                    continue;
                // (The part's ends matched to its nodes by where they are, whichever way round it was made.)
                var (a, b) = (segment.From, segment.To);
                static double Squared((double X, double Z) p, TrackNode n) => (p.X - n.X) * (p.X - n.X) + (p.Z - n.Z) * (p.Z - n.Z);
                pieces.Add(Squared(segment.Part.From, a) <= Squared(segment.Part.From, b)
                    ? new Trackbed.Piece(segment.Part, a.Y, b.Y)
                    : new Trackbed.Piece(segment.Part, b.Y, a.Y));
            }

            batch.Add((tile, pieces));
        }

        _trackbedDue.Clear();
        if (batch.Count > 0)
            _trackbedWork = Task.Run(() => batch.Select(t => (t.Tile, Trackbed.Build(t.Tile, t.Pieces))).ToList());
    }

    /// A tile's trackbed worked out, laid over the ground: the patches where it was or now is built again, its dirt painted, saved.
    private void LayTrackbed(TerrainSource source, Tile tile, EditGrid<TrackbedSample> grid)
    {
        var had = TerrainSource.Edits.Find(tile);
        if (had is null && !grid.Any)
            return;
        var edits = had ?? TerrainSource.Edits.Open(tile);
        var was = edits.Trackbed.Bounds();
        edits.Trackbed = grid;
        var local = new Tile(tile.I - source.Origin.I, tile.J - source.Origin.J);
        source.EditsOf(local);
        if ((was, grid.Bounds()) is var (before, after) && (before ?? after) is { } first)
        {
            var b = before ?? first;
            var a = after ?? first;
            var (x0, z0) = (local.I * source.Quads, -(local.J + 1) * source.Quads);
            source.HeightsEdited(x0 + Math.Min(a.X0, b.X0) - 1, z0 + Math.Min(a.Z0, b.Z0) - 1, x0 + Math.Max(a.X1, b.X1) + 1, z0 + Math.Max(a.Z1, b.Z1) + 1);
            source.GroundEdited();
        }

        edits.Painted(0, TileEdits.GroundCells - 1);
        TerrainSource.Edits.PaintChanged();
        TerrainSource.Edits.Save(edits);
        _guidesDue.Add(tile);
    }

    /// Whether a tile's guides were baked before its ground was last shaped (its trackbed or height edits written since).
    private static bool GuidesStale(Tile tile)
    {
        var folder = TileFiles.FolderOf(tile);
        DateTime Written(string file) => File.GetLastWriteTimeUtc(Path.Combine(folder, file));
        var guides = Path.Combine(folder, "Guides.bin");
        return File.Exists(guides) && File.GetLastWriteTimeUtc(guides) < (Written("Trackbed.bin") > Written("HeightEdits.bin") ? Written("Trackbed.bin") : Written("HeightEdits.bin"));
    }

    /// The guides due baked again, a couple of tiles a frame: each once it's held with its full heights in (so they're draped on those).
    private void RebakeGuides(TerrainSource source)
    {
        if (_guidesDue.Count == 0 || _renderer is not { } renderer)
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
            var ways = Path.Combine(folder, "Track.bin");
            if (!File.Exists(ways))
                continue;
            var bed = TerrainSource.Edits.Find(tile)?.Trackbed;
            float Distance(float x, float z) =>
                bed is { Any: true } && bed.Get((int)MathF.Round(x), (int)MathF.Round(z + q)) is { On: > 0 } s ? s.Distance : float.MaxValue;
            var (ox, oz) = (local.I * Tiles.Size, -local.J * Tiles.Size);
            var baked = TrackGuides.Bake(TrackGuides.Cut(TileFiles.ReadWays(ways), Distance, GuideCovered, GuideKept), (x, z) => source.HeightAt(ox + x, oz + z));
            renderer.Guides.Replace(local, baked);
            var path = Path.Combine(folder, "Guides.bin");
            _guidesWriting = _guidesWriting.ContinueWith(_ => TrackGuides.Write(path, baked), TaskScheduler.Default);
            if (++done == 2)
                return;
        }
    }
}
