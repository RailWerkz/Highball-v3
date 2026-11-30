namespace Highball.World;

/// A triangle of a model as a window's picture shows it: its corners across and up the picture, their texture places, and the image (its
/// ModelPreviews' number, or -1 for none) and colour it's drawn in.
public readonly record struct PreviewTriangle(int Image, float4 Colour, float2 A, float2 B, float2 C, float2 UvA, float2 UvB, float2 UvC);

/// A model as a window's picture shows it: its triangles that face the eye, farthest first; and the part of it the picture's framed on.
public sealed record Preview(PreviewTriangle[] Triangles, float2 Min, float2 Max);

/// Models' pictures for a tool's window (the signs'), drawn from their triangles (no rendering): each seen from its own +z, the faces
/// looking at the eye kept, farthest first; and the images they're drawn with, each by number, the first time it's seen.
public sealed class ModelPreviews
{
    private readonly List<byte[]> _images = [];
    private readonly Dictionary<byte[], int> _numbers = new(ReferenceEqualityComparer.Instance);

    /// The images the pictures are drawn with (their files' bytes), by number.
    public IReadOnlyList<byte[]> Images => _images;

    /// A model's picture: seen from its +z, framed on frame (across and up it), else on all of it; null where nothing faces the eye.
    public Preview? Of(List<(ModelFile.Shape Shape, ModelFile.Look Look)> looks, (float2 Min, float2 Max)? frame = null)
    {
        var triangles = new List<(float Depth, PreviewTriangle Triangle)>();
        foreach (var (shape, look) in looks)
        {
            var image = -1;
            if (look.Image is { } bytes && !_numbers.TryGetValue(bytes, out image))
            {
                _numbers[bytes] = image = _images.Count;
                _images.Add(bytes);
            }

            var (p, n, uv) = (shape.Positions, shape.Normals, shape.Uvs);
            for (var k = 0; k + 2 < shape.Indices.Length; k += 3)
            {
                var (a, b, c) = ((int)shape.Indices[k], (int)shape.Indices[k + 1], (int)shape.Indices[k + 2]);
                if (n[a].Z + n[b].Z + n[c].Z < 0.6f)
                    continue;
                var (pa, pb, pc) = (p[a], p[b], p[c]);
                triangles.Add(((pa.Z + pb.Z + pc.Z) / 3f, new PreviewTriangle(image, look.Colour, new float2(pa.X, pa.Y), new float2(pb.X, pb.Y),
                    new float2(pc.X, pc.Y), uv[a], uv[b], uv[c])));
            }
        }

        if (triangles.Count == 0)
            return null;
        var ordered = triangles.OrderBy(t => t.Depth).Select(t => t.Triangle).ToArray();
        var (min, max) = frame ?? Bounds(ordered);
        return new Preview(ordered, min, max);
    }

    /// The least and most corners of triangles.
    private static (float2 Min, float2 Max) Bounds(PreviewTriangle[] triangles)
    {
        var (min, max) = (new float2(float.MaxValue, float.MaxValue), new float2(float.MinValue, float.MinValue));
        foreach (var t in triangles)
            foreach (var p in (ReadOnlySpan<float2>)[t.A, t.B, t.C])
                (min, max) = (new float2(MathF.Min(min.X, p.X), MathF.Min(min.Y, p.Y)), new float2(MathF.Max(max.X, p.X), MathF.Max(max.Y, p.Y)));
        return (min, max);
    }
}
