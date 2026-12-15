using System.Globalization;
using System.Text;
using Highball.World;
using RailWerkz.Core.IO;

namespace Highball.Tests;

/// Read only, the route itself: the tunnels round tracks 5655, 5672 and 5675 (Cajon Summit), what they're made of, and the roads that
/// cross them: their heights, the least the tunnels hold them at, and the ground under them, written out to look at.
public static class TunnelRoute
{
    public const string Name = "tunnel-route";

    private static readonly int[] Tracks = [5655, 5672, 5675];

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.GetFullPath(TileFiles.RouteFolder);
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Open();
        network.ReadAll();
        var roads = new RoadNetwork(folder, Regions.Load(folder));
        roads.Open();
        network.RoadsUnder = roads;
        var o = new StringBuilder();
        var tiles = new HashSet<Tile>();
        // (The tracks within 400 m of the spot, whatever they're numbered now.)
        var spot = (X: -1954450.0, Z: 283980.0);
        var near = network.Segments.Values.Where(s => s.Part.DistanceTo(spot) < 400.0).Select(s => s.Id).ToList();
        foreach (var id in near)
        {
            if (!network.Segments.TryGetValue(id, out var s))
            {
                o.AppendLine(CultureInfo.InvariantCulture, $"track {id}: none");
                continue;
            }

            var p = network.ProfileOf(s);
            o.AppendLine(CultureInfo.InvariantCulture, $"track {id}: {s.TrackType} {s.Part.Length:0.0} m, tile {s.Tile}, from {s.Part.At(0)} to {s.Part.At(1)}");
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                    tiles.Add(new Tile(s.Tile.I + di, s.Tile.J + dj));
        }

        foreach (var tile in tiles)
            roads.EnsureLoaded(tile);
        var bridging = new RoadBridges(network, roads);
        var least = bridging.RoadLeast();
        var seen = new HashSet<int>();
        foreach (var tile in tiles)
        {
            if (!network.TileSegments.ContainsKey(tile))
                continue;
            foreach (var t in network.TunnelsNear(tile))
            {
                if (!seen.Add(t.Object.Id))
                    continue;
                var (a, _, ha) = t.Along.Point(network, t.Along.From);
                var (b, _, hb) = t.Along.Point(network, t.Along.To);
                o.AppendLine(CultureInfo.InvariantCulture,
                    $"tunnel {t.Object.Id}: {t.Object.Bore} box {t.Box}, along tracks {string.Join(",", t.Along.Run.Select(r => r.Segment.Id))} {t.Along.From:0.0}-{t.Along.To:0.0} ({t.Along.To - t.Along.From:0.0} m), from ({a.X:0.0},{a.Z:0.0}) h {ha:0.00} to ({b.X:0.0},{b.Z:0.0}) h {hb:0.00}, members {string.Join(";", t.Members.Select(m => string.Join(",", m.Run.Select(r => r.Segment.Id))))} offsets {string.Join(",", t.Offsets.Select(x => x.ToString("0.00", CultureInfo.InvariantCulture)))}, middle {t.Middle:0.00} half {t.BoreHalf:0.00} top {t.Top:0.00} head {t.Head:0.00}");
                foreach (var road in bridging.RoadsOver(t.Along, t.Along.From, t.Along.To))
                {
                    var n = road.Heights.Length;
                    var held = least(road, n);
                    // (Held up by the tunnels no further than it needs to be: its stations more than 50 m along it from any over a tunnel
                    // held no higher than the ground there, where the ground's over the fill on the tunnel it crosses.)
                    var over = bridging.TunnelLeast(road, n) ?? [];
                    var step = road.Part.Length / Math.Max(n - 1, 1);
                    var top = over.Length == 0 ? -1 : Array.IndexOf(over, over.Max());
                    var worst = 0.0;
                    for (var k = 0; k < over.Length; k++)
                        if (Math.Abs(k - top) * step > 50.0)
                            worst = Math.Max(worst, over[k] - Ground(folder, road.Part.At(n == 1 ? 0.5 : k / (double)(n - 1))));
                    if (over.Length > 0 && over[top] <= Ground(folder, road.Part.At(n == 1 ? 0.5 : top / (double)(n - 1))))
                        run.Check(worst <= 0.0, $"road {road.Id} over tunnel {t.Object.Id}: held up 50 m past the tunnel at most {worst:0.00} m over the ground");
                    var (first, last) = RoadNetwork.EndsOf(road);
                    o.AppendLine(CultureInfo.InvariantCulture, $"  road {road.Id} {road.Type} {road.Part.Length:0.0} m, {n} stations, tile {road.Tile}, first node {first.Id} y {first.Y:0.00} ground {Ground(folder, (first.X, first.Z)):0.00}, last node {last.Id} y {last.Y:0.00} ground {Ground(folder, (last.X, last.Z)):0.00}");
                    for (var k = 0; k < n; k++)
                    {
                        var at = road.Part.At(n == 1 ? 0.5 : k / (double)(n - 1));
                        o.AppendLine(CultureInfo.InvariantCulture,
                            $"    {k,3} ({at.X:0.0},{at.Z:0.0}) h {road.Heights[k]:0.00} least {(held is null ? double.NaN : held[k]):0.00} ground {Ground(folder, at):0.00}");
                    }
                }
            }
        }

        // (Every road round them: any more than 3 m over the ground anywhere, how far and where; and every crossing within 40 m of a tunnel.)
        foreach (var road in tiles.Where(roads.TileSegments.ContainsKey).SelectMany(t => roads.TileSegments[t]).Distinct().OrderBy(r => r.Id))
        {
            var n = road.Heights.Length;
            if (n < 2)
                continue;
            var over = Enumerable.Range(0, n).Select(k => (K: k, Up: road.Heights[k] - Ground(folder, road.Part.At(k / (double)(n - 1))))).MaxBy(x => x.Up);
            var (first, last) = RoadNetwork.EndsOf(road);
            if (over.Up > 3.0)
                o.AppendLine(CultureInfo.InvariantCulture,
                    $"high road {road.Id} {road.Type} {road.Part.Length:0.0} m: {over.Up:0.00} m over the ground at station {over.K}/{n - 1} ({road.Part.At(over.K / (double)(n - 1)).X:0.0},{road.Part.At(over.K / (double)(n - 1)).Z:0.0}); nodes {first.Id} y {first.Y:0.00} (ground {Ground(folder, (first.X, first.Z)):0.00}, {first.Segments.Count} pieces) {last.Id} y {last.Y:0.00} (ground {Ground(folder, (last.X, last.Z)):0.00}, {last.Segments.Count} pieces); heights {string.Join(" ", road.Heights.Select(h => h.ToString("0.0", CultureInfo.InvariantCulture)))}");
        }

        foreach (var tile in tiles)
            if (network.TileObjects.TryGetValue(tile, out var objects))
                foreach (var c in objects.Values.Where(x => x.Kind == ObjectKind.Crossing))
                    foreach (var t in network.TunnelsNear(tile).Where(t => t.Along.Point(network, t.Along.Nearest((c.X, c.Z)).S).At is var at && Math.Sqrt((at.X - c.X) * (at.X - c.X) + (at.Z - c.Z) * (at.Z - c.Z)) < 40.0 && t.Along.Nearest((c.X, c.Z)).S is var s && s >= t.Along.From - 5.0 && s <= t.Along.To + 5.0))
                        o.AppendLine(CultureInfo.InvariantCulture, $"crossing {c.Id} at ({c.X:0.0},{c.Z:0.0}) y {c.Y:0.00} over tunnel {t.Object.Id}");

        // (The roads over them graded again as the editor would (in a change never kept, so nothing's saved): how far over the ground
        // each is, at most and most often.)
        var crossing = seen.SelectMany(id => tiles.Where(network.TileSegments.ContainsKey).SelectMany(network.TunnelsNear).Where(t => t.Object.Id == id).Take(1))
            .SelectMany(t => bridging.RoadsOver(t.Along, t.Along.From, t.Along.To)).Distinct().ToList();
        roads.Begin();
        roads.Regrade(crossing, (x, z) => Ground(folder, (x, z)), _ => null, least);
        foreach (var road in crossing)
        {
            var n = road.Heights.Length;
            var above = Enumerable.Range(0, n).Select(k => road.Heights[k] - Ground(folder, road.Part.At(n == 1 ? 0.5 : k / (double)(n - 1)))).ToList();
            o.AppendLine(CultureInfo.InvariantCulture, $"regraded road {road.Id}: over the ground at most {above.Max():0.00} m, under it at most {-above.Min():0.00} m, middling {above.Order().ElementAt(n / 2):0.00} m");
            run.Check(above.Max() < 1.5, $"road {road.Id} graded again over the tunnels: at most {above.Max():0.00} m over the ground");
        }

        foreach (var tile in tiles)
            if (network.TileObjects.TryGetValue(tile, out var all))
                foreach (var x in all.Values.Where(x => x.Kind is ObjectKind.Bridge or ObjectKind.Crossing or ObjectKind.Tunnel))
                    o.AppendLine(CultureInfo.InvariantCulture, $"object {x.Id} {x.Kind} {x.Model} at ({x.X:0.0},{x.Z:0.0}) y {x.Y:0.00} to ({x.EndX:0.0},{x.EndZ:0.0})");

        foreach (var tile in tiles)
            if (network.TileObjects.TryGetValue(tile, out var all))
                foreach (var x in all.Values.Where(x => x.Kind is ObjectKind.Crossing))
                    if (Crossings.Lay(x, network.SegmentsNear, network.ProfileOf, (gx, gz) => Ground(folder, (gx, gz))) is { } l)
                        o.AppendLine(CultureInfo.InvariantCulture, $"layout {x.Id}: tracks {string.Join(",", l.Tracks.Select(t => $"{t.S:0.0}@{t.Y:0.00}"))} ends {l.HeightAt(l.RoadFrom, 0.0):0.00} {l.HeightAt(l.RoadTo, 0.0):0.00} ground {l.GroundAt(l.RoadFrom):0.00} {l.GroundAt(l.RoadTo):0.00}");

        // (The high roads graded again in memory every way the game might: the ground in or not (NaN), their ends held or not.)
        var high = new[] { 219, 220, 221 }.Where(roads.Segments.ContainsKey).Select(id => roads.Segments[id]).ToList();
        if (high.Count > 0)
        {
            var saved = high.ToDictionary(r => r, r => r.Heights);
            foreach (var (name, groundAt) in new (string, Func<double, double, double>)[] { ("ground", (x, z) => Ground(folder, (x, z))), ("no ground", (_, _) => double.NaN),
                         ("ground half", (x, z) => x > -1954460.0 ? double.NaN : Ground(folder, (x, z))) })
            {
                foreach (var r in high)
                    r.Heights = saved[r];
                roads.Regrade(high, groundAt, _ => null, least);
                o.AppendLine(CultureInfo.InvariantCulture, $"try {name}: {string.Join("; ", high.Select(r => $"{r.Id} {string.Join(" ", r.Heights.Select(h => h.ToString("0.0", CultureInfo.InvariantCulture)))}"))}");
                foreach (var r in high)
                    r.Heights = [];
                roads.Regrade(high, groundAt, _ => null, least);
                o.AppendLine(CultureInfo.InvariantCulture, $"try {name} fresh: {string.Join("; ", high.Select(r => $"{r.Id} {string.Join(" ", r.Heights.Select(h => h.ToString("0.0", CultureInfo.InvariantCulture)))}"))}");
            }
        }

        // (The hand-shaped ground round each box tunnel's portals: where the trackbed leaves it other than it was shaped, by how much, and
        // what kind of trackbed sample it is, and where it is from the nearest portal: along the track from it (out positive) and across.)
        var store = new TileEditStore();
        var boxes = tiles.Where(network.TileSegments.ContainsKey).SelectMany(network.TunnelsNear).Where(t => t.Box).DistinctBy(t => t.Object.Id).ToList();
        foreach (var tunnel in boxes)
        {
            var kinds = new Dictionary<string, (int Count, double Most, string Where)>();
            var portals = new[] { (tunnel.Along.From, -1.0), (tunnel.Along.To, 1.0) }.Select(p => (P: tunnel.Along.Point(network, p.Item1), Out: p.Item2)).ToList();
            var (minX, maxX) = (portals.Min(p => p.P.At.X) - 60.0, portals.Max(p => p.P.At.X) + 60.0);
            var (minZ, maxZ) = (portals.Min(p => p.P.At.Z) - 60.0, portals.Max(p => p.P.At.Z) + 60.0);
            for (var z = Math.Floor(minZ); z <= maxZ; z++)
                for (var x = Math.Floor(minX); x <= maxX; x++)
                {
                    var tile = Tiles.Under((x, z));
                    if (store.Find(tile) is not { } edits)
                        continue;
                    var (x0, z0) = (tile.I * Tiles.Size, -(tile.J + 1) * Tiles.Size);
                    var (sx, sz) = ((int)(x - x0), (int)(z - z0));
                    if (!edits.Heights.Any || edits.Heights.Get(sx, sz) is not { Mask: > 0 } edit)
                        continue;
                    var natural = (float)Ground(folder, (x, z));
                    var shaped = natural + (edit.Target - natural) * (edit.Mask / 255f);
                    var bed = edits.Trackbed.Any ? edits.Trackbed.Get(sx, sz) : default;
                    var final = bed.On > 0 ? Trackbed.Apply(bed, shaped) : shaped;
                    var off = final - shaped;
                    if (Math.Abs(off) < 0.3)
                        continue;
                    var nearest = portals.MinBy(p => (p.P.At.X - x) * (p.P.At.X - x) + (p.P.At.Z - z) * (p.P.At.Z - z));
                    var (wx, wz) = (nearest.P.Way.X * nearest.Out, nearest.P.Way.Z * nearest.Out);
                    var (along, across) = ((x - nearest.P.At.X) * wx + (z - nearest.P.At.Z) * wz, -(x - nearest.P.At.X) * wz + (z - nearest.P.At.Z) * wx);
                    var key = $"On {bed.On} {(off > 0 ? "held up" : "cut down")}";
                    var k = kinds.GetValueOrDefault(key);
                    kinds[key] = (k.Count + 1, Math.Max(k.Most, Math.Abs(off)), Math.Abs(off) > k.Most ? FormattableString.Invariant($"{along:0.0} out, {across:0.0} across (Level {bed.Level - nearest.P.Height:0.0}, Distance {bed.Distance - nearest.P.Height:0.0} over the track)") : k.Where);
                }

            foreach (var (key, (count, most, where)) in kinds.OrderBy(kv => kv.Key))
                o.AppendLine(CultureInfo.InvariantCulture, $"edits round tunnel {tunnel.Object.Id}: {key}: {count} samples, most {most:0.0} m at {where}");
        }

        // (Behind each box tunnel's wing walls, every 4 m out from its portals: the trackbed as saved, the ground as downloaded and as
        // shaped by hand, and the ground left, against the wall's top.)
        foreach (var tunnel in boxes)
            foreach (var (s, outward) in new[] { (tunnel.Along.From, -1.0), (tunnel.Along.To, 1.0) })
                foreach (var side in new[] { -1.0, 1.0 })
                {
                    var line = new StringBuilder();
                    for (var past = 2.0; past <= Trackbed.WingAlong * tunnel.Head + 8.0; past += 4.0)
                    {
                        var (at, way, height) = tunnel.Along.Point(network, s + outward * past);
                        var left = (X: -way.Z, Z: way.X);
                        var wing = Trackbed.WingAt(past, tunnel.BoreHalf, tunnel.Head);
                        var across = tunnel.Middle + side * ((wing?.Out ?? tunnel.BoreHalf) + Trackbed.Wing + 0.7);
                        var (x, z) = (Math.Round(at.X + left.X * across), Math.Round(at.Z + left.Z * across));
                        var tile = Tiles.Under((x, z));
                        var edits = store.Find(tile);
                        var (x0, z0) = (tile.I * Tiles.Size, -(tile.J + 1) * Tiles.Size);
                        var (sx, sz) = ((int)(x - x0), (int)(z - z0));
                        var natural = (float)Ground(folder, (x, z));
                        var shaped = edits is { Heights.Any: true } && edits.Heights.Get(sx, sz) is { Mask: > 0 } e ? natural + (e.Target - natural) * (e.Mask / 255f) : natural;
                        var bed = edits is { Trackbed.Any: true } ? edits.Trackbed.Get(sx, sz) : default;
                        var final = bed.On > 0 ? Trackbed.Apply(bed, shaped) : shaped;
                        line.Append(CultureInfo.InvariantCulture, $" | {past:0} m: On {bed.On} natural {natural - height:0.0} shaped {shaped - height:0.0} left {final - height:0.0} top {wing?.Top ?? 0.0:0.0}");
                    }

                    o.AppendLine(CultureInfo.InvariantCulture, $"behind tunnel {tunnel.Object.Id} {(outward < 0 ? "first" : "last")} portal {(side > 0 ? "left" : "right")}:{line}");
                }

        File.WriteAllText(Path.Combine(run.Folder, "tunnels.txt"), o.ToString());
        run.Note(o.ToString());
        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static readonly Dictionary<Tile, float[]?> Heights = [];

    /// The ground as downloaded (Heights.bin, rows north to south) at a place in the route's metres.
    internal static double Ground(string folder, (double X, double Z) at)
    {
        var tile = Tiles.Under(at);
        if (!Heights.TryGetValue(tile, out var h))
        {
            var path = Path.Combine(TileFiles.FolderOf(tile), "Heights.bin");
            h = null;
            if (File.Exists(path))
            {
                using var r = Files.OpenDeflated(path, "HBH1"u8);
                var n = r.ReadInt32();
                r.ReadSingle();
                h = new float[n * n];
                r.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(h.AsSpan()));
            }

            Heights[tile] = h;
        }

        if (h is null)
            return double.NaN;
        var side = (int)Math.Sqrt(h.Length);
        var (x0, z0) = (tile.I * Tiles.Size, -(tile.J + 1) * Tiles.Size);
        var (gx, gz) = ((int)Math.Round(at.X - x0), (int)Math.Round(at.Z - z0));
        // (Stored south first: row 0 the tile's south edge.)
        return h[(side - 1 - Math.Clamp(gz, 0, side - 1)) * side + Math.Clamp(gx, 0, side - 1)];
    }
}
