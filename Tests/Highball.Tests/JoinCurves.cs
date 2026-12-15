using Highball.World;

namespace Highball.Tests;

/// A join's two curves (as Join lays them, between two straights) made one by Add spirals: no sharper than the sharper of them, kept
/// near where they were, spiralled, and canted on its own once laid.
public static class JoinCurves
{
    public const string Name = "join-curves";

    private static readonly Tile Home = new(500, 216);
    private static readonly double MidX = (Home.I + 0.5) * Tiles.Size, MidZ = -(Home.J + 0.5) * Tiles.Size;

    public static int Check()
    {
        var run = new Run(Name);
        var turn = 35.0 * Math.PI / 180.0;
        var p1 = (X: MidX - 150.0, Z: MidZ);
        var t1 = (X: 1.0, Z: 0.0);
        var pi = (X: p1.X + 300.0, Z: p1.Z);
        var t2 = (X: Math.Cos(turn), Z: Math.Sin(turn));
        var p2 = (X: pi.X + t2.X * 150.0, Z: pi.Z + t2.Z * 150.0);
        var farEnd = (X: p2.X + t2.X * 250.0, Z: p2.Z + t2.Z * 250.0);

        // (Two curves as Join lays them, between two straights, uneven: one end twice as far from where the lines meet as the other.)
        var straightIn = TrackPart.Straight((p1.X - 200.0, p1.Z), p1);
        // (Two curves as Join laid them before it shared the turn out: meeting where both are as far along their ways.)
        var biarc = EqualJoin(p1, t1, p2, t2);
        var join = TrackGeometry.Biarc(p1, t1, p2, t2);
        run.Check(join.Count == 2 && join.All(p => !p.Curve || Math.Sign(p.Sweep) == Math.Sign(biarc[0].Sweep)) &&
                  join.Where(p => p.Curve).Min(p => p.Radius) >= Math.Min(biarc[0].Radius, biarc[1].Radius),
            $"Join now: {string.Join(" and ", join.Select(p => p.Curve ? $"{p.Radius:0} m" : "straight"))}, bending one way, no sharper than {Math.Min(biarc[0].Radius, biarc[1].Radius):0} m");
        var straightOut = TrackPart.Straight(p2, farEnd);
        run.Check(biarc.Count == 2 && Math.Abs(biarc[0].Radius - biarc[1].Radius) > 1.0,
            $"two curves: as a join laid them, {biarc[0].Radius:0} m and {biarc[1].Radius:0} m");
        // (A join on the route, Cajon's segments 6957 and 6958: laid as 9.9° and 2.5° when the two met half way.)
        static (double X, double Z) Way(double degrees) => (Math.Cos(degrees * Math.PI / 180.0), Math.Sin(degrees * Math.PI / 180.0));
        var cajon = TrackGeometry.Biarc((-1950543.04, 284139.57), Way(20.32), (-1950426.42, 284240.97), Way(52.13));
        var cajonSharper = cajon.Where(p => p.Curve).Max(p => TrackGeometry.DegreesOf(p.Radius));
        run.Check(cajonSharper < 9.9 - 1.0,
            $"Cajon's join: {string.Join(" and ", cajon.Select(p => p.Curve ? $"{TrackGeometry.DegreesOf(p.Radius):0.0}°" : "straight"))} (was 9.9° and 2.5°)");

        Func<TrackPart, double> spiral = c => TrackCant.SpiralLength("Main", c.Radius);
        var one = TrackGeometry.OneCurve(straightIn, biarc[0], biarc[1], straightOut, spiral);
        if (!run.Check(one is { Length: 3 }, "two curves: made one between the straights"))
            return Done(run);
        var sharper = Math.Min(biarc[0].Radius, biarc[1].Radius);
        run.Check(one![1].Radius >= sharper - 1e-6, $"two curves: the one {one[1].Radius:0} m, no sharper than the sharper ({sharper:0} m)");
        var (spiralled, inner) = TrackGeometry.WithSpirals([.. one], spiral);
        run.Check(spiralled.Count(p => p.Spiral) == 2 && spiralled.Count(p => p.Curve) == 1,
            $"two curves: spiralled ({string.Join(", ", spiralled.Select(Kind))})");
        Smooth(run, spiralled, straightIn.From, t1, farEnd, t2);
        var old = new List<TrackPart> { straightIn, biarc[0], biarc[1], straightOut };
        var moved = Math.Max(Apart(old, spiralled), Apart(spiralled, old));
        run.Note($"two curves: the spiralled curve {moved:0.00} m off the old at most");

        // (Laid: its curve canted on its own.)
        var folder = Path.Combine(run.Folder, "route");
        Directory.CreateDirectory(folder);
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Begin();
        var laid = network.LayChain((_, _) => 100.0, spiralled, null, null, "Main", inner);
        var curve = spiralled.First(p => p.Curve);
        var cants = laid.Where(s => s.Part.Curve).Select(TrackCant.Of).ToList();
        var auto = TrackCant.Auto(curve.Radius, TrackCant.DesignSpeed("Main", curve.Radius));
        run.Check(cants.Count > 0 && cants.All(c => c > 0.0 && Math.Abs(c - auto) < 1e-6),
            $"laid: its curve canted on its own ({string.Join(", ", cants.Select(c => $"{c:0.0} in"))}; auto {auto:0.0} in)");
        return Done(run);
    }

    private static List<TrackPart> EqualJoin((double X, double Z) p1, (double X, double Z) t1, (double X, double Z) p2, (double X, double Z) t2)
    {
        var (vx, vz) = (p2.X - p1.X, p2.Z - p1.Z);
        var vt = vx * (t1.X + t2.X) + vz * (t1.Z + t2.Z);
        var vv = vx * vx + vz * vz;
        var a = 2.0 * (1.0 - (t1.X * t2.X + t1.Z * t2.Z));
        var d = (-vt + Math.Sqrt(vt * vt + a * vv)) / a;
        var middle = ((p1.X + d * t1.X + p2.X - d * t2.X) * 0.5, (p1.Z + d * t1.Z + p2.Z - d * t2.Z) * 0.5);
        return [TrackGeometry.ArcTo(p1, t1, middle), TrackGeometry.ArcTo(p2, (-t2.X, -t2.Z), middle).Reversed()];
    }

    private static int Done(Run run)
    {
        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static string Kind(TrackPart p) => p.Spiral ? $"spiral {p.SpiralLength:0.0} m" : p.Curve ? $"curve {p.Radius:0} m" : $"straight {p.Length:0.0} m";

    private static double Squared((double X, double Z) a, (double X, double Z) b) => (a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z);

    /// Its parts run on from each other smoothly, from one end along its way to the other along its.
    private static void Smooth(Run run, List<TrackPart> parts, (double X, double Z) p1, (double X, double Z) t1, (double X, double Z) p2,
        (double X, double Z) t2)
    {
        var (gap, bend) = (0.0, 1.0);
        for (var k = 0; k + 1 < parts.Count; k++)
        {
            gap = Math.Max(gap, Math.Sqrt(Squared(parts[k].To, parts[k + 1].From)));
            var (a, b) = (parts[k].EndDirection()!.Value, parts[k + 1].StartDirection()!.Value);
            bend = Math.Min(bend, a.X * b.X + a.Z * b.Z);
        }

        var (s, e) = (parts[0].StartDirection()!.Value, parts[^1].EndDirection()!.Value);
        var ends = Math.Max(Math.Sqrt(Squared(parts[0].From, p1)), Math.Sqrt(Squared(parts[^1].To, p2)));
        var ways = Math.Min(s.X * t1.X + s.Z * t1.Z, e.X * t2.X + e.Z * t2.Z);
        run.Check(gap < 1e-3 && bend > 0.999999 && ends < 1e-3 && ways > 0.999999,
            $"two curves: smooth throughout and onto the straights' far ends (gaps {gap * 1000.0:0.000} mm, ends {ends * 1000.0:0.000} mm, kinks {Math.Acos(Math.Min(bend, 1.0)) * 180.0 / Math.PI:0.0000} deg)");
    }

    /// How far two lines of parts are apart at most: every metre along the first, to the nearest of the second.
    private static double Apart(List<TrackPart> a, List<TrackPart> b) =>
        a.SelectMany(p => Enumerable.Range(0, (int)Math.Ceiling(p.Length) + 1).Select(k => p.At(Math.Min(k / Math.Max(p.Length, 1.0), 1.0))))
            .Max(q => b.Min(p => p.DistanceTo(q)));
}
