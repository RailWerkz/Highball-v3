using System.Globalization;
using System.Text;
using Highball.World;

namespace Highball.Tests;

/// Truss bridges (BridgeMeshes.Truss) over gaps made up here, set by hand to be trusses as the editor does it: one track, two at 4.1 m
/// (Southern Avenue's), Southern Avenue's three (two in one truss, one 11 m off in its own), four in two pairs, two too far apart to
/// share, and one over a road aslant. Whether each is one bridge, as many trusses as it should have, as wide and as many panels long as
/// it should be, its piers at panel points; each written out as a model (.obj) to look at. The game isn't started.
public static class BridgeTruss
{
    public const string Name = "bridge-truss";

    private static readonly Tile Home = new(500, 216);
    private static readonly double MidX = (Home.I + 0.5) * Tiles.Size, MidZ = -(Home.J + 0.5) * Tiles.Size;

    public static int Check()
    {
        var run = new Run(Name);
        (string Name, double[] Tracks, double Width, double Slant, bool Road, int Groups)[] cases =
        [
            ("one track", [0.0], 60.0, 0.0, false, 1),
            ("two at 4.1 m", [0.0, 4.1], 70.0, 0.0, false, 1),
            ("Southern Avenue's three", [0.0, 4.1, 15.1], 71.0, 0.0, false, 1),
            ("four in two pairs", [0.0, 4.1, 15.1, 19.2], 71.0, 0.0, false, 1),
            ("two 30 m apart", [0.0, 30.0], 50.0, 0.0, false, 2),
            ("one over a road 15 degrees aslant", [0.0, 4.1], 30.0, 15.0, true, 1),
            ("one long, over a wide valley", [0.0], 150.0, 0.0, false, 1),
        ];
        foreach (var c in cases)
        {
            var folder = Path.Combine(run.Folder, "route", c.Name.Replace(' ', '-'));
            Directory.CreateDirectory(folder);
            RoadNetwork? roads = null;
            if (c.Road)
            {
                roads = new RoadNetwork(folder, Regions.Load(folder));
                roads.Begin();
                var (dx, dz) = (Math.Sin(c.Slant * Math.PI / 180.0) * 80.0, Math.Cos(c.Slant * Math.PI / 180.0) * 80.0);
                var (a, b) = ((MidX - dx, MidZ - dz), (MidX + dx, MidZ + dz));
                roads.AddSegment(roads.NewNode(a.Item1, 100.0, a.Item2), roads.NewNode(b.Item1, 100.0, b.Item2), TrackPart.Straight(a, b), RoadType.Collector, "Asphalt");
            }

            var network = new TrackNetwork(folder, Regions.Load(folder)) { RoadsUnder = roads };
            network.Begin();
            var width = c.Width;
            // (A road in a cutting, the track on the ground over it; else a gap 12 m deep.)
            var (sx, sz) = (Math.Sin(c.Slant * Math.PI / 180.0), Math.Cos(c.Slant * Math.PI / 180.0));
            Func<double, double, double> ground = c.Road ? (x, z) => Math.Abs((x - MidX) * sz - (z - MidZ) * sx) < 9.0 ? 100.0 : 106.5
                : (x, _) => Math.Abs(x - MidX) < width * 0.5 ? 88.0 : 100.0;
            foreach (var off in c.Tracks)
                network.LayChain(ground, [TrackPart.Straight((MidX - 400, MidZ + off), (MidX + 400, MidZ + off))], null, null, "Main");
            for (var pass = 0; pass < 4; pass++)
                foreach (var tile in network.TileSegments.Keys.ToList())
                {
                    var window = network.GradeWindowAt(tile, ground);
                    network.TakeGrades(window, GradeSolver.Solve(window));
                }

            // (Each track's bridge set by hand to be a truss, as the editor's Bridges page does: a Bridge object on its ends.)
            var found = new List<TrackBridge>();
            foreach (var segment in network.Segments.Values)
                TrackNetwork.AddBridges(found, network.BridgesOn(segment, ground));
            foreach (var bridge in found)
            {
                var (a, _, ha) = bridge.Point(network, bridge.From);
                var (b, _, _) = bridge.Point(network, bridge.To);
                network.PlaceObject(new RouteObject { Kind = ObjectKind.Bridge, Model = "bridge", X = a.X, Y = ha, Z = a.Z, EndX = b.X, EndZ = b.Z, Type = BridgeType.ThroughTruss });
            }

            var bridges = new List<TrackBridge>();
            foreach (var segment in network.Segments.Values)
                TrackNetwork.AddBridges(bridges, network.BridgesOn(segment, ground));
            var groups = TrackNetwork.Groups(bridges, network);
            run.Check(groups.Count == c.Groups && groups.All(g => g.Type == BridgeType.ThroughTruss), $"{c.Name}: {groups.Count} truss bridge(s) (should be {c.Groups})");
            foreach (var g in groups)
            {
                var panel = (g.To - g.From) / g.Panels;
                run.Check(Math.Abs(panel - BridgeGroup.TrussPanel) < BridgeGroup.TrussPanel * 0.25,
                    $"{c.Name}: {g.Panels} panels of {panel:0.00} m over {g.To - g.From:0.0} m");
                var spans = g.Piers.Prepend(0.0).Append(1.0).Zip(g.Piers.Append(1.0)).Select(p => (int)Math.Round((p.Second - p.First) * g.Panels)).ToList();
                run.Check(g.Piers.All(p => Math.Abs(p * g.Panels - Math.Round(p * g.Panels)) < 1e-6) && spans.All(s => s <= BridgeGroup.TrussSpans),
                    $"{c.Name}: piers at panel points {string.Join(", ", g.Piers.Select(p => (p * g.Panels).ToString("0", CultureInfo.InvariantCulture)))}, spans {string.Join("/", spans)} panels");
            }

            var tiles = network.TileSegments.Keys.ToList();
            var obj = new StringBuilder();
            var count = 0;
            foreach (var tile in tiles)
            {
                var (vertices, indices) = BridgeMeshes.Lay(tile, bridges, network, ground).Arrays();
                var (x0, z0) = (tile.I * Tiles.Size, -tile.J * Tiles.Size);
                foreach (var v in vertices)
                    obj.Append(CultureInfo.InvariantCulture, $"v {v.Position.X + x0 - MidX:0.000} {v.Position.Y - 100.0:0.000} {v.Position.Z + z0 - MidZ:0.000}\n");
                for (var k = 0; k + 2 < indices.Length; k += 3)
                    obj.Append(CultureInfo.InvariantCulture, $"f {count + indices[k] + 1} {count + indices[k + 1] + 1} {count + indices[k + 2] + 1}\n");
                count += vertices.Length;
            }

            run.Check(count > 0, $"{c.Name}: {count} vertices");
            File.WriteAllText(Path.Combine(run.Folder, c.Name.Replace(' ', '-') + ".obj"), obj.ToString());
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }
}
