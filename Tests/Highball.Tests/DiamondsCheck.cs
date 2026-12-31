using Brutal.Numerics;
using Highball.World;

namespace Highball.Tests;

/// Diamonds measured as they're built, at angles from 10 to 90 degrees, on a curve, and two tracks over one or two: nothing where a wheel's
/// flange runs on any track; every rail's top there for its tread, but for the flangeways (and their heads' rounded corners); its rails held all along by ties or base plates;
/// no two ties in each other; a casting's bolts and fillers there; every face wound the way it's lit. Opens nothing.
public static class DiamondsCheck
{
    public const string Name = "diamonds";
    private const double Half = 0.7175, RailCentre = 0.7548, Flangeway = 0.0476, TieTop = 0.483, Top = TieTop + 0.016 + 0.1857, TieLength = 2.5908, Reach = 45.0;
    private static readonly Tile Home = new(500, 216);

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(run.Folder, "route");
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(Path.Combine(folder, "All"));
        File.WriteAllText(Path.Combine(folder, "Regions.xml"), "<Regions><Region Name=\"All\" Folder=\"All\" /></Regions>");
        File.WriteAllText(Path.Combine(folder, "All", "Region.xml"), "<Region><Outline><Ring>-9e6,-9e6 9e6,-9e6 9e6,9e6 -9e6,9e6 -9e6,-9e6</Ring></Outline></Region>");
        var angles = new[] { 10.0, 14.0, 18.0, 25.0, 35.0, 45.0, 55.0, 60.0, 62.0, 75.0, 90.0, 120.0, 150.0 };
        var cases = angles.Select(a => (Angle: a, Radius: 0.0, Along: 1, Over: 1)).ToList();
        cases.AddRange(new[] { 18.0, 45.0, 90.0 }.SelectMany(a => new[] { (a, 400.0, 1, 1), (a, 0.0, 1, 2), (a, 0.0, 2, 2) }));
        var plans = cases.Select(c => (c, Plan: Laid(folder, c.Angle, c.Radius, c.Along, c.Over))).ToList();
        var notes = new System.Collections.Concurrent.ConcurrentBag<(string What, List<string> Wrong, string Measured)>();
        Parallel.ForEach(plans, new ParallelOptions { MaxDegreeOfParallelism = 6 }, p =>
        {
            var (wrong, measured) = Measure(p.Plan);
            notes.Add(($"{p.c.Angle,3:0} degrees, {(p.c.Radius > 0.0 ? $"R {p.c.Radius:0}" : $"{p.c.Over} over {p.c.Along}")}", wrong, measured));
        });
        foreach (var (what, wrong, measured) in notes.OrderBy(n => n.What))
            run.Check(wrong.Count == 0, $"{what}: {measured}{(wrong.Count > 0 ? " WRONG: " + string.Join("; ", wrong) : "")}");
        run.Check(notes.Count == cases.Count, $"{notes.Count} diamonds measured");
        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static DiamondPlan Laid(string folder, double angle, double radius, int along, int over)
    {
        var (x, z) = ((Home.I + 0.5) * Tiles.Size, -(Home.J + 0.5) * Tiles.Size);
        var (c, s) = (Math.Cos(angle * Math.PI / 180.0), Math.Sin(angle * Math.PI / 180.0));
        const double Apart = 4.6;
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Begin();
        var tracks = new List<TrackPart>();
        for (var k = 0; k < along; k++)
            tracks.Add(TrackPart.Straight((x - Reach, z + k * Apart), (x + Reach, z + k * Apart)));
        for (var k = 0; k < over; k++)
        {
            var (px, pz) = (x - s * k * Apart, z + c * k * Apart);
            if (radius > 0.0)
            {
                // (Curved, its middle at the crossing.)
                var from = Reach / radius;
                (double X, double Z) Turned(double a) => (c * Math.Cos(a) - s * Math.Sin(a), s * Math.Cos(a) + c * Math.Sin(a));
                (double X, double Z) At(double a) => (px + radius * (Turned(a).Z - s), pz + radius * (c - Turned(a).X));
                var (p, q) = (At(-from), At(from));
                tracks.Add(TrackGeometry.ArcTo(p, Turned(-from), q));
            }
            else
                tracks.Add(TrackPart.Straight((px - c * Reach, pz - s * Reach), (px + c * Reach, pz + s * Reach)));
        }

        var laid = tracks.ConvertAll(t => network.LayChain((_, _) => 0.0, [t], null, null, "Main"));
        network.End();
        var pieces = laid.ConvertAll(t => t.ConvertAll(q => new Trackbed.Piece(q.Part, network.ProfileOf(q), Cant: default)));
        var crossings = new List<(int, int, double, double)>();
        for (var a = 0; a < along; a++)
            for (var b = along; b < tracks.Count; b++)
            {
                // (Along the straight across to the other's middle line there, looked for by halving.)
                var (track, other) = (pieces[a][0].Part, pieces[b][0].Part);
                double Beside(double t) => other.At(t).Z - track.At(0.0).Z;
                var (low, high) = (0.0, 1.0);
                for (var k = 0; k < 60; k++)
                    (low, high) = Math.Sign(Beside((low + high) * 0.5)) == Math.Sign(Beside(low)) ? ((low + high) * 0.5, high) : (low, (low + high) * 0.5);
                crossings.Add((a, b, other.At(low).X - track.At(0.0).X, low * other.Length));
            }

        return new DiamondPlan(pieces, crossings);
    }

    private static ((double X, double Z) At, (double X, double Z) Way) On(List<Trackbed.Piece> track, double s)
    {
        var part = track[0].Part;
        var t = Math.Clamp(s / part.Length, 0.0, 1.0);
        return (part.At(t), part.DirectionAt(t));
    }

    private static (List<string> Wrong, string Measured) Measure(DiamondPlan plan)
    {
        var wrong = new List<string>();
        var (x0, z0) = (Home.I * Tiles.Size, -Home.J * Tiles.Size);
        // (As the game has it: its tracks with what the group lays left out.)
        var layout = DiamondMesh.Layout(plan);
        var own = plan.Tracks.Select((t, k) =>
        {
            var length = t[0].Part.Length;
            Trackbed.Clip Clip(double from, double to, float rail) => new(Math.Clamp(from / length, 0.0, 1.0), Math.Clamp(to / length, 0.0, 1.0), rail);
            return t[0] with { Clips = [.. layout.Rails.Where(r => r.Track == k).SelectMany(r => new[] { Clip(r.From, r.To, 1f), Clip(r.From, r.To, -1f) }),
                .. layout.Ties.Where(r => r.Track == k).Select(r => Clip(r.From, r.To, 0f))] };
        }).ToList();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var built = TrackMesh.Build(Home, own, [], [plan], 0.5f);
        var took = watch.Elapsed.TotalMilliseconds;
        var v = built.Vertices;

        // Every triangle, by the half metre squares it's in.
        var cells = new Dictionary<(int, int), List<int>>();
        var (faces, against) = (0, 0);
        for (var i = 0; i < built.Indices.Length; i += 3)
        {
            var (a, b, c) = (v[built.Indices[i]], v[built.Indices[i + 1]], v[built.Indices[i + 2]]);
            var n = Cross(b.Position - a.Position, c.Position - a.Position);
            if (n.X * n.X + n.Y * n.Y + n.Z * n.Z > 1e-12f)
            {
                faces++;
                if (Dot(n, a.Normal) < 0f)
                    against++;
            }

            if (Math.Max(a.Position.Y, Math.Max(b.Position.Y, c.Position.Y)) < TieTop - 0.05)
                continue;
            for (var gx = Cell(Math.Min(a.Position.X, Math.Min(b.Position.X, c.Position.X))); gx <= Cell(Math.Max(a.Position.X, Math.Max(b.Position.X, c.Position.X))); gx++)
                for (var gz = Cell(Math.Min(a.Position.Z, Math.Min(b.Position.Z, c.Position.Z))); gz <= Cell(Math.Max(a.Position.Z, Math.Max(b.Position.Z, c.Position.Z))); gz++)
                {
                    if (!cells.TryGetValue((gx, gz), out var list))
                        cells[(gx, gz)] = list = [];
                    list.Add(i);
                }
        }

        // The highest thing at a place (straight down on it).
        double Highest(double x, double z)
        {
            var (px, pz, best) = (x - x0, z - z0, double.MinValue);
            foreach (var i in cells.GetValueOrDefault((Cell(px), Cell(pz))) ?? [])
            {
                var (a, b, c) = (v[built.Indices[i]].Position, v[built.Indices[i + 1]].Position, v[built.Indices[i + 2]].Position);
                var area = (b.X - a.X) * (double)(c.Z - a.Z) - (c.X - a.X) * (double)(b.Z - a.Z);
                if (Math.Abs(area) < 1e-9)
                    continue;
                var u = ((b.X - px) * (c.Z - pz) - (c.X - px) * (b.Z - pz)) / area;
                var w = ((c.X - px) * (a.Z - pz) - (a.X - px) * (c.Z - pz)) / area;
                if (u >= -1e-6 && w >= -1e-6 && u + w <= 1.0 + 1e-6)
                    best = Math.Max(best, u * a.Y + w * b.Y + (1.0 - u - w) * c.Y);
            }

            return best;
        }

        // Every tie there: its own rectangle.
        var ties = built.Timbers.Sorted.Concat(built.Ties.Sorted).Select(t => (X: t.TopSeed.X + x0, Z: t.TopSeed.Z + z0, Way: t.Direction, Long: TieLength * t.Stretch.X)).ToList();
        bool OnTie(double x, double z, double slack) => ties.Exists(t => Math.Abs((x - t.X) * t.Way.X + (z - t.Z) * t.Way.Y) < 0.115 + slack && Math.Abs((z - t.Z) * t.Way.X - (x - t.X) * t.Way.Y) < t.Long * 0.5 + slack);

        var (fouls, foul, bare, longest, lone, lowest) = (0, "", 0.0, 0.0, "", 1.0);
        for (var k = 0; k < plan.Tracks.Count; k++)
        {
            var at = plan.Crossings.Where(c => c.A == k || c.B == k).Select(c => c.A == k ? c.SA : c.SB).ToList();
            foreach (var side in new[] { -1, 1 })
            {
                var (gap, free) = (0.0, 0.0);
                for (var s = Math.Max(at.Min() - 14.0, 1.0); s < Math.Min(at.Max() + 14.0, 2.0 * Reach - 1.0); s += 0.01)
                {
                    var (p, way) = On(plan.Tracks[k], s);
                    (double X, double Z) Off(double y) => (p.X - way.Z * y, p.Z + way.X * y);

                    // (Where its flange runs, in from its gauge line.)
                    foreach (var inside in new[] { 0.004, 0.02, 0.04 })
                    {
                        var (x, z) = Off(side * (Half - inside));
                        var up = Highest(x, z) - Top;
                        if (up > -0.036)
                        {
                            fouls++;
                            foul = $"track {k} at {s:0.00} m, {inside * 1000:0} mm in, {up * 1000:0} mm up";
                        }
                    }

                    // (Its tread's, the middle of its head.)
                    var (hx, hz) = Off(side * RailCentre);
                    var head = Highest(hx, hz) - Top;
                    lowest = Math.Min(lowest, head);
                    gap = head > -0.003 ? 0.0 : gap + 0.01;
                    bare = Math.Max(bare, gap);
                    if (head > 0.002)
                        wrong.Add($"track {k}'s rail stands {head * 1000:0.0} mm high at {s:0.00} m");

                    // (What holds it: a tie, or a base plate, seen either side of its foot.)
                    var held = OnTie(hx, hz, 0.0) || new[] { 0.09, 0.12 }.Any(o => Off(side * (RailCentre + o)) is var q && Math.Abs(Highest(q.X, q.Z) - (TieTop + 0.013)) < 0.002);
                    free = held ? 0.0 : free + 0.01;
                    if (free > longest)
                        (longest, lone) = (free, $"track {k} at {s:0.00} m");
                }
            }
        }

        // Ties in each other.
        var (over, overs) = (0, "");
        for (var i = 0; i < ties.Count; i++)
            for (var j = 0; j < ties.Count; j++)
                if (i != j && Math.Abs(ties[i].X - ties[j].X) + Math.Abs(ties[i].Z - ties[j].Z) < 8.0)
                    for (var y = -0.5; y <= 0.5; y += 0.05)
                        foreach (var w in new[] { -0.11, 0.11 })
                        {
                            var (t, o) = (ties[i], ties[j]);
                            var (x, z) = (t.X - t.Way.Y * y * t.Long + t.Way.X * w, t.Z + t.Way.X * y * t.Long + t.Way.Y * w);
                            if (Math.Abs((x - o.X) * o.Way.X + (z - o.Z) * o.Way.Y) < 0.105 && Math.Abs((z - o.Z) * o.Way.X - (x - o.X) * o.Way.Y) < o.Long * 0.5 - 0.01)
                            {
                                over++;
                                overs = $"{built.Timbers.Sorted.Length > i} {built.Timbers.Sorted.Length > j}, {t.Long:0.00} and {o.Long:0.00} long, at {x - x0 - 1024:0.0} {z - z0 + 1024:0.0}, ways {t.Way.X:0.00} {o.Way.X:0.00}";
                            }
                        }

        var sin = plan.Crossings.Min(c => On(plan.Tracks[c.A], c.SA).Way is var a && On(plan.Tracks[c.B], c.SB).Way is var b ? Math.Abs(a.X * b.Z - a.Z * b.X) : 1.0);
        var bolts = built.Joints.Sorted.Count(j => j.Shape == -1f);
        if (fouls > 0)
            wrong.Add($"{fouls} places in a flange's way, one {foul}");
        if (bare > (Flangeway + 0.024) / sin + 0.03)
            wrong.Add("a rail's top is missing past its flangeway");
        if (longest > 0.75)
            wrong.Add($"a rail is held by nothing for {longest:0.00} m: {lone}");
        if (over > 0)
            wrong.Add($"{over} places where ties are in each other: {overs}");
        if (against > 0)
            wrong.Add($"{against} of {faces} faces wound against their normals");
        if (bolts < 8 * plan.Crossings.Count)
            wrong.Add($"only {bolts} casting bolts");
        return ([.. wrong.Distinct().Take(6)], $"flangeways {bare * 1000:0} mm along a rail, most between ties {longest:0.00} m, {bolts} casting bolts, {built.Timbers.Sorted.Length} ties, {built.Indices.Length / 3} triangles, built in {took:0.0} ms");
    }

    private static int Cell(double x) => (int)Math.Floor(x * 2.0);

    private static float3 Cross(float3 a, float3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    private static float Dot(float3 a, float3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
}
