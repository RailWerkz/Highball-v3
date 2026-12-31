using RailWerkz.Vulkan;

namespace Highball.World;

/// A mesh being put together, in a tile's metres (from its south-west corner): quads with their own flat normals, and models'
/// parts placed.
public sealed class MeshBuilder((double X, double Z) corner)
{
    public static readonly double3 Up = new(0.0, 1.0, 0.0);

    private readonly List<TrackVertex> _vertices = [];
    private readonly List<uint> _indices = [];

    public int Count => _indices.Count;

    /// A quad as the other, its first two corners of one material and its last two of another (only what's past a code's whole number, run
    /// between them).
    public void Quad(double3 a, double3 b, double3 c, double3 d, double3 hint, float2 ua, float2 ub, float2 uc, float2 ud, float2 near, float2 far)
    {
        var first = _vertices.Count;
        Quad(a, b, c, d, hint, ua, ub, uc, ud, near);
        for (var k = first + 2; k < _vertices.Count; k++)
            _vertices[k] = _vertices[k] with { Material = far };
    }

    /// A quad (route metres), its normal the way of hint (its corners' order turned so it faces that way), each corner's texture
    /// place, all of a material.
    public void Quad(double3 a, double3 b, double3 c, double3 d, double3 hint, float2 ua, float2 ub, float2 uc, float2 ud, float2 material)
    {
        var (u, v) = (b - a, d - a);
        var n = new double3(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
        var length = Math.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z);
        if (length < 1e-12)
            return;
        n = new double3(n.X / length, n.Y / length, n.Z / length);
        var flip = n.X * hint.X + n.Y * hint.Y + n.Z * hint.Z < 0.0;
        if (flip)
            n = new double3(-n.X, -n.Y, -n.Z);
        var normal = new float3((float)n.X, (float)n.Y, (float)n.Z);
        var first = (uint)_vertices.Count;
        _vertices.Add(new TrackVertex(Local(a), normal, ua, material));
        _vertices.Add(new TrackVertex(Local(b), normal, ub, material));
        _vertices.Add(new TrackVertex(Local(c), normal, uc, material));
        _vertices.Add(new TrackVertex(Local(d), normal, ud, material));
        if (flip)
            _indices.AddRange([first, first + 2, first + 1, first, first + 3, first + 2]);
        else
            _indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
    }

    /// The curbs built the ground's to be cut along.
    public List<GroundCut> Cuts { get; } = [];

    /// The edges of asphalt with no curb in it, for their broken lips (RoadLips).
    public List<LipPiece> Lips { get; } = [];

    /// A triangle (route metres), its normal the way of hint (its corners' order turned so it faces that way), each corner's texture
    /// place, of a material.
    public void Triangle(double3 a, double3 b, double3 c, double3 hint, float2 ua, float2 ub, float2 uc, float2 material)
    {
        var (u, v) = (b - a, c - a);
        var n = new double3(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
        var length = Math.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z);
        if (length < 1e-12)
            return;
        n = new double3(n.X / length, n.Y / length, n.Z / length);
        var flip = n.X * hint.X + n.Y * hint.Y + n.Z * hint.Z < 0.0;
        if (flip)
            n = new double3(-n.X, -n.Y, -n.Z);
        var normal = new float3((float)n.X, (float)n.Y, (float)n.Z);
        var first = (uint)_vertices.Count;
        _vertices.Add(new TrackVertex(Local(a), normal, ua, material));
        _vertices.Add(new TrackVertex(Local(b), normal, ub, material));
        _vertices.Add(new TrackVertex(Local(c), normal, uc, material));
        _indices.AddRange(flip ? [first, first + 2, first + 1] : [first, first + 1, first + 2]);
    }

    /// A triangle as the other, each corner of a material of its own (only what's past a code's whole number, run between them).
    public void Triangle(double3 a, double3 b, double3 c, double3 hint, float2 ua, float2 ub, float2 uc, float2 ma, float2 mb, float2 mc)
    {
        var first = _vertices.Count;
        Triangle(a, b, c, hint, ua, ub, uc, ma);
        if (_vertices.Count == first)
            return;
        _vertices[first + 1] = _vertices[first + 1] with { Material = mb };
        _vertices[first + 2] = _vertices[first + 2] with { Material = mc };
    }

    /// A box standing upright (route metres): its middle, the way its length runs (a unit vector, flat), half its length and width,
    /// and its bottom's and top's heights; its four sides and its top and bottom, all of a material, textured in metres (its sides along
    /// and up them, its top and bottom across the ground).
    public void Box((double X, double Z) middle, (double X, double Z) along, double halfLength, double halfWidth, double bottom, double top, float2 material)
    {
        var across = (X: along.Z, Z: -along.X);
        double3 Corner(double a, double c, double y) =>
            new(middle.X + along.X * a + across.X * c, y, middle.Z + along.Z * a + across.Z * c);
        var (l, w) = (halfLength, halfWidth);
        var centre = new double3(middle.X, (bottom + top) * 0.5, middle.Z);
        // (Each side's corners, its normal pointing out from the middle; textured from its first corner along it, and up.)
        (double A, double C)[] ring = [(-l, -w), (l, -w), (l, w), (-l, w)];
        for (var k = 0; k < 4; k++)
        {
            var (a0, c0) = ring[k];
            var (a1, c1) = ring[(k + 1) % 4];
            var (p, q) = (Corner(a0, c0, bottom), Corner(a1, c1, bottom));
            var out_ = new double3((p.X + q.X) * 0.5 - centre.X, 0.0, (p.Z + q.Z) * 0.5 - centre.Z);
            var span = (float)Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Z - p.Z) * (q.Z - p.Z));
            var (v0, v1) = ((float)bottom, (float)top);
            Quad(p, q, Corner(a1, c1, top), Corner(a0, c0, top), out_, new float2(0f, v0), new float2(span, v0), new float2(span, v1), new float2(0f, v1), material);
        }

        float2 Flat(double3 c) => new((float)(c.X - corner.X), (float)(c.Z - corner.Z));
        var (t0, t1, t2, t3) = (Corner(-l, -w, top), Corner(l, -w, top), Corner(l, w, top), Corner(-l, w, top));
        Quad(t0, t1, t2, t3, Up, Flat(t0), Flat(t1), Flat(t2), Flat(t3), material);
        var (b0, b1, b2, b3) = (Corner(-l, -w, bottom), Corner(l, -w, bottom), Corner(l, w, bottom), Corner(-l, w, bottom));
        Quad(b0, b1, b2, b3, new double3(0.0, -1.0, 0.0), Flat(b0), Flat(b1), Flat(b2), Flat(b3), material);
    }

    /// A straight beam from one point to another (route metres), square to its length: so wide across (side to side, square to up) and so
    /// deep (the way of up, as near as it can be square to its length); its four sides and its ends, of a material, textured in metres
    /// along it and round it.
    public void Beam(double3 a, double3 b, double3 up, double halfWidth, double halfDepth, float2 material)
    {
        static double3 Cross(double3 p, double3 q) => new(p.Y * q.Z - p.Z * q.Y, p.Z * q.X - p.X * q.Z, p.X * q.Y - p.Y * q.X);
        static double3 Unit(double3 p) => p * (1.0 / Math.Max(Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z), 1e-12));
        var d = b - a;
        var length = Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
        if (length < 1e-6)
            return;
        d = d * (1.0 / length);
        var side = Cross(d, up);
        if (side.X * side.X + side.Y * side.Y + side.Z * side.Z < 1e-9)
            side = Cross(d, new double3(1.0, 0.0, 0.0));
        side = Unit(side);
        var deep = Unit(Cross(side, d));
        var (w, h) = (side * halfWidth, deep * halfDepth);
        double3[] ring = [w + h, w - h, -w - h, -w + h];
        var (around, l) = (0f, (float)length);
        for (var k = 0; k < 4; k++)
        {
            var (p, q) = (ring[k], ring[(k + 1) % 4]);
            var e = q - p;
            var span = (float)Math.Sqrt(e.X * e.X + e.Y * e.Y + e.Z * e.Z);
            Quad(a + p, b + p, b + q, a + q, (p + q) * 0.5, new float2(0f, around), new float2(l, around), new float2(l, around + span), new float2(0f, around + span), material);
            around += span;
        }

        foreach (var (end, out_) in (ReadOnlySpan<(double3, double3)>)[(a, -d), (b, d)])
            Quad(end + ring[0], end + ring[1], end + ring[2], end + ring[3], out_, new float2(0f, 0f), new float2(0f, (float)halfDepth * 2f),
                new float2((float)halfWidth * 2f, (float)halfDepth * 2f), new float2((float)halfWidth * 2f, 0f), material);
    }

    /// A round column standing upright (route metres, eight-sided): its foot's middle, its radius, its bottom's and top's heights;
    /// textured round it and up it, in metres.
    public void Column((double X, double Z) foot, double radius, double bottom, double top, float2 material)
    {
        const int Sides = 8;
        var side = (float)(Math.PI * 2.0 * radius / Sides);
        for (var k = 0; k < Sides; k++)
        {
            var (a0, a1) = (Math.PI * 2.0 * k / Sides, Math.PI * 2.0 * (k + 1) / Sides);
            var (p, q) = ((foot.X + Math.Cos(a0) * radius, foot.Z + Math.Sin(a0) * radius), (foot.X + Math.Cos(a1) * radius, foot.Z + Math.Sin(a1) * radius));
            var out_ = new double3(Math.Cos((a0 + a1) * 0.5), 0.0, Math.Sin((a0 + a1) * 0.5));
            var (u0, u1, v0, v1) = (side * k, side * (k + 1), (float)bottom, (float)top);
            Quad(new double3(p.Item1, bottom, p.Item2), new double3(q.Item1, bottom, q.Item2), new double3(q.Item1, top, q.Item2), new double3(p.Item1, top, p.Item2),
                out_, new float2(u0, v0), new float2(u1, v0), new float2(u1, v1), new float2(u0, v1), material);
        }
    }

    /// A rivet's or bolt's head on a face (route metres): its foot's middle on the face, the face's normal (a unit vector, out of it),
    /// its radius at the face and its height, how many sides round it, and its top's radius as a share of its foot's (a button head's
    /// dome, 1 for a nut, none for a low pyramid); its sides and top, of a material.
    public void Stud(double3 at, double3 normal, double radius, double height, int sides, double topShare, float2 material)
    {
        static double3 Cross(double3 p, double3 q) => new(p.Y * q.Z - p.Z * q.Y, p.Z * q.X - p.X * q.Z, p.X * q.Y - p.Y * q.X);
        static double3 Unit(double3 p) => p * (1.0 / Math.Max(Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z), 1e-12));
        var u = Unit(Cross(normal, Math.Abs(normal.Y) < 0.9 ? Up : new double3(1.0, 0.0, 0.0)));
        var v = Cross(normal, u);
        var top = at + normal * height;
        double3 Ring(double3 middle, double r, int k)
        {
            var angle = Math.PI * 2.0 * k / sides;
            return middle + u * (Math.Cos(angle) * r) + v * (Math.Sin(angle) * r);
        }

        var (rt, size) = (radius * topShare, (float)(radius * 2.0));
        // (No top: a low pyramid, its sides meeting at a point; the cheapest head.)
        if (topShare <= 0.0)
        {
            for (var k = 0; k < sides; k++)
            {
                var (p0, p1) = (Ring(at, radius, k), Ring(at, radius, k + 1));
                Triangle(p0, p1, top, (p0 + p1) * 0.5 - at + normal * radius, new float2(0f, 0f), new float2(size, 0f), new float2(size * 0.5f, size), material);
            }

            return;
        }

        for (var k = 0; k < sides; k++)
        {
            var (p0, p1, q1, q0) = (Ring(at, radius, k), Ring(at, radius, k + 1), Ring(top, rt, k + 1), Ring(top, rt, k));
            Quad(p0, p1, q1, q0, (p0 + p1 + q0 + q1) * 0.25 - (at + top) * 0.5, new float2(0f, 0f), new float2(size, 0f), new float2(size, size), new float2(0f, size), material);
        }

        for (var k = 1; k + 1 < sides; k++)
            Triangle(Ring(top, rt, 0), Ring(top, rt, k), Ring(top, rt, k + 1), normal, new float2(0f, 0f), new float2(size, 0f), new float2(size, size), material);
    }

    /// A model's part placed (in the tile's metres): its origin at foot, its x along xAxis, y up, z along zAxis (a right-handed
    /// frame, so it keeps its own faces and normals); material its paint (nothing for a textured model's).
    public void Place(ModelFile.Shape shape, float3 foot, float3 xAxis, float3 zAxis, float2 material)
    {
        var first = (uint)_vertices.Count;
        for (var k = 0; k < shape.Positions.Length; k++)
        {
            var (p, n) = (shape.Positions[k], shape.Normals[k]);
            var at = foot + xAxis * p.X + new float3(0f, p.Y, 0f) + zAxis * p.Z;
            var normal = xAxis * n.X + new float3(0f, n.Y, 0f) + zAxis * n.Z;
            _vertices.Add(new TrackVertex(at, normal, shape.Uvs[k], material));
        }

        foreach (var index in shape.Indices)
            _indices.Add(first + index);
    }

    private float3 Local(double3 p) => new((float)(p.X - corner.X), (float)p.Y, (float)(p.Z - corner.Z));

    public Mesh? Build() => _indices.Count == 0 ? null : Mesh.Create<TrackVertex>([.. _vertices], TrackVertex.Layout, [.. _indices], later: true, name: "track.structures");

    /// What's built, as arrays (for a mesh made on the main thread from geometry built off it).
    public (TrackVertex[] Vertices, uint[] Indices) Arrays() => ([.. _vertices], [.. _indices]);
}
