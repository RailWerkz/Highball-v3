using System.Globalization;
using System.Text;
using Highball.World;

namespace Highball.Tests;

/// Read only, the route itself: round each box tunnel's portals, the ground as the game draws it at its finest (as downloaded, shaped by
/// hand, then by the trackbed as the game works it out now from the track and roads round it (not as saved), the samples beside its wing walls drawn against them, none at its mouth), with its concrete,
/// written out as models to look at, each portal's own; and the trackbed's samples round it, their kinds and heights, as text.
public static class TunnelGround
{
    public const string Name = "tunnel-ground";

    /// How far round a portal's middle the ground's written out (metres).
    private const int Reach = 50;

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.GetFullPath(TileFiles.RouteFolder);
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Open();
        network.ReadAll();
        var store = new TileEditStore();
        var roads = new RoadNetwork(folder, Regions.Load(folder));
        roads.Open();
        network.RoadsUnder = roads;
        var bridging = new RoadBridges(network, roads);
        Func<double, double, double> groundAt = (x, z) => TunnelRoute.Ground(folder, (x, z));
        // (Each tile's trackbed as RouteWorld works it out: its track's pieces, the roads round it and the junctions among them, the surfaces.)
        var beds = new Dictionary<Tile, EditGrid<TrackbedSample>>();
        EditGrid<TrackbedSample> BedOf(Tile tile)
        {
            if (beds.TryGetValue(tile, out var known))
                return known;
            var pieces = network.SegmentsNear(tile).Where(s => Trackbed.Near(s.Part, tile))
                .Select(s => new Trackbed.Piece(s.Part, network.ProfileOf(s), Bridged: network.BridgedOf(s, groundAt), Cant: TrackCant.Along(s),
                    Tunnels: network.TunnelsOf(s), Look: s.Look)).ToList();
            var near = new List<Trackbed.Road>();
            var areas = new List<Trackbed.Area>();
            var junctions = new HashSet<RoadNode>();
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                {
                    var round = new Tile(tile.I + di, tile.J + dj);
                    roads.EnsureLoaded(round);
                    if (roads.TileSegments.TryGetValue(round, out var segments))
                    {
                        near.AddRange(segments.Select(s => RoadMeshes.BedOf(s, _ => null) with { Bridged = bridging.RoadBridged(s, groundAt) }));
                        junctions.UnionWith(segments.SelectMany(s => (RoadNode[])[s.From, s.To]).Where(n => n.Segments.Count >= 3));
                    }

                    if (roads.TileAreas.TryGetValue(round, out var filed))
                        areas.AddRange(filed.Where(a => a.Corners.Length >= 3).Select(RoadMeshes.BedOf));
                }

            foreach (var node in junctions)
                near.AddRange(RoadMeshes.JunctionBeds(node, _ => null));
            return beds[tile] = Trackbed.Build(tile, pieces, near, areas);
        }

        var tunnels = network.TileObjects.Values.SelectMany(o => o.Values).Where(o => o.Kind == ObjectKind.Tunnel && o.Bore == TunnelType.Box)
            .Select(network.TunnelOf).OfType<TrackTunnel>().ToList();
        var notes = new StringBuilder();
        foreach (var tunnel in tunnels)
        {
            notes.AppendLine(CultureInfo.InvariantCulture,
                $"tunnel {tunnel.Object.Id}: skew {tunnel.Object.Skew:0.0} {tunnel.Object.EndSkew:0.0}, turned {tunnel.Turned}, from {tunnel.SkewFrom:0.000} to {tunnel.SkewTo:0.000}, {tunnel.Members.Count} track(s), half {tunnel.BoreHalf:0.00} head {tunnel.Head:0.00}, {tunnel.Along.To - tunnel.Along.From:0.0} m");
            var walls = new[] { (tunnel.Along.From, -1.0), (tunnel.Along.To, 1.0) }
                .SelectMany(p => new[] { -1.0, 1.0 }.Select(side => RouteWorld.WallOf(network, tunnel, p.Item1, p.Item2, side, q => q))).ToArray();
            foreach (var far in new[] { false, true })
            {
                var (at, way, height) = tunnel.Along.Point(network, far ? tunnel.Along.To : tunnel.Along.From);
                var left = JunctionGeometry.LeftOf(way);
                var middle = (X: at.X + left.X * tunnel.Middle, Z: at.Z + left.Z * tunnel.Middle);
                var name = $"tunnel-{tunnel.Object.Id}-{(far ? "last" : "first")}";
                var obj = new StringBuilder();
                var count = 0;
                // (Its concrete, from the tile its portal's in.)
                var tile = Tiles.Under(at);
                var (vertices, indices) = BridgeMeshes.Lay(tile, [], network, (x, z) => TunnelRoute.Ground(folder, (x, z))).Arrays();
                var (tx, tz) = (tile.I * Tiles.Size, -tile.J * Tiles.Size);
                foreach (var v in vertices)
                    obj.Append(CultureInfo.InvariantCulture, $"v {v.Position.X + tx - middle.X:0.000} {v.Position.Y - height:0.000} {v.Position.Z + tz - middle.Z:0.000}\n");
                obj.Append("g concrete\n");
                for (var k = 0; k + 2 < indices.Length; k += 3)
                    obj.Append(CultureInfo.InvariantCulture, $"f {indices[k] + 1} {indices[k + 1] + 1} {indices[k + 2] + 1}\n");
                count = vertices.Length;
                var ids = new int[2 * Reach + 1, 2 * Reach + 1];
                var ys = new double[2 * Reach + 1, 2 * Reach + 1];
                var moved = new bool[2 * Reach + 1, 2 * Reach + 1];
                var was = new double[2 * Reach + 1, 2 * Reach + 1];
                var kinds = new byte[2 * Reach + 1, 2 * Reach + 1];
                var text = new StringBuilder();
                for (var j = -Reach; j <= Reach; j++)
                {
                    for (var i = -Reach; i <= Reach; i++)
                    {
                        var (x, z) = (Math.Round(middle.X) + i, Math.Round(middle.Z) + j);
                        var t = Tiles.Under((x, z));
                        var edits = store.Find(t);
                        var (x0, z0) = (t.I * Tiles.Size, -(t.J + 1) * Tiles.Size);
                        var (sx, sz) = ((int)(x - x0), (int)(z - z0));
                        var natural = (float)TunnelRoute.Ground(folder, (x, z));
                        var shaped = edits is { Heights.Any: true } && edits.Heights.Get(sx, sz) is { Mask: > 0 } e ? natural + (e.Target - natural) * (e.Mask / 255f) : natural;
                        var bed = BedOf(t).Get(sx, sz);
                        kinds[j + Reach, i + Reach] = bed.On;
                        if (Math.Abs(i) <= 20 && Math.Abs(j) <= 20)
                            text.Append(bed.On);
                        if (bed.On == 6)
                            continue;
                        var y = bed.On > 0 ? Trackbed.Apply(bed, shaped) : shaped;
                        var (dx, dz, top) = TerrainSource.ToWalls((int)x, (int)z, walls);
                        y = top ?? y;
                        obj.Append(CultureInfo.InvariantCulture, $"v {x + dx - middle.X:0.000} {y - height:0.000} {z + dz - middle.Z:0.000}\n");
                        ids[j + Reach, i + Reach] = ++count;
                        (ys[j + Reach, i + Reach], moved[j + Reach, i + Reach], was[j + Reach, i + Reach]) = (y, dx != 0f || dz != 0f, shaped);
                    }

                    if (Math.Abs(j) <= 20)
                        text.Append('\n');
                }

                for (var j = 0; j < 2 * Reach; j++)
                    for (var i = 0; i < 2 * Reach; i++)
                    {
                        var (p, q, r, s) = (ids[j, i], ids[j, i + 1], ids[j + 1, i + 1], ids[j + 1, i]);
                        if (p > 0 && q > 0 && r > 0 && s > 0)
                            obj.Append(CultureInfo.InvariantCulture, $"g ground{kinds[j, i]}\nf {p} {s} {r} {q}\n");
                    }

                // (The steepest the ground's drawn between samples side by side within 30 m of the portal, but across a wall (either drawn
                // against it), and steeper than it was before the trackbed shaped it: more than a cut's side and a sample's rounding is a
                // step, but where a road's bed beside it is met as a steep bank (Trackbed.Steepest: across the samples, aslant, so much the
                // more).)
                var steps = new List<(double Step, int I, int J, byte A, byte B)>();
                for (var j = Reach - 30; j <= Reach + 30; j++)
                    for (var i = Reach - 30; i <= Reach + 30; i++)
                        foreach (var (di, dj) in new[] { (1, 0), (0, 1) })
                            if (ids[j, i] > 0 && ids[j + dj, i + di] > 0 && !moved[j, i] && !moved[j + dj, i + di])
                                if (Math.Abs(ys[j, i] - ys[j + dj, i + di]) > Math.Abs(was[j, i] - was[j + dj, i + di]) + 0.05)
                                    steps.Add((Math.Abs(ys[j, i] - ys[j + dj, i + di]), i - Reach, j - Reach, kinds[j, i], kinds[j + dj, i + di]));
                var worst = steps.OrderByDescending(s => s.Step).Take(3).ToList();
                run.Check(worst.Count == 0 || worst[0].Step <= Trackbed.Steepest * Math.Sqrt(2.0) + 0.1,
                    $"{name}: the ground steps at most {(worst.Count > 0 ? worst[0].Step : 0.0):0.00} m between samples ({string.Join("; ", worst.Select(w => FormattableString.Invariant($"{w.Step:0.00} m at {w.I},{w.J} kinds {w.A}/{w.B}")))})");
                File.WriteAllText(Path.Combine(run.Folder, name + ".obj"), obj.ToString());
                File.WriteAllText(Path.Combine(run.Folder, name + "-kinds.txt"), text.ToString());
                notes.AppendLine(CultureInfo.InvariantCulture,
                    $"  {(far ? "last" : "first")} portal at ({middle.X:0.0},{middle.Z:0.0}) h {height:0.00}, way out ({way.X * (far ? 1 : -1):0.000},{way.Z * (far ? 1 : -1):0.000}), left ({left.X:0.000},{left.Z:0.000})");
            }
        }

        File.WriteAllText(Path.Combine(run.Folder, "tunnels.txt"), notes.ToString());
        run.Note(notes.ToString());
        run.Write();
        return run.Passed ? 0 : 1;
    }
}
