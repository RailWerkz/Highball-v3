namespace Highball.World;

/// A paved surface laid by its outline (a parking lot, a yard, a forecourt): how it looks (AreaLook); filed in the tile its first
/// corner's in, saved in that tile's file with the roads.
public sealed class RoadArea
{
    public int Id;
    public AreaLook Look = new([], "Asphalt", []);
    public Tile Tile;

    /// The building whose own it is (its object's id; 0: none's): it goes where that goes, and isn't changed by itself (FollowBuildings).
    public int Building;

    /// Whether it's a slab carrying a building's walk on to a sidewalk (RoadMeshes.WalkLinks): never one of the route's own.
    public bool Links;

    public (double X, double Y, double Z)[] Corners => Look.Corners;
    public string Surface => Look.Surface;
    public BayRow[] Bays => Look.Bays;

    /// How worn its asphalt and its paint are (Crossings.Laid): as set, else worn.
    public int Wear => (int)(Look.Condition != RoadCondition.Usual ? Look.Condition : RoadCondition.Worn);
}

/// A surface a building brings with it (its model says where: BuildingMeshes.SurfacesOf): what it's surfaced in, and its corners in order
/// round it, in the building's own axes.
public sealed record BuildingSurface(string Surface, (double X, double Y, double Z)[] Corners);

/// How a surface looks: its corners in order round it (the route's metres, each at its height: a road node's or crossing road's end's
/// where it was put on one, else the ground's), what it's surfaced in (Crossings.RoadSurfaces), its rows of parking bays,
/// and its condition.
public sealed record AreaLook((double X, double Y, double Z)[] Corners, string Surface, BayRow[] Bays, RoadCondition Condition = RoadCondition.Usual);

/// A row of parking bays painted on a surface: its back line from A to B (the route's metres), the bays standing off it on its left (or
/// its right), or on both sides back to back (Double); each so wide along the row and so deep off it (metres), at an angle to it
/// (degrees: 90, 60 or 45), leaning toward B.
public sealed record BayRow((double X, double Z) A, (double X, double Z) B, int Angle, bool Double, bool Left, double Width, double Depth)
{
    /// The usual bay (9 ft by 18 ft), and the aisle between rows (24 ft), in metres.
    public const double UsualWidth = 2.74, UsualDepth = 5.49, Aisle = 7.32;

    /// Each line painted: the stall lines between its bays (as many whole bays as fit along it, a line at each end of each), each from
    /// its back line out along its angle; and, a double row, its back line too.
    public List<((double X, double Z) From, (double X, double Z) To)> Lines()
    {
        var lines = new List<((double, double), (double, double))>();
        var (dx, dz) = (B.X - A.X, B.Z - A.Z);
        var length = Math.Sqrt(dx * dx + dz * dz);
        if (length < 0.5)
            return lines;
        var u = (dx / length, dz / length);
        var angle = Math.Clamp(Angle, 30, 90) * Math.PI / 180.0;
        var (sin, cos) = Math.SinCos(angle);
        var spacing = Width / sin;
        var reach = Depth / sin;
        var bays = (int)Math.Floor(length / spacing);
        foreach (var side in Double ? (ReadOnlySpan<double>)[1.0, -1.0] : [Left ? 1.0 : -1.0])
        {
            // (Off the row's left is LeftOf its way; each line leaning toward B.)
            var n = (u.Item2 * side, -u.Item1 * side);
            var v = (n.Item1 * sin + u.Item1 * cos, n.Item2 * sin + u.Item2 * cos);
            for (var k = 0; k <= bays; k++)
            {
                var at = (A.X + u.Item1 * spacing * k, A.Z + u.Item2 * spacing * k);
                lines.Add((at, (at.Item1 + v.Item1 * reach, at.Item2 + v.Item2 * reach)));
            }
        }

        if (Double && bays > 0)
            lines.Add((A, (A.X + u.Item1 * spacing * bays, A.Z + u.Item2 * spacing * bays)));
        return lines;
    }

    /// The rows filling a surface: double rows along its longest edge, an aisle between each and on the outside of the outer ones, as
    /// many as fit across it, each as long as the surface is along that edge.
    public static BayRow[] Fill(IReadOnlyList<(double X, double Y, double Z)> ring, int angle, double width, double depth)
    {
        var longest = Enumerable.Range(0, ring.Count).MaxBy(k =>
            Math.Pow(ring[(k + 1) % ring.Count].X - ring[k].X, 2) + Math.Pow(ring[(k + 1) % ring.Count].Z - ring[k].Z, 2));
        var (a, b) = (ring[longest], ring[(longest + 1) % ring.Count]);
        var length = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));
        if (length < 1e-6)
            return [];
        var u = ((b.X - a.X) / length, (b.Z - a.Z) / length);
        var n = (-u.Item2, u.Item1);
        var (along, across) = (ring.Select(p => (p.X - a.X) * u.Item1 + (p.Z - a.Z) * u.Item2).ToArray(), ring.Select(p => (p.X - a.X) * n.Item1 + (p.Z - a.Z) * n.Item2).ToArray());
        var (s0, s1, t0, t1) = (along.Min(), along.Max(), across.Min(), across.Max());
        var reach = depth / Math.Sin(Math.Clamp(angle, 30, 90) * Math.PI / 180.0);
        var module = reach * 2.0 + Aisle;
        var count = (int)Math.Floor((t1 - t0 - Aisle) / module);
        if (count < 1)
            return [];
        var margin = (t1 - t0 - count * module + Aisle) * 0.5;
        var rows = new BayRow[count];
        for (var k = 0; k < count; k++)
        {
            var t = t0 + margin + reach + k * module;
            rows[k] = new BayRow((a.X + u.Item1 * s0 + n.Item1 * t, a.Z + u.Item2 * s0 + n.Item2 * t),
                (a.X + u.Item1 * s1 + n.Item1 * t, a.Z + u.Item2 * s1 + n.Item2 * t), angle, true, true, width, depth);
        }

        return rows;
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
    public RoadArea AddArea((double X, double Y, double Z)[] corners, string surface, RoadCondition condition = RoadCondition.Usual)
    {
        var area = new RoadArea { Id = _nextAreaId++, Look = new AreaLook(corners, surface, [], condition), Tile = Tiles.Under((corners[0].X, corners[0].Z)) };
        EnsureLoaded(area.Tile);
        AttachArea(area);
        _change?.AddedAreas.Add(area);
        return area;
    }

    /// The surfaces of the buildings a change to the track put down, moved or took away: theirs laid where they stand now, those of the
    /// ones gone (or stood elsewhere) taken up, as part of the change being made to the roads.
    public void FollowBuildings(TrackChange change, Func<string, IReadOnlyList<BuildingSurface>> surfacesOf)
    {
        foreach (var gone in change.RemovedObjects.Where(o => o.Kind == ObjectKind.Structure))
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                {
                    var round = new Tile(gone.Tile.I + di, gone.Tile.J + dj);
                    EnsureLoaded(round);
                    if (_tileAreas.TryGetValue(round, out var areas))
                        foreach (var area in areas.Where(a => a.Building == gone.Id).ToList())
                            RemoveArea(area);
                }

        foreach (var placed in change.AddedObjects.Where(o => o.Kind == ObjectKind.Structure))
        {
            var (x, z) = TrackNetwork.WayOf(placed.Heading);
            foreach (var its in surfacesOf(placed.Model))
                AddArea([.. its.Corners.Select(c => (placed.X + z * c.X + x * c.Z, placed.Y + c.Y, placed.Z - x * c.X + z * c.Z))], its.Surface).Building = placed.Id;
        }
    }

    /// A surface taken away, as part of the change being made.
    public void RemoveArea(RoadArea area)
    {
        DetachArea(area);
        if (_change is { } change && !change.AddedAreas.Remove(area))
            change.RemovedAreas.Add(area);
    }

    /// A surface's look changed, as part of the change being made (filed again where its first corner now is).
    public void SetArea(RoadArea area, AreaLook look)
    {
        var tile = Tiles.Under((look.Corners[0].X, look.Corners[0].Z));
        if (_change is { } change)
            change.ChangedAreas[area] = (change.ChangedAreas.TryGetValue(area, out var known) ? known.Before : (area.Look, area.Tile), (look, tile));
        Refile(area, look, tile);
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

    private void Refile(RoadArea area, AreaLook look, Tile tile)
    {
        DetachArea(area);
        (area.Look, area.Tile) = (look, tile);
        AttachArea(area);
    }

    private void AttachArea(RoadArea area)
    {
        Changed.Touch(area.Tile);
        _areas[area.Id] = area;
        if (!_tileAreas.TryGetValue(area.Tile, out var set))
            _tileAreas[area.Tile] = set = [];
        set.Add(area);
        Version++;
    }

    private void DetachArea(RoadArea area)
    {
        Changed.Touch(area.Tile);
        _areas.Remove(area.Id);
        if (_tileAreas.TryGetValue(area.Tile, out var set))
            set.Remove(area);
        Version++;
    }
}
