namespace Highball.World;

/// A paved surface laid by its outline (a parking lot, a yard, a forecourt): its corners in order round it (the route's metres, each at
/// its height: a road node's or crossing road's end's where it was put on one, else the ground's), and what it's surfaced in
/// (Crossings.Roads' names); filed in the tile its first corner's in, saved in that tile's file with the roads.
public sealed class RoadArea
{
    public int Id;
    public (double X, double Y, double Z)[] Corners = [];
    public string Surface = "Asphalt";
    public Tile Tile;

    /// Its corners and surface together.
    public ((double X, double Y, double Z)[] Corners, string Surface) Look
    {
        get => (Corners, Surface);
        set => (Corners, Surface) = value;
    }
}

/// An outline's geometry: whether a place is inside it, the nearest place on its edge, its surface's height anywhere over it, and its
/// triangles.
public static class Outline
{
    /// Whether a place is inside an outline (its corners in order round it, either way).
    public static bool Contains(IReadOnlyList<(double X, double Y, double Z)> ring, (double X, double Z) p)
    {
        var inside = false;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
        {
            var (a, b) = (ring[i], ring[j]);
            if ((a.Z > p.Z) != (b.Z > p.Z) && p.X < (b.X - a.X) * (p.Z - a.Z) / (b.Z - a.Z) + a.X)
                inside = !inside;
        }

        return inside;
    }

    /// The place on an outline's edge nearest a place: which edge (from corner Edge to the next), how far along it (0 to 1), where, and
    /// how far off.
    public static (int Edge, double T, (double X, double Z) At, double Distance) Nearest(IReadOnlyList<(double X, double Y, double Z)> ring,
        (double X, double Z) p)
    {
        (int, double, (double, double), double) best = (0, 0.0, (ring[0].X, ring[0].Z), double.MaxValue);
        for (var i = 0; i < ring.Count; i++)
        {
            var (a, b) = (ring[i], ring[(i + 1) % ring.Count]);
            var (dx, dz) = (b.X - a.X, b.Z - a.Z);
            var l2 = dx * dx + dz * dz;
            var t = l2 > 1e-12 ? Math.Clamp(((p.X - a.X) * dx + (p.Z - a.Z) * dz) / l2, 0.0, 1.0) : 0.0;
            var at = (a.X + dx * t, a.Z + dz * t);
            var d = Math.Sqrt((p.X - at.Item1) * (p.X - at.Item1) + (p.Z - at.Item2) * (p.Z - at.Item2));
            if (d < best.Item4)
                best = (i, t, at, d);
        }

        return best;
    }

    /// The way out of an outline across one of its edges (from corner edge to the next).
    public static (double X, double Z) Off(IReadOnlyList<(double X, double Y, double Z)> ring, int edge)
    {
        var (a, b) = (ring[edge], ring[(edge + 1) % ring.Count]);
        var length = Math.Max(Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z)), 1e-9);
        var n = (-(b.Z - a.Z) / length, (b.X - a.X) / length);
        var mid = ((a.X + b.X) * 0.5 + n.Item1 * 0.05, (a.Z + b.Z) * 0.5 + n.Item2 * 0.05);
        return Contains(ring, mid) ? (-n.Item1, -n.Item2) : n;
    }

    /// The height on an outline's edge a share of the way along one of its edges.
    public static double EdgeHeight(IReadOnlyList<(double X, double Y, double Z)> ring, int edge, double t) =>
        ring[edge].Y + (ring[(edge + 1) % ring.Count].Y - ring[edge].Y) * t;

    /// An outline's triangles (by its corners' numbers, each turned the same way), its ears clipped one by one (a corner in a straight
    /// line between its neighbours left out); none where it crosses itself too badly to clip.
    public static List<(int A, int B, int C)> Triangles(IReadOnlyList<(double X, double Y, double Z)> ring)
    {
        var triangles = new List<(int, int, int)>();
        var left = Enumerable.Range(0, ring.Count).ToList();
        // (Which way round it goes: its signed area.)
        var area = 0.0;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            area += ring[j].X * ring[i].Z - ring[i].X * ring[j].Z;
        var turn = Math.Sign(area);
        double Cross(int a, int b, int c) => (ring[b].X - ring[a].X) * (ring[c].Z - ring[a].Z) - (ring[b].Z - ring[a].Z) * (ring[c].X - ring[a].X);
        bool Inside(int p, int a, int b, int c) =>
            Cross(a, b, p) * turn >= 0.0 && Cross(b, c, p) * turn >= 0.0 && Cross(c, a, p) * turn >= 0.0;
        var guard = left.Count * left.Count;
        while (left.Count > 3 && guard-- > 0)
        {
            var clipped = false;
            for (var k = 0; k < left.Count; k++)
            {
                var (a, b, c) = (left[(k + left.Count - 1) % left.Count], left[k], left[(k + 1) % left.Count]);
                if (Math.Abs(Cross(a, b, c)) <= 1e-9)
                {
                    left.RemoveAt(k);
                    clipped = true;
                    break;
                }

                if (Cross(a, b, c) * turn <= 0.0 || left.Any(p => p != a && p != b && p != c && Inside(p, a, b, c)))
                    continue;
                triangles.Add((a, b, c));
                left.RemoveAt(k);
                clipped = true;
                break;
            }

            if (!clipped)
                return [];
        }

        if (left.Count == 3 && Math.Abs(Cross(left[0], left[1], left[2])) > 1e-9)
            triangles.Add((left[0], left[1], left[2]));
        return triangles;
    }

    /// The surface's height over a place inside an outline (on its triangles, each flat through its corners); null outside.
    public static double? HeightAt(IReadOnlyList<(double X, double Y, double Z)> ring, List<(int A, int B, int C)> triangles, (double X, double Z) p)
    {
        foreach (var (a, b, c) in triangles)
        {
            var (pa, pb, pc) = (ring[a], ring[b], ring[c]);
            var d = (pb.Z - pc.Z) * (pa.X - pc.X) + (pc.X - pb.X) * (pa.Z - pc.Z);
            if (Math.Abs(d) < 1e-12)
                continue;
            var u = ((pb.Z - pc.Z) * (p.X - pc.X) + (pc.X - pb.X) * (p.Z - pc.Z)) / d;
            var v = ((pc.Z - pa.Z) * (p.X - pc.X) + (pa.X - pc.X) * (p.Z - pc.Z)) / d;
            if (u >= -1e-9 && v >= -1e-9 && u + v <= 1.0 + 1e-9)
                return pa.Y * u + pb.Y * v + pc.Y * (1.0 - u - v);
        }

        return null;
    }
}

/// The route's paved surfaces (RoadArea), kept and saved with the roads, as part of a change to them.
public sealed partial class RoadNetwork
{
    private readonly Dictionary<int, RoadArea> _areas = [];
    private readonly Dictionary<Tile, HashSet<RoadArea>> _tileAreas = [];
    private int _nextAreaId = 1;

    public IReadOnlyDictionary<int, RoadArea> Areas => _areas;
    public IReadOnlyDictionary<Tile, HashSet<RoadArea>> TileAreas => _tileAreas;

    /// A surface laid by its outline, as part of the change being made.
    public RoadArea AddArea((double X, double Y, double Z)[] corners, string surface)
    {
        var area = new RoadArea { Id = _nextAreaId++, Corners = corners, Surface = surface, Tile = Tiles.Under((corners[0].X, corners[0].Z)) };
        EnsureLoaded(area.Tile);
        AttachArea(area);
        _change?.AddedAreas.Add(area);
        return area;
    }

    /// A surface taken away, as part of the change being made.
    public void RemoveArea(RoadArea area)
    {
        DetachArea(area);
        if (_change is { } change && !change.AddedAreas.Remove(area))
            change.RemovedAreas.Add(area);
    }

    /// A surface's outline and surface changed, as part of the change being made (filed again where its first corner now is).
    public void SetArea(RoadArea area, (double X, double Y, double Z)[] corners, string surface)
    {
        if (_change is { } change)
            change.ChangedAreas[area] = (change.ChangedAreas.TryGetValue(area, out var known) ? known.Before : (area.Look, area.Tile),
                ((corners, surface), Tiles.Under((corners[0].X, corners[0].Z))));
        Refile(area, (corners, surface), Tiles.Under((corners[0].X, corners[0].Z)));
    }

    /// The surfaces in the tiles round a place (read first where they weren't) whose outlines come within so far of it.
    public List<RoadArea> AreasNear((double X, double Z) at, double reach)
    {
        var tile = Tiles.Under(at);
        var near = new List<RoadArea>();
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
            {
                var round = new Tile(tile.I + di, tile.J + dj);
                EnsureLoaded(round);
                if (_tileAreas.TryGetValue(round, out var areas))
                    near.AddRange(areas.Where(a => Outline.Contains(a.Corners, at) || Outline.Nearest(a.Corners, at).Distance < reach));
            }

        return near;
    }

    private void Refile(RoadArea area, ((double X, double Y, double Z)[] Corners, string Surface) look, Tile tile)
    {
        DetachArea(area);
        (area.Look, area.Tile) = (look, tile);
        AttachArea(area);
    }

    private void AttachArea(RoadArea area)
    {
        _areas[area.Id] = area;
        if (!_tileAreas.TryGetValue(area.Tile, out var set))
            _tileAreas[area.Tile] = set = [];
        set.Add(area);
        Version++;
    }

    private void DetachArea(RoadArea area)
    {
        _areas.Remove(area.Id);
        if (_tileAreas.TryGetValue(area.Tile, out var set))
            set.Remove(area);
        Version++;
    }
}
