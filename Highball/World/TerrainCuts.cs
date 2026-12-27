namespace Highball.World;

/// The ground's finest patches cut along the retaining walls through them (WallLine): each triangle a wall's line crosses is split along
/// it, what's in front of it ending at the wall's foot and what's behind at its top, so the ground steps straight down there whatever way
/// the wall runs across the samples. The step's open, inside the wall's thickness. Where a wall ends in a triangle it's slit as far as
/// that.
///
/// Every place a wall crosses a side of a triangle is worked out from that side alone (its ends always taken the same way round), so
/// the triangles either side of it, in the same patch or the next, meet there exactly.
public static class TerrainCuts
{
    /// What cutting a patch gives: its vertices with those along the cuts added, which of its squares are cut (their own triangles left
    /// out), and those squares' triangles instead (three indices each), square by square (From, Count into Triangles).
    public sealed record Cuts(TerrainVertex[] Vertices, bool[] Squares, uint[] Triangles, Dictionary<int, (int From, int Count)> Ranges);

    /// A corner of a piece of a triangle: where it is (samples), its vertex.
    private readonly record struct Corner(double X, double Z, uint Vertex);

    /// A piece of a triangle: its corners in order (inside on the left), and for the side from each to the next, which of the
    /// triangle's sides it's along (-1: a cut) and the shares of the way along that it runs between.
    private sealed class Piece
    {
        public readonly List<Corner> Corners = [];
        public readonly List<(int Side, double From, double To)> Sides = [];

        public void Add(Corner corner, (int, double, double) side)
        {
            Corners.Add(corner);
            Sides.Add(side);
        }
    }

    /// One time a wall's line goes into or out of a triangle: so far along the wall, through which side, how far along that, where.
    private readonly record struct Through(double Along, int Side, double Share, (double X, double Z) At);

    /// A patch of so many squares a side, its first sample at x0, z0 (samples a metre), cut along the walls; null where none crosses it.
    public static Cuts? Cut(TerrainVertex[] vertices, bool[]? valid, int quads, int x0, int z0, WallLine[] walls)
    {
        var width = quads + 1;
        // (The squares each stretch of each wall runs over: only those looked at.)
        var over = new SortedDictionary<int, HashSet<WallLine>>();
        foreach (var wall in walls)
            for (var k = 0; k + 1 < wall.Cut.Length; k++)
            {
                var (a, b) = (wall.Cut[k], wall.Cut[k + 1]);
                var steps = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Z - a.Z))));
                for (var n = 0; n < steps; n++)
                {
                    var (p, q) = (((a.X + (b.X - a.X) * n / steps) - x0, (a.Z + (b.Z - a.Z) * n / steps) - z0),
                        ((a.X + (b.X - a.X) * (n + 1) / steps) - x0, (a.Z + (b.Z - a.Z) * (n + 1) / steps) - z0));
                    var (c0, c1) = ((int)Math.Floor(Math.Min(p.Item1, q.Item1) - 1e-6), (int)Math.Floor(Math.Max(p.Item1, q.Item1) + 1e-6));
                    var (r0, r1) = ((int)Math.Floor(Math.Min(p.Item2, q.Item2) - 1e-6), (int)Math.Floor(Math.Max(p.Item2, q.Item2) + 1e-6));
                    for (var r = Math.Max(r0, 0); r <= Math.Min(r1, quads - 1); r++)
                        for (var c = Math.Max(c0, 0); c <= Math.Min(c1, quads - 1); c++)
                            (over.TryGetValue(r * quads + c, out var set) ? set : over[r * quads + c] = []).Add(wall);
                }
            }

        if (over.Count == 0)
            return null;
        var added = new List<TerrainVertex>();
        var triangles = new List<uint>();
        var ranges = new Dictionary<int, (int, int)>();
        var squares = new bool[quads * quads];
        foreach (var (square, near) in over)
        {
            var (x, z) = (square % quads, square / quads);
            Corner At(int cx, int cz) => new(x0 + cx, z0 + cz, (uint)(cz * width + cx));
            var (nw, ne, sw, se) = (At(x, z), At(x + 1, z), At(x, z + 1), At(x + 1, z + 1));
            if (valid is not null && !(valid[nw.Vertex] && valid[ne.Vertex] && valid[sw.Vertex] && valid[se.Vertex]))
                continue;
            var from = triangles.Count;
            // (In the order their walls are given, so a patch built again is as it was.)
            var ordered = walls.Where(near.Contains).ToArray();
            var cut = Split([nw, sw, ne], ordered, vertices, added, triangles, x0, z0);
            cut |= Split([ne, sw, se], ordered, vertices, added, triangles, x0, z0);
            if (!cut)
            {
                triangles.RemoveRange(from, triangles.Count - from);
                continue;
            }

            squares[square] = true;
            ranges[square] = (from, triangles.Count - from);
        }

        return ranges.Count == 0 ? null : new Cuts([.. vertices, .. added], squares, [.. triangles], ranges);
    }

    /// A triangle (inside on its sides' left) split along the walls, its pieces' triangles added; whether any crosses it.
    private static bool Split(Corner[] corners, WallLine[] walls, TerrainVertex[] vertices, List<TerrainVertex> added, List<uint> triangles, int x0, int z0)
    {
        var whole = new Piece();
        for (var k = 0; k < 3; k++)
            whole.Add(corners[k], (k, 0.0, 1.0));
        var pieces = new List<Piece> { whole };
        var any = false;

        uint Vertex((double X, double Z) at, float height, float3 normal)
        {
            added.Add(new TerrainVertex(new float3((float)(at.X - x0), height, (float)(at.Z - z0)), normal));
            return (uint)(vertices.Length + added.Count - 1);
        }

        foreach (var wall in walls)
        {
            // (The triangle's corners' normals on each side of it, for what's laid against it.)
            float3 NormalOf(bool high)
            {
                foreach (var c in corners)
                    if (wall.Nearest(c.X, c.Z) is var place && place.High == high)
                        return vertices[c.Vertex].Normal;
                return new float3(0f, 1f, 0f);
            }

            var (footNormal, topNormal) = (NormalOf(false), NormalOf(true));
            Corner Foot(double along, (double X, double Z) at) => new(at.X, at.Z, Vertex(at, wall.Edge(along, false), footNormal));
            Corner Top(double along, (double X, double Z) at) => new(at.X, at.Z, Vertex(at, wall.Edge(along, true), topNormal));

            var through = Throughs(corners, wall);
            if (through.Count == 0)
                continue;
            var inside = Inside(corners, wall.Cut[0]);
            // (A ring's: from where it first comes in, the last time round past where it starts.)
            if (wall.Closed)
            {
                if (inside)
                    (through[0], through) = (through[0], [.. through.Skip(1), through[0]]);
                for (var k = 0; k + 1 < through.Count; k += 2)
                    any |= Across(pieces, wall, through[k], through[k + 1], Foot, Top);
                continue;
            }

            var next = 0;
            // (Its first point in the triangle: a slit from where it goes out back to it.)
            if (inside)
            {
                any |= Slit(pieces, wall, through[0], false, Foot, Top, at => Vertex(at, wall.EndHeight(false), topNormal));
                next = 1;
            }

            for (; next + 1 < through.Count; next += 2)
                any |= Across(pieces, wall, through[next], through[next + 1], Foot, Top);
            // (Its last point in the triangle: a slit from where it comes in on to it.)
            if (next < through.Count)
                any |= Slit(pieces, wall, through[next], true, Foot, Top, at => Vertex(at, wall.EndHeight(true), topNormal));
        }

        foreach (var piece in pieces)
            Fill(piece.Corners, triangles);
        return any;
    }

    /// Whether a point's in a triangle (its inside on its sides' left; a side taken the way round it always is).
    private static bool Inside(Corner[] corners, (double X, double Z) p)
    {
        for (var k = 0; k < 3; k++)
        {
            var (u, v, turned) = SideOf(corners, k);
            if (WallLine.SideOf(u, v, p.X, p.Z) > 0.0 == turned)
                return false;
        }

        return true;
    }

    /// A side of a triangle, its ends always the same way round whichever triangle it's looked at from, and whether that's turned from
    /// the way this one runs it.
    private static ((double X, double Z) U, (double X, double Z) V, bool Turned) SideOf(Corner[] corners, int side)
    {
        var (a, b) = (corners[side], corners[(side + 1) % 3]);
        return a.X < b.X || a.X == b.X && a.Z < b.Z ? ((a.X, a.Z), (b.X, b.Z), false) : ((b.X, b.Z), (a.X, a.Z), true);
    }

    /// Every time a wall's line goes through a side of a triangle, in order along it.
    private static List<Through> Throughs(Corner[] corners, WallLine wall)
    {
        var found = new List<Through>();
        for (var side = 0; side < 3; side++)
        {
            var (u, v, turned) = SideOf(corners, side);
            for (var k = 0; k + 1 < wall.Cut.Length; k++)
                if (wall.Crossing(k, u, v) is var (on, other))
                    found.Add(new Through(wall.AlongOf(k) + (wall.AlongOf(k + 1) - wall.AlongOf(k)) * on, side, turned ? 1.0 - other : other,
                        (u.X + (v.X - u.X) * other, u.Z + (v.Z - u.Z) * other)));
        }

        found.Sort((a, b) => a.Along.CompareTo(b.Along));
        return found;
    }

    /// A wall's own points between two places along it.
    private static IEnumerable<(double Along, (double X, double Z) At)> Between(WallLine wall, double from, double to)
    {
        // (Round past a ring's start: on to its end, and from its start again.)
        if (wall.Closed && to < from)
        {
            for (var k = 0; k < wall.Cut.Length; k++)
                if (wall.AlongOf(k) > from)
                    yield return (wall.AlongOf(k), wall.Cut[k]);
            for (var k = 1; k < wall.Cut.Length && wall.AlongOf(k) < to; k++)
                yield return (wall.AlongOf(k), wall.Cut[k]);
            yield break;
        }

        for (var k = 0; k < wall.Cut.Length; k++)
            if (wall.AlongOf(k) > from && wall.AlongOf(k) < to)
                yield return (wall.AlongOf(k), wall.Cut[k]);
    }

    /// The side of a piece a place through one of the triangle's sides is on; less than nothing where it's on none (another wall's cut
    /// it off).
    private static int On(Piece piece, Through at) =>
        piece.Sides.FindIndex(s => s.Side == at.Side && at.Share >= s.From && at.Share <= s.To);

    /// A piece cut in two along a wall from where it comes in to where it goes out.
    private static bool Across(List<Piece> pieces, WallLine wall, Through into, Through out_, Func<double, (double X, double Z), Corner> foot,
        Func<double, (double X, double Z), Corner> top)
    {
        var index = pieces.FindIndex(p => On(p, into) >= 0 && On(p, out_) >= 0);
        if (index < 0)
            return false;
        var piece = pieces[index];
        var (i, j) = (On(piece, into), On(piece, out_));
        var between = Between(wall, into.Along, out_.Along).ToList();
        // (Round from where it leaves by one side to where it leaves by another, then along the wall back: forward along it, the inside's
        // on its left, its high side; back along it, its low side.)
        Piece Half(Through from, int fromSide, Through to, int toSide, bool high)
        {
            var lay = high ? top : foot;
            var half = new Piece();
            var n = piece.Corners.Count;
            var side = piece.Sides[fromSide];
            if (fromSide == toSide && to.Share > from.Share)
                half.Add(lay(from.Along, from.At), (side.Side, from.Share, to.Share));
            else
            {
                half.Add(lay(from.Along, from.At), (side.Side, from.Share, side.To));
                for (var k = (fromSide + 1) % n; k != toSide; k = (k + 1) % n)
                    half.Add(piece.Corners[k], piece.Sides[k]);
                var last = piece.Sides[toSide];
                half.Add(piece.Corners[toSide], (last.Side, last.From, to.Share));
            }

            half.Add(lay(to.Along, to.At), (-1, 0.0, 0.0));
            foreach (var (along, at) in high ? between : Enumerable.Reverse(between))
                half.Add(lay(along, at), (-1, 0.0, 0.0));
            return half;
        }

        pieces[index] = Half(out_, j, into, i, true);
        pieces.Add(Half(into, i, out_, j, false));
        return true;
    }

    /// A piece slit along a wall from a side of it to the wall's end in it: its last point (from where it comes in), or its first (from
    /// where it goes out).
    private static bool Slit(List<Piece> pieces, WallLine wall, Through at, bool last, Func<double, (double X, double Z), Corner> foot,
        Func<double, (double X, double Z), Corner> top, Func<(double X, double Z), uint> endOf)
    {
        var index = pieces.FindIndex(p => On(p, at) >= 0);
        if (index < 0)
            return false;
        var piece = pieces[index];
        var i = On(piece, at);
        var between = last ? Between(wall, at.Along, wall.Length).ToList() : [.. Between(wall, 0.0, at.Along).Reverse()];
        between.RemoveAll(b => b.Along <= 0.0 || b.Along >= wall.Length);
        var end = last ? wall.Cut[^1] : wall.Cut[0];
        // (In along it with the inside on the left: its high side, going on along it; its low side, going back.)
        var (down, up) = last ? (top, foot) : (foot, top);
        var slit = new Piece();
        for (var k = 0; k < piece.Corners.Count; k++)
        {
            if (k != i)
            {
                slit.Add(piece.Corners[k], piece.Sides[k]);
                continue;
            }

            var side = piece.Sides[k];
            slit.Add(piece.Corners[k], (side.Side, side.From, at.Share));
            slit.Add(down(at.Along, at.At), (-1, 0.0, 0.0));
            foreach (var (along, p) in between)
                slit.Add(down(along, p), (-1, 0.0, 0.0));
            slit.Add(new Corner(end.X, end.Z, endOf(end)), (-1, 0.0, 0.0));
            foreach (var (along, p) in Enumerable.Reverse(between))
                slit.Add(up(along, p), (-1, 0.0, 0.0));
            slit.Add(up(at.Along, at.At), (side.Side, at.Share, side.To));
        }

        pieces[index] = slit;
        return true;
    }

    /// A piece filled with triangles, an ear at a time (a slit's two sides lie on each other, so only what's strictly inside an ear
    /// stops it being one); each, seen from above, the way round the ground's are.
    private static void Fill(List<Corner> piece, List<uint> triangles)
    {
        var ring = new List<Corner>(piece);
        static double Turn(Corner a, Corner b, Corner c) => WallLine.SideOf((a.X, a.Z), (b.X, b.Z), c.X, c.Z);
        while (ring.Count >= 3)
        {
            var (best, wide) = (-1, 0.0);
            for (var k = 0; k < ring.Count; k++)
            {
                var (a, b, c) = (ring[(k + ring.Count - 1) % ring.Count], ring[k], ring[(k + 1) % ring.Count]);
                var turn = Turn(a, b, c);
                if (turn <= 1e-12)
                    continue;
                var clear = true;
                for (var m = 0; m < ring.Count && clear; m++)
                {
                    var p = ring[m];
                    clear = !(Turn(a, b, p) > 1e-12 && Turn(b, c, p) > 1e-12 && Turn(c, a, p) > 1e-12);
                    // (Nor a side of it running through the ear with neither end in it, or along its open side: a slit's.)
                    if (clear && ring.Count > 3)
                    {
                        var q = ring[(m + 1) % ring.Count];
                        clear = !(Turn(a, c, p) * Turn(a, c, q) < -1e-20 && Turn(p, q, a) * Turn(p, q, c) < -1e-20);
                    }
                }

                // (The fattest first: its smallest height over its longest side.)
                var longest = Math.Max(Apart(a, b), Math.Max(Apart(b, c), Apart(c, a)));
                if (clear && turn / longest > wide)
                    (best, wide) = (k, turn / longest);
            }

            if (best < 0)
                return;
            var (p0, p1, p2) = (ring[(best + ring.Count - 1) % ring.Count], ring[best], ring[(best + 1) % ring.Count]);
            triangles.AddRange([p0.Vertex, p1.Vertex, p2.Vertex]);
            ring.RemoveAt(best);
        }

        static double Apart(Corner a, Corner b) => (a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z);
    }
}
