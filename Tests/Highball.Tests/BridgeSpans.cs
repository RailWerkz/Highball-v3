using System.Collections.Concurrent;
using Highball.World;

namespace Highball.Tests;

/// Track laid over gaps of every shape (wide, narrow, deep, shallow, aslant, over nodes, tile edges and turnout ends, side by side, on
/// curves), graded, bridged and its ground shaped as the game does it, on ground made up here: whether every gap's bridged, none of it's
/// filled, no ground stands up through a bridge, and nothing's bridged where there's no gap. Nothing's read or saved but in a folder of
/// its own: the game isn't started.
public static class BridgeSpans
{
    public const string Name = "bridge-spans";

    private static readonly Tile Home = new(500, 216);

    private sealed record Case(string Text, Func<double, double, double> Ground, Action<TrackNetwork, Func<double, double, double>> Lay,
        Func<double, double, bool>? Gap, Func<double, double, bool> Open, RoadNetwork? Roads = null, bool None = false);

    public static int Check()
    {
        var run = new Run(Name);
        var cases = Cases(run.Folder).ToList();
        var bad = new ConcurrentBag<string>();
        Parallel.ForEach(cases, new ParallelOptions { MaxDegreeOfParallelism = 8 }, (c, _, k) =>
        {
            try
            {
                if (Try(c, Path.Combine(run.Folder, "route", k.ToString())) is { } wrong)
                    bad.Add($"{c.Text}: {wrong}");
            }
            catch (Exception e)
            {
                bad.Add($"{c.Text}: {e}");
            }
        });
        foreach (var text in bad.Order())
            run.Note("BAD   " + text);
        run.Check(bad.IsEmpty, $"{cases.Count - bad.Count} of {cases.Count} cases");
        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static string? Try(Case c, string folder)
    {
        Directory.CreateDirectory(folder);
        var network = new TrackNetwork(folder, Regions.Load(folder)) { RoadsUnder = c.Roads };
        network.Begin();
        c.Lay(network, c.Ground);
        for (var pass = 0; pass < 4; pass++)
            foreach (var tile in network.TileSegments.Keys.ToList())
            {
                var window = network.GradeWindowAt(tile, c.Ground);
                network.TakeGrades(window, GradeSolver.Solve(window));
            }

        var pieces = network.Segments.Values.Select(s => new Trackbed.Piece(s.Part, network.ProfileOf(s), Bridged: network.BridgedOf(s, c.Ground))).ToList();
        var bridged = pieces.Sum(p => (p.Bridged ?? []).Sum(b => (b.To - b.From) * p.Part.Length));
        if (c.None)
            return bridged > 0.0 ? $"bridged {bridged:0.0} m" : null;
        var wrong = new List<string>();
        foreach (var p in pieces)
            for (var s = 0.5; s < p.Part.Length; s += 1.0)
            {
                var t = s / p.Part.Length;
                var at = p.Part.At(t);
                var on = (p.Bridged ?? []).Any(b => t >= b.From && t <= b.To);
                if (c.Gap!(at.X, at.Z) && !on)
                {
                    wrong.Add($"not bridged at {s:0.0} m, {p.HeightAt(t) - c.Ground(at.X, at.Z):0.00} over the ground");
                    break;
                }
            }

        foreach (var tile in network.TileSegments.Keys)
        {
            var grid = Trackbed.Build(tile, pieces, [], []);
            if (grid.Bounds() is not { } b)
                continue;
            var (x0, z0) = (tile.I * Tiles.Size, -(tile.J + 1) * Tiles.Size);
            var (most, where) = (0.0, "");
            for (var z = b.Z0; z <= b.Z1; z++)
                for (var x = b.X0; x <= b.X1; x++)
                {
                    if (grid.Get(x, z) is not { On: > 0 } sample)
                        continue;
                    var (wx, wz) = (x0 + x, z0 + z);
                    var ground = (float)c.Ground(wx, wz);
                    var up = Trackbed.Apply(sample, ground);
                    if (c.Open(wx, wz) && up - ground > Math.Max(most, 0.05))
                        (most, where) = (up - ground, $"filled {up - ground:0.00} m, {sample.Distance:0.0} m from the track (kind {sample.On}) at {wx - MidX:0}, {wz - MidZ:0}; bridged " +
                            string.Join(", ", pieces.SelectMany(p => (p.Bridged ?? []).Select(h => $"{p.Part.At(h.From).X - MidX:0.0} to {p.Part.At(h.To).X - MidX:0.0}"))));
                    if (sample.On == 3 && sample.Distance < 3.0 && up > sample.Level + 0.01)
                        (most, where) = (99.0, "ground through a bridge");
                }

            if (where.Length > 0)
                wrong.Add(where);
        }

        return wrong.Count > 0 ? string.Join("; ", wrong.Distinct().Take(4)) : null;
    }

    private static readonly double MidX = (Home.I + 0.5) * Tiles.Size, MidZ = -(Home.J + 0.5) * Tiles.Size;

    /// Track straight east through a place, in the pieces given (their ends, metres east of it), so many tracks 4 m apart.
    private static Action<TrackNetwork, Func<double, double, double>> East(double cx, double cz, double[] ends, int tracks = 1) => (network, ground) =>
    {
        for (var k = 0; k < tracks; k++)
            network.LayChain(ground, [.. ends.Zip(ends.Skip(1)).Select(e => TrackPart.Straight((cx + e.First, cz + k * 4.0), (cx + e.Second, cz + k * 4.0)))], null, null, "Main");
    };

    private static IEnumerable<Case> Cases(string folder)
    {
        double[] whole = [-420, 420];
        // (Gaps with steep sides, cut straight across the ground, aslant or square.)
        foreach (var width in (double[])[8, 10, 14, 20, 30, 50, 80, 110])
            foreach (var depth in (double[])[4, 5, 7, 12])
                foreach (var slant in (double[])[0, 30, 50])
                    foreach (var tracks in (int[])[1, 2, 4])
                        yield return Cut($"cut {width} wide {depth} deep, {slant} aslant, {tracks} tracks", MidX, MidZ, width, depth, slant, East(MidX, MidZ, whole, tracks), tracks * 4.0);
        foreach (var width in (double[])[10, 20, 60])
            foreach (var depth in (double[])[4, 6, 10])
            {
                // (With a node in the middle of it, near its edge, and several; over a tile's edge; on a hill; on a curve.)
                yield return Cut($"cut {width}x{depth}, a node in it", MidX, MidZ, width, depth, 0, East(MidX, MidZ, [-420, 0.7, 420]), 4);
                yield return Cut($"cut {width}x{depth}, a node at its edge", MidX, MidZ, width, depth, 0, East(MidX, MidZ, [-420, -width * 0.5 + 2, 420]), 4);
                yield return Cut($"cut {width}x{depth}, three nodes", MidX, MidZ, width, depth, 20, East(MidX, MidZ, [-420, -6, 2, 7, 420], 2), 8);
                var edge = (Home.I + 1) * Tiles.Size;
                yield return Cut($"cut {width}x{depth}, a tile's edge", edge, MidZ, width, depth, 0, East(edge, MidZ, whole), 4);
                yield return Cut($"cut {width}x{depth}, a tile's edge, two tracks", edge + 3, MidZ, width, depth, 25, East(edge, MidZ, whole, 2), 8);
                yield return Cut($"cut {width}x{depth}, uphill", MidX, MidZ, width, depth, 0, East(MidX, MidZ, whole), 4, 0.012);
                yield return Cut($"cut {width}x{depth}, over rough ground", MidX, MidZ, width, depth, 15, East(MidX, MidZ, whole), 4, 0.004, 0.6);
                var bend = TrackGeometry.ArcTo((MidX - 300, MidZ), (1, 0), (MidX, MidZ + 60));
                yield return Cut($"cut {width}x{depth}, on a curve", MidX - 150, bend.At(0.5).Z, width, depth, 0, (n, g) => n.LayChain(g, [bend], null, null, "Main"), 4);
            }

        // (Valleys with gentle sides.)
        foreach (var width in (double[])[60, 120, 200, 400])
            foreach (var depth in (double[])[6, 10, 18])
            {
                double Ground(double x, double z) => 100.0 - depth * Math.Pow(Math.Max(0.0, Math.Cos(Math.Clamp((x - MidX) / width * Math.PI, -Math.PI / 2, Math.PI / 2))), 1.0);
                yield return new Case($"valley {width}x{depth}", Ground, East(MidX, MidZ, [-800, 800]), depth / width > 0.07 ? (x, _) => Math.Abs(x - MidX) < width * 0.2 : (_, _) => false,
                    (x, _) => depth / width > 0.07 && Math.Abs(x - MidX) < width * 0.2);
            }

        // (No gap: flat, a hillside along it and across it, rolling ground, a ditch.)
        (string, Func<double, double, double>)[] plain =
        [
            ("flat", (_, _) => 100.0), ("a grade", (x, _) => 100.0 + (x - MidX) * 0.012), ("a hillside across", (_, z) => 100.0 + (z - MidZ) * 0.2),
            ("rolling", (x, _) => 100.0 + 2.0 * Math.Sin((x - MidX) / 90.0)), ("a ditch", (x, _) => Math.Abs(x - MidX) < 4 ? 98.4 : 100.0),
            ("a steep hill along", (x, _) => 100.0 + Math.Max(0.0, x - MidX) * 0.03),
        ];
        foreach (var (text, ground) in plain)
            yield return new Case($"none: {text}", ground, East(MidX, MidZ, whole), null, (_, _) => false, None: true);

        // (A bank 4 m high held over flat ground, a road under it: bridged just there, whichever way it runs; one beside it: not.)
        foreach (var slant in (double[])[0, 35, 55])
            foreach (var tracks in (int[])[1, 2])
                yield return Road(folder, slant, tracks);
        yield return Road(folder, 90, 1);
    }

    /// A gap cut across the ground through a place: its width at its top (its sides 2 m wide), its depth, and how far round from square to
    /// the track (degrees).
    private static Case Cut(string text, double cx, double cz, double width, double depth, double slant, Action<TrackNetwork, Func<double, double, double>> lay, double across,
        double grade = 0.0, double rough = 0.0)
    {
        var (nx, nz) = (Math.Cos(slant * Math.PI / 180.0), Math.Sin(slant * Math.PI / 180.0));
        double Into(double x, double z) => width * 0.5 - Math.Abs((x - cx) * nx + (z - cz) * nz);
        double Ground(double x, double z) => 100.0 + (x - cx) * grade + rough * Math.Sin(x * 0.11) * Math.Cos(z * 0.07) - depth * Math.Clamp(Into(x, z) / 2.0, 0.0, 1.0);
        // (Its bottom clear of what falls from the bridge's ends; as far out as the banks' sides can reach.)
        return new Case(text, Ground, lay, (x, z) => Into(x, z) >= 2.0, (x, z) => Into(x, z) > Math.Min(width * 0.5 - 0.5, 5.0) && Math.Abs(z - cz) < 12.0 + across);
    }

    private static Case Road(string folder, double slant, int tracks)
    {
        var place = Path.Combine(folder, "route", $"roads-{slant}-{tracks}");
        Directory.CreateDirectory(place);
        var roads = new RoadNetwork(place, Regions.Load(place));
        roads.Begin();
        var (dx, dz) = (Math.Sin(slant * Math.PI / 180.0) * 80.0, Math.Cos(slant * Math.PI / 180.0) * 80.0);
        var beside = slant >= 90 ? 9.0 : 0.0;
        var (a, b) = ((MidX - dx, MidZ - dz + beside), (MidX + dx, MidZ + dz + beside));
        roads.AddSegment(roads.NewNode(a.Item1, 100.0, a.Item2), roads.NewNode(b.Item1, 100.0, b.Item2), TrackPart.Straight(a, b), RoadType.Local, "Asphalt");
        var clear = RoadSection.Of(RoadType.Local).Outer;
        double Off(double x, double z) => Math.Abs((x - MidX) * dz - (z - MidZ) * dx) / 80.0;
        void Lay(TrackNetwork network, Func<double, double, double> ground)
        {
            East(MidX, MidZ, [-400, -200, 200, 400], tracks)(network, ground);
            foreach (var node in network.Nodes.Values)
                network.HoldNode(node, true, 104.0);
        }

        return new Case($"a road under a bank, {slant} aslant, {tracks} tracks", (_, _) => 100.0, Lay, (x, z) => Off(x, z) < clear, (x, z) => Off(x, z) < clear && Math.Abs(z - MidZ) < 18.0,
            roads, slant >= 90);
    }
}
