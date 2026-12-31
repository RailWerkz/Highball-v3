namespace Highball.World;

/// A stretch of curb the ground's cut along: its back edge from A to B (A to B, inside the curb) and the height the ground meets it at at each,
/// and how far in under the pavement from there it's taken away (C by B, D by A).
/// Or a place under a slab, only taken away (Hole): its corners, C and D the same for a triangle, and no height.
public readonly record struct GroundCut((double X, double Z) A, (double X, double Z) B, (double X, double Z) C, (double X, double Z) D, double YA, double YB)
{
    public static GroundCut Hole((double X, double Z) a, (double X, double Z) b, (double X, double Z) c, (double X, double Z) d) => new(a, b, c, d, double.NaN, double.NaN);

    /// Only an edge the ground cut away by it is at the height of.
    public static GroundCut Edge(double3 a, double3 b) => new((a.X, a.Z), (b.X, b.Z), (b.X, b.Z), (a.X, a.Z), a.Y, b.Y);

    public bool IsHole => double.IsNaN(YA);

    public GroundCut Moved(double x, double z) =>
        new((A.X + x, A.Z + z), (B.X + x, B.Z + z), (C.X + x, C.Z + z), (D.X + x, D.Z + z), YA, YB);

    public (double X0, double Z0, double X1, double Z1) Bounds =>
        (Math.Min(Math.Min(A.X, B.X), Math.Min(C.X, D.X)), Math.Min(Math.Min(A.Z, B.Z), Math.Min(C.Z, D.Z)),
            Math.Max(Math.Max(A.X, B.X), Math.Max(C.X, D.X)), Math.Max(Math.Max(A.Z, B.Z), Math.Max(C.Z, D.Z)));

    /// Which way round its corners go (1 or -1).
    public double Turn => (C.X - A.X) * (D.Z - B.Z) - (C.Z - A.Z) * (D.X - B.X) <= 0.0 ? 1.0 : -1.0;

    /// Its sides, but any whose two ends are as good as one place.
    public IEnumerable<((double X, double Z) P, (double X, double Z) Q)> Sides()
    {
        const double Apart = 1e-3;
        foreach (var (p, q) in new[] { (A, B), (B, C), (C, D), (D, A) })
            if (Math.Abs(p.X - q.X) + Math.Abs(p.Z - q.Z) > Apart)
                yield return (p, q);
    }

    public bool Contains(double x, double z)
    {
        var turn = Turn;
        var sides = 0;
        foreach (var (p, q) in Sides())
        {
            if (WallLine.SideOf(p, q, x, z) * turn <= 0.0)
                return false;
            sides++;
        }

        return sides >= 3;
    }

    /// The nearest place on its back edge: how far off, the height the ground's at there, and where.
    public (double Off, double Y, (double X, double Z) At) Nearest(double x, double z)
    {
        var (dx, dz) = (B.X - A.X, B.Z - A.Z);
        var t = Math.Clamp(((x - A.X) * dx + (z - A.Z) * dz) / Math.Max(dx * dx + dz * dz, 1e-12), 0.0, 1.0);
        var at = (X: A.X + dx * t, Z: A.Z + dz * t);
        return (Math.Sqrt((x - at.X) * (x - at.X) + (z - at.Z) * (z - at.Z)), YA + (YB - YA) * t, at);
    }
}

/// The curbs the ground's cut along that a tile's roads have (RoadMeshes): the ground's finest patches end exactly at a curb's back, at its
/// height, and are taken away under the pavement by it, so real ground and grass run right up to it though the ground's samples are a metre
/// apart (Open). Never changed once made. In whatever metres they're given in.
public sealed class GroundCuts
{
    /// How far under the pavement the ground's taken away from a curb's back: past every sample of a square the curb runs through.
    public const double Under = 1.45;

    /// How far behind a curb its height carries on over the ground's own.
    private const double Beside = 1.45;

    /// How near a curb's back a place along a cut is on it.
    private const double OnEdge = 0.6;

    private const double Cell = 8.0;

    public GroundCut[] All { get; }
    public (double X0, double Z0, double X1, double Z1) Bounds { get; }
    private readonly Dictionary<(int, int), List<int>> _cells = [];

    public GroundCuts(GroundCut[] all)
    {
        All = all;
        var (x0, z0, x1, z1) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
        for (var k = 0; k < all.Length; k++)
        {
            var b = all[k].Bounds;
            (x0, z0, x1, z1) = (Math.Min(x0, b.X0), Math.Min(z0, b.Z0), Math.Max(x1, b.X1), Math.Max(z1, b.Z1));
            for (var j = (int)Math.Floor((b.Z0 - Beside) / Cell); j <= (int)Math.Floor((b.Z1 + Beside) / Cell); j++)
                for (var i = (int)Math.Floor((b.X0 - Beside) / Cell); i <= (int)Math.Floor((b.X1 + Beside) / Cell); i++)
                    (_cells.TryGetValue((i, j), out var filed) ? filed : _cells[(i, j)] = []).Add(k);
        }

        Bounds = (x0, z0, x1, z1);
    }

    public GroundCuts Moved(double x, double z) => new([.. All.Select(c => c.Moved(x, z))]);

    public bool Meets(double x0, double z0, double x1, double z1) => All.Length > 0 && Bounds.X1 >= x0 && Bounds.X0 <= x1 && Bounds.Z1 >= z0 && Bounds.Z0 <= z1;

    /// The ground's height at a place by a curb, where it's cut along it: the curb's back's there, run into the ground as it is Beside
    /// off (heightAt); null further off, or (but where under) in under its pavement.
    public static double? HeightBy(GroundCuts[] cuts, double x, double z, bool under, Func<double, double, double> heightAt)
    {
        var (off, y, at, inside) = (double.MaxValue, 0.0, (X: 0.0, Z: 0.0), false);
        foreach (var some in cuts)
            if (some._cells.TryGetValue(((int)Math.Floor(x / Cell), (int)Math.Floor(z / Cell)), out var filed))
                foreach (var k in filed)
                {
                    inside |= some.All[k].Contains(x, z);
                    if (!some.All[k].IsHole && some.All[k].Nearest(x, z) is var near && near.Off < off)
                        (off, y, at) = near;
                }

        if (off >= Beside || inside && !under)
            return null;
        if (inside || off < 1e-3)
            return y;
        var past = Beside / off;
        return y + (heightAt(at.X + (x - at.X) * past, at.Z + (z - at.Z) * past) - y) * (off / Beside);
    }

    /// Whether grass can grow at a place by a curb or a sidewalk: not under it or on the curb; behind it, right up to it; null further off.
    public static bool? Grows(GroundCuts[] cuts, double x, double z)
    {
        var off = double.MaxValue;
        foreach (var some in cuts)
            if (some._cells.TryGetValue(((int)Math.Floor(x / Cell), (int)Math.Floor(z / Cell)), out var filed))
                foreach (var k in filed)
                {
                    if (some.All[k].Contains(x, z))
                        return false;
                    if (!some.All[k].IsHole)
                        off = Math.Min(off, some.All[k].Nearest(x, z).Off);
                }

        return off < OnCurb ? false : off < 1.0 ? true : null;
    }

    /// How much of a curb is behind where the ground's cut along it.
    private const double OnCurb = 0.08;

    private readonly record struct Corner(double X, double Z, double Y, float3 Normal, int Vertex);

    /// A patch of so many squares a side, its first sample at x0, z0 (samples a metre), opened along the curbs near it: the squares they cross
    /// cut, what's under the pavement left out. walls: it as it's already cut along retaining walls (those squares left as they are). Null
    /// where nothing's cut.
    public static TerrainCuts.Cuts? Open(TerrainVertex[] vertices, bool[]? valid, int quads, int x0, int z0, GroundCut[] cuts, TerrainCuts.Cuts? walls)
    {
        if (cuts.Length == 0)
            return walls;
        var width = quads + 1;
        var over = new SortedDictionary<int, List<int>>();
        for (var k = 0; k < cuts.Length; k++)
        {
            var b = cuts[k].Bounds;
            for (var z = Math.Max((int)Math.Floor(b.Z0) - z0, 0); z <= Math.Min((int)Math.Floor(b.Z1) - z0, quads - 1); z++)
                for (var x = Math.Max((int)Math.Floor(b.X0) - x0, 0); x <= Math.Min((int)Math.Floor(b.X1) - x0, quads - 1); x++)
                    if (Touches(cuts[k], x0 + x, z0 + z))
                        (over.TryGetValue(z * quads + x, out var filed) ? filed : over[z * quads + x] = []).Add(k);
        }

        // (The squares a curb's back runs through or along, either side of each: their sides bend where it crosses them, both squares' alike.)
        var backs = new Dictionary<int, List<int>>();
        for (var k = 0; k < cuts.Length; k++)
        {
            if (cuts[k].IsHole)
                continue;
            const double On = 1e-6;
            var (a, c) = (cuts[k].A, cuts[k].B);
            for (var z = Math.Max((int)Math.Floor(Math.Min(a.Z, c.Z) - On) - z0, 0); z <= Math.Min((int)Math.Floor(Math.Max(a.Z, c.Z) + On) - z0, quads - 1); z++)
                for (var x = Math.Max((int)Math.Floor(Math.Min(a.X, c.X) - On) - x0, 0); x <= Math.Min((int)Math.Floor(Math.Max(a.X, c.X) + On) - x0, quads - 1); x++)
                {
                    (backs.TryGetValue(z * quads + x, out var filed) ? filed : backs[z * quads + x] = []).Add(k);
                    if (!over.ContainsKey(z * quads + x))
                        over[z * quads + x] = [];
                }
        }

        if (over.Count == 0)
            return walls;
        var all = new List<TerrainVertex>(walls?.Vertices ?? vertices);
        var squares = walls is null ? new bool[quads * quads] : (bool[])walls.Squares.Clone();
        var triangles = new List<uint>(walls?.Triangles ?? []);
        var ranges = walls is null ? new Dictionary<int, (int From, int Count)>() : new Dictionary<int, (int From, int Count)>(walls.Ranges);
        var any = false;
        foreach (var (square, near) in over)
        {
            if (squares[square])
                continue;
            var (sx, sz) = (square % quads, square / quads);
            Corner At(int x, int z)
            {
                var at = z * width + x;
                return new Corner(x0 + x, z0 + z, vertices[at].Position.Y, vertices[at].Normal, at);
            }

            var (nw, ne, sw, se) = (At(sx, sz), At(sx + 1, sz), At(sx, sz + 1), At(sx + 1, sz + 1));
            if (valid is not null && !(valid[nw.Vertex] && valid[ne.Vertex] && valid[sw.Vertex] && valid[se.Vertex]))
                continue;
            var from = triangles.Count;
            var cut = false;
            var whole = new List<Corner[]>();
            foreach (var triangle in (ReadOnlySpan<Corner[]>)[[nw, sw, ne], [ne, sw, se]])
            {
                List<Corner[]> pieces = [triangle];
                foreach (var k in near)
                    pieces = [.. pieces.SelectMany(p => Without(p, cuts[k], ref cut))];
                whole.AddRange(pieces);
            }

            // (Along the square's sides: straight between its corners and where curbs' backs cross them, worked out from those alone, so the
            // square the other side has just the same and no crack opens between them.)
            var sides = new List<(double At, double Y)>[4];
            for (var side = 0; side < 4; side++)
            {
                var (p, q) = side switch { 0 => (nw, ne), 1 => (sw, se), 2 => (nw, sw), _ => (ne, se) };
                sides[side] = [(0.0, p.Y), (1.0, q.Y)];
                foreach (var k in backs.TryGetValue(square, out var crossing) ? crossing : [])
                    Cross(sides[side], cuts[k], p, q);
                sides[side].Sort();
            }

            if (!cut && sides.All(s => s.Count == 2))
                continue;
            double? Along(int side, Corner c)
            {
                var (across, at) = side switch { 0 => (c.Z - nw.Z, c.X - nw.X), 1 => (c.Z - sw.Z, c.X - nw.X), 2 => (c.X - nw.X, c.Z - nw.Z), _ => (c.X - ne.X, c.Z - nw.Z) };
                return Math.Abs(across) < 1e-6 ? at : null;
            }

            for (var k = 0; k < whole.Count; k++)
                whole[k] = Bent(whole[k]);

            // (A piece with the bends of the square's sides it lies along put in it.)
            Corner[] Bent(Corner[] piece)
            {
                List<Corner>? made = null;
                for (var c = 0; c < piece.Length; c++)
                {
                    var (p, q) = (piece[c], piece[(c + 1) % piece.Length]);
                    made?.Add(p);
                    for (var side = 0; side < 4; side++)
                        if (sides[side].Count > 2 && Along(side, p) is { } from0 && Along(side, q) is { } to0)
                        {
                            var between = sides[side].Where(b => b.At > Math.Min(from0, to0) + 1e-6 && b.At < Math.Max(from0, to0) - 1e-6);
                            foreach (var (at, y) in from0 < to0 ? between : between.Reverse())
                            {
                                made ??= [.. piece[..(c + 1)]];
                                var share = (at - from0) / (to0 - from0);
                                made.Add(new Corner(p.X + (q.X - p.X) * share, p.Z + (q.Z - p.Z) * share, y, p.Normal, -1));
                            }

                            break;
                        }
                }

                return made is null ? piece : [.. made];
            }

            (double Off, double Y) EdgeBy(Corner c)
            {
                var (off, height) = (OnEdge, c.Y);
                foreach (var other in cuts)
                    if (!other.IsHole && other.Nearest(c.X, c.Z) is var on && on.Off < off)
                        (off, height) = (on.Off, on.Y);
                return (off, height);
            }

            // (And one's corner part way along another's edge put in that too, so none opens a crack between the two inside the square.)
            var corners = whole.SelectMany(p => p).DistinctBy(c => (Math.Round(c.X, 6), Math.Round(c.Z, 6))).ToList();
            for (var k = 0; k < whole.Count; k++)
                whole[k] = Met(whole[k]);

            Corner[] Met(Corner[] piece)
            {
                List<Corner>? made = null;
                for (var c = 0; c < piece.Length; c++)
                {
                    var (p, q) = (piece[c], piece[(c + 1) % piece.Length]);
                    made?.Add(p);
                    var (dx, dz) = (q.X - p.X, q.Z - p.Z);
                    var length = Math.Sqrt(dx * dx + dz * dz);
                    if (length < 1e-6)
                        continue;
                    List<(double At, Corner It)>? on = null;
                    foreach (var other in corners)
                        if (((other.X - p.X) * dx + (other.Z - p.Z) * dz) / length is var along && along > 1e-5 && along < length - 1e-5 &&
                            Math.Abs((other.X - p.X) * dz - (other.Z - p.Z) * dx) / length < 1e-5)
                            (on ??= []).Add((along, other));
                    if (on is null)
                        continue;
                    made ??= [.. piece[..(c + 1)]];
                    made.AddRange(on.OrderBy(o => o.At).Select(o => o.It));
                }

                return made is null ? piece : [.. made];
            }

            foreach (var piece in whole)
            {
                var at = new uint[piece.Length];
                for (var c = 0; c < piece.Length; c++)
                {
                    var corner = piece[c];
                    if (corner.Vertex < 0)
                    {
                        // (On a curb's back: at its height there, the same worked out from any square.)
                        var (_, height) = EdgeBy(corner);
                        for (var side = 0; side < 4; side++)
                            if (Along(side, corner) is { } share)
                            {
                                var next = Math.Clamp(sides[side].FindIndex(p => p.At >= share), 1, sides[side].Count - 1);
                                var (p0, p1) = (sides[side][next - 1], sides[side][next]);
                                height = p1.At - p0.At < 1e-9 ? p1.Y : p0.Y + (p1.Y - p0.Y) * (share - p0.At) / (p1.At - p0.At);
                                break;
                            }

                        all.Add(new TerrainVertex(new float3((float)(corner.X - x0), (float)height, (float)(corner.Z - z0)), corner.Normal));
                        at[c] = (uint)all.Count - 1;
                    }
                    else
                        at[c] = (uint)corner.Vertex;
                }

                if (piece.Length > 4)
                {
                    // (Bent along a side: fanned from its middle, so no bend's left out of its triangles.)
                    var (mx, my, mz) = (0.0, 0.0, 0.0);
                    foreach (var v in at)
                        (mx, my, mz) = (mx + all[(int)v].Position.X, my + all[(int)v].Position.Y, mz + all[(int)v].Position.Z);
                    all.Add(new TerrainVertex(new float3((float)(mx / at.Length), (float)(my / at.Length), (float)(mz / at.Length)), piece[0].Normal));
                    var middle = (uint)all.Count - 1;
                    for (var c = 0; c < at.Length; c++)
                        triangles.AddRange([middle, at[c], at[(c + 1) % at.Length]]);
                    continue;
                }

                // (Four corners, one of them a bend: fanned from it, so it's in both.)
                var first = 0;
                for (var c = 0; c < piece.Length; c++)
                    if (Area(piece[(c + piece.Length - 1) % piece.Length], piece[c], piece[(c + 1) % piece.Length]) < 1e-9)
                        first = c;
                for (var c = 1; c + 1 < piece.Length; c++)
                    if (Area(piece[first], piece[(first + c) % piece.Length], piece[(first + c + 1) % piece.Length]) > 1e-9)
                        triangles.AddRange([at[first], at[(first + c) % piece.Length], at[(first + c + 1) % piece.Length]]);
            }

            any = squares[square] = true;
            ranges[square] = (from, triangles.Count - from);
        }

        return any ? new TerrainCuts.Cuts([.. all], squares, [.. triangles], ranges) : walls;

        static double Area(Corner a, Corner b, Corner c) => Math.Abs((b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X)) * 0.5;
    }

    /// Where a curb's back crosses a square's side (p to q, a metre) or runs along it, put on it: how far along, and its height there.
    private static void Cross(List<(double At, double Y)> side, GroundCut back, Corner p, Corner q)
    {
        var (dx, dz) = (q.X - p.X, q.Z - p.Z);
        // (Each of its ends: how far along the side, and how far off it.)
        var (ta, oa) = ((back.A.X - p.X) * dx + (back.A.Z - p.Z) * dz, (back.A.X - p.X) * dz - (back.A.Z - p.Z) * dx);
        var (tb, ob) = ((back.B.X - p.X) * dx + (back.B.Z - p.Z) * dz, (back.B.X - p.X) * dz - (back.B.Z - p.Z) * dx);
        void Put(double at, double y)
        {
            if (at > 1e-4 && at < 1.0 - 1e-4 && side.All(s => Math.Abs(s.At - at) > 1e-4))
                side.Add((at, y));
        }

        if (Math.Abs(oa) < 1e-6 && Math.Abs(ob) < 1e-6)
        {
            Put(ta, back.YA);
            Put(tb, back.YB);
        }
        else if (Math.Min(oa, ob) <= 1e-9 && Math.Max(oa, ob) >= -1e-9)
        {
            var share = Math.Clamp(oa / (oa - ob), 0.0, 1.0);
            Put(ta + (tb - ta) * share, back.YA + (back.YB - back.YA) * share);
        }
    }

    /// Whether a stretch may reach into the square with its first corner there.
    private static bool Touches(GroundCut cut, double x, double z)
    {
        var turn = cut.Turn;
        // (One as good as a line takes nothing away.)
        if (cut.Sides().Count() < 3)
            return false;
        foreach (var (p, q) in cut.Sides())
            if (WallLine.SideOf(p, q, x, z) * turn <= 0.0 && WallLine.SideOf(p, q, x + 1.0, z) * turn <= 0.0 && WallLine.SideOf(p, q, x, z + 1.0) * turn <= 0.0 &&
                WallLine.SideOf(p, q, x + 1.0, z + 1.0) * turn <= 0.0)
                return false;
        return true;
    }

    /// A piece (its corners in order, nowhere hollow) with a stretch taken out of it: the pieces left of it, itself where they don't meet.
    private static List<Corner[]> Without(Corner[] piece, GroundCut cut, ref bool any)
    {
        var turn = cut.Turn;
        var left = new List<Corner[]>();
        var rest = piece;
        foreach (var (p, q) in cut.Sides())
        {
            var (inside, outside) = Split(rest, p, q, turn);
            if (Size(inside) < 1e-7)
                return [piece];
            if (Size(outside) > 1e-7)
                left.Add(outside);
            rest = inside;
        }

        any = true;
        return left;
    }

    private static double Size(Corner[] piece)
    {
        var twice = 0.0;
        for (var k = 1; k + 1 < piece.Length; k++)
            twice += (piece[k].X - piece[0].X) * (piece[k + 1].Z - piece[0].Z) - (piece[k].Z - piece[0].Z) * (piece[k + 1].X - piece[0].X);
        return Math.Abs(twice) * 0.5;
    }

    /// A piece cut in two along a line: what's on its inside (turn: which side that is) and what isn't.
    private static (Corner[] Inside, Corner[] Outside) Split(Corner[] piece, (double X, double Z) p, (double X, double Z) q, double turn)
    {
        var (inside, outside) = (new List<Corner>(piece.Length + 1), new List<Corner>(piece.Length + 1));
        var length = Math.Max(Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Z - p.Z) * (q.Z - p.Z)), 1e-9);
        double Off(Corner c) => WallLine.SideOf(p, q, c.X, c.Z) * turn / length is var d && Math.Abs(d) < 1e-7 ? 0.0 : d;
        for (var k = 0; k < piece.Length; k++)
        {
            var (a, b) = (piece[k], piece[(k + 1) % piece.Length]);
            var (da, db) = (Off(a), Off(b));
            if (da >= 0.0)
                inside.Add(a);
            if (da <= 0.0)
                outside.Add(a);
            if (da * db >= 0.0)
                continue;
            // (Its light that of the end outside: the ground's, not what's dug under the pavement.)
            var t = da / (da - db);
            var on = new Corner(a.X + (b.X - a.X) * t, a.Z + (b.Z - a.Z) * t, a.Y + (b.Y - a.Y) * t, da < 0.0 ? a.Normal : b.Normal, -1);
            inside.Add(on);
            outside.Add(on);
        }

        return ([.. inside], [.. outside]);
    }
}
