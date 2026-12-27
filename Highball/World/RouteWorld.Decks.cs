namespace Highball.World;

/// The bridges laid by outline (World.OutlineNetwork) kept in step with what they're built to: each worked out again (OutlineDeck)
/// whenever the outlines, the track, its grades, the walls or the roads have changed, and where that comes out different the track on it
/// carried by it, the ground under it shaped, its abutments stood and it built again. Its paint changes only its surface.
public sealed partial class RouteWorld
{
    /// Each deck held (by its outline's number); what they were last worked out at.
    private readonly Dictionary<int, OutlineDeck> _decks = [];
    private (int, int, int, int, int) _decksOf = (-1, -1, -1, -1, -1);

    /// What each deck was last worked out from: its outline's look, the walls by it, and the track and roads round it (and the tiles those
    /// are in). Worked out again only once one of them's other than it was.
    private readonly Dictionary<int, (DeckLook Look, bool Walled, HashSet<Tile> Tiles, TrackNetwork.DeckSurroundings Round)> _decksFrom = [];

    /// The tiles whose track or roads have changed since the decks were last looked at; the walls' lines, and which walls they're of.
    private readonly HashSet<Tile> _deckTrackWatch, _deckRoadWatch;
    private List<WallLine> _deckWallLines = [];
    private int _deckWallsOf = -1;

    /// The decks whose bridge or whose surface is to be built again, and the paint each surface was built with.
    private readonly HashSet<int> _deckMeshDue = [], _deckTopDue = [], _deckPaintDue = [];
    private readonly Dictionary<int, DeckPaint?> _deckPainted = [];

    /// Where a deck's come, gone or changed since the walls were last brought up to date.
    private readonly List<(double X0, double Z0, double X1, double Z1)> _deckWalls = [];

    /// How much of a frame the decks due are built for (milliseconds; one at least).
    private const double DeckBudget = 3.0;

    public IReadOnlyDictionary<int, OutlineDeck> Decks => _decks;

    /// The paint on a deck while it's being brushed, in place of its outline's own (the outline changed once the stroke's done).
    private readonly Dictionary<int, DeckPaint> _deckBrushed = [];

    /// A deck's paint as the brush has it so far; null: its outline's own again.
    public void BrushDeck(int id, DeckPaint? paint)
    {
        if (paint is null)
            _deckBrushed.Remove(id);
        else
            _deckBrushed[id] = paint;
        _deckPaintDue.Add(id);
    }

    /// The abutments the decks need of their own, as retaining walls.
    private IEnumerable<RetainingWall> Abutments => _decks.Values.SelectMany(d => d.Abutments);

    private static bool Meet((double X0, double Z0, double X1, double Z1) a, (double X0, double Z0, double X1, double Z1) b, double within) =>
        a.X1 + within >= b.X0 && a.X0 - within <= b.X1 && a.Z1 + within >= b.Z0 && a.Z0 - within <= b.Z1;

    /// The decks near a route tile.
    private List<OutlineDeck> DecksNear(Tile tile)
    {
        var (x0, z0) = (tile.I * Tiles.Size, -(tile.J + 1) * Tiles.Size);
        return [.. _decks.Values.Where(d => Meet(d.Bounds, (x0, z0, x0 + Tiles.Size, z0 + Tiles.Size), Trackbed.Reach)).OrderBy(d => d.Id)];
    }

    /// Once a frame, before anything that's worked out from the decks.
    private void UpdateDecks()
    {
        var now = (Outlines.Version, Track.Version, Track.GradeVersion, Walls.Version, Roads.Version);
        if (now == _decksOf)
            return;
        _decksOf = now;
        var touched = new HashSet<Tile>(_deckTrackWatch);
        touched.UnionWith(_deckRoadWatch);
        _deckTrackWatch.Clear();
        _deckRoadWatch.Clear();
        if (Outlines.Items.Count == 0 && _decks.Count == 0)
            return;
        var changed = new HashSet<Tile>();
        void Changed(OutlineDeck deck)
        {
            _deckWalls.Add(deck.Bounds);
            foreach (var corner in deck.Corners)
                changed.Add(Tiles.Under(corner));
        }

        var different = false;
        foreach (var (id, deck) in _decks.ToList())
            if (!Outlines.Items.ContainsKey(id))
            {
                Changed(deck);
                different |= _decks.Remove(id);
                _deckPainted.Remove(id);
                _decksFrom.Remove(id);
                Renderer?.DeckMeshes.Remove(id);
                Renderer?.DeckTops.Remove(id);
            }

        var wallsChanged = _deckWallsOf != Walls.Version;
        if (wallsChanged)
            (_deckWallsOf, _deckWallLines) = (Walls.Version, Walls.Walls.Count == 0 ? [] : [.. WallNetwork.Runs(Walls.Walls.Values).Select(r => WallLine.Of(LooksOf(r))).OfType<WallLine>()]);
        var runs = _deckWallLines;
        foreach (var outline in Outlines.Items.Values)
        {
            var corners = outline.Look.Corners;
            var known = _decksFrom.TryGetValue(outline.Id, out var from) && ReferenceEquals(from.Look, outline.Look) && _decks.ContainsKey(outline.Id);
            var untouched = known && !touched.Overlaps(from.Tiles);
            if (untouched && !wallsChanged)
                continue;
            var bounds = (corners.Min(p => p.X), corners.Min(p => p.Z), corners.Max(p => p.X), corners.Max(p => p.Z));
            var near = runs.FindAll(r => Meet(r.Bounds, bounds, 2.0));
            var ends = near.Count == 0 ? [] : Walls.Walls.Values.SelectMany(w => new[] { w.Look.Start, w.Look.End }).Where(p => Meet((p.X, p.Z, p.X, p.Z), bounds, 2.0)).ToList();
            var round = untouched ? from.Round : Track.RoundDeck(corners);
            var same = known && !(wallsChanged && (from.Walled || near.Count > 0)) && (untouched || round.Same(from.Round));
            _decksFrom[outline.Id] = (outline.Look, near.Count > 0, known ? from.Tiles : TrackNetwork.TilesRound(corners), round);
            if (same)
                continue;
            var deck = OutlineDeck.Of(outline, Track, near, ends, round);
            if (_decks.TryGetValue(outline.Id, out var was) && was.Stamp == deck.Stamp)
            {
                // (Only what's painted on it changed, if anything.)
                if (!ReferenceEquals(_deckPainted.GetValueOrDefault(outline.Id), outline.Look.Paint))
                    _deckPaintDue.Add(outline.Id);
                continue;
            }

            if (was is not null)
                Changed(was);
            Changed(deck);
            _decks[outline.Id] = deck;
            _deckMeshDue.Add(outline.Id);
            _deckTopDue.Add(outline.Id);
            different = true;
        }

        if (!different)
            return;
        Track.SetDecks([.. _decks.Values.OrderBy(d => d.Id)]);
        _wallsVersion = -1;
        _bridgeLook.UnionWith(Round(changed, 1));
        TrackbedDue(changed);
    }

    /// Once a frame: the decks due built, once their ground's in.
    private void BuildDecks(TerrainSource source, WorldRenderer renderer)
    {
        if (_deckMeshDue.Count == 0 && _deckTopDue.Count == 0 && _deckPaintDue.Count == 0)
            return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var id in _deckTopDue.ToList())
        {
            _deckTopDue.Remove(id);
            if (!_decks.TryGetValue(id, out var deck) || !Outlines.Items.TryGetValue(id, out var outline))
                continue;
            _deckPainted[id] = outline.Look.Paint;
            renderer.DeckTops.Set(id, deck, _deckBrushed.GetValueOrDefault(id, outline.Look.Paint!), source);
            _deckPaintDue.Remove(id);
        }

        foreach (var id in _deckPaintDue)
            if (Outlines.Items.TryGetValue(id, out var outline))
            {
                _deckPainted[id] = outline.Look.Paint;
                renderer.DeckTops.Paint(id, _deckBrushed.GetValueOrDefault(id, outline.Look.Paint!));
            }

        _deckPaintDue.Clear();

        foreach (var id in _deckMeshDue.ToList())
        {
            if (!_decks.TryGetValue(id, out var deck))
            {
                _deckMeshDue.Remove(id);
                continue;
            }

            var (a, b) = (source.FromRoute((deck.Bounds.X0, deck.Bounds.Z0)), source.FromRoute((deck.Bounds.X1, deck.Bounds.Z1)));
            var (x0, z0, x1, z1) = ((int)Math.Floor(a.X) - 2, (int)Math.Floor(a.Z) - 2, (int)Math.Ceiling(b.X) + 2, (int)Math.Ceiling(b.Z) + 2);
            if (!source.CoarseReady(x0, z0, x1, z1) || !source.FullReady(x0, z0, x1, z1))
                continue;
            _deckMeshDue.Remove(id);
            renderer.DeckMeshes.Set(id, deck, p => source.FromRoute(p) is var w ? source.HeightAt(w.X, w.Z) : 0.0);
            if (clock.Elapsed.TotalMilliseconds > DeckBudget)
                break;
        }
    }

    /// Where a line from a place, going a way, first meets a deck (all in world metres), and which: for the pointer.
    public (int Id, (double X, double Y, double Z) At)? DeckUnder((double X, double Y, double Z) from, (double X, double Y, double Z) way, TerrainSource source)
    {
        (int, (double, double, double))? best = null;
        var nearest = double.MaxValue;
        foreach (var deck in _decks.Values)
        {
            var height = deck.Ring.Average(p => p.Y);
            for (var pass = 0; pass < 6; pass++)
            {
                if (Math.Abs(way.Y) < 1e-9)
                    break;
                var t = (height - from.Y) / way.Y;
                if (t <= 0.0 || t >= nearest)
                    break;
                (double X, double Z) at = (from.X + way.X * t, from.Z + way.Z * t);
                var p = source.ToRoute(at.X, at.Z);
                var there = deck.Height(p.X, p.Z);
                if (Math.Abs(there - height) < 0.01)
                {
                    if (deck.Contains(p))
                        (best, nearest) = ((deck.Id, (at.X, there, at.Z)), t);
                    break;
                }

                height = there;
            }
        }

        return best;
    }

    /// The outlines laid, moved or taken away: the track and the ground they were over looked at again (UpdateDecks does the rest).
    public void OutlinesChanged(OutlineChange change)
    {
        var tiles = change.Tiles();
        foreach (var look in change.Looks())
            tiles.UnionWith(look.Corners.Select(Tiles.Under));
        _bridgeLook.UnionWith(Round(tiles, 1));
    }
}
