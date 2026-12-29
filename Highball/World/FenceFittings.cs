using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The small parts of a chain link fence, each drawn as copies of one mesh (FenceFittings): a line post's cap and the sleeve on it the top
/// rail runs through; an end or corner post's cap; the cups rails end in and the bands that hold those; the bar an end of the mesh is
/// held by, and the bands that hold that; a gate's frame's corners, its hinges' two halves, the latch between its leaves (or on its post),
/// and the rod that holds one to the ground, with its handle and guides; the arm barbed wire's strung on; and the ties that hold the mesh to a post
/// and to a rail.
public enum FenceFitting { LineCap, Sleeve, EndCap, EndCup, EndBand, Corner, PostHinge, LeafHinge, Latch, DropRod, RodHandle, RodGuide, BarbArm, Bar, BarBand, PostTie, RailTie }

/// A copy of a fitting: where it is (its tile's metres); the way it's turned to; which side of that the mesh is on (1: its left);
/// and how tall it is, for those made a metre tall.
[StructLayout(LayoutKind.Sequential)]
public readonly struct FenceCopy(float3 at, float side, float3 way, float tall)
{
    public readonly float4 AtSide = new(at.X, at.Y, at.Z, side);
    public readonly float4 WayTall = new(way.X, way.Y, way.Z, tall);

    public static readonly VertexAttribute[] Layout = [new(4, 4, 0), new(5, 4, 16)];
}

/// The fittings' shapes, made here once: x the way they're turned to, y up, z to the mesh (fence_fitting.vert).
public static class FenceFittings
{
    /// How thick the pipes they go on are (outside, inches): each kind's made for each of them.
    private static readonly double[] Pipes = [1.66, 1.9, 2.375, 2.875, 3.5, 4.0, 6.625, 8.625];

    /// How many sizes of fence there are (FenceSize.Step), those from the bar on made for each of them: what's between the mesh and the pipe.
    private const int Steps = 3;

    /// How many there are, of every kind for every pipe (and size of fence), a kind after another; the first of the ties.
    public static readonly int Kinds = First(FenceFitting.RailTie + 1), Ties = First(FenceFitting.PostTie);

    private static int First(FenceFitting kind) => (Math.Min((int)kind, (int)FenceFitting.Bar) + Math.Max(kind - FenceFitting.Bar, 0) * Steps) * Pipes.Length;

    /// Which one a kind on a pipe of a radius, on a size of fence, is; and what kind one is.
    public static int Of(FenceFitting kind, double radius, int step = 0) =>
        First(kind) + (kind < FenceFitting.Bar ? 0 : step * Pipes.Length) + Array.FindIndex(Pipes, p => Math.Abs(p * FenceLine.Inch * 0.5 - radius) < 1e-5);
    public static FenceFitting KindOf(int which) => Enum.GetValues<FenceFitting>().Last(k => First(k) <= which);

    private const double Mm = 0.001;

    /// How far along from a post's middle the bar holding the mesh's end is; the mesh's wire's radius.
    private const double Wire = FenceLine.WireRadius;
    public static double BarAlong(double post) => post + 13.5 * Mm;

    /// How far off its upright's back a gate's rod slides.
    private const double RodOff = 9.0 * Mm;

    /// Its bar: 3/16 by 3/4 in. Its bands and the rails' (their height; how thick).
    private const double BarThick = 3.0 / 16.0 * FenceLine.Inch, BarWide = 0.75 * FenceLine.Inch, BandHigh = 0.875 * FenceLine.Inch, BandThick = 2.0 * Mm;

    /// Every fitting's shape in one mesh, and where each one's indices are in it.
    public static (Mesh Mesh, (int First, int Count)[] Ranges) Create()
    {
        var (parts, ranges) = (new FenceParts((0.0, 0.0)), new (int, int)[Kinds]);
        for (var kind = 0; kind < Kinds; kind++)
        {
            var first = parts.IndexCount;
            Shape(parts, KindOf(kind), Pipes[kind % Pipes.Length] * FenceLine.Inch * 0.5, FenceSize.OffOf((kind - First(KindOf(kind))) / Pipes.Length));
            ranges[kind] = (first, parts.IndexCount - first);
        }

        return (Mesh.Create<TrackVertex>(parts.Vertices(), TrackVertex.Layout, parts.Indices(), later: true, name: "fence.fittings"), ranges);
    }

    private static void Shape(FenceParts parts, FenceFitting kind, double pipe, double off)
    {
        const double Rail = FenceLine.RailRadius, Frame = GateLine.Frame;
        var (along, up) = (new float3(1f, 0f, 0f), new float3(0f, 1f, 0f));
        switch (kind)
        {
            // (About the rail's middle: a cup on the post, drawn in under the sleeve.)
            case FenceFitting.LineCap:
                parts.Turned(default, up, [(pipe - Mm, -Rail - 0.035), (pipe + 1.5 * Mm, -Rail - 0.035), (pipe + 1.5 * Mm, -Rail), (Rail * 0.8, -Rail * 0.4)], pipe, false);
                break;
            case FenceFitting.Sleeve:
                parts.Turned(default, along, [(Rail - Mm, -0.019), (Rail + 2.5 * Mm, -0.019), (Rail + 2.5 * Mm, 0.019), (Rail - Mm, 0.019)], pipe, false);
                break;
            // (About the post's top.)
            case FenceFitting.EndCap:
                parts.Turned(default, up, [(pipe - Mm, -0.032), (pipe + 2.0 * Mm, -0.032), (pipe + 2.0 * Mm, 0.002)], pipe, false);
                parts.Turned(default, up, [.. Enumerable.Range(0, 5).Select(k => Math.SinCos(Math.PI * 0.5 * k / 4)).Select(a => ((pipe + 2.0 * Mm) * a.Cos, 0.002 + pipe * 0.6 * a.Sin))], pipe, true);
                break;
            // (About the rail's middle where it meets the post's.)
            case FenceFitting.EndCup:
                parts.Turned(default, along, [(Rail + 3.0 * Mm, pipe - 0.012), (Rail + 3.0 * Mm, pipe + 0.040), (Rail - Mm, pipe + 0.040)], pipe, false);
                break;
            case FenceFitting.EndBand:
                Band(0.0125);
                break;
            // (About its foot, a metre tall.)
            case FenceFitting.Bar:
                parts.Box(new double3(BarAlong(pipe) - BarWide * 0.5, 0.0, off - BarThick * 0.5), new double3(BarAlong(pipe) + BarWide * 0.5, 1.0, off + BarThick * 0.5), pipe);
                break;
            // (Round the post, its two ends either side of the bar, and the bolt through them past it.)
            case FenceFitting.BarBand:
                Band(BandHigh * 0.5);
                var bolt = BarAlong(pipe) + BarWide * 0.5 + 6.0 * Mm;
                foreach (var side in new[] { -1.0, 1.0 })
                {
                    var middle = off + side * (BarThick * 0.5 + 1.3 * Mm);
                    parts.Box(new double3(0.004, -BandHigh * 0.5, middle - 1.5 * Mm), new double3(bolt + 9.0 * Mm, BandHigh * 0.5, middle + 1.5 * Mm), pipe);
                }

                var bolted = BarThick * 0.5 + 8.0 * Mm;
                parts.Turned(new double3(bolt, 0.0, off), new float3(0f, 0f, 1f), [(0.0, -bolted), (6.5 * Mm, -bolted), (6.5 * Mm, bolted), (0.0, bolted)], pipe, false);
                break;
            // (A gate's frame's: a round elbow, the pipe's own size.)
            case FenceFitting.Corner:
                parts.Turned(default, up, [.. Enumerable.Range(0, 9).Select(k => Math.SinCos(Math.PI * (k / 8.0 - 0.5))).Select(a => (Math.Max(pipe * a.Cos, 0.0), pipe * a.Sin))], pipe, true);
                break;
            // (Round the gate's post: a lug out to where the hinge turns, and the pin on it.)
            case FenceFitting.PostHinge:
                Band(0.019);
                var pin = pipe + GateLine.HingeGap * 0.5;
                parts.Box(new double3(pipe - 2.0 * Mm, -0.019, -0.013), new double3(pin + 0.013, -0.007, 0.013), pipe);
                parts.Turned(new double3(pin, 0.0, 0.0), up, [(7.0 * Mm, -0.010), (7.0 * Mm, 0.032), (0.0, 0.034)], pipe, false);
                break;
            // (Round the leaf's first upright: a lug out to the eye that sits on that pin.)
            case FenceFitting.LeafHinge:
                Band(0.0145);
                var eye = pipe + GateLine.HingeGap * 0.5;
                parts.Box(new double3(pipe - 2.0 * Mm, -0.006, -0.010), new double3(eye - 5.0 * Mm, 0.0135, 0.010), pipe);
                parts.Turned(new double3(eye, 0.0, 0.0), up, [(5.0 * Mm, -0.007), (13.0 * Mm, -0.007), (13.0 * Mm, 0.022), (5.0 * Mm, 0.022)], pipe, false);
                break;
            // (Round the leaf's last upright; a bar from it across the back of the pipe it shuts against, turned in past that, with a grip.)
            case FenceFitting.Latch:
                parts.Turned(default, up, [(Frame - Mm, -0.019), (Frame + BandThick, -0.019), (Frame + BandThick, 0.019), (Frame - Mm, 0.019)], pipe, false);
                var (back, past) = (-(Math.Max(pipe, Frame) + 1.0 * Mm), Frame + GateLine.LatchGap + pipe * 2.0);
                parts.Box(new double3(-0.016, -0.012, back - 3.0 * Mm), new double3(0.016, 0.012, -Frame + 3.0 * Mm), pipe);
                parts.Box(new double3(-0.045, -0.016, back - 9.5 * Mm), new double3(past + 0.012, 0.016, back - 1.5 * Mm), pipe);
                parts.Box(new double3(past + 0.004, -0.0155, back - 2.0 * Mm), new double3(past + 0.0115, 0.0155, -0.004), pipe);
                parts.Box(new double3(-0.044, 0.010, back - 9.0 * Mm), new double3(-0.018, 0.085, back - 2.0 * Mm), pipe);
                break;
            // (Beside the other leaf's last upright: a half inch rod a metre tall from its foot, its grip, and a guide it slides in.)
            case FenceFitting.DropRod:
                parts.Turned(new double3(0.0, 0.0, -pipe - RodOff), up, [(0.0, 0.0), (6.35 * Mm, 0.0), (6.35 * Mm, 1.0), (0.0, 1.0)], pipe, false);
                break;
            case FenceFitting.RodHandle:
                parts.Box(new double3(-0.006, -0.014, -pipe - RodOff - 0.055), new double3(0.006, -0.002, -pipe - RodOff + 0.004), pipe);
                break;
            case FenceFitting.RodGuide:
                Band(0.0125);
                parts.Turned(new double3(0.0, 0.0, -pipe - RodOff), up, [(6.0 * Mm, -0.0135), (9.5 * Mm, -0.0135), (9.5 * Mm, 0.0135), (6.0 * Mm, 0.0135)], pipe, false);
                break;
            // (From the top rail's middle, up and out to past the last strand: which run through its face.)
            case FenceFitting.BarbArm:
                var past_ = FenceLine.Strands[^1] + 0.015;
                parts.Channel(default, new double3(0.0, past_, past_), 0.034, 0.018, 2.5 * Mm, 0.012, pipe);
                break;
            // (Wire once round: tight on the pipe, and out over the front of the mesh's wires.)
            case FenceFitting.PostTie:
                Tie(up);
                break;
            case FenceFitting.RailTie:
                Tie(along);
                break;
        }

        void Band(double half) =>
            parts.Turned(default, up, [(pipe - Mm, -half), (pipe + BandThick, -half), (pipe + BandThick, half), (pipe - Mm, half)], pipe, false);

        void Tie(float3 axis)
        {
            const int Round = 14;
            var (tight, front, wide) = (pipe + Wire * 0.8, off + Wire * 1.8, 2.0 * Mm);
            var from = Math.Atan2(wide, front) + Math.Acos(Math.Min(tight / Math.Sqrt(wide * wide + front * front), 1.0));
            var path = new List<(double Across, double Out)> { (wide, front) };
            for (var k = 0; k <= Round; k++)
                if (Math.SinCos(from + (Math.Tau - from * 2.0) * k / Round) is var a)
                    path.Add((a.Sin * tight, a.Cos * tight));
            path.Add((-wide, front));
            parts.Tie(axis, path, Wire);
        }
    }
}

/// A piece of fence's fittings put together: each kind's copies.
internal sealed class FenceCopies((double X, double Z) corner)
{
    private readonly List<FenceCopy>[] _kinds = [.. Enumerable.Range(0, FenceFittings.Kinds).Select(_ => new List<FenceCopy>())];

    public void Add(FenceFitting kind, double pipe, double3 at, double3 way, double side, double tall = 1.0, int step = 0)
    {
        var length = Math.Max(Math.Sqrt(way.X * way.X + way.Y * way.Y + way.Z * way.Z), 1e-9);
        _kinds[FenceFittings.Of(kind, pipe, step)].Add(new FenceCopy(new float3((float)(at.X - corner.X), (float)at.Y, (float)(at.Z - corner.Z)), (float)side,
            new float3((float)(way.X / length), (float)(way.Y / length), (float)(way.Z / length)), (float)tall));
    }

    public FenceCopies Copy()
    {
        var copy = new FenceCopies(corner);
        for (var kind = 0; kind < _kinds.Length; kind++)
            copy._kinds[kind].AddRange(_kinds[kind]);
        return copy;
    }

    /// All of them, a kind after another; and which kinds there are, with how many of each.
    public (FenceCopy[] Copies, (int Kind, int Count)[] Counts) All() =>
        ([.. _kinds.SelectMany(k => k)], [.. _kinds.Select((k, n) => (n, k.Count)).Where(k => k.Count > 0)]);
}
