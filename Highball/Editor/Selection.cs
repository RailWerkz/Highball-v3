using Highball.World;
using RailWerkz.Vulkan;

namespace Highball.Editor;

/// The picked line's tint: a see-through green sheet on each finished line it became, lying a hair over its ballast's top (or its
/// road's surface) and as wide as it, so the ties and rails standing on the ballast cover it and only the ballast shows green.
public static class Selection
{
    private static readonly float4 Tint = new(0.2f, 1f, 0.45f, 0.5f);

    /// The ballast's top over the line's height (NetworkLine.BallastHeight), and a hair more so it isn't lost in it.
    private const float BallastTop = NetworkLine.BallastHeight + 0.006f;

    public static SelectionMesh? Build(TrackStore store, long way, bool rail)
    {
        var shapes = store.LinesOf(way).Select(store.Line).OfType<TrackStore.LineShape>().Where(s => s.Points.Length >= 6).ToList();
        if (shapes.Count == 0)
            return null;

        var (ox, oz) = (shapes[0].OriginX, shapes[0].OriginZ);
        var lift = rail ? BallastTop : 0.03f;
        var vertices = new List<EditorVertex>();
        var indices = new List<uint>();
        var up = new float3(0f, 1f, 0f);
        foreach (var shape in shapes)
        {
            var (dx, dz) = ((float)(shape.OriginX - ox), (float)(shape.OriginZ - oz));
            var p = shape.Points;
            var n = p.Length / 3;
            var half = shape.HalfWidth;
            for (var i = 0; i < n; i++)
            {
                // Across the line: square to the way it runs here (from its neighbours).
                var (a, b) = (Math.Max(i - 1, 0), Math.Min(i + 1, n - 1));
                var (ax, az) = (p[b * 3] - p[a * 3], p[b * 3 + 1] - p[a * 3 + 1]);
                var length = MathF.Max(MathF.Sqrt(ax * ax + az * az), 1e-4f);
                var side = new float3(-az / length * half, 0f, ax / length * half);
                var centre = new float3(p[i * 3] + dx, p[i * 3 + 2] + lift, p[i * 3 + 1] + dz);
                var at = (uint)vertices.Count;
                vertices.Add(new EditorVertex(centre - side, up, Tint));
                vertices.Add(new EditorVertex(centre + side, up, Tint));
                if (i > 0)
                    indices.AddRange([at - 2, at - 1, at, at, at - 1, at + 1]);
            }
        }

        return new SelectionMesh(Mesh.Create<EditorVertex>(vertices.ToArray(), EditorVertex.Layout, indices.ToArray()), ox, oz);
    }
}
