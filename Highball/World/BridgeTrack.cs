using System.Runtime.InteropServices;
using System.Text.Json;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Vulkan;

namespace Highball.World;

/// A run of track on a moving bridge, as its model's file has it (its extras' `track`: Tools/Buildings/bascule.py), in metres about where the part
/// that carries it is hung (Part empty: what stands still, in the model's axes): its middle so far Across (x), From one place along (z) To
/// another, its rails' tops at Top. Rails: their ends' feet so much further along than their tops (RakeFrom, RakeTo). Guards: the two guard rails
/// inside a track; brought together to a point at Tip, if it's given, past To. Ties: Count of them evenly from From to To, each Half its
/// length either side, down to Bottom; with Every given, the third of each so many is a long one under all the tracks, and only its plates are
/// this run's (Long: those long ones, of the same count and places). Ring: a rail round the model's middle, Half from it.
public sealed record BridgeRun(string Kind, string Part, float Across, float From, float To, float Top, float RakeFrom = 0f, float RakeTo = 0f, float? Tip = null,
    int Count = 0, float Half = 0f, float Bottom = 0f, int Every = 0);

/// The track one part of a moving bridge carries: its rails and guard rails (vertices, indices); those with a plain block for each tie, to cast
/// shadows; and its ties, plates and guard rails' spikes (TieInstance: a tie's Bed how much deeper than the route's it is), in runs of one
/// kind and shape, each near a middle and within a reach of it.
public sealed record BuiltBridgeTrack(string Part, (TrackVertex[] Vertices, uint[] Indices) Rails, (TrackVertex[] Vertices, uint[] Indices) Casters, TieInstance[] Copies,
    BridgeTrack.Run[] Runs, float Reach);

/// The route's own track on the moving bridges (Plans/MovingBridgeTrack.md): built once for a model, in its parts' axes, from the runs its file gives.
public static class BridgeTrack
{
    public enum Kind { Tie, Plate, Spikes }

    /// So many copies of a kind and shape, near a place.
    public readonly record struct Run(Kind Kind, float Shape, int First, int Count, float3 Middle, float Reach);

    /// How long a stretch's ties are drawn together (metres).
    private const float Stretch = 8f;

    /// A guard rail's middle from its track's (metres), where the two come together at a point, and how far from its tip that is; how far
    /// back from the tip they start to.
    private const float GuardOff = 0.489f, GuardMeet = 0.080f, NoseBack = 0.25f, BendBack = 2.44f;

    /// How far under the rails' tops the ties' are.
    private const float TieDown = TrackMesh.RailHigh + TrackMesh.PlateSeat;

    /// How many of each hundred ties are each worn shape (ties.glb's), and how much a caster's block is inside its tie, clear of its worn top.
    private static readonly int[] Shares = [30, 34, 14, 10, 0, 0, 0, 12];
    private const float Within = 0.012f;

    /// The runs a model's file gives, none if it has its rails modelled or has none.
    public static BridgeRun[] Read(string path)
    {
        using var file = File.OpenRead(path);
        var head = new byte[20];
        file.ReadExactly(head);
        var json = new byte[BitConverter.ToInt32(head, 12)];
        file.ReadExactly(json);
        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty("extras", out var extras) && extras.TryGetProperty("track", out var track)
            ? track.Deserialize<BridgeRun[]>(JsonSerializerOptions.Web) ?? [] : [];
    }

    /// Each part's track built.
    public static BuiltBridgeTrack[] Build(BridgeRun[] runs) => [.. runs.GroupBy(r => r.Part).Select(g => Build(g.Key, [.. g]))];

    private static BuiltBridgeTrack Build(string part, BridgeRun[] runs)
    {
        var (vertices, indices) = (new List<TrackVertex>(), new List<uint>());
        var copies = new List<(Kind Kind, int Cell, TieInstance Copy)>();
        foreach (var run in runs.Where(r => r.Kind == "rails"))
            foreach (var off in (ReadOnlySpan<float>)[-TrackMesh.RailCentre, TrackMesh.RailCentre])
                Rail(vertices, indices, run, run.Across + off, off < 0f);
        foreach (var run in runs.Where(r => r.Kind == "guards"))
            Guards(vertices, indices, run);
        foreach (var run in runs.Where(r => r.Kind == "ring"))
            Ring(vertices, indices, run);

        var (blocks, faces) = (new List<TrackVertex>(vertices), new List<uint>(indices));
        foreach (var run in runs.Where(r => r.Kind is "ties" or "long"))
            for (var k = 0; k < run.Count; k++)
            {
                var z = run.From + (run.To - run.From) * k / Math.Max(run.Count - 1, 1);
                var (top, cell) = (new float3(run.Across, run.Top - TieDown, z), (int)MathF.Floor(z / Stretch));
                var (deep, wide) = (top.Y - run.Bottom, TrackMesh.TieWidth * 0.5f);
                var tie = TieInstance.At(top, (0.0, 1.0), run.Half * 2f / TrackMesh.TieLength);
                var (all, held) = (run.Kind == "long", run.Every > 0 && k % run.Every == 2);
                if (all && !held)
                    continue;
                if (all || !held)
                    copies.Add((Kind.Tie, cell, tie with { Shape = all ? -TrackMesh.ShapeOf(tie.TopSeed.W, TrackMesh.TimberShares) : TrackMesh.ShapeOf(tie.TopSeed.W, Shares), Bed = deep / TrackMesh.TieDepth }));
                foreach (var side in all ? [] : (ReadOnlySpan<float>)[-1f, 1f])
                {
                    // (Its field side out; a guard rail's spikes at its foot, both sides of it, which stands on the tie with no plate.)
                    copies.Add((Kind.Plate, cell, TieInstance.At(top + new float3(side * TrackMesh.RailCentre, 0f, 0f), (0.0, side))));
                    if (runs.Any(g => g.Kind == "guards" && g.Across == run.Across && z > MathF.Min(g.From, g.To) + 0.1f && z < MathF.Max(g.From, g.To) - 0.1f))
                        foreach (var way in (ReadOnlySpan<double>)[-1.0, 1.0])
                            copies.Add((Kind.Spikes, cell, TieInstance.At(top + new float3(side * GuardOff, -TrackMesh.PlateSeat, 0f), (0.0, way)) with { Shape = -2f }));
                }

                if (held && !all)
                    continue;
                // (Its underside, which the route's ties, down in their ballast, haven't.)
                Under(vertices, indices, run.Across - run.Half, run.Across + run.Half, z - wide, z + wide, run.Bottom, tie.TopSeed.W);
                float3[] Ring(float x) => [new(x, run.Bottom, z - wide + Within), new(x, run.Bottom, z + wide - Within), new(x, top.Y - Within, z + wide - Within), new(x, top.Y - Within, z - wide + Within)];
                TrackMesh.Loft(blocks, faces, [Ring(run.Across - run.Half + Within), Ring(run.Across + run.Half - Within)], 1f);
            }

        var (sorted, ranges) = (new List<TieInstance>(), new List<Run>());
        foreach (var g in copies.GroupBy(c => (c.Kind, c.Cell, c.Copy.Shape)).OrderBy(g => g.Key.Kind).ThenBy(g => g.Key.Cell))
        {
            var (min, max) = (new float3(float.MaxValue), new float3(float.MinValue));
            foreach (var (_, _, c) in g)
                (min, max) = (new float3(MathF.Min(min.X, c.TopSeed.X), MathF.Min(min.Y, c.TopSeed.Y), MathF.Min(min.Z, c.TopSeed.Z)),
                    new float3(MathF.Max(max.X, c.TopSeed.X), MathF.Max(max.Y, c.TopSeed.Y), MathF.Max(max.Z, c.TopSeed.Z)));
            ranges.Add(new Run(g.Key.Kind, g.Key.Shape, sorted.Count, g.Count(), (min + max) * 0.5f, Length(max - min) * 0.5f + (g.Key.Kind == Kind.Tie ? g.Max(c => c.Copy.Stretch.X) * TrackMesh.TieLength * 0.5f : 0.25f)));
            sorted.AddRange(g.Select(c => c.Copy));
        }

        return new BuiltBridgeTrack(part, ([.. vertices], [.. indices]), ([.. blocks], [.. faces]), [.. sorted], [.. ranges], blocks.Count == 0 ? 0f : blocks.Max(v => Length(v.Position)));
    }

    private static float Length(float3 v) => MathF.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

    /// A running rail, its ends cut to their rake and bare steel.
    private static void Rail(List<TrackVertex> vertices, List<uint> indices, BridgeRun run, float x, bool right)
    {
        var first = vertices.Count;
        // (Along +z its right's toward -x.)
        var side = new float3(-1f, 0f, 0f);
        TrackMesh.ExtrudeRail(vertices, indices, [(new float3(x, run.Top - TrackMesh.RailHigh, run.From), side, run.From, 1f, 0f, 1f), (new float3(x, run.Top - TrackMesh.RailHigh, run.To), side, run.To, 1f, 0f, 1f)]);
        foreach (ref var v in CollectionsMarshal.AsSpan(vertices)[first..])
        {
            var end = MathF.Abs(v.Position.Z - run.From) < 1e-4f;
            v.Position.Z += (end ? run.RakeFrom : run.RakeTo) * (run.Top - v.Position.Y) / TrackMesh.RailHigh;
            if (MathF.Abs(v.Normal.Z) > 0.9f)
                (v.Uv.Y, v.Material.X) = (TrackMesh.RailTopMiddle, RailHead);
            else if (right && v.Material.X < RailHead)
                v.Material.X += TrackMesh.RightRail;
        }
    }

    /// A turntable's rail round its pit, polished by the bridge's wheels.
    private static void Ring(List<TrackVertex> vertices, List<uint> indices, BridgeRun run)
    {
        const int Steps = 96;
        TrackMesh.ExtrudeRail(vertices, indices, [.. Enumerable.Range(0, Steps + 1).Select(k =>
        {
            var (sin, cos) = MathF.SinCos(MathF.Tau * (k % Steps) / Steps);
            return (new float3(run.Half * cos, run.Top - TrackMesh.RailHigh, run.Half * sin), new float3(-cos, 0f, -sin), run.Half * MathF.Tau * k / Steps, 1f, 0f, 1f);
        })]);
    }

    /// track.frag's RailHead.
    private const float RailHead = 4f;

    /// A track's two guard rails, dull all round, and the point they come to.
    private static void Guards(List<TrackVertex> vertices, List<uint> indices, BridgeRun run)
    {
        const float Slack = 0.001f;
        var (way, foot) = (run.To > run.From ? 1f : -1f, run.Top - TieDown + Slack);
        var places = new List<(float Off, float Z)> { (GuardOff, run.From), (GuardOff, run.Tip is { } far ? far - way * BendBack : run.To) };
        if (run.Tip is { } tip)
        {
            // (Bent in over the first quarter, then straight to the point.)
            const int Steps = 12;
            const float Bend = 0.25f;
            for (var k = 1; k <= Steps; k++)
            {
                var s = k / (float)Steps;
                var on = (s < Bend ? s * s / (2f * Bend) : s - Bend * 0.5f) / (1f - Bend * 0.5f);
                places.Add((GuardOff + (GuardMeet - GuardOff) * on, tip - way * (BendBack - (BendBack - NoseBack) * s)));
            }

            float3[] Ring(float back, float wide, float top)
            {
                var (z, x, bevel) = (tip - way * back, run.Across, MathF.Min(0.022f, wide * 0.5f));
                var (low, high) = (run.Top - TieDown - 0.006f, run.Top - top);
                return [new(x - wide, low, z), new(x + wide, low, z), new(x + wide, high - bevel, z), new(x + wide - bevel, high, z), new(x - wide + bevel, high, z), new(x - wide, high - bevel, z)];
            }

            TrackMesh.Loft(vertices, indices, [Ring(0.52f, 0.158f, 0.010f), Ring(0.24f, 0.128f, 0.010f), Ring(0.08f, 0.080f, 0.052f), Ring(0f, 0.036f, 0.130f)], 2f);
        }

        foreach (var side in (ReadOnlySpan<float>)[-1f, 1f])
        {
            var rings = new List<(float3, float3, float, float, float, float)>();
            for (var k = 0; k < places.Count; k++)
            {
                var (a, b) = (places[Math.Max(k - 1, 0)], places[Math.Min(k + 1, places.Count - 1)]);
                var (dx, dz) = ((b.Off - a.Off) * side, b.Z - a.Z);
                var l = MathF.Sqrt(dx * dx + dz * dz);
                rings.Add((new float3(run.Across + places[k].Off * side, foot, places[k].Z), new float3(-dz / l, 0f, dx / l), places[k].Z, 1f, 0f, 1f));
            }

            // (Nothing runs on them: the shine moved off their tops.)
            TrackMesh.ExtrudeRail(vertices, indices, rings, run: [.. rings.Select(_ => 0.08f)]);
        }
    }

    private static void Under(List<TrackVertex> vertices, List<uint> indices, float x0, float x1, float z0, float z1, float y, float seed)
    {
        var first = (uint)vertices.Count;
        foreach (var (x, z) in (ReadOnlySpan<(float, float)>)[(x0, z0), (x1, z0), (x1, z1), (x0, z1)])
            vertices.Add(new TrackVertex(new float3(x, y, z), new float3(0f, -1f, 0f), new float2(x, z), new float2(1f, seed)));
        TrackMesh.Quad(vertices, indices, first, first + 1, first + 2, first + 3);
    }
}

/// A part's track on the GPU.
public sealed class BridgeTrackPart(BuiltBridgeTrack built, MovingPart? on) : IDisposable
{
    /// The part it's on (null: what stands still).
    public MovingPart? On { get; } = on;
    public float Reach { get; } = built.Reach;
    public BridgeTrack.Run[] Runs { get; } = built.Runs;
    public Mesh Rails { get; } = Mesh.Create<TrackVertex>(built.Rails.Vertices, TrackVertex.Layout, built.Rails.Indices, later: true, name: "bridge.rails");
    public Mesh Casters { get; } = Mesh.Create<TrackVertex>(built.Casters.Vertices, TrackVertex.Layout, built.Casters.Indices, later: true, name: "bridge.casters");
    public BufferEx? Copies { get; } = built.Copies.Length > 0 ? Buffers.UploadLater(MemoryMarshal.AsBytes(built.Copies.AsSpan()), VkBufferUsageFlags.VertexBufferBit, "bridge.ties") : null;

    public void Dispose()
    {
        Rails.Dispose();
        Casters.Dispose();
        if (Copies is { } copies)
            Gpu.Defer(copies.Dispose);
    }
}
