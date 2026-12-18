using Brutal.Numerics;

namespace Highball.World;

/// A signal bridge's length. The kit's gantry is an L over two tracks; its arm is let out a bay of its truss at a time, its leg and its
/// arm's end as they are: everything from the arm's end to the cut (Cut, by its posts' side: only straight beams, rails and the
/// walkway cross it) moved out, what crosses lengthened with it, and the bay just past the cut (its post, braces and cross pieces)
/// copied along the gap. What stands on top, over the two tracks, is let out the same at its own cut (TopCut), its railing's posts
/// copied evenly along, and (the three head gantry's) its platform copied for each track between the two.
public static class SignalGantry
{
    /// How long the truss's bay is (metres), and how many its arm can be let out by: enough for eight tracks.
    public const double Bay = 1.475;
    public const int MostBays = 22;

    /// How many tracks a bridge has signals over for it to be a span, a leg at each end (WithSecondLeg), not an L.
    public const int SpanFrom = 4;

    /// Where the gantry's leg starts (the model's x): every piece wholly past it is the leg (its footing, its tower, its ladder and where
    /// the truss meets it).
    private const float LegFrom = 6.2f;

    /// Where the arm's cut, and where what's on top of it is; how high what's on top starts and stands over, how far along it's all
    /// within; the railing's post that's copied, and how far it is to the next; the platform that's copied, and how far it is to the one
    /// at the arm's end; how far apart the tracks are (the model's metres).
    private const float Cut = 3.58f, TopCut = 1.1f, TopFrom = 10.4f, TopOver = 10.565f, TopEnd = 5f, PostFrom = 0.45f, PostTo = 0.7f, PostGap = 1.18f,
        PlatformFrom = 1.37f, PlatformTo = 2.78f, PlatformGap = 4.14f, TrackGap = 4.572f;

    /// How many bays a bridge as long as this has been let out by.
    public static int BaysOf(double span) => Math.Clamp((int)Math.Round((span - SignalMeshes.GantryLength) / Bay), 0, MostBays);

    /// How long a bridge let out by so many bays is.
    public static double SpanOf(int bays) => SignalMeshes.GantryLength + bays * Bay;

    /// A part of the gantry (as the kit has it) with its arm let out by so many bays; tiled, its texture runs on along what's
    /// lengthened (the walkway's grating), not stretched with it (plain steel). platforms: whether the gantry has them.
    public static ModelFile.Shape Lengthened(ModelFile.Shape shape, int bays, bool tiled, bool platforms)
    {
        if (bays <= 0)
            return shape;
        var by = (float)(bays * Bay);
        var positions = shape.Positions.ToList();
        var normals = shape.Normals.ToList();
        var uvs = shape.Uvs.ToList();
        var indices = shape.Indices.ToList();
        foreach (var piece in PiecesOf(shape))
        {
            var vertices = piece.Distinct().ToArray();
            var low = vertices.Select(v => shape.Positions[v]).Aggregate(float3.Min);
            var high = vertices.Select(v => shape.Positions[v]).Aggregate(float3.Max);
            void Copy(float along)
            {
                var at = new Dictionary<uint, uint>();
                foreach (var v in vertices)
                {
                    at[v] = (uint)positions.Count;
                    positions.Add(shape.Positions[v] - new float3(along, 0f, 0f));
                    normals.Add(shape.Normals[v]);
                    uvs.Add(shape.Uvs[v]);
                }

                indices.AddRange(piece.Select(v => at[v]));
            }

            var top = low.Y >= TopFrom && high.Y > TopOver && high.X < TopEnd;
            var cut = top ? TopCut : Cut;
            if (low.X < cut)
            {
                // (How its texture runs along it, from end to end.)
                var (first, last) = (vertices.MinBy(v => shape.Positions[v].X), vertices.MaxBy(v => shape.Positions[v].X));
                var run = tiled && high.X > cut ? (shape.Uvs[last] - shape.Uvs[first]) * (1f / (high.X - low.X)) : default;
                foreach (var v in vertices)
                    if (shape.Positions[v].X < cut)
                    {
                        positions[(int)v] -= new float3(by, 0f, 0f);
                        uvs[(int)v] -= new float2(run.X * by, 0f);
                    }
            }
            else if (!top && high.X < Cut + Bay)
                for (var k = 1; k <= bays; k++)
                    Copy(k * (float)Bay);

            if (top && low.X > PostFrom && high.X < PostTo)
            {
                // (The post itself has gone out with the arm's end: its copies back toward where it was.)
                var posts = Math.Max((int)MathF.Round(by / PostGap), 1);
                for (var k = 1; k <= posts; k++)
                    Copy(by - k * (by + PostGap) / (posts + 1));
            }
            else if (top && platforms && low.X > PlatformFrom && high.X < PlatformTo)
            {
                var between = (int)MathF.Round(by / TrackGap);
                for (var k = 1; k <= between; k++)
                    Copy(k * (by + PlatformGap) / (between + 1));
            }
        }

        return shape with { Positions = [.. positions], Normals = [.. normals], Uvs = [.. uvs], Indices = [.. indices], Open = null };
    }

    /// A part of the gantry (its arm let out by so many bays: Lengthened) with its leg copied to its arm's end, turned to face back
    /// along the arm (mirrored end for end), so the bridge stands on a leg at each end.
    public static ModelFile.Shape WithSecondLeg(ModelFile.Shape shape, int bays)
    {
        // (The leg's pieces, x' = the arm's end + (the gantry's end - x): its outside at the arm's end, as the first's is at its own.)
        var mirror = (float)(SignalMeshes.GantryStart - bays * Bay + SignalMeshes.GantryEnd);
        var positions = shape.Positions.ToList();
        var normals = shape.Normals.ToList();
        var uvs = shape.Uvs.ToList();
        var indices = shape.Indices.ToList();
        foreach (var piece in PiecesOf(shape))
        {
            var vertices = piece.Distinct().ToArray();
            if (vertices.Min(v => shape.Positions[v].X) < LegFrom)
                continue;
            var at = new Dictionary<uint, uint>();
            foreach (var v in vertices)
            {
                at[v] = (uint)positions.Count;
                var p = shape.Positions[v];
                var n = shape.Normals[v];
                positions.Add(new float3(mirror - p.X, p.Y, p.Z));
                normals.Add(new float3(-n.X, n.Y, n.Z));
                uvs.Add(shape.Uvs[v]);
            }

            // (Mirrored, so each triangle's corners the other way round, to face out still.)
            for (var t = 0; t + 2 < piece.Count; t += 3)
                indices.AddRange([at[piece[t]], at[piece[t + 2]], at[piece[t + 1]]]);
        }

        return shape with { Positions = [.. positions], Normals = [.. normals], Uvs = [.. uvs], Indices = [.. indices], Open = null };
    }

    /// A shape's separate pieces (each a beam, a post, a rail), each its triangles' corners: those that share a place (to the
    /// millimetre) are one.
    private static List<List<uint>> PiecesOf(ModelFile.Shape shape)
    {
        var parent = Enumerable.Range(0, shape.Positions.Length).ToArray();
        int Root(int v)
        {
            while (parent[v] != v)
                v = parent[v] = parent[parent[v]];
            return v;
        }

        var at = new Dictionary<(int, int, int), int>();
        for (var v = 0; v < parent.Length; v++)
        {
            var p = shape.Positions[v];
            var key = ((int)MathF.Round(p.X * 1000f), (int)MathF.Round(p.Y * 1000f), (int)MathF.Round(p.Z * 1000f));
            if (!at.TryAdd(key, v))
                parent[Root(v)] = Root(at[key]);
        }

        for (var t = 0; t + 2 < shape.Indices.Length; t += 3)
        {
            parent[Root((int)shape.Indices[t + 1])] = Root((int)shape.Indices[t]);
            parent[Root((int)shape.Indices[t + 2])] = Root((int)shape.Indices[t]);
        }

        var pieces = new Dictionary<int, List<uint>>();
        for (var t = 0; t + 2 < shape.Indices.Length; t += 3)
        {
            var root = Root((int)shape.Indices[t]);
            if (!pieces.TryGetValue(root, out var piece))
                pieces[root] = piece = [];
            piece.AddRange([shape.Indices[t], shape.Indices[t + 1], shape.Indices[t + 2]]);
        }

        return [.. pieces.Values];
    }
}
