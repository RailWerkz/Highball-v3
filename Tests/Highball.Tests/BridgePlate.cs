using System.Globalization;
using System.Text;
using Highball.World;

namespace Highball.Tests;

/// Through plate girder bridges (BridgeMeshes.PlateGirder) over gaps made up here, set by hand to be plate girders as the editor does it:
/// one track over a 20 m gap (one 72 ft span), a 25 m one (one 85 ft span), a 70 m valley (spans on supports), two tracks at 4.3 m (one
/// pair of girders round both), and two 30 m apart (each its own bridge). Whether each is the bridges it should be, its spans no longer
/// than the kit's longest, its girders as deep, as high over the rail and as far out from the track as the kit's (measured from what's
/// built), its abutments down into the ground and up to the formation, its supports standing on the ground; each written out as a model
/// (.obj) to look at. The game isn't started.
public static class BridgePlate
{
    public const string Name = "bridge-plate";

    private static readonly Tile Home = new(500, 216);
    private static readonly double MidX = (Home.I + 0.5) * Tiles.Size, MidZ = -(Home.J + 0.5) * Tiles.Size;

    public static int Check()
    {
        var run = new Run(Name);
        var c0 = CultureInfo.InvariantCulture;
        (string Name, double[] Tracks, double Width, int Groups, double Deep, double Top)[] cases =
        [
            ("one track over 20 m", [0.0], 20.0, 1, 2.34, 1.23),
            ("one track over 25 m", [0.0], 25.0, 1, 3.14, 2.11),
            ("one track over a 70 m valley", [0.0], 70.0, 1, 3.14, 2.11),
            ("two at 4.3 m", [0.0, 4.3], 20.0, 1, 2.34, 1.23),
            ("two 30 m apart", [0.0, 30.0], 20.0, 2, 2.34, 1.23),
        ];
        const double Formation = 100.0;
        foreach (var c in cases)
        {
            var folder = Path.Combine(run.Folder, "route", c.Name.Replace(' ', '-'));
            Directory.CreateDirectory(folder);
            var network = new TrackNetwork(folder, Regions.Load(folder));
            network.Begin();
            var width = c.Width;
            Func<double, double, double> ground = (x, _) => Math.Abs(x - MidX) < width * 0.5 ? Formation - 12.0 : Formation;
            foreach (var off in c.Tracks)
                network.LayChain(ground, [TrackPart.Straight((MidX - 400, MidZ + off), (MidX + 400, MidZ + off))], null, null, "Main");
            for (var pass = 0; pass < 4; pass++)
                foreach (var tile in network.TileSegments.Keys.ToList())
                {
                    var window = network.GradeWindowAt(tile, ground);
                    network.TakeGrades(window, GradeSolver.Solve(window));
                }

            // (Each track's bridge set by hand to be a plate girder, as the editor's Bridges page does: a Bridge object on its ends.)
            var found = new List<TrackBridge>();
            foreach (var segment in network.Segments.Values)
                TrackNetwork.AddBridges(found, network.BridgesOn(segment, ground));
            foreach (var bridge in found)
            {
                var (a, _, ha) = bridge.Point(network, bridge.From);
                var (b, _, _) = bridge.Point(network, bridge.To);
                network.PlaceObject(new RouteObject { Kind = ObjectKind.Bridge, Model = "bridge", X = a.X, Y = ha, Z = a.Z, EndX = b.X, EndZ = b.Z, Type = BridgeType.PlateGirder });
            }

            var bridges = new List<TrackBridge>();
            foreach (var segment in network.Segments.Values)
                TrackNetwork.AddBridges(bridges, network.BridgesOn(segment, ground));
            var groups = TrackNetwork.Groups(bridges, network);
            run.Check(groups.Count == c.Groups && groups.All(g => g.Type == BridgeType.PlateGirder), $"{c.Name}: {groups.Count} plate girder bridge(s) (should be {c.Groups})");
            foreach (var g in groups)
            {
                var shares = g.Piers.Prepend(0.0).Append(1.0).ToList();
                var spans = shares.Zip(shares.Skip(1)).Select(p => (p.Second - p.First) * (g.To - g.From)).ToList();
                run.Check(spans.All(s => s <= BridgeGroup.PlateSpanMost + 1e-6),
                    $"{c.Name}: {spans.Count} span(s) of {string.Join(", ", spans.Select(s => s.ToString("0.0", c0)))} m over {g.To - g.From:0.0} m");
            }

            // (What's built, in the bridge's own terms: along the track (x), across it from the first track's middle (z), up from the
            // formation (y).)
            var tiles = network.TileSegments.Keys.ToList();
            var obj = new StringBuilder();
            var points = new List<(double X, double Y, double Z)>();
            var count = 0;
            foreach (var tile in tiles)
            {
                var (vertices, indices) = BridgeMeshes.Lay(tile, bridges, network, ground).Arrays();
                var (x0, z0) = (tile.I * Tiles.Size, -tile.J * Tiles.Size);
                foreach (var v in vertices)
                {
                    var p = (X: v.Position.X + x0 - MidX, Y: v.Position.Y - Formation, Z: v.Position.Z + z0 - MidZ);
                    points.Add(p);
                    obj.Append(c0, $"v {p.X:0.000} {p.Y:0.000} {p.Z:0.000}\n");
                }

                for (var k = 0; k + 2 < indices.Length; k += 3)
                    obj.Append(c0, $"f {count + indices[k] + 1} {count + indices[k + 1] + 1} {count + indices[k + 2] + 1}\n");
                count += vertices.Length;
            }

            File.WriteAllText(Path.Combine(run.Folder, c.Name.Replace(' ', '-') + ".obj"), obj.ToString());
            run.Check(count > 0, $"{c.Name}: {count} vertices");

            // The girders: over the middle of the gap, the highest steel over the rail and its deepest under it; how far out from the
            // outer tracks.
            // (Over the middle of the first span, from the track's height there.)
            var first = groups[0];
            var mid = first.From + (first.To - first.From) * (first.Piers.Length > 0 ? first.Piers[0] * 0.5 : 0.5);
            var (midAt, _, midHeight) = first.Along.Point(network, mid);
            var rail = 0.6847 + midHeight - Formation;
            var middle = points.Where(p => Math.Abs(p.X - (midAt.X - MidX)) < 2.0 && p.Y > rail - 4.0).ToList();
            var (top, bottom) = (middle.Max(p => p.Y) - rail, middle.Min(p => p.Y) - rail);
            var deep = top - bottom;
            run.Check(Math.Abs(top - (c.Top + 0.02)) < 0.05 && Math.Abs(deep - (c.Deep + 0.02)) < 0.3,
                $"{c.Name}: girders {deep:0.00} m deep with their cover plate (the kit's {c.Deep:0.00}), top {top:0.00} m over the rail (the kit's {c.Top:0.00} and the cover plate)");
            var (outRight, outLeft) = (c.Tracks.Min() - middle.Min(p => p.Z), middle.Max(p => p.Z) - c.Tracks.Max());
            run.Check(Math.Abs(outRight - 2.985) < 0.05 && Math.Abs(outLeft - 2.985) < 0.05,
                $"{c.Name}: girders' outer edges {outRight:0.00} m and {outLeft:0.00} m out from the outer tracks (2.75 to the web, 0.235 its flange)");

            // The abutments: at each end, down past the ground there and up to the formation.
            foreach (var g in groups)
                foreach (var s in (ReadOnlySpan<double>)[g.From, g.To])
                {
                    var (at, _, height) = g.Along.Point(network, s);
                    var (x, z) = (at.X - MidX, at.Z - MidZ);
                    var under = ground(at.X, at.Z) - Formation;
                    var near = points.Where(p => Math.Abs(p.X - x) < 2.0 && Math.Abs(p.Z - z) < 5.0).ToList();
                    var (low, high) = (near.Count > 0 ? near.Min(p => p.Y) : double.NaN, near.Count > 0 ? near.Max(p => p.Y) : double.NaN);
                    run.Check(low < under - 1.0 && high > height - Formation - 0.05,
                        $"{c.Name}: abutment at {x:0.0} m from {low:0.00} to {high:0.00} m (the ground {under:0.00}, the formation {height - Formation:0.00})");
                }

            // The supports: as many as the spans need, each from under the ground up to the shoes.
            foreach (var g in groups)
                foreach (var share in g.Piers)
                {
                    var x = g.Along.Point(network, g.From + (g.To - g.From) * share).At.X - MidX;
                    var column = points.Where(p => Math.Abs(p.X - x) < 1.4 && p.Y < 0.0).ToList();
                    run.Check(column.Count > 0 && column.Min(p => p.Y) < -12.0 && column.Max(p => p.Y) > -1.0,
                        $"{c.Name}: support at {x:0.0} m from {(column.Count > 0 ? column.Min(p => p.Y) : double.NaN):0.00} to {(column.Count > 0 ? column.Max(p => p.Y) : double.NaN):0.00} m");
                }
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }
}
