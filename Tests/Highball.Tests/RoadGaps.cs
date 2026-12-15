using System.Globalization;
using System.Text;
using Highball.World;

namespace Highball.Tests;

/// Roads over gaps (RoadBridges.GapsOn): roads laid on ground made up here, across a ravine 30 m wide and 15 m deep and on over a broad
/// dip 200 m wide and 4 m deep, graded as the Roads page grades them. One road one piece, another two pieces meeting in the ravine. Whether
/// each carries straight over the ravine and is bridged there, one bridge from rim to rim (the two pieces' too), its ground left as it is
/// there; whether each follows the dip down with no bridge; and what's built, its girders concrete under its deck down to the depth the
/// road bridges over track are (written out as a model, .obj, to look at). The game isn't started.
public static class RoadGaps
{
    public const string Name = "road-gaps";

    private static readonly Tile Home = new(500, 216);
    private static readonly double MidX = (Home.I + 0.5) * Tiles.Size, MidZ = -(Home.J + 0.5) * Tiles.Size;

    /// Read only, the route itself (road-gaps route): the road bridges over gaps its roads would have as they're graded now, each where
    /// it is and how long; and how long finding them took, a tile at a time as the game does.
    public static double[]? Line;

    public static int Route()
    {
        var run = new Run(Name + "-route");
        var folder = Path.GetFullPath(TileFiles.RouteFolder);
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Open();
        network.ReadAll();
        var roads = new RoadNetwork(folder, Regions.Load(folder));
        roads.Open();
        Func<double, double, double> ground = (x, z) => TunnelRoute.Ground(folder, (x, z));
        var tiles = Directory.EnumerateDirectories(folder, "Roads", SearchOption.AllDirectories)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.xml")).Select(f => TileFiles.TileOfName(Path.GetFileNameWithoutExtension(f))).OfType<Tile>().Distinct().ToList();
        foreach (var tile in tiles)
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                    roads.EnsureLoaded(new Tile(tile.I + di, tile.J + dj));
        var bridging = new RoadBridges(network, roads);
        foreach (var tile in tiles)
            bridging.RoadDecksIn(tile, ground);
        var c = CultureInfo.InvariantCulture;
        var notes = new StringBuilder();
        var (count, slowest, total) = (0, 0.0, 0.0);
        foreach (var tile in tiles)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var decks = bridging.RoadDecksIn(tile, ground).Where(d => d.Object is null).ToList();
            var ms = watch.Elapsed.TotalMilliseconds;
            (slowest, total) = (Math.Max(slowest, ms), total + ms);
            var pieces = roads.TileSegments.TryGetValue(tile, out var set) ? set.Count : 0;
            notes.AppendLine(string.Create(c, $"tile {tile.I} {tile.J}: {pieces} road pieces, {decks.Count} bridges over gaps, {ms:0.0} ms"));
            foreach (var deck in decks)
            {
                count++;
                var length = 0.0;
                for (var k = 1; k < deck.Points.Count; k++)
                    length += Math.Sqrt(Math.Pow(deck.Points[k].X - deck.Points[k - 1].X, 2) + Math.Pow(deck.Points[k].Z - deck.Points[k - 1].Z, 2));
                var mid = deck.Points[deck.Points.Count / 2];
                var high = deck.Points.Max(pt => pt.Y - ground(pt.X, pt.Z));
                notes.AppendLine(string.Create(c, $"  at {mid.X:0} {-mid.Z:0}: {length:0} m long, up to {high:0.0} m over the ground"));
            }
        }

        // (Where each road crosses track: the rail there, the ground as it lies along the road 25 m out each side, the road's height; and
        // whether it's on a bridge.)
        foreach (var road in roads.Segments.Values)
        {
            var heights = RoadNetwork.HeightsFor(road);
            var steps = Math.Max(1, (int)Math.Ceiling(road.Part.Length));
            foreach (var track in network.SegmentsNear(road.Part.At(0.5), road.Part.Length * 0.5 + 10.0))
                for (var k = 0; k <= steps; k++)
                {
                    var t = k / (double)steps;
                    var p = road.Part.At(t);
                    if (track.Part.DistanceTo(p) > 0.5)
                        continue;
                    var rail = network.ProfileOf(track).HeightAt(track.Part.NearestShare(p)) + 0.6847;
                    var (back, ahead) = (road.Part.At(Math.Max(t - 25.0 / road.Part.Length, 0.0)), road.Part.At(Math.Min(t + 25.0 / road.Part.Length, 1.0)));
                    notes.AppendLine(string.Create(c, $"road {road.Id} over track {track.Id} at {p.X:0} {-p.Z:0} ({t:0.00} along, {road.Part.Length:0} m long): rail {rail:0.0}, " +
                        $"ground under {ground(p.X, p.Z) - rail:0.0}, 25 m back {ground(back.X, back.Z) - rail:0.0}, 25 m on {ground(ahead.X, ahead.Z) - rail:0.0} over the rail; " +
                        $"road {RoadNetwork.HeightAlong(heights, t) - rail:0.0} over it; bridge by hand {bridging.RoadBridgeOver(road)?.Id.ToString() ?? "none"}; gaps {string.Join(" ", bridging.GapsOn(road, ground).Select(g => $"{g.From:0.00}-{g.To:0.00}"))}; held up to {(bridging.TrackLeast(road, heights.Length) is { } held ? (held.Max() - rail).ToString("0.0", c) : "nothing")} over the rail; in a tunnel {network.InTunnel(track.Part.At(track.Part.NearestShare(p)))}; formation {network.ProfileOf(track).HeightAt(track.Part.NearestShare(p)) - rail:0.00}"));
                    break;
                }
        }

        // (Each road's costs: its gaps, how it's held, its tunnels' and track's least heights.)
        foreach (var road in roads.Segments.Values)
        {
            var n = RoadNetwork.HeightsFor(road).Length;
            var w = System.Diagnostics.Stopwatch.StartNew();
            var g = bridging.GapsOn(road, ground);
            var tg = w.Elapsed.TotalMilliseconds;
            w.Restart(); bridging.RoadLeast()(road, n); var tl = w.Elapsed.TotalMilliseconds;
            w.Restart(); bridging.TunnelLeast(road, n); var tt = w.Elapsed.TotalMilliseconds;
            w.Restart(); bridging.TrackLeast(road, n); var tk = w.Elapsed.TotalMilliseconds;
            if (tg + tl > 5.0)
                notes.AppendLine(string.Create(c, $"cost road {road.Id} ({road.Part.Length:0} m, {n} heights, {g.Count} gaps): gaps {tg:0.0} ms, held {tl:0.0} (tunnels {tt:0.0}, track {tk:0.0})"));
        }

        foreach (var objects in network.TileObjects.Values)
            foreach (var o in objects.Values.Where(RoadBridges.IsRoadBridge))
            {
                var w = System.Diagnostics.Stopwatch.StartNew();
                var of = bridging.RoadOf(o);
                var tr = w.Elapsed.TotalMilliseconds;
                w.Restart(); bridging.PiersOf(o); var tp = w.Elapsed.TotalMilliseconds;
                w.Restart(); var decks = bridging.RoadDecksIn(o.Tile, ground); var td = w.Elapsed.TotalMilliseconds;
                w.Restart(); foreach (var s in of) bridging.GapsOn(s, ground); var tg = w.Elapsed.TotalMilliseconds;
                notes.AppendLine(string.Create(c, $"cost bridge {o.Id}: its road {of.Count} pieces {tr:0.0} ms, piers {tp:0.0}, its tile's decks {td:0.0} ({decks.Count}), its road's gaps {tg:0.0}"));
            }

        // (Along a line between two road ends given (road-gaps route x0 z0 x1 z1, z north): the ground as it lies, the track crossed and its rail.)
        if (Line is { } line)
        {
            var (x0, z0, x1, z1) = (line[0], -line[1], line[2], -line[3]);
            var length = Math.Sqrt((x1 - x0) * (x1 - x0) + (z1 - z0) * (z1 - z0));
            for (var s = 0.0; s <= length; s += 5.0)
            {
                var (x, z) = (x0 + (x1 - x0) * s / length, z0 + (z1 - z0) * s / length);
                var near = network.SegmentsNear((x, z), 3.0).Select(t => $"track {t.Id} rail {network.ProfileOf(t).HeightAt(t.Part.NearestShare((x, z))) + 0.6847:0.0}{(network.InTunnel((x, z)) ? " in a tunnel" : "")}");
                notes.AppendLine(string.Create(c, $"  {s:0} m: ground {ground(x, z):0.0} {string.Join(", ", near)}"));
            }
        }

        run.Note(string.Create(c, $"{tiles.Count} tiles with roads; {count} road bridges over gaps; finding them {total:0} ms in all, {slowest:0.0} ms the slowest tile"));
        run.Note(notes.ToString());
        run.Write();
        return 0;
    }

    public static int Check()
    {
        var run = new Run(Name);
        var c = CultureInfo.InvariantCulture;
        const double Rim = 100.0, Ravine = 15.0, RavineHalf = 15.0, DipAt = 250.0, DipHalf = 100.0, Dip = 4.0;
        Func<double, double, double> ground = (x, _) =>
        {
            var u = x - MidX;
            if (Math.Abs(u) < RavineHalf)
                return Rim - Ravine;
            var d = Math.Abs(u - DipAt);
            return d < DipHalf ? Rim - Dip * 0.5 * (1.0 + Math.Cos(Math.PI * d / DipHalf)) : Rim;
        };

        var folder = Path.Combine(run.Folder, "route");
        Directory.CreateDirectory(folder);
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Begin();
        var roads = new RoadNetwork(folder, Regions.Load(folder));
        roads.Begin();
        var bridging = new RoadBridges(network, roads);

        // (One road one piece; another 60 m off, two pieces meeting in the ravine's middle.)
        var (a, b) = ((MidX - 300.0, MidZ), (MidX + 450.0, MidZ));
        var one = roads.AddSegment(roads.NewNode(a.Item1, Rim, a.Item2), roads.NewNode(b.Item1, Rim, b.Item2), TrackPart.Straight(a, b), RoadType.Collector, "Asphalt");
        var (p, m, q) = ((MidX - 300.0, MidZ + 60.0), (MidX, MidZ + 60.0), (MidX + 450.0, MidZ + 60.0));
        var middle = roads.NewNode(m.Item1, Rim, m.Item2);
        var first = roads.AddSegment(roads.NewNode(p.Item1, Rim, p.Item2), middle, TrackPart.Straight(p, m), RoadType.Collector, "Asphalt");
        var second = roads.AddSegment(middle, roads.NewNode(q.Item1, Rim, q.Item2), TrackPart.Straight(m, q), RoadType.Collector, "Asphalt");
        roads.Regrade([one, first, second], ground, _ => null, bridging.RoadLeast());

        double Surface(RoadSegment s, double x) => RoadNetwork.HeightAlong(RoadNetwork.HeightsFor(s), s.Part.NearestShare((x, s.Part.At(0.0).Z)));
        foreach (var (name, over, along) in new[] { ("one piece", one, one), ("two pieces", first, second) })
        {
            var deepest = Surface(over, MidX - 0.5);
            run.Check(deepest > Rim - 2.0, string.Create(c, $"{name}: carried over the ravine, its surface {deepest - Rim:0.00} m from the rims' height over its middle (the ravine {Ravine:0} m deep)"));
            var low = Surface(along, MidX + DipAt);
            // (As roads did before they were carried over gaps: their vertical curves round off its bottom.)
            run.Check(low < Rim - 1.5, string.Create(c, $"{name}: follows the dip down, its surface {low - Rim:0.00} m at the dip's bottom (the ground {-Dip:0.00}; graded as roads were before, -2.02)"));
        }

        var decks = Enumerable.Range(-1, 3).SelectMany(dj => Enumerable.Range(-1, 3).Select(di => new Tile(Home.I + di, Home.J + dj)))
            .SelectMany(t => bridging.RoadDecksIn(t, ground)).Where(d => d.Object is null).ToList();
        run.Check(decks.Count == 2, $"{decks.Count} road bridges over gaps (should be 2: one each road, the two pieces' one)");
        foreach (var deck in decks)
        {
            var (from, to) = (deck.Points.Min(pt => pt.X) - MidX, deck.Points.Max(pt => pt.X) - MidX);
            run.Check(from <= -RavineHalf + 1.5 && from >= -RavineHalf - 5.0 && to >= RavineHalf - 1.5 && to <= RavineHalf + 5.0,
                string.Create(c, $"bridge from {from:0.0} to {to:0.0} m (the ravine's rims at -{RavineHalf:0} and {RavineHalf:0})"));
            run.Check(deck.Points.All(pt => Math.Abs(pt.X - MidX - DipAt) > DipHalf), "no bridge in the dip");
        }

        foreach (var (name, s) in new[] { ("one piece", one), ("first of two", first), ("second of two", second) })
        {
            var bridged = bridging.RoadBridged(s, ground) ?? [];
            var over = s.Part.NearestShare((MidX - (s == second ? -5.0 : 5.0), s.Part.At(0.0).Z));
            var dip = s.Part.NearestShare((MidX + DipAt, s.Part.At(0.0).Z));
            run.Check(bridged.Any(t => over >= t.From && over <= t.To) && (s == first || !bridged.Any(t => dip >= t.From && dip <= t.To)),
                $"{name}: its ground left as it is over the ravine ({string.Join(", ", bridged.Select(t => $"{t.From:0.000}-{t.To:0.000}"))}), not in the dip");
        }

        // What's built: concrete girders under the deck, as deep as over track.
        var obj = new StringBuilder();
        var count = 0;
        var girderFoot = double.MaxValue;
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
            {
                var tile = new Tile(Home.I + di, Home.J + dj);
                var (vertices, indices) = BridgeMeshes.Lay(tile, [], network, ground, bridging.RoadDecksIn(tile, ground)).Arrays();
                var (x0, z0) = (tile.I * Tiles.Size, -tile.J * Tiles.Size);
                foreach (var v in vertices)
                {
                    var (x, y, z) = (v.Position.X + x0 - MidX, v.Position.Y - Rim, v.Position.Z + z0 - MidZ);
                    if (Math.Abs(x) < 3.0 && y > -2.05)
                        girderFoot = Math.Min(girderFoot, y);
                    obj.Append(c, $"v {x:0.000} {y:0.000} {z:0.000}\n");
                }

                for (var k = 0; k + 2 < indices.Length; k += 3)
                    obj.Append(c, $"f {count + indices[k] + 1} {count + indices[k + 1] + 1} {count + indices[k + 2] + 1}\n");
                count += vertices.Length;
            }

        File.WriteAllText(Path.Combine(run.Folder, "road-gaps.obj"), obj.ToString());
        var surface = Surface(one, MidX) - Rim;
        run.Check(count > 0 && Math.Abs(surface - girderFoot - RoadBridges.RoadBridgeBelow) < 0.1,
            string.Create(c, $"{count} vertices; the girders' feet {surface - girderFoot:0.00} m under the road over the ravine (over track: {RoadBridges.RoadBridgeBelow:0.00})"));

        run.Write();
        return run.Passed ? 0 : 1;
    }
}
