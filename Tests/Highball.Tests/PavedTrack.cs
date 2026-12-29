using Brutal.Numerics;
using Highball.World;

namespace Highball.Tests;

/// Paved track, on an empty route of its own with made-up ground: a straight and a curve paved, graded with their rails level with the
/// ground and the track either side climbing back to its own height; saved, read back, split, joined, undone and redone; the ground under and beside it;
/// its strip drawn; and a surface it runs through cut round it with no gap, overlap or crack.
public static class PavedTrack
{
    public const string Name = "paved-track";

    private static readonly Tile Home = new(500, 216);
    private static readonly double MidX = (Home.I + 0.5) * Tiles.Size, MidZ = -(Home.J + 0.5) * Tiles.Size;

    public static int Check()
    {
        var run = new Run(Name);
        try
        {
            Kept(run);
            Heights(run, "flat", (_, _) => 100.0);
            Heights(run, "slope", (x, z) => 100.0 + (x - MidX) * 0.006 + (z - MidZ) * 0.02);
            Heights(run, "bumps", (x, z) => 100.0 + 0.08 * Math.Sin(x * 0.9) * Math.Cos(z * 0.7));
            Beside(run);
            Drawn(run);
            Dirt(run);
            Surfaces(run);
        }
        catch (Exception e)
        {
            run.Fail($"Threw: {e}");
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static TrackNetwork Fresh(Run run, string name)
    {
        var folder = Path.Combine(run.Folder, name);
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(Path.Combine(folder, "All"));
        File.WriteAllText(Path.Combine(folder, "Regions.xml"), "<Regions><Region Name=\"All\" Folder=\"All\" /></Regions>");
        File.WriteAllText(Path.Combine(folder, "All", "Region.xml"), "<Region><Outline><Ring>-9e6,-9e6 9e6,-9e6 9e6,9e6 -9e6,9e6 -9e6,-9e6</Ring></Outline></Region>");
        return new TrackNetwork(folder, Regions.Load(folder));
    }

    /// 400 m of straight, a paved straight (100 m) and curve (120 m, 200 m radius), and 400 m straight on from it.
    private static (List<TrackSegment> Before, List<TrackSegment> Paved, List<TrackSegment> After) Lay(TrackNetwork network, Func<double, double, double> ground, bool pave = true)
    {
        (double X, double Z) a = (MidX - 420.0, MidZ), b = (MidX - 20.0, MidZ), c = (MidX + 80.0, MidZ);
        const double radius = 200.0, turn = 0.6;
        (double X, double Z) d = (c.X + radius * Math.Sin(turn), c.Z + radius * (1.0 - Math.Cos(turn)));
        (double X, double Z) e = (d.X + 400.0 * Math.Cos(turn), d.Z + 400.0 * Math.Sin(turn));
        network.Begin();
        var before = network.LayChain(ground, [TrackPart.Straight(a, b)], null, null, "Industry");
        var curve = TrackGeometry.ArcTo(c, (1.0, 0.0), d);
        var paved = network.LayChain(ground, [TrackPart.Straight(b, c), curve], before[^1].To, null, "Industry");
        var after = network.LayChain(ground, [TrackPart.Straight(d, e)], paved[^1].To, null, "Industry");
        if (pave)
            foreach (var segment in paved)
                network.SetPaved(segment, Paving.Concrete);
        network.End();
        return (before, paved, after);
    }

    private static void Grade(TrackNetwork network, Func<double, double, double> ground, Func<double, double, double?>? surface = null)
    {
        for (var sweep = 0; sweep < 3; sweep++)
            foreach (var tile in network.Segments.Values.Select(s => s.Tile).Distinct().ToList())
            {
                var window = network.GradeWindowAt(tile, ground, surface);
                network.TakeGrades(window, GradeSolver.Solve(window));
            }
    }

    private static Trackbed.Piece PieceOf(TrackNetwork network, TrackSegment s) => new(s.Part, network.ProfileOf(s), Cant: TrackCant.Along(s), RailsOnly: s.Paved != Paving.None,
        Paved: s.Paved, Beyond: s.Paved != Paving.None ? network.BeyondOf(s) : default, Near: network.NearPaved(s));

    private static void Kept(Run run)
    {
        static double Flat(double x, double z) => 100.0;
        var network = Fresh(run, "kept");
        var (_, paved, _) = Lay(network, Flat, false);
        network.Begin();
        foreach (var segment in paved)
            network.SetPaved(segment, Paving.Asphalt);
        var change = network.End();
        run.Check(change is { Empty: false } && change.GroundTiles().Count > 0 && network.AnyPaved, "paving's a change, with its tiles' ground to shape");
        network.Undo(change!);
        run.Check(!network.AnyPaved && network.Segments.Values.All(s => s.Paved == Paving.None), "undone");
        network.Redo(change!);
        run.Check(paved.All(s => s.Paved == Paving.Asphalt), "redone");

        network.Begin();
        var (node, _) = network.SplitHere(paved[0], paved[0].Part.At(0.4));
        var split = network.End();
        run.Check(node is { Segments.Count: 2 } && node.Segments.All(s => s.Paved == Paving.Asphalt), "split: both halves paved");
        var plan = network.PlanSimplify([.. node!.Segments]);
        network.Begin();
        network.Simplify(plan, Flat);
        var joined = network.End();
        run.Check(plan.Why is null && network.Segments.Values.Count(s => s.Paved == Paving.Asphalt) == paved.Count, $"joined again: paved still ({plan.Why})");
        network.Undo(joined!);
        network.Undo(split!);
        network.Redo(split!);
        network.Redo(joined!);
        run.Check(network.Segments.Values.Count(s => s.Paved == Paving.Asphalt) == paved.Count, "split and joined undone and redone: paved still");
        var mixed = network.PlanSimplify([.. network.Segments.Values.Where(s => s.From.Segments.Concat(s.To.Segments).Any(o => o.Paved != s.Paved)).OrderBy(s => s.From.X).Take(2)]);
        run.Check(mixed.Why == "Paving differs", $"paved track isn't joined to ordinary: {mixed.Why}");

        network.Flush();
        var folder = Path.Combine(run.Folder, "kept");
        var again = new TrackNetwork(folder, Regions.Load(folder));
        again.Open();
        again.ReadAll();
        run.Check(again.AnyPaved && again.Segments.Count == network.Segments.Count && again.Segments.Values.All(s => network.Segments[s.Id].Paved == s.Paved), "saved and read back the same");
        var files = Directory.GetFiles(folder, "*.xml", SearchOption.AllDirectories).Where(f => File.ReadAllText(f).Contains("Paved=")).ToList();
        run.Check(files.Count > 0 && files.Sum(f => File.ReadAllText(f).Split("Paved=").Length - 1) == paved.Count, "only paved segments have it in the file");
    }

    private static void Heights(Run run, string name, Func<double, double, double> ground)
    {
        var network = Fresh(run, name);
        var (before, paved, after) = Lay(network, ground);
        Grade(network, ground);
        double Off(TrackSegment s, double t) => s.Part.At(t) is var p ? network.ProfileOf(s).HeightAt(t) + Crossings.RailTop - ground(p.X, p.Z) : 0.0;
        IEnumerable<double> Along(IEnumerable<TrackSegment> of) => of.SelectMany(s => Enumerable.Range(0, 41).Select(k => Off(s, k / 40.0)));
        var worst = Along(paved).Max(Math.Abs);
        run.Check(worst < (name == "bumps" ? 0.10 : 0.02), $"{name}: paved rails within {worst * 1000.0:0} mm of the ground");
        var steepest = before.Concat(after).Max(s => Enumerable.Range(0, 200).Max(k =>
            Math.Abs((network.ProfileOf(s).HeightAt((k + 1) / 200.0) - network.ProfileOf(s).HeightAt(k / 200.0)) / (s.Part.Length / 200.0))));
        run.Check(steepest < (name == "slope" ? 0.03 : 0.02), $"{name}: the track either side is {steepest * 100.0:0.00} % at its steepest");
        var far = before.Concat(after).SelectMany(s => Enumerable.Range(0, 41).Select(k => (P: s.Part.At(k / 40.0), H: Off(s, k / 40.0)))).ToList();
        var ends = new[] { paved[0].From, paved[^1].To };
        var back = far.Where(f => ends.All(n => Math.Sqrt((n.X - f.P.X) * (n.X - f.P.X) + (n.Z - f.P.Z) * (n.Z - f.P.Z)) > 160.0)).Max(f => Math.Abs(f.H - Crossings.RailTop));
        run.Note($"NOTE  {name}: before it, height off its own: " + string.Join(" ", Enumerable.Range(0, 21).Select(k => $"{Off(before[^1], 1.0 - k / 20.0) - Crossings.RailTop:0.000}")) + $" every {before[^1].Part.Length / 20.0:0} m; after: " + string.Join(" ", after.SelectMany(s => Enumerable.Range(0, 11).Select(k => $"{Off(s, k / 10.0) - Crossings.RailTop:0.000}"))));
        run.Check(back < (name == "bumps" ? 0.10 : 0.04), $"{name}: past 160 m it's within {back * 1000.0:0} mm of its own height");
        var joint = new[] { (before[^1], paved[0]), (paved[^1], after[0]) }.Max(j => Math.Abs(Off(j.Item1, 1.0) - Off(j.Item2, 0.0)));
        run.Check(joint < 0.002, $"{name}: no step where it meets ordinary track ({joint * 1000.0:0.0} mm)");
    }

    /// Track beside paved track stays at its own height.
    private static void Beside(Run run)
    {
        static double Flat(double x, double z) => 100.0;
        var network = Fresh(run, "beside");
        Lay(network, Flat);
        network.Begin();
        var other = network.LayChain(Flat, [TrackPart.Straight((MidX - 420.0, MidZ - 4.6), (MidX + 80.0, MidZ - 4.6))], null, null, "Industry");
        network.End();
        Grade(network, Flat);
        var sunk = other.Max(s => Enumerable.Range(0, 41).Max(k => Math.Abs(network.ProfileOf(s).HeightAt(k / 40.0) - 100.0)));
        run.Check(sunk < 0.02, $"track 4.6 m beside it moves {sunk * 1000.0:0} mm");
        var near = network.TrackHeightNear((MidX + 30.0, MidZ + 4.6));
        run.Check(near is { } h && Math.Abs(h - 100.0) < 0.03, $"new track laid beside it goes at the ground's height: {near:0.000}");
    }

    private static void Drawn(Run run)
    {
        static double Flat(double x, double z) => 100.0;
        var network = Fresh(run, "drawn");
        var (before, paved, after) = Lay(network, Flat);
        Grade(network, Flat);
        var pieces = network.Segments.Values.OrderBy(s => s.Id).Select(s => PieceOf(network, s)).ToList();

        // The ground, as it's shaped, across the paved part and across the climb from it.
        var grid = Trackbed.Build(Home, pieces, [], []);
        var (x0, z0) = (Home.I * Tiles.Size, -(Home.J + 1) * Tiles.Size);
        double Ground(double x, double z) => grid.Get((int)Math.Round(x - x0), (int)Math.Round(z - z0)) is { On: > 0 } s ? Trackbed.Apply(s, 100f) : 100.0;
        var across = Enumerable.Range(-12, 25).Select(k => Ground(MidX + 30.0, MidZ + k)).ToList();
        run.Note("NOTE  ground across the paved: " + string.Join(" ", across.Select(h => $"{h - 100.0:0.00}")));
        run.Check(across.All(h => h is > 99.7 and < 100.005) && Ground(MidX + 30.0, MidZ) < 99.8 && across.Where((_, k) => Math.Abs(k - 12) >= 2).All(h => h > 99.91), "the ground's clear under the strip's gaps, a pavement down at its edges, level beyond, no trench");
        foreach (var out_ in new[] { 3.0, 12.0, 30.0, 60.0, 100.0 })
        {
            var x = MidX - 20.0 - out_;
            var formation = network.ProfileOf(before[^1]).HeightAt(before[^1].Part.ShareOf((x, MidZ)));
            var row = Enumerable.Range(-6, 13).Select(k => Ground(x, MidZ + k)).ToList();
            run.Note($"NOTE  {out_:0} m before it, formation {formation - 100.0:0.00}: ground {string.Join(" ", row.Select(h => $"{h - 100.0:0.00}"))}");
            run.Check(row.Min() > formation - 0.01 && row.Max() < 100.01 && row[6] < formation + 0.46, $"{out_:0} m before it, the ground's round the ballast, not over it");
        }

        // The strip: faces up where they should be, all in reach, none of it over the rails.
        var built = TrackMesh.Build(Home, [.. pieces.Where(p => p.Paved != Paving.None)], [], [], 0f);
        var road = Crossings.RoadCode("Concrete");
        var turned = 0;
        for (var i = 0; i < built.Indices.Length; i += 3)
        {
            var (a, b, c) = (built.Vertices[built.Indices[i]], built.Vertices[built.Indices[i + 1]], built.Vertices[built.Indices[i + 2]]);
            if (a.Material.X != road)
                continue;
            var (u, v) = (b.Position - a.Position, c.Position - a.Position);
            var face = new float3(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
            if (face.X * a.Normal.X + face.Y * a.Normal.Y + face.Z * a.Normal.Z < 0f)
                turned++;
        }

        // (Which way round's outward: as the rails' own.)
        var (rails, back) = (0, 0);
        for (var i = 0; i < built.Indices.Length; i += 3)
        {
            var (a, b, c) = (built.Vertices[built.Indices[i]], built.Vertices[built.Indices[i + 1]], built.Vertices[built.Indices[i + 2]]);
            if (a.Material.X == road || a.Normal.Y < 0.9f)
                continue;
            var (u, v) = (b.Position - a.Position, c.Position - a.Position);
            rails++;
            if (u.Z * v.X - u.X * v.Z < 0f)
                back++;
        }

        var faces = Enumerable.Range(0, built.Indices.Length / 3).Count(i => built.Vertices[built.Indices[i * 3]].Material.X == road);
        run.Note($"NOTE  strip: {faces} faces, {turned} wound against their normals; the rest facing up: {rails}, {back} so");
        run.Check(faces > 0 && turned == (back > rails / 2 ? faces : 0), "the strip's faces are wound as the rails' are");
        var top = built.Vertices.Where(v => v.Material.X == road).Max(v => v.Position.Y);
        var railTop = built.Vertices.Where(v => v.Material.X != road).Max(v => v.Position.Y);
        run.Check(railTop - top is > 0.001f and < 0.02f, $"the strip's {(railTop - top) * 1000f:0} mm under the rails' tops");
        run.Check(built.Vertices.All(v => !float.IsNaN(v.Position.X + v.Position.Y + v.Position.Z)) && built.Ties.Sorted.Length == 0, "no ties on it");
    }

    /// Track sunk in dirt: kept in its file and read back, its strip all dirt with nothing black in it and no joints, where the concrete's is.
    private static void Dirt(Run run)
    {
        static double Flat(double x, double z) => 100.0;
        var network = Fresh(run, "dirt");
        var (_, paved, _) = Lay(network, Flat);
        Grade(network, Flat);
        BuiltTrack Strip() => TrackMesh.Build(Home, [.. paved.Select(s => PieceOf(network, s))], [], [], 0f);
        var concrete = Strip();
        network.Begin();
        foreach (var segment in paved)
            network.SetPaved(segment, Paving.Dirt);
        network.End();
        var dirt = Strip();
        var (road, black) = (Crossings.RoadCode("Dirt"), MaterialLibrary.Code(5, 0));
        run.Check(road != Crossings.RoadCode("Asphalt") && road != Crossings.RoadCode("Concrete"), "dirt has a look of its own");
        run.Check(dirt.Vertices.Any(v => v.Material.X == road) && !dirt.Vertices.Any(v => v.Material.X == Crossings.RoadCode("Concrete")), "the strip's dirt");
        run.Note($"NOTE  black corners: {concrete.Vertices.Count(v => v.Material.X == black)} in concrete, {dirt.Vertices.Count(v => v.Material.X == black)} in dirt");
        (float Low, float High) Reach(BuiltTrack m, string of) => m.Vertices.Where(v => v.Material.X == Crossings.RoadCode(of)).Select(v => v.Position.Y).ToList() is var y ? (y.Min(), y.Max()) : default;
        run.Check(Reach(dirt, "Dirt") == Reach(concrete, "Concrete"), $"as high as concrete: {Reach(dirt, "Dirt")}");
        network.Flush();
        var folder = Path.Combine(run.Folder, "dirt");
        var again = new TrackNetwork(folder, Regions.Load(folder));
        again.Open();
        again.ReadAll();
        run.Check(again.Segments.Values.Count(s => s.Paved == Paving.Dirt) == paved.Count, "saved and read back as dirt");
    }

    private static void Surfaces(Run run)
    {
        static double Flat(double x, double z) => 100.0;
        var network = Fresh(run, "surfaces");
        var (_, paved, _) = Lay(network, Flat);
        (double X, double Y, double Z) P(double x, double z, double y = 100.0) => (MidX + x, y, MidZ + z);
        double Tilt(double x) => 100.0 + x * 0.004;
        foreach (var (name, ring) in new (string, (double X, double Y, double Z)[])[]
        {
            ("a pad over the straight", [P(0, -15), P(60, -15), P(60, 15), P(0, 15)]),
            ("a pad over the curve", [P(70, -20), P(200, -20), P(200, 60), P(70, 60)]),
            ("a tilted pad", [P(0, -15, Tilt(0)), P(60, -15, Tilt(60)), P(60, 15, Tilt(60)), P(0, 15, Tilt(0))]),
            ("an L round the end", [P(-60, -20), P(40, -20), P(40, 20), P(0, 20), P(0, -8), P(-60, -8)]),
            ("a pad alongside, its edge in the strip", [P(0, 1), P(60, 1), P(60, 20), P(0, 20)]),
            ("a pad clear of it", [P(0, 5), P(60, 5), P(60, 20), P(0, 20)]),
        })
        {
            var triangles = Outline.Triangles(ring);
            Grade(network, Flat, (x, z) => Outline.HeightAt(ring, triangles, (x, z)));
            var strips = paved.Select(s => new PavedStrip(PieceOf(network, s))).ToList();
            var cut = PavedStrip.Cut(ring, triangles, strips);
            if (name.EndsWith("clear of it"))
            {
                run.Check(cut is null, $"{name}: left as it is");
                continue;
            }

            if (!run.Check(cut is not null, $"{name}: cut"))
                continue;

            // (Sampled: every place in the surface is covered once by what's left of it or by the strip, never both or neither.)
            var (bad, tested) = (0, 0);
            var random = new Random(7);
            var (x0, x1, z0, z1) = (ring.Min(p => p.X), ring.Max(p => p.X), ring.Min(p => p.Z), ring.Max(p => p.Z));
            static double Turn((double X, double Y, double Z) a, (double X, double Y, double Z) b, (double X, double Z) p) => (b.X - a.X) * (p.Z - a.Z) - (b.Z - a.Z) * (p.X - a.X);
            for (var n = 0; n < 4000; n++)
            {
                (double X, double Z) p = (x0 + (x1 - x0) * random.NextDouble(), z0 + (z1 - z0) * random.NextDouble());
                if (!Outline.Contains(ring, p))
                    continue;
                tested++;
                var over = cut!.Triangles.Count(t => (Turn(t.A, t.B, p), Turn(t.B, t.C, p), Turn(t.C, t.A, p)) is var (u, v, w) && (u > 0 && v > 0 && w > 0 || u < 0 && v < 0 && w < 0));
                if (over + (cut.OnStrip(p) ? 1 : 0) != 1)
                    bad++;
            }

            run.Check(tested > 500 && bad == 0, $"{name}: {bad} of {tested} places missed or covered twice");

            // (Edges: each shared by two triangles exactly, corner for corner, but those round the surface's outside and along the strip;
            // and along the strip, at the strip's height.)
            var edges = new Dictionary<(double, double, double, double, double, double), int>();
            foreach (var t in cut!.Triangles)
                foreach (var (a, b) in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
                {
                    var (p, q) = (a.X, a.Z).CompareTo((b.X, b.Z)) < 0 ? (a, b) : (b, a);
                    edges[(p.X, p.Y, p.Z, q.X, q.Y, q.Z)] = edges.GetValueOrDefault((p.X, p.Y, p.Z, q.X, q.Y, q.Z)) + 1;
                }

            var (cracks, gap) = (0, 0.0);
            foreach (var ((ax, ay, az, bx, by, bz), count) in edges)
            {
                if (count == 2)
                    continue;
                (double X, double Z) m = ((ax + bx) / 2, (az + bz) / 2);
                if (count == 1 && Outline.Nearest(ring, m).Distance < 1e-3)
                    continue;
                // (On the strip's edge: how far from it, and from its height.)
                var best = strips.SelectMany(s => s.Rings.Zip(s.Rings.Skip(1))).SelectMany(r => new[] { -PavedStrip.Half, PavedStrip.Half }.Select(h => (A: r.First.At(h), B: r.Second.At(h))))
                    .Select(e =>
                    {
                        var (dx, dz) = (e.B.X - e.A.X, e.B.Z - e.A.Z);
                        var t = Math.Clamp(((m.X - e.A.X) * dx + (m.Z - e.A.Z) * dz) / (dx * dx + dz * dz), 0.0, 1.0);
                        return (Off: Math.Sqrt(Math.Pow(e.A.X + dx * t - m.X, 2) + Math.Pow(e.A.Z + dz * t - m.Z, 2)), Up: Math.Abs(e.A.Y + (e.B.Y - e.A.Y) * t - (ay + by) / 2));
                    }).MinBy(e => e.Off);
                var end = strips.SelectMany(s => new[] { s.Rings[0], s.Rings[^1] }).Any(r => Math.Abs((m.X - r.X) * r.RightZ - (m.Z - r.Z) * r.RightX) < 1e-3 && Math.Abs((m.X - r.X) * r.RightX + (m.Z - r.Z) * r.RightZ) <= PavedStrip.Half);
                if (count != 1 || best.Off > 1e-3 && !end)
                    cracks++;
                else if (!end)
                    gap = Math.Max(gap, best.Up);
            }

            run.Check(cracks == 0, $"{name}: {cracks} edges that don't meet another, of {edges.Count}");
            run.Check(gap < 0.001, $"{name}: {gap * 1000.0:0.00} mm between the surface and the strip in height");
            var step = 0.0;
            foreach (var s in strips)
                foreach (var (from, to) in s.Rings.Zip(s.Rings.Skip(1)))
                    for (var k = 0; k <= 10; k++)
                        if (PavedStrip.Ring.Between(from, to, k / 10.0) is var r && Outline.HeightAt(ring, triangles, (r.X, r.Z)) is { } h)
                            step = Math.Max(step, Math.Abs(h - r.Y));
            run.Check(step < 0.03, $"{name}: the strip's within {step * 1000.0:0} mm of the surface's own level");
        }
    }
}
