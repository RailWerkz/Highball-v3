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
        var lines = store.LinesOf(way).Select(store.Line).OfType<TrackPrint.Line>().Where(l => l.Count >= 2).ToList();
        if (lines.Count == 0)
            return null;

        var (ox, oz) = (lines[0].X[0], lines[0].Z[0]);
        var lift = rail ? BallastTop : 0.03f;
        var vertices = new List<EditorVertex>();
        var indices = new List<uint>();
        var up = new float3(0f, 1f, 0f);
        foreach (var line in lines)
        {
            var n = line.Count;
            var half = line.Half;
            for (var i = 0; i < n; i++)
            {
                // Across the line: square to the way it runs here (from its neighbours).
                var (a, b) = (Math.Max(i - 1, 0), Math.Min(i + 1, n - 1));
                var (ax, az) = ((float)(line.X[b] - line.X[a]), (float)(line.Z[b] - line.Z[a]));
                var length = MathF.Max(MathF.Sqrt(ax * ax + az * az), 1e-4f);
                var side = new float3(-az / length * half, 0f, ax / length * half);
                var centre = new float3((float)(line.X[i] - ox), line.Y[i] + lift, (float)(line.Z[i] - oz));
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
