namespace Highball.World;

/// What a piece of track's paved in, or sunk in (TrackSegment.Paved): its rails level with the ground in it, no ties or ballast showing.
/// Each but None one of Crossings.Roads, by name.
public enum Paving { None, Concrete, Asphalt, Dirt }

/// What's beyond an end of a paved piece: more paved track, ordinary track, or none.
public enum PavedEnd { Paved, Track, None }

/// The strip a paved piece of track lies in (Plans/Track-Paved.md): a slab between its rails with a gap inside each for the wheels'
/// flanges, and pavement outside them as far as Half either side of its middle, all level with the rails' tops. Drawn with the track
/// (Build). A surface drawn over it is cut round it (Cut): both from its Rings, so their edges are the same points.
public sealed class PavedStrip
{
    /// How far either side of its middle it reaches (just past where the ties would end), and how far under the rails' tops it lies (as
    /// a crossing's panels do).
    public const double Half = 1.75, Under = 0.004;

    /// The slab's edge between the rails (the gap's between it and the rail's head), and the pavement's outside them; how deep the gap
    /// is; how far down its sides go, and how far out by there; how deep its ends go; its joints' width and how far apart they are (concrete's: 15 ft),
    /// and how deep they are.
    private const double Inner = 0.654, Outer = 0.8021, Gap = 0.05, Skirt = 0.35, Batter = 0.2, EndDeep = 0.45, Joint = 0.012, JointEvery = 4.572, JointDeep = 0.02;

    /// How far its top may be from a surface's to be cut out of it (metres): further, the track passes over or under it.
    private const double Level = 0.3;

    /// How far inside a surface's edge a strip has to be to go through it there (metres).
    private const double Inside = 0.01;

    /// A place along it: its middle at its top (the route's metres), and the way to its right.
    public readonly record struct Ring(double X, double Y, double Z, double RightX, double RightZ)
    {
        public (double X, double Y, double Z) At(double across) => (X + RightX * across, Y, Z + RightZ * across);

        public static Ring Between(Ring a, Ring b, double t)
        {
            double Mix(double p, double q) => p + (q - p) * t;
            return new(Mix(a.X, b.X), Mix(a.Y, b.Y), Mix(a.Z, b.Z), Mix(a.RightX, b.RightX), Mix(a.RightZ, b.RightZ));
        }
    }

    /// Its places along it, and the share of the way along its part each is.
    public Ring[] Rings { get; }
    private readonly double[] _shares;

    public PavedStrip(Trackbed.Piece piece)
    {
        _shares = TrackMesh.Stations(piece, 0.0, 1.0);
        Rings = [.. _shares.Select(t =>
        {
            var (x, z) = piece.Part.At(t);
            var (dx, dz) = piece.Part.DirectionAt(t);
            return new Ring(x, piece.HeightAt(t) + Crossings.RailTop - Under, z, -dz, dx);
        })];
    }

    /// What it's made from, as one number.
    public int Stamp => Rings.Aggregate(Rings.Length, HashCode.Combine);

    // --- Drawn. ---

    /// It drawn for a tile (its corner at x0, z0; the way the track's meshes are): concrete in slabs with joints between, asphalt and dirt
    /// whole; its sides sloping down into the ground, the gaps' floors dark (dirt's, dirt), and its ends too where no more of it's beyond.
    public static void Build(Trackbed.Piece piece, double x0, double z0, List<TrackVertex> vertices, List<uint> indices)
    {
        var strip = new PavedStrip(piece);
        var concrete = piece.Paved == Paving.Concrete;
        var paving = new float2(Crossings.RoadCode(piece.Paved.ToString()), 0.5f + (piece.Paved == Paving.Asphalt ? Crossings.Laid("Asphalt", 0.0, 2) : 0f));
        var dark = piece.Paved == Paving.Dirt ? paving : new float2(MaterialLibrary.Code(5, 0), TrackMesh.PaintNumber(Array.IndexOf(TrackMesh.Paints, "Black")));
        var (s0, s1) = (piece.Profile.S0, piece.Profile.S1);
        double Along(double t) => s0 + (s1 - s0) * t;

        // (A band of it from one share of the way along to another, from one place across (and down) to another, its normal the one up
        // or to the side its corners make, right to left over its top.)
        void Band(Ring[] rings, double[] shares, (double C, double Y) a, (double C, double Y) b, float2 material)
        {
            var (dc, dy) = (b.C - a.C, b.Y - a.Y);
            var wide = Math.Sqrt(dc * dc + dy * dy);
            var (nc, ny) = (dy / wide, -dc / wide);
            var first = (uint)vertices.Count;
            for (var k = 0; k < rings.Length; k++)
            {
                var ring = rings[k];
                var normal = new float3((float)(ring.RightX * nc), (float)ny, (float)(ring.RightZ * nc));
                foreach (var (c, y) in (ReadOnlySpan<(double, double)>)[a, b])
                {
                    var p = ring.At(c);
                    vertices.Add(new TrackVertex(new float3((float)(p.X - x0), (float)(p.Y + y), (float)(p.Z - z0)), normal,
                        new float2((float)Along(shares[k]), (float)(Math.Abs(ny) > 0.5 ? c : y)), material));
                }
            }

            for (var k = 0; k + 1 < rings.Length; k++)
            {
                var i = first + (uint)k * 2;
                indices.AddRange([i, i + 3, i + 1, i, i + 2, i + 3]);
            }
        }

        // (The whole length: its sides, and the gaps' floors.)
        var side = Half + Batter;
        Band(strip.Rings, strip._shares, (side, -Skirt), (Half, 0.0), paving);
        Band(strip.Rings, strip._shares, (-Half, 0.0), (-side, -Skirt), paving);
        Band(strip.Rings, strip._shares, (Outer, -Gap), (Inner, -Gap), dark);
        Band(strip.Rings, strip._shares, (-Inner, -Gap), (-Outer, -Gap), dark);

        // (Its slabs: between its joints, evenly along its run so they go on through its pieces.)
        var cuts = new List<double> { 0.0 };
        if (concrete && Math.Abs(s1 - s0) > 1e-6)
        {
            var (low, high) = (Math.Min(s0, s1), Math.Max(s0, s1));
            var length = high - low;
            for (var s = Math.Ceiling((low + 0.1) / JointEvery) * JointEvery; s < high - 0.1; s += JointEvery)
                cuts.Add((s - s0) / (s1 - s0));
            cuts.Sort();
            var half = Joint * 0.5 / length;
            foreach (var t in cuts.Skip(1))
            {
                var (rings, shares) = strip.Between(t - half, t + half);
                Band(rings, shares, (Half, -JointDeep), (Outer, -JointDeep), dark);
                Band(rings, shares, (Inner, -JointDeep), (-Inner, -JointDeep), dark);
                Band(rings, shares, (-Outer, -JointDeep), (-Half, -JointDeep), dark);
            }
        }

        cuts.Add(1.0);
        for (var k = 0; k + 1 < cuts.Count; k++)
        {
            var open = Joint * 0.5 / Math.Max(Math.Abs(s1 - s0), 1e-6);
            var (rings, shares) = strip.Between(cuts[k] + (k > 0 ? open : 0.0), cuts[k + 1] - (k + 2 < cuts.Count ? open : 0.0));
            Band(rings, shares, (Half, 0.0), (Outer, 0.0), paving);
            Band(rings, shares, (Outer, 0.0), (Outer, -Gap), paving);
            Band(rings, shares, (Inner, -Gap), (Inner, 0.0), paving);
            Band(rings, shares, (Inner, 0.0), (-Inner, 0.0), paving);
            Band(rings, shares, (-Inner, 0.0), (-Inner, -Gap), paving);
            Band(rings, shares, (-Outer, -Gap), (-Outer, 0.0), paving);
            Band(rings, shares, (-Outer, 0.0), (-Half, 0.0), paving);
        }

        if (piece.Beyond.From != PavedEnd.Paved)
            End(strip.Rings[0], -1.0);
        if (piece.Beyond.To != PavedEnd.Paved)
            End(strip.Rings[^1], 1.0);

        // (An end, sloping out and down into the ground as a surface's edges do, lower across the gaps; a corner each side to its own
        // slope there. Lit as its top is, as a surface's edges are.)
        void End(Ring ring, double way)
        {
            const double Deep = EndDeep, Far = EndDeep * 1.5;
            void Face(params ReadOnlySpan<(double C, double Y, double Out)> corners)
            {
                var first = (uint)vertices.Count;
                foreach (var (c, y, far) in corners)
                {
                    var p = ring.At(c);
                    // (The way along it: its right turned.)
                    vertices.Add(new TrackVertex(new float3((float)(p.X + ring.RightZ * way * far - x0), (float)(p.Y + y), (float)(p.Z - ring.RightX * way * far - z0)),
                        new float3(0f, 1f, 0f), new float2((float)c, (float)far), paving));
                }

                for (var k = 1u; k + 1 < corners.Length; k++)
                    indices.AddRange(way < 0.0 ? [first, first + k, first + k + 1] : [first, first + k + 1, first + k]);
            }

            (double C, double Top)[] face =
                [(-Half, 0.0), (-Outer, 0.0), (-Outer, -Gap), (-Inner, -Gap), (-Inner, 0.0), (Inner, 0.0), (Inner, -Gap), (Outer, -Gap), (Outer, 0.0), (Half, 0.0)];
            for (var k = 0; k + 1 < face.Length; k++)
            {
                var (a, b) = (face[k], face[k + 1]);
                if (b.C - a.C > 1e-9)
                    Face((a.C, -Deep, Far), (b.C, -Deep, Far), (b.C, b.Top, 0.0), (a.C, a.Top, 0.0));
                else
                    Face((a.C, -Deep, Far), (b.C, b.Top, 0.0), (a.C, a.Top, 0.0));
            }

            Face((-side, -Skirt, 0.0), (-Half, -Deep, Far), (-Half, 0.0, 0.0));
            Face((Half, -Deep, Far), (side, -Skirt, 0.0), (Half, 0.0, 0.0));
        }
    }

    /// Its places from one share of the way along to another (those between kept).
    private (Ring[] Rings, double[] Shares) Between(double from, double to)
    {
        Ring At(double t)
        {
            var k = Math.Clamp(Array.FindIndex(_shares, s => s > t) - 1, 0, _shares.Length - 2);
            if (t >= _shares[^1])
                k = _shares.Length - 2;
            return Ring.Between(Rings[k], Rings[k + 1], Math.Clamp((t - _shares[k]) / (_shares[k + 1] - _shares[k]), 0.0, 1.0));
        }

        var (rings, shares) = (new List<Ring> { At(from) }, new List<double> { from });
        for (var k = 0; k < _shares.Length; k++)
            if (_shares[k] > from + 1e-9 && _shares[k] < to - 1e-9)
            {
                rings.Add(Rings[k]);
                shares.Add(_shares[k]);
            }

        rings.Add(At(to));
        shares.Add(to);
        return ([.. rings], [.. shares]);
    }

    // --- Cut out of a surface. ---

    /// A surface with the strips through it cut out: its triangles (the route's metres), and whether a place is on a strip through it and
    /// which stretches of one of its edges (from corner a to b, shares of the way along; out: the way out of it there) aren't.
    /// (Just inside it's what counts: one that ends on the edge, as a building's does, has an end of its own there.)
    public sealed class CutSurface
    {
        public readonly List<((double X, double Y, double Z) A, (double X, double Y, double Z) B, (double X, double Y, double Z) C)> Triangles = [];
        internal readonly List<Cell> Cells = [];

        public bool OnStrip((double X, double Z) p) => Cells.Exists(c => c.Contains(p));

        public List<(double From, double To)> Clear((double X, double Y, double Z) a, (double X, double Y, double Z) b, (double X, double Z) @out)
        {
            (a, b) = ((a.X - @out.X * Inside, a.Y, a.Z - @out.Z * Inside), (b.X - @out.X * Inside, b.Y, b.Z - @out.Z * Inside));
            var clear = new List<(double, double)>();
            var at = 0.0;
            foreach (var (from, to) in Cells.Select(c => c.Along(a, b)).Where(c => c.To > c.From).OrderBy(c => c.From))
            {
                if (from > at + 1e-6)
                    clear.Add((at, from));
                at = Math.Max(at, to);
            }

            if (at < 1.0 - 1e-6)
                clear.Add((at, 1.0));
            return clear;
        }
    }

    /// A stretch of a strip between two of its places: its four corners, in order round it so inside's on one side of each edge.
    internal sealed class Cell
    {
        public readonly (double X, double Y, double Z)[] Corners;
        public readonly double X0, Z0, X1, Z1;

        public Cell(Ring a, Ring b)
        {
            Corners = [a.At(-Half), a.At(Half), b.At(Half), b.At(-Half)];
            if (Turn(Corners[0], Corners[1], Corners[2]) < 0.0)
                Array.Reverse(Corners);
            (X0, X1) = (Corners.Min(c => c.X), Corners.Max(c => c.X));
            (Z0, Z1) = (Corners.Min(c => c.Z), Corners.Max(c => c.Z));
        }

        public (double X, double Y, double Z) Middle => (Corners.Average(c => c.X), Corners.Average(c => c.Y), Corners.Average(c => c.Z));

        public bool Contains((double X, double Z) p) =>
            Enumerable.Range(0, 4).All(k => Turn(Corners[k], Corners[(k + 1) % 4], (p.X, 0.0, p.Z)) >= 0.0);

        /// How much of a line from a to b is over it (shares of the way along; To before From: none).
        public (double From, double To) Along((double X, double Y, double Z) a, (double X, double Y, double Z) b)
        {
            var (from, to) = (0.0, 1.0);
            for (var k = 0; k < 4; k++)
            {
                var (da, db) = (Turn(Corners[k], Corners[(k + 1) % 4], a), Turn(Corners[k], Corners[(k + 1) % 4], b));
                if (da < 0.0 && db < 0.0)
                    return (1.0, 0.0);
                if (da < 0.0)
                    from = Math.Max(from, da / (da - db));
                else if (db < 0.0)
                    to = Math.Min(to, da / (da - db));
            }

            return (from, to);
        }

        /// Its edge's height at a place on it, or null where it isn't on it.
        public double? EdgeAt((double X, double Y, double Z) p)
        {
            if (p.X < X0 - Same || p.X > X1 + Same || p.Z < Z0 - Same || p.Z > Z1 + Same)
                return null;
            for (var k = 0; k < 4; k++)
                if (On(Corners[k], Corners[(k + 1) % 4], p) is { } t)
                    return Corners[k].Y + (Corners[(k + 1) % 4].Y - Corners[k].Y) * t;
            return null;
        }
    }

    /// How near two places are the same (metres).
    private const double Same = 1e-4;

    /// Which side of a line from a to b a place is (twice the area they make; plus: a cell's inside).
    private static double Turn((double X, double Y, double Z) a, (double X, double Y, double Z) b, (double X, double Y, double Z) p) =>
        (b.X - a.X) * (p.Z - a.Z) - (b.Z - a.Z) * (p.X - a.X);

    /// How far along a line from a to b a place on it is (a share), or null where it's off it.
    private static double? On((double X, double Y, double Z) a, (double X, double Y, double Z) b, (double X, double Y, double Z) p)
    {
        var (dx, dz) = (b.X - a.X, b.Z - a.Z);
        var l2 = dx * dx + dz * dz;
        if (l2 < 1e-12)
            return null;
        var t = Math.Clamp(((p.X - a.X) * dx + (p.Z - a.Z) * dz) / l2, 0.0, 1.0);
        var (ox, oz) = (a.X + dx * t - p.X, a.Z + dz * t - p.Z);
        return ox * ox + oz * oz <= Same * Same ? t : null;
    }

    /// A surface (its outline and its triangles) with the strips through it cut out, or null where none is. What's left of each triangle
    /// round each stretch of a strip is flat pieces; every place where one's corner lies along another's edge is a corner of both, so
    /// they meet with no crack, and those on a strip's edge take its height there.
    public static CutSurface? Cut(IReadOnlyList<(double X, double Y, double Z)> ring, List<(int A, int B, int C)> triangles, IReadOnlyList<PavedStrip> strips)
    {
        if (strips.Count == 0 || triangles.Count == 0)
            return null;
        var (x0, x1, z0, z1) = (ring.Min(p => p.X), ring.Max(p => p.X), ring.Min(p => p.Z), ring.Max(p => p.Z));
        // (From its first corner, so the sums keep their places.)
        var o = ring[0];
        (double X, double Y, double Z) Near((double X, double Y, double Z) p) => (p.X - o.X, p.Y, p.Z - o.Z);
        var pieces = triangles.Select(t => new List<(double X, double Y, double Z)> { Near(ring[t.A]), Near(ring[t.B]), Near(ring[t.C]) }).ToList();
        var cut = new CutSurface();
        var cells = new List<Cell>();
        foreach (var strip in strips)
            for (var k = 0; k + 1 < strip.Rings.Length; k++)
            {
                var cell = new Cell(strip.Rings[k], strip.Rings[k + 1]);
                if (cell.X1 < x0 || cell.X0 > x1 || cell.Z1 < z0 || cell.Z0 > z1)
                    continue;
                var middle = cell.Middle;
                if (Outline.HeightAt(ring, triangles, (middle.X, middle.Z)) is { } height && Math.Abs(height - middle.Y) > Level)
                    continue;
                var (a, b) = (strip.Rings[k], strip.Rings[k + 1]);
                var near = new Cell(a with { X = a.X - o.X, Z = a.Z - o.Z }, b with { X = b.X - o.X, Z = b.Z - o.Z });
                var (left, taken) = (new List<List<(double X, double Y, double Z)>>(), false);
                foreach (var piece in pieces)
                    taken |= Take(piece, near, left);
                if (!taken)
                    continue;
                pieces = left;
                cells.Add(near);
                cut.Cells.Add(cell);
            }

        if (cells.Count == 0)
            return null;

        // (Each corner once, however many pieces have it; the strips' own with them, so where one bends the pieces along it do.)
        var corners = new List<(double X, double Y, double Z)>();
        var filed = new Dictionary<(long, long), List<int>>();
        int Corner((double X, double Y, double Z) p)
        {
            var (i, j) = ((long)Math.Floor(p.X / (Same * 2.0)), (long)Math.Floor(p.Z / (Same * 2.0)));
            for (var di = -1; di <= 1; di++)
                for (var dj = -1; dj <= 1; dj++)
                    if (filed.TryGetValue((i + di, j + dj), out var there))
                        foreach (var k in there)
                            if (Math.Abs(corners[k].X - p.X) <= Same && Math.Abs(corners[k].Z - p.Z) <= Same)
                                return k;
            if (!filed.TryGetValue((i, j), out var own))
                filed[(i, j)] = own = [];
            own.Add(corners.Count);
            corners.Add(p);
            return corners.Count - 1;
        }

        foreach (var cell in cells)
            foreach (var corner in cell.Corners)
                Corner(corner);
        var outlines = pieces.Select(p =>
        {
            var ids = new List<int>();
            foreach (var id in p.Select(Corner))
                if (ids.Count == 0 || ids[^1] != id && ids[0] != id)
                    ids.Add(id);
            return ids;
        }).Where(p => p.Count >= 3).ToList();
        var order = Enumerable.Range(0, corners.Count).OrderBy(k => corners[k].X).ToArray();
        var xs = order.Select(k => corners[k].X).ToArray();
        foreach (var k in order)
            foreach (var cell in cells)
                if (cell.EdgeAt(corners[k]) is { } edge)
                {
                    corners[k] = corners[k] with { Y = edge };
                    break;
                }

        (double X, double Y, double Z) Back((double X, double Y, double Z) p) => (p.X + o.X, p.Y, p.Z + o.Z);
        foreach (var outline in outlines)
        {
            var whole = new List<(double X, double Y, double Z)>();
            for (var k = 0; k < outline.Count; k++)
            {
                var (ia, ib) = (outline[k], outline[(k + 1) % outline.Count]);
                var (a, b) = (corners[ia], corners[ib]);
                whole.Add(a);
                var (low, high) = (Math.Min(a.X, b.X) - Same, Math.Max(a.X, b.X) + Same);
                var start = Array.BinarySearch(xs, low);
                var on = new List<(double T, int Corner)>();
                for (var n = start < 0 ? ~start : start; n < xs.Length && xs[n] <= high; n++)
                    if (order[n] != ia && order[n] != ib && On(a, b, corners[order[n]]) is > 0.0 and < 1.0 and var t)
                        on.Add((t, order[n]));
                whole.AddRange(on.OrderBy(p => p.T).Select(p => corners[p.Corner]));
            }

            if (whole.Count == 3)
            {
                cut.Triangles.Add((Back(whole[0]), Back(whole[1]), Back(whole[2])));
                continue;
            }

            var middle = (whole.Average(p => p.X), whole.Average(p => p.Y), whole.Average(p => p.Z));
            for (var k = 0; k < whole.Count; k++)
                cut.Triangles.Add((Back(middle), Back(whole[k]), Back(whole[(k + 1) % whole.Count])));
        }

        return cut;
    }

    /// What's left of a flat piece (its corners round it, bulging out all the way round) outside a cell, added to left: itself where the
    /// cell's nowhere over it. Whether any was taken.
    private static bool Take(List<(double X, double Y, double Z)> piece, Cell cell, List<List<(double X, double Y, double Z)>> left)
    {
        if (piece.Max(p => p.X) <= cell.X0 || piece.Min(p => p.X) >= cell.X1 || piece.Max(p => p.Z) <= cell.Z0 || piece.Min(p => p.Z) >= cell.Z1)
        {
            left.Add(piece);
            return false;
        }

        var outside = new List<List<(double X, double Y, double Z)>>();
        var inside = piece;
        // (Its long sides first: what's left is long pieces beside the strip, not slivers across it.)
        var along = Square(cell.Corners[0], cell.Corners[1]) > Square(cell.Corners[1], cell.Corners[2]) ? 0 : 1;
        foreach (var k in (ReadOnlySpan<int>)[along, along + 2, 1 - along, 3 - along])
        {
            var (a, b) = (cell.Corners[k % 4], cell.Corners[(k + 1) % 4]);
            var (within, beyond) = (new List<(double X, double Y, double Z)>(), new List<(double X, double Y, double Z)>());
            for (var n = 0; n < inside.Count; n++)
            {
                var (p, q) = (inside[n], inside[(n + 1) % inside.Count]);
                var size = Math.Sqrt(Square(a, b));
                var (dp, dq) = (Turn(a, b, p) / size, Turn(a, b, q) / size);
                if (dp >= -1e-7)
                    within.Add(p);
                if (dp <= 1e-7)
                    beyond.Add(p);
                if (dp > 1e-7 && dq < -1e-7 || dp < -1e-7 && dq > 1e-7)
                {
                    var t = dp / (dp - dq);
                    var at = (p.X + (q.X - p.X) * t, p.Y + (q.Y - p.Y) * t, p.Z + (q.Z - p.Z) * t);
                    within.Add(at);
                    beyond.Add(at);
                }
            }

            if (Size(beyond) > 1e-7)
                outside.Add(beyond);
            inside = within;
            if (Size(inside) <= 1e-7)
            {
                left.Add(piece);
                return false;
            }
        }

        left.AddRange(outside);
        return true;
    }

    private static double Square((double X, double Y, double Z) a, (double X, double Y, double Z) b) => (b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z);

    /// A flat piece's area (square metres).
    private static double Size(List<(double X, double Y, double Z)> piece)
    {
        var twice = 0.0;
        for (var k = 1; k + 1 < piece.Count; k++)
            twice += Turn(piece[0], piece[k], piece[k + 1]);
        return Math.Abs(twice) * 0.5;
    }
}
