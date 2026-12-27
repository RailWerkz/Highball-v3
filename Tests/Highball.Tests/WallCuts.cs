using System.Globalization;
using System.Text;
using Brutal.Numerics;
using Highball.World;

namespace Highball.Tests;

/// No route, no window: made-up ground a sample a metre with a step in it smeared over 3 m (as elevation data has a wall), retaining walls
/// laid along the step at many angles, and the patches round them built as Terrain builds its finest: straight, bent, a sharp corner, two
/// facing across a road. Checks the ground's whole (every triangle's side met by another's but at the patches' edges and the cuts), covers
/// what it should once, and never slopes through a wall; that a wall's saved and read back; and that a track's fill stops at one.
public static class WallCuts
{
    public const string Name = "wall-cuts";
    private const int Quads = 64;

    public static int Check()
    {
        var run = new Run(Name);
        var random = new Random(5);
        var worst = new Dictionary<string, (double Area, int Open, double Step, int Flipped)>();
        foreach (var kind in new[] { "straight", "bend", "corner", "facing", "sharp", "joined", "touching", "pit" })
        {
            var (area, open, step, flipped, cut) = (0.0, 0, 0.0, 0, 0);
            for (var n = 0; n < 60; n++)
            {
                var angle = n < 8 ? n * Math.PI / 4.0 : random.NextDouble() * Math.PI * 2.0;
                (double, double) middle = n < 4 ? (0.0, 0.0) : (random.NextDouble() * 6.0 - 3.0, random.NextDouble() * 6.0 - 3.0);
                var r = One(kind, angle, middle, n == 9 ? Path.Combine(run.Folder, kind + ".obj") : null);
                (area, open, step, flipped, cut) = (Math.Max(area, r.Area), open + r.Open, Math.Max(step, r.Step), flipped + r.Flipped, cut + r.Cut);
            }

            run.Check(cut > 60, $"{kind}: {cut} squares cut");
            run.Check(area < 0.01, $"{kind}: covers the ground to within {area:0.0000} m2");
            run.Check(open == 0, $"{kind}: {open} sides open");
            run.Check(flipped == 0, $"{kind}: {flipped} triangles turned over");
            run.Check(step < (kind is "joined" or "touching" ? 1.8 : 1.0), $"{kind}: ground by a wall rises at most {step:0.00} m in a triangle (the wall's 5 m)");
        }

        Heights(run);
        Fill(run);
        Saved(run);
        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static (double Area, int Open, double Step, int Flipped, int Cut) One(string kind, double angle, (double X, double Z) middle, string? obj)
    {
        var (sin, cos) = Math.SinCos(angle);
        (double X, double Z) P(double u, double v) => (middle.X + u * cos - v * sin, middle.Z + u * sin + v * cos);
        // (Each wall's face, the high side on its left as its points run: v less than its line's.)
        (double U, double V)[][] faces = kind switch
        {
            "bend" => [[(-24, 3), (-4, 0), (5, -1), (24, 5)]],
            "corner" => [[(-22, 0), (0, 0), (0, 22)]],
            "sharp" => [[(-20, 0), (0, 0), (-12, 14)]],
            "facing" => [[(-24, -5), (24, -5)], [(24, 5), (-24, 5)]],
            "joined" or "touching" => [[(-22, 0), (0, 0)], [(0, 0), (0, 22)]],
            _ => [[(-24, 0), (24, 0)]],
        };
        var looks = faces.Select(f => new WallLook([.. f.Select(p => P(p.U, p.V))], true)).ToArray();
        // (Joined: a thick one with its top set and a further reach, on from a thin one. Touching: the same two, not made one run.)
        if (kind is "joined" or "touching")
        {
            looks[0] = looks[0] with { Thick = 0.25, Edge = WallEdge.Railing };
            looks[1] = looks[1] with { Thick = 1.0, Reach = 7.0, Tops = [5.4, 6.4], Edge = WallEdge.Parapet };
        }

        // (A turntable's pit: a ring, low inside it.)
        var pit = kind == "pit" ? WallLine.Pit(middle, 14.0266, 0.0, 2.1, (x, z) => 2.0f + (float)(x * 0.03)) : null;
        var lines = pit is not null ? [pit] : kind == "joined" ? [WallLine.Of(looks)!] : looks.Select(l => WallLine.Of(l)!).ToArray();
        // (5 m up on the high side, smeared 1.5 m either side of the face; a grade along it, and a little roughness.)
        float Natural(double x, double z)
        {
            var near = lines.Select(l => l.Nearest(x, z)).MinBy(p => p.Off);
            var d = near.High ? near.Off : -near.Off;
            return (float)(5.0 * Math.Clamp(d / 3.0 + 0.5, 0.0, 1.0) + x * 0.03 + 0.03 * Math.Sin(x * 1.7) * Math.Cos(z * 1.3));
        }

        var ends = pit is not null ? [] : lines.SelectMany(l => new[] { l.Cut[0], l.Cut[^1] }).ToArray();
        var walls = pit is not null ? lines : lines.Select(l => l.Measure(Natural, lines)).ToArray();
        var sides = new Dictionary<((long, long, long), (long, long, long)), int>();
        var (area, step, flipped, cut) = (0.0, 0.0, 0, 0);
        var text = new StringBuilder();
        var count = 0;
        for (var pz = -1; pz <= 0; pz++)
            for (var px = -1; px <= 0; px++)
            {
                var (x0, z0) = (px * Quads, pz * Quads);
                var width = Quads + 1;
                var vertices = new TerrainVertex[width * width];
                for (var z = 0; z < width; z++)
                    for (var x = 0; x < width; x++)
                    {
                        var (gx, gz) = (x0 + x, z0 + z);
                        var h = Natural(gx, gz);
                        if (TerrainSource.NearestWall(walls, gx, gz) is var (wall, place))
                            h = wall.Shape(gx, gz, place, h);
                        vertices[z * width + x] = new TerrainVertex(new float3(x, h, z), new float3(0f, 1f, 0f));
                    }

                var cuts = TerrainCuts.Cut(vertices, null, Quads, x0, z0, walls);
                var all = cuts?.Vertices ?? vertices;
                var triangles = new List<uint>();
                for (var z = 0; z < Quads; z++)
                    for (var x = 0; x < Quads; x++)
                    {
                        if (cuts is not null && cuts.Squares[z * Quads + x])
                        {
                            var (from, length) = cuts.Ranges[z * Quads + x];
                            triangles.AddRange(cuts.Triangles.AsSpan(from, length));
                            cut++;
                            continue;
                        }

                        var k = (uint)(z * width + x);
                        triangles.AddRange([k, k + (uint)width, k + 1, k + 1, k + (uint)width, k + (uint)width + 1]);
                    }

                (double X, double Y, double Z) At(uint i) => (all[i].Position.X + x0, all[i].Position.Y, all[i].Position.Z + z0);
                if (obj is not null)
                {
                    foreach (var v in all)
                        text.Append(CultureInfo.InvariantCulture, $"v {v.Position.X + x0:0.0000} {v.Position.Y:0.0000} {v.Position.Z + z0:0.0000}\n");
                    for (var i = 0; i < triangles.Count; i += 3)
                        text.Append(CultureInfo.InvariantCulture, $"f {triangles[i] + 1 + count} {triangles[i + 1] + 1 + count} {triangles[i + 2] + 1 + count}\n");
                    count += all.Length;
                }

                for (var i = 0; i < triangles.Count; i += 3)
                {
                    var (a, b, c) = (At(triangles[i]), At(triangles[i + 1]), At(triangles[i + 2]));
                    var turn = -((b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X)) * 0.5;
                    area += turn;
                    if (turn < -1e-6)
                        flipped++;
                    var (mx, mz) = ((a.X + b.X + c.X) / 3.0, (a.Z + b.Z + c.Z) / 3.0);
                    if (lines.Min(l => l.Nearest(mx, mz).Off) < 1.5 && ends.All(e => Math.Pow(e.X - mx, 2) + Math.Pow(e.Z - mz, 2) > 25.0))
                        step = Math.Max(step, Math.Max(a.Y, Math.Max(b.Y, c.Y)) - Math.Min(a.Y, Math.Min(b.Y, c.Y)));
                    foreach (var (p, q) in new[] { (a, b), (b, c), (c, a) })
                    {
                        static (long, long, long) Key((double X, double Y, double Z) p) => ((long)Math.Round(p.X * 500), (long)Math.Round(p.Y * 500), (long)Math.Round(p.Z * 500));
                        var (kp, kq) = (Key(p), Key(q));
                        if (kp == kq)
                            continue;
                        var key = kp.CompareTo(kq) < 0 ? (kp, kq) : (kq, kp);
                        sides[key] = sides.GetValueOrDefault(key) + (kp.CompareTo(kq) < 0 ? 1 : -1);
                    }
                }
            }

        var open = 0;
        foreach (var ((a, b), n) in sides)
        {
            if (n == 0)
                continue;
            (double X, double Z) Of((long X, long Y, long Z) k) => (k.X / 500.0, k.Z / 500.0);
            var (p, q) = (Of(a), Of(b));
            bool Edge(double v, double w) => Math.Abs(Math.Abs(v) - Quads) < 0.01 && Math.Abs(v - w) < 0.01;
            if (Edge(p.X, q.X) || Edge(p.Z, q.Z))
                continue;
            // (A cut's own side: both its ends, and its middle, on a wall's line.)
            if (lines.Any(l => l.Nearest(p.X, p.Z).Off < 0.01 && l.Nearest(q.X, q.Z).Off < 0.01 && l.Nearest((p.X + q.X) / 2, (p.Z + q.Z) / 2).Off < 0.01))
                continue;
            open++;
        }

        if (obj is not null)
        {
            var b = new MeshBuilder((0.0, 0.0));
            foreach (var wall in walls)
                for (var k = 0; k < (kind == "joined" ? 2 : 1); k++)
                    wall.Lay(b, new float2(0f, 0f), default, k);
            var (vertices, indices) = b.Arrays();
            text.Append("g wall\n");
            foreach (var v in vertices)
                text.Append(CultureInfo.InvariantCulture, $"v {v.Position.X:0.0000} {v.Position.Y:0.0000} {v.Position.Z:0.0000}\n");
            for (var i = 0; i < indices.Length; i += 3)
                text.Append(CultureInfo.InvariantCulture, $"f {indices[i] + 1 + count} {indices[i + 1] + 1 + count} {indices[i + 2] + 1 + count}\n");
            File.WriteAllText(obj, text.ToString());
        }

        return (Math.Abs(area - 4.0 * Quads * Quads), open, step, flipped, cut);
    }

    /// Walls with their tops set, laid either way round: as high as set at each point, straight between, never under the foot; and which
    /// walls are joined into runs.
    private static void Heights(Run run)
    {
        foreach (var left in new[] { true, false })
        {
            (double X, double Z)[] points = [(0.3, 0.2), (10.3, 0.2), (30.3, 5.2)];
            var line = WallLine.Of(new WallLook(points, left) { Tops = [3.0, 5.0, -2.0] })!;
            var measured = line.Measure((_, _) => 1f, [line]);
            float At((double X, double Z) p) => measured.Edge(measured.Nearest(p.X, p.Z).Along, true);
            run.Check(Math.Abs(At(points[0]) - 3f) < 0.05f && Math.Abs(At(points[1]) - 5f) < 0.05f && Math.Abs(At((5.3, 0.2)) - 4f) < 0.05f,
                $"high side {(left ? "left" : "right")}: tops {At(points[0]):0.00}, {At((5.3, 0.2)):0.00}, {At(points[1]):0.00} (3, 4, 5 set)");
            run.Check(Math.Abs(At(points[2]) - 1f) < 1e-3f, $"set under its foot, it's at its foot: {At(points[2]):0.00}");
        }

        RetainingWall W(int id, bool left, params (double X, double Z)[] points) => new() { Id = id, Look = new WallLook(points, left) };
        // (1 on into 2, laid the other way about; 3 at 2's end but holding up the other side; 4 and 5 a ring.)
        var runs = WallNetwork.Runs([W(1, true, (0, 0), (9, 0)), W(2, false, (9, 9), (9, 0)), W(3, false, (9, 9), (20, 9)),
            W(4, true, (50, 0), (60, 0), (60, 9)), W(5, true, (60, 9), (50, 0))]);
        var named = string.Join(" ", runs.Select(r => string.Join("-", r.Select(w => w.Id))));
        run.Check(named == "1-2 3 4-5", $"runs {named}");
    }

    /// A track 6 m over flat ground, a wall 5 m from it: its fill falling at a side's slope without the wall, and with it none in front.
    private static void Fill(Run run)
    {
        var tile = new Tile(0, 0);
        var part = TrackPart.Straight((500.0, -1000.0), (1500.0, -1000.0));
        var piece = new Trackbed.Piece(part, new SegmentProfile([6.0, 6.0], 0.0, 1000.0, 1000.0));
        var wall = WallLine.Of(new WallLook([(800.0, -995.0), (1200.0, -995.0)], true))!;
        float At(EditGrid<TrackbedSample> grid, int x, int z) => grid.Get(x, z + 2048) is { On: > 0 } s ? Trackbed.Apply(s, 0f) : 0f;
        var (without, with) = (Trackbed.Build(tile, [piece], [], []), Trackbed.Build(tile, [piece], [], [], [wall]));
        run.Check(At(without, 1000, -992) > 3f, $"without a wall the fill's {At(without, 1000, -992):0.00} m deep 8 m out");
        run.Check(At(with, 1000, -992) == 0f, $"with one between, {At(with, 1000, -992):0.00} m");
        run.Check(At(with, 1000, -996) > 5f, $"behind the wall it's still {At(with, 1000, -996):0.00} m");
        var most = 0f;
        for (var x = 1190; x < 1215; x++)
            for (var z = -994; z < -980; z++)
                most = Math.Max(most, Math.Max(Math.Abs(At(with, x, z) - At(with, x + 1, z)), Math.Abs(At(with, x, z) - At(with, x, z + 1))));
        run.Check(most <= 1.05f, $"in front of the wall's end the fill runs out round it at most {most:0.00} m a sample");
        run.Check(Trackbed.StampOf([piece], [], []) == Trackbed.StampOf([piece], [], [], []), "a tile with no walls is as it was");
    }

    /// A wall laid, saved, read back, undone.
    private static void Saved(Run run)
    {
        var folder = Path.Combine(Path.GetTempPath(), "highball-wall-cuts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            WallNetwork Open()
            {
                var network = new WallNetwork(folder, Regions.Load(folder));
                network.Open();
                return network;
            }

            var look = new WallLook([(1000.25, -2000.5), (1010.125, -2004.0), (1030.0, -2004.0)], false);
            var tile = Tiles.Under(look.Points[0]);
            var walls = Open();
            walls.Begin();
            var wall = walls.Add(look);
            var change = walls.End()!;
            walls.Begin();
            walls.Set(wall, look with { HighLeft = true });
            var flip = walls.End()!;
            walls.Undo(flip);
            run.Check(!walls.Walls[wall.Id].Look.HighLeft, "a flip undone");
            var files = new Func<string[]>(() => Directory.GetFiles(folder, "Tile_*.xml", SearchOption.AllDirectories));
            // (All its writes done: laid, flipped, put back.)
            Thread.Sleep(500);
            run.Note($"      {files().FirstOrDefault()?[folder.Length..]}");
            // (Read straight from its file: a folder with no regions isn't looked in for tiles.)
            var read = File.ReadAllText(files()[0]);
            run.Check(read.Contains("High=\"Right\"") && read.Contains("1000.250 2000.500 1010.125 2004.000 1030.000 2004.000"), "saved as laid");
            walls.Begin();
            walls.Set(wall, look with { Tops = [1.5, 2.25, 3.0], Thick = 0.6, Reach = 6.0, Material = "Concrete012", Edge = WallEdge.Railing });
            var set = walls.End()!;
            Thread.Sleep(500);
            var parsed = (System.Collections.IEnumerable)typeof(WallNetwork).BaseType!.GetMethod("TryRead", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(walls, [tile, files()[0]])!;
            var back = ((int Id, WallLook Look))parsed.Cast<object>().Single();
            run.Check(back.Look.Tops!.SequenceEqual([1.5, 2.25, 3.0]) && back.Look is { Thick: 0.6, Reach: 6.0, Material: "Concrete012", Edge: WallEdge.Railing, HighLeft: false },
                "what's set on it saved and read back");
            walls.Undo(set);
            walls.Undo(change);
            run.Check(walls.Walls.Count == 0, "laying it undone");
            walls.Redo(change);
            run.Check(walls.Round(tile).Count == 1, "and made again");
            Thread.Sleep(200);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
