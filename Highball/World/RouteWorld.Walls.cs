namespace Highball.World;

/// The retaining walls (World.WallNetwork) kept in step with the ground, a run of them joined end to end as one line: its foot and top
/// measured from the ground either side of it once that's in (WallLine.Measure), and again whenever it changes there; the ground then laid
/// to it and cut along it (TerrainSource.SetRetaining) and its walls' meshes built. Only the runs something's changed at are measured
/// again.
public sealed partial class RouteWorld
{
    /// Each run held as it's laid now (by its first wall's number): its walls and their looks when it was measured, its line in samples
    /// here and in the route's metres.
    private readonly Dictionary<int, (int[] Ids, WallLook[] Looks, WallLine Here, WallLine Route)> _wallsLaid = [];

    /// The runs as they should be; those to be measured (again) once their ground's in; the network's version they were last looked at.
    private Dictionary<int, (int[] Ids, WallLook[] Looks)> _wallRuns = [];
    private readonly HashSet<int> _wallsDue = [];
    private int _wallsVersion = -1;

    private static WallLook[] LooksOf(List<RetainingWall> run) => [.. run.Select(w => w.Look)];

    /// The turntables' pits: each turntable near the camera, and its pit's line as it's cut in the ground (once its ground's in); those to
    /// be measured (again).
    private readonly Dictionary<int, (RouteObject Table, WallLine? Here)> _pits = [];
    private readonly HashSet<int> _pitsDue = [];
    private bool _pitsGone;

    /// How far past a turntable's rim its pit's cut (metres: inside its wall), how far under its floor's top the ground is there, and how high
    /// the ground's brought to outside, over its tracks' grade; and how far inside the rim its tracks' beds are held back.
    private const double PitWall = 0.21, UnderPit = 0.08, PitTop = 0.15, PitBeds = 0.07;

    /// The turntables among some tiles' objects, set from them (UpdateTrackMeshes: the tiles' own, those that have gone from them too).
    private void SetPits(IReadOnlyCollection<RouteObject> objects, IReadOnlyCollection<Tile>? only)
    {
        var tables = objects.Where(o => MovingModels.Of(o) is { Turntable: true }).ToDictionary(o => o.Id);
        foreach (var (id, pit) in _pits.ToList())
            if (!tables.ContainsKey(id) && (only is null || only.Contains(pit.Table.Tile)))
            {
                _pits.Remove(id);
                _pitsDue.Remove(id);
                _pitsGone |= pit.Here is not null;
            }

        foreach (var (id, table) in tables)
            if (!_pits.TryGetValue(id, out var pit) || !ReferenceEquals(pit.Table, table))
            {
                _pits[id] = (table, pit.Here);
                _pitsDue.Add(id);
            }
    }

    /// The pits due measured, those whose ground's in; whether any's changed.
    private bool UpdatePits(TerrainSource source)
    {
        var changed = _pitsGone;
        _pitsGone = false;
        foreach (var id in _pitsDue.ToList())
        {
            var (table, was) = _pits[id];
            if (MovingModels.Of(table) is not { Rim: { } rim } model)
                continue;
            var middle = source.FromRoute((table.X, table.Z));
            var out_ = (int)Math.Ceiling(rim * 1.6) + 2;
            var (x, z) = ((int)Math.Floor(middle.X), (int)Math.Floor(middle.Z));
            if (!source.CoarseReady(x - out_, z - out_, x + out_, z + out_) || !source.FullReady(x - out_, z - out_, x + out_, z + out_) || !source.HasGround(middle.X, middle.Z))
                continue;
            _pitsDue.Remove(id);
            var here = WallLine.Pit(middle, rim + PitWall, table.Y + model.Floor - UnderPit, table.Y + PitTop, source.UnwalledHeightAt);
            if (was is not null && was.Same(here))
                continue;
            _pits[id] = (table, here);
            changed = true;
        }

        return changed;
    }

    /// The walls near a route tile (as far as its trackbed can be reached round them), in the route's metres; and the turntables' pits.
    private List<WallLine> WallsNear(Tile tile)
    {
        var (x0, z0) = (tile.I * Tiles.Size, -(tile.J + 1) * Tiles.Size);
        var pits = Track.ObjectsAround(tile).Select(o => (o, Rim: MovingModels.Of(o)?.Rim)).Where(t => t.Rim is not null).Select(t => WallLine.Pit((t.o.X, t.o.Z), t.Rim!.Value - PitBeds));
        return [.. WallNetwork.Runs(Walls.Round(tile).Concat(DecksNear(tile).SelectMany(d => d.Abutments))).Select(r => WallLine.Of(LooksOf(r))).OfType<WallLine>().Concat(pits).Where(w => w.Bounds is var b &&
            b.X1 + Trackbed.Reach >= x0 && b.X0 - Trackbed.Reach <= x0 + Tiles.Size && b.Z1 + Trackbed.Reach >= z0 && b.Z0 - Trackbed.Reach <= z0 + Tiles.Size)];
    }

    /// Once a frame.
    private void UpdateWalls(TerrainSource source, WorldRenderer renderer)
    {
        var changed = false;
        if (_wallsVersion != Walls.Version)
        {
            _wallsVersion = Walls.Version;
            var abutments = Abutments.ToDictionary(w => w.Id);
            _wallRuns = WallNetwork.Runs(Walls.Walls.Values.Concat(abutments.Values)).ToDictionary(r => r[0].Id, r => (r.Select(w => w.Id).ToArray(), LooksOf(r)));
            foreach (var (first, laid) in _wallsLaid.ToList())
            {
                foreach (var id in laid.Ids)
                    if (!Walls.Walls.ContainsKey(id) && !abutments.ContainsKey(id))
                        renderer.Walls.Remove(id);
                if (_wallRuns.ContainsKey(first))
                    continue;
                WallsBeside(laid.Here);
                _wallsLaid.Remove(first);
                changed = true;
            }

            _wallsDue.RemoveWhere(first => !_wallRuns.ContainsKey(first));
            foreach (var (first, run) in _wallRuns)
                if (!_wallsLaid.TryGetValue(first, out var laid) || !AsLaid(run.Ids, run.Looks, laid.Ids, laid.Looks))
                    _wallsDue.Add(first);
        }

        // (Those by a deck that's changed: they're topped off flush with it.)
        foreach (var deck in _deckWalls)
            foreach (var (first, laid) in _wallsLaid)
                if (_wallRuns.ContainsKey(first) && Meet(laid.Route.Bounds, deck, 2.0))
                    _wallsDue.Add(first);
        _deckWalls.Clear();

        foreach (var (x0, z0, x1, z1) in source.TakeWallChanges())
        {
            // (And what stands under a deck, where the ground there's changed.)
            var (a, b) = (source.ToRoute(x0, z0), source.ToRoute(x1, z1));
            foreach (var deck in _decks.Values)
                if (Meet(deck.Bounds, (a.X, a.Z, b.X, b.Z), 0.0))
                    _deckMeshDue.Add(deck.Id);
            foreach (var (first, laid) in _wallsLaid)
                if (Meet(laid.Here.Bounds, (x0, z0, x1, z1), 0.0))
                    _wallsDue.Add(first);
            foreach (var (id, pit) in _pits)
                if (pit.Here is { } here && Meet(here.Bounds, (x0, z0, x1, z1), 0.0))
                    _pitsDue.Add(id);
        }

        changed |= UpdatePits(source);

        foreach (var first in _wallsDue.ToList())
        {
            if (!_wallRuns.TryGetValue(first, out var run) || WallLine.Of(run.Looks, source.FromRoute) is not { } line || WallLine.Of(run.Looks) is not { } route)
            {
                _wallsDue.Remove(first);
                continue;
            }

            // (Its ground not all in at its full detail yet: as it was till it is.)
            var (x0, z0, x1, z1) = line.Bounds;
            var out_ = (int)Math.Ceiling(line.ReachMost) + 1;
            var (gx0, gz0, gx1, gz1) = ((int)Math.Floor(x0) - out_, (int)Math.Floor(z0) - out_, (int)Math.Ceiling(x1) + out_, (int)Math.Ceiling(z1) + out_);
            if (!source.CoarseReady(gx0, gz0, gx1, gz1) || !source.FullReady(gx0, gz0, gx1, gz1) || !source.HasGround(line.Cut[0].X, line.Cut[0].Z))
                continue;
            _wallsDue.Remove(first);
            var others = _wallRuns.Where(r => r.Key != first).Select(r => WallLine.Of(r.Value.Looks, source.FromRoute)).OfType<WallLine>()
                .Where(w => w.Bounds is var b && b.X1 >= gx0 && b.X0 <= gx1 && b.Z1 >= gz0 && b.Z0 <= gz1).Append(line).ToList();
            var ends = _decks.Values.Where(d => Meet(d.Bounds, route.Bounds, 2.0)).SelectMany(d => d.Rests)
                .Select(e => new DeckEnd(source.FromRoute(e.A), source.FromRoute(e.B), (x, z) => source.ToRoute(x, z) is var p ? e.Height(p.X, p.Z) : 0.0)).ToList();
            var here = line.Measure(source.UnwalledHeightAt, others, ends);
            var had = _wallsLaid.TryGetValue(first, out var was);
            var same = had && was.Here.Same(here);
            if (same && AsLaid(run.Ids, run.Looks, was.Ids, was.Looks))
                continue;

            // (A run that's new or moved: those near it measured again, how far out they read the ground being up to it.)
            if (!had || !was.Here.Cut.AsSpan().SequenceEqual(here.Cut))
            {
                WallsBeside(here);
                if (had)
                    WallsBeside(was.Here);
                _wallsDue.Remove(first);
            }

            var drawn = route.With(here);
            _wallsLaid[first] = (run.Ids, run.Looks, here, drawn);
            for (var k = 0; k < run.Ids.Length; k++)
                renderer.Walls.Set(run.Ids[k], drawn, k, run.Looks[k]);
            changed |= !same;
        }

        if (changed)
            source.SetRetaining([.. _wallsLaid.OrderBy(w => w.Key).Select(w => w.Value.Here), .. _pits.OrderBy(p => p.Key).Select(p => p.Value.Here).OfType<WallLine>()]);
    }

    /// Whether a run's the walls it was, as they were.
    private static bool AsLaid(int[] ids, WallLook[] looks, int[] wereIds, WallLook[] were) =>
        ids.AsSpan().SequenceEqual(wereIds) && looks.Length == were.Length && looks.Zip(were).All(l => ReferenceEquals(l.First, l.Second));

    /// The runs near one, due measured again.
    private void WallsBeside(WallLine line)
    {
        var a = line.Bounds;
        foreach (var (first, laid) in _wallsLaid)
            if (_wallRuns.ContainsKey(first) && laid.Here.Bounds is var b && b.X1 >= a.X0 && b.X0 <= a.X1 && b.Z1 >= a.Z0 && b.Z0 <= a.Z1)
                _wallsDue.Add(first);
    }

    /// The heights of a wall's foot and its top at one of its points, as it's laid; null till it is.
    public (float Foot, float Top)? WallHeights(RetainingWall wall, int point)
    {
        foreach (var laid in _wallsLaid.Values)
            if (laid.Ids.Contains(wall.Id))
            {
                var (x, z) = wall.Look.Points[point];
                var along = laid.Route.Nearest(x, z).Along;
                return (laid.Route.Edge(along, false), laid.Route.Edge(along, true));
            }

        return null;
    }

    /// The tiles whose trackbed walls laid, moved or taken away hold back: due worked out again.
    public void WallsChanged(WallChange change)
    {
        var tiles = change.Tiles();
        foreach (var look in change.Looks())
            tiles.UnionWith(look.Points.Select(Tiles.Under));
        TrackbedDue(tiles);
    }
}
