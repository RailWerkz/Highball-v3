using System.Globalization;
using System.Text;
using Highball.World;

namespace Highball.Tests;

/// Tunnels and road bridges on ground made up here, set as the editor's Bridges & Tunnels and Roads pages set them. A track laid through a
/// ridge: where it's deep enough for a tunnel (TunnelCandidates), a tunnel set on it; the ground over it left whole (the trackbed's
/// samples there), its mouths open, the cut outside it dug; its bore's width for one track and for two at 14 ft. A road laid across a
/// track and made a bridge over it: the road graded up to 23 ft over the rail, no steeper than its steepest grade, the ground under it
/// left, its piers clear of the track. A box tunnel (cut and cover) set on flat ground: the ground built up over it, its mouths open,
/// level between its wing walls and kept to their tops behind them; a road across it graded up over its fill, no steeper than its
/// steepest, the fill not cut down beside it; two tracks in one, their portals' mouths only across its inside. A tunnel OpenStreetMap has where there's track: found. A track laid
/// over a hill 60 m high and 1.5 km across: graded through it, no bridges on its way to it, no steeper than its steepest, a tunnel found
/// through it; one up a climb steeper than that the whole way: none found. Each written out
/// as a model (.obj) to look at, the tunnels' portals with the ground round them. The game isn't started.
public static class BridgesTunnels
{
    public const string Name = "bridges-tunnels";

    private static readonly Tile Home = new(500, 216);
    private static readonly double MidX = (Home.I + 0.5) * Tiles.Size, MidZ = -(Home.J + 0.5) * Tiles.Size;

    public static int Check()
    {
        var run = new Run(Name);
        Tunnel(run, "one track", [0.0]);
        Tunnel(run, "two at 14 ft", [0.0, 4.2672]);
        RoadBridge(run);
        BoxTunnel(run);
        TurnedBox(run);
        RoadOverBox(run);
        TwoInABox(run);
        BoxPastSegment(run);
        OsmTunnel(run);
        Hill(run);
        Climb(run);
        run.Write();
        return run.Passed ? 0 : 1;
    }

    /// The trackbed sample at a place (route metres) in Home.
    private static TrackbedSample SampleAt(EditGrid<TrackbedSample> grid, double x, double z) =>
        grid.Get((int)Math.Round(x - Home.I * Tiles.Size), (int)Math.Round(z + (Home.J + 1) * Tiles.Size));

    private static void Tunnel(Run run, string name, double[] tracks)
    {
        var folder = Path.Combine(run.Folder, "route", "tunnel-" + name.Replace(' ', '-'));
        Directory.CreateDirectory(folder);
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Begin();
        // (A ridge across the track, 45 m high, its sides falling 1 in 3.)
        Func<double, double, double> ground = (x, _) => 100.0 + Math.Max(0.0, 45.0 - Math.Abs(x - MidX) / 3.0);
        foreach (var off in tracks)
            network.LayChain(ground, [TrackPart.Straight((MidX - 500, MidZ + off), (MidX + 500, MidZ + off))], null, null, "Main");
        for (var pass = 0; pass < 4; pass++)
            foreach (var tile in network.TileSegments.Keys.ToList())
            {
                var window = network.GradeWindowAt(tile, ground);
                network.TakeGrades(window, GradeSolver.Solve(window));
            }

        // (Where the first track's deep enough: a tunnel there, its portals at the ends of that stretch, as a click on it makes one.)
        var first = network.Segments.Values.Where(s => Math.Abs(s.Part.At(0.5).Z - MidZ) < 0.5).ToList();
        var deep = first.SelectMany(s => network.TunnelCandidates(s, ground).Select(c => (Segment: s, c.From, c.To))).Where(c => c.To > c.From).ToList();
        run.Check(deep.Count > 0, $"tunnel, {name}: {deep.Count} stretch(es) deep enough for a tunnel");
        if (deep.Count == 0)
            return;
        var (a, b) = (deep.Select(d => d.Segment.Part.At(d.From)).MinBy(p => p.X), deep.Select(d => d.Segment.Part.At(d.To)).MaxBy(p => p.X));
        var placed = network.PlaceObject(new RouteObject { Kind = ObjectKind.Tunnel, Model = "tunnel", X = a.X, Y = 100.0, Z = a.Z, EndX = b.X, EndZ = b.Z });
        var tunnel = network.TunnelOf(placed);
        run.Check(tunnel is not null && tunnel.Members.Count == tracks.Length, $"tunnel, {name}: {tunnel?.Members.Count ?? 0} track(s) through it (should be {tracks.Length})");
        if (tunnel is null)
            return;
        var wanted = tracks.Length == 1 ? 16.0 : 30.0;
        run.Check(Math.Abs(tunnel.BoreHalf * 2.0 / 0.3048 - wanted) < 0.05, $"tunnel, {name}: bore {tunnel.BoreHalf * 2.0 / 0.3048:0.00} ft wide (should be {wanted} ft)");
        run.Check(tunnel.Along.To - tunnel.Along.From > 50.0, $"tunnel, {name}: {tunnel.Along.To - tunnel.Along.From:0.0} m from portal to portal");

        // (The trackbed of the tile, as the editor works it out.)
        var pieces = network.Segments.Values.Select(s => new Trackbed.Piece(s.Part, network.ProfileOf(s), Tunnels: network.TunnelsOf(s))).ToList();
        var grid = Trackbed.Build(Home, pieces, [], []);
        var (_, way, formation) = tunnel.Along.Point(network, (tunnel.Along.From + tunnel.Along.To) * 0.5);
        var middle = tunnel.Along.Point(network, (tunnel.Along.From + tunnel.Along.To) * 0.5).At;
        var over = SampleAt(grid, middle.X, middle.Z);
        var natural = ground(middle.X, middle.Z);
        run.Check(over.On == 5 && Math.Abs(Trackbed.Apply(over, (float)natural) - natural) < 1e-3,
            $"tunnel, {name}: the ground over its middle left whole ({Trackbed.Apply(over, (float)natural):0.00} m, the hill {natural:0.00} m, the track {formation:0.00} m)");
        foreach (var (s, end) in (ReadOnlySpan<(double, string)>)[(tunnel.Along.From, "first"), (tunnel.Along.To, "last")])
        {
            var portal = tunnel.Along.Point(network, s).At;
            run.Check(SampleAt(grid, portal.X, portal.Z).On == 6, $"tunnel, {name}: no ground at its {end} portal's mouth");
            var outward = s == tunnel.Along.From ? -1.0 : 1.0;
            var (cut, height) = (tunnel.Along.Point(network, s + outward * 10.0).At, tunnel.Along.Point(network, s + outward * 10.0).Height);
            var dug = SampleAt(grid, cut.X, cut.Z);
            run.Check(dug.On == 1 && Math.Abs(Trackbed.Apply(dug, (float)ground(cut.X, cut.Z)) - height) < 0.05,
                $"tunnel, {name}: the cut 10 m outside its {end} portal dug to the track ({Trackbed.Apply(dug, (float)ground(cut.X, cut.Z)):0.00} m, the track {height:0.00} m)");
        }

        // (Its lining and portals, and the ground round its first portal as the trackbed leaves it, its mouth open.)
        var (vertices, indices) = BridgeMeshes.Lay(Home, [], network, ground).Arrays();
        run.Check(vertices.Length > 0, $"tunnel, {name}: {vertices.Length} vertices");
        var obj = new StringBuilder();
        var (x0, z0) = (Home.I * Tiles.Size, -Home.J * Tiles.Size);
        foreach (var v in vertices)
            obj.Append(CultureInfo.InvariantCulture, $"v {v.Position.X + x0 - MidX:0.000} {v.Position.Y - 100.0:0.000} {v.Position.Z + z0 - MidZ:0.000}\n");
        for (var k = 0; k + 2 < indices.Length; k += 3)
            obj.Append(CultureInfo.InvariantCulture, $"f {indices[k] + 1} {indices[k + 1] + 1} {indices[k + 2] + 1}\n");
        var count = vertices.Length;
        var start = tunnel.Along.Point(network, tunnel.Along.From).At;
        const int Reach = 60;
        var ids = new int[2 * Reach + 1, 2 * Reach + 1];
        for (var j = -Reach; j <= Reach; j++)
            for (var i = -Reach; i <= Reach; i++)
            {
                var (x, z) = (Math.Round(start.X) + i, Math.Round(start.Z) + j);
                var sample = SampleAt(grid, x, z);
                if (sample.On == 6)
                    continue;
                var natural2 = ground(x, z);
                var y = sample.On == 0 ? natural2 : Trackbed.Apply(sample, (float)natural2);
                obj.Append(CultureInfo.InvariantCulture, $"v {x - MidX:0.000} {y - 100.0:0.000} {z - MidZ:0.000}\n");
                ids[j + Reach, i + Reach] = ++count;
            }

        for (var j = 0; j < 2 * Reach; j++)
            for (var i = 0; i < 2 * Reach; i++)
            {
                var (p, q, r, t) = (ids[j, i], ids[j, i + 1], ids[j + 1, i + 1], ids[j + 1, i]);
                if (p > 0 && q > 0 && r > 0 && t > 0)
                    obj.Append($"g ground\nf {p} {t} {r} {q}\n");
            }

        File.WriteAllText(Path.Combine(run.Folder, "tunnel-" + name.Replace(' ', '-') + ".obj"), obj.ToString());
    }

    /// A track network in a folder of its own under the run's, a straight track laid on the ground from one place to another and graded.
    private static TrackNetwork Laid(Run run, string name, Func<double, double, double> ground, double reach)
    {
        var folder = Path.Combine(run.Folder, "route", name);
        Directory.CreateDirectory(folder);
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Begin();
        network.LayChain(ground, [TrackPart.Straight((MidX - reach, MidZ), (MidX + reach, MidZ))], null, null, "Main");
        for (var pass = 0; pass < 6; pass++)
            foreach (var tile in network.TileSegments.Keys.ToList())
            {
                var window = network.GradeWindowAt(tile, ground);
                network.TakeGrades(window, GradeSolver.Solve(window));
            }

        return network;
    }

    /// A tile's bridges and tunnels written out as a model, with the ground round a place as the trackbed leaves it.
    private static void Write(Run run, string name, TrackNetwork network, Func<double, double, double> ground, EditGrid<TrackbedSample> grid, (double X, double Z) round)
    {
        var (vertices, indices) = BridgeMeshes.Lay(Home, [], network, ground).Arrays();
        var obj = new StringBuilder();
        var (x0, z0) = (Home.I * Tiles.Size, -Home.J * Tiles.Size);
        foreach (var v in vertices)
            obj.Append(CultureInfo.InvariantCulture, $"v {v.Position.X + x0 - MidX:0.000} {v.Position.Y - 100.0:0.000} {v.Position.Z + z0 - MidZ:0.000}\n");
        for (var k = 0; k + 2 < indices.Length; k += 3)
            obj.Append(CultureInfo.InvariantCulture, $"f {indices[k] + 1} {indices[k + 1] + 1} {indices[k + 2] + 1}\n");
        var count = vertices.Length;
        // (The samples beside box tunnels' wing walls drawn against them, as the game's finest patches draw them.)
        var walls = network.TunnelsNear(Home).Where(t => t.Box)
            .SelectMany(t => new[] { (t.Along.From, -1.0), (t.Along.To, 1.0) }.SelectMany(p => new[] { -1.0, 1.0 }.Select(side => RouteWorld.WallOf(network, t, p.Item1, p.Item2, side, q => q))))
            .ToArray();
        const int Reach = 60;
        var ids = new int[2 * Reach + 1, 2 * Reach + 1];
        for (var j = -Reach; j <= Reach; j++)
            for (var i = -Reach; i <= Reach; i++)
            {
                var (x, z) = (Math.Round(round.X) + i, Math.Round(round.Z) + j);
                var sample = SampleAt(grid, x, z);
                if (sample.On == 6)
                    continue;
                var y = sample.On == 0 ? ground(x, z) : Trackbed.Apply(sample, (float)ground(x, z));
                var (dx, dz, top) = TerrainSource.ToWalls((int)x, (int)z, walls);
                y = top ?? y;
                obj.Append(CultureInfo.InvariantCulture, $"v {x + dx - MidX:0.000} {y - 100.0:0.000} {z + dz - MidZ:0.000}\n");
                ids[j + Reach, i + Reach] = ++count;
            }

        for (var j = 0; j < 2 * Reach; j++)
            for (var i = 0; i < 2 * Reach; i++)
            {
                var (p, q, r, t) = (ids[j, i], ids[j, i + 1], ids[j + 1, i + 1], ids[j + 1, i]);
                if (p > 0 && q > 0 && r > 0 && t > 0)
                    obj.Append($"g ground\nf {p} {t} {r} {q}\n");
            }

        File.WriteAllText(Path.Combine(run.Folder, name + ".obj"), obj.ToString());
    }

    /// A box tunnel whose portal's 10 m from the end of the segment it's on: its wing walls run out over the segment before, and the
    /// ground behind them is kept up to their tops there too (TrackNetwork.TunnelsOf: the segments on from a run's ends).
    private static void BoxPastSegment(Run run)
    {
        Func<double, double, double> ground = (_, _) => 100.0;
        var folder = Path.Combine(run.Folder, "route", "box-past-segment");
        Directory.CreateDirectory(folder);
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Begin();
        network.LayChain(ground, [TrackPart.Straight((MidX - 400.0, MidZ), (MidX - 40.0, MidZ)), TrackPart.Straight((MidX - 40.0, MidZ), (MidX + 400.0, MidZ))], null, null, "Main");
        for (var pass = 0; pass < 6; pass++)
            foreach (var tile in network.TileSegments.Keys.ToList())
            {
                var window = network.GradeWindowAt(tile, ground);
                network.TakeGrades(window, GradeSolver.Solve(window));
            }

        var placed = network.PlaceObject(new RouteObject
            { Kind = ObjectKind.Tunnel, Model = "tunnel", X = MidX - 30.0, Y = 100.0, Z = MidZ, EndX = MidX + 30.0, EndZ = MidZ, Bore = TunnelType.Box });
        var tunnel = network.TunnelOf(placed);
        run.Check(network.Segments.Count == 2 && tunnel is { Box: true }, $"box past a segment: {network.Segments.Count} segments, the tunnel set on the second");
        if (tunnel is null)
            return;
        var pieces = network.Segments.Values.Select(s => new Trackbed.Piece(s.Part, network.ProfileOf(s), Tunnels: network.TunnelsOf(s))).ToList();
        var grid = Trackbed.Build(Home, pieces, [], []);
        var s = tunnel.Along.From < tunnel.Along.To ? tunnel.Along.From : tunnel.Along.To;
        var outward = s == tunnel.Along.From ? -1.0 : 1.0;
        // (Straight out from its portal: the track's straight, and its run through the tunnel ends 10 m out.)
        var (portal, way, level) = tunnel.Along.Point(network, s);
        foreach (var past in (ReadOnlySpan<double>)[4.0, 14.0, 24.0, 30.0])
        {
            var at = (X: portal.X + way.X * outward * past, Z: portal.Z + way.Z * outward * past);
            var wing = Trackbed.WingAt(past, tunnel.BoreHalf, tunnel.Head)!.Value;
            foreach (var side in (ReadOnlySpan<double>)[-1.0, 1.0])
            {
                var across = side * (wing.Out + Trackbed.Wing + 1.0);
                var back = Trackbed.Apply(SampleAt(grid, at.X - way.Z * across, at.Z + way.X * across), 100f) - level;
                run.Check(Math.Abs(back - wing.Top) < 0.3,
                    $"box past a segment: {past:0} m out ({Math.Abs(at.X - (MidX - 40.0)):0} m {(at.X < MidX - 40.0 ? "onto the segment before" : "short of its end")}), behind its {(side > 0 ? "left" : "right")} wall {back:0.00} m up (its top {wing.Top:0.00})");
            }
        }
    }

    private static void BoxTunnel(Run run)
    {
        Func<double, double, double> ground = (_, _) => 100.0;
        var network = Laid(run, "box-tunnel", ground, 400.0);
        var placed = network.PlaceObject(new RouteObject
            { Kind = ObjectKind.Tunnel, Model = "tunnel", X = MidX - 30.0, Y = 100.0, Z = MidZ, EndX = MidX + 30.0, EndZ = MidZ, Bore = TunnelType.Box });
        var tunnel = network.TunnelOf(placed);
        run.Check(tunnel is { Box: true }, "box tunnel: set on flat ground");
        if (tunnel is null)
            return;
        run.Check(Math.Abs(tunnel.BoreHalf * 2.0 - 6.4) < 0.01, $"box tunnel: {tunnel.BoreHalf * 2.0:0.00} m across inside (the I-15 box: 6.4 m)");
        var pieces = network.Segments.Values.Select(s => new Trackbed.Piece(s.Part, network.ProfileOf(s), Tunnels: network.TunnelsOf(s))).ToList();
        var grid = Trackbed.Build(Home, pieces, [], []);
        var (middle, _, formation) = tunnel.Along.Point(network, (tunnel.Along.From + tunnel.Along.To) * 0.5);
        var over = Trackbed.Apply(SampleAt(grid, middle.X, middle.Z), 100f);
        run.Check(over >= formation + tunnel.Top + Trackbed.Cover - 0.05,
            $"box tunnel: the ground built up over its middle to {over - formation:0.00} m over the track (its roof's top {tunnel.Top:0.00} m, and {Trackbed.Cover:0.0} m)");
        foreach (var (s, end) in (ReadOnlySpan<(double, string)>)[(tunnel.Along.From, "first"), (tunnel.Along.To, "last")])
        {
            var (portal, way, height) = tunnel.Along.Point(network, s);
            run.Check(SampleAt(grid, portal.X, portal.Z).On == 6, $"box tunnel: no ground at its {end} portal's mouth");
            var outward = s == tunnel.Along.From ? -1.0 : 1.0;
            var past = 6.0;
            var (front, _, level) = tunnel.Along.Point(network, s + outward * past);
            var between = Trackbed.Apply(SampleAt(grid, front.X, front.Z), 100f);
            var wing = Trackbed.WingAt(past, tunnel.BoreHalf, tunnel.Head)!.Value;
            var left = (-way.Z, way.X);
            var behind = (X: front.X + left.Item1 * (wing.Out + Trackbed.Wing + 1.0), Z: front.Z + left.Item2 * (wing.Out + Trackbed.Wing + 1.0));
            var back = Trackbed.Apply(SampleAt(grid, behind.X, behind.Z), 100f);
            run.Check(Math.Abs(between - level) < 0.05 && back - level > wing.Top - 1.0,
                $"box tunnel: {past:0} m outside its {end} portal, level between its wing walls ({between - level:0.00} m), kept up behind them ({back - level:0.00} m, the wall's top {wing.Top:0.00} m)");
        }

        // (How high the ground can stand and how low it can lie round its first portal, walked along the track a metre at a time from
        // 20 m in to past its wing walls' ends at either side: no step anywhere, the most a cut or a fill's slope climbs in a metre and
        // a sample's rounding; from past the wing walls' backs, where they stand, out.)
        foreach (var (name, natural, most) in (ReadOnlySpan<(string, float, double)>)[("cut down", 1000f, Trackbed.CutSlope * 1.8), ("held up", -1000f, Trackbed.FillSlope * 1.8)])
        {
            var worst = (Step: 0.0, Past: 0.0, D: 0.0);
            for (var d = 8.0; d <= 40.0; d += 2.0)
                foreach (var side in (ReadOnlySpan<double>)[-1.0, 1.0])
                {
                    double? was = null;
                    for (var past = -20.0; past <= Trackbed.WingAlong * tunnel.Head + 12.0; past += 1.0)
                    {
                        var (at, way, _) = tunnel.Along.Point(network, tunnel.Along.From - past);
                        var left = (X: -way.Z, Z: way.X);
                        var h = (double)Trackbed.Apply(SampleAt(grid, at.X + left.X * side * d, at.Z + left.Z * side * d), natural);
                        if (was is { } w && Math.Abs(h - w) > worst.Step)
                            worst = (Math.Abs(h - w), past, side * d);
                        was = h;
                    }
                }

            run.Check(worst.Step <= most + 0.05, $"box tunnel: the ground {name} round its portal steps at most {worst.Step:0.00} m a metre along (at {worst.Past:0} m out, {worst.D:0} m across; a slope's {most:0.00})");
        }

        // (The ground across its first portal's wing walls every 4 m out from it, a sample a metre, to look at.)
        var across = new StringBuilder();
        for (var past = 0.0; past <= 32.0; past += 4.0)
        {
            var (at, way, level) = tunnel.Along.Point(network, tunnel.Along.From - past);
            across.Append(CultureInfo.InvariantCulture, $"{past:0} m:");
            for (var d = -10; d <= 10; d++)
            {
                var (x, z) = (Math.Round(at.X), Math.Round(at.Z + d));
                var sample = SampleAt(grid, x, z);
                across.Append(CultureInfo.InvariantCulture, $" {(sample.On == 6 ? "--" : (Trackbed.Apply(sample, 100f) - level).ToString("0.0", CultureInfo.InvariantCulture))}/{sample.On}");
            }

            across.Append('\n');
        }

        File.WriteAllText(Path.Combine(run.Folder, "box-across.txt"), across.ToString());
        Write(run, "box-tunnel", network, ground, grid, tunnel.Along.Point(network, tunnel.Along.From).At);
    }

    /// A box tunnel with its headwalls turned from square (30° at its first portal, -20° at its last): its mouth's hole along the turned
    /// line, the ground behind its wing walls up to their tops from where they start on that line, no step round its portals, its wing
    /// walls given to the terrain from there.
    private static void TurnedBox(Run run)
    {
        Func<double, double, double> ground = (_, _) => 100.0;
        var network = Laid(run, "turned-box", ground, 400.0);
        var placed = network.PlaceObject(new RouteObject
        {
            Kind = ObjectKind.Tunnel, Model = "tunnel", X = MidX - 30.0, Y = 100.0, Z = MidZ, EndX = MidX + 30.0, EndZ = MidZ, Bore = TunnelType.Box,
            Skew = 30.0, EndSkew = -20.0,
        });
        var tunnel = network.TunnelOf(placed);
        run.Check(tunnel is { Box: true }, "turned box: set on flat ground");
        if (tunnel is null)
            return;
        var (first, last) = tunnel.Turned ? (tunnel.SkewTo, tunnel.SkewFrom) : (tunnel.SkewFrom, tunnel.SkewTo);
        run.Check(Math.Abs(first - Math.Tan(30.0 * Math.PI / 180.0)) < 1e-9 && Math.Abs(last - Math.Tan(-20.0 * Math.PI / 180.0)) < 1e-9,
            $"turned box: its portals turned {Math.Atan(first) * 180.0 / Math.PI:0.0}° and {Math.Atan(last) * 180.0 / Math.PI:0.0}° (set 30° and -20°)");
        var pieces = network.Segments.Values.Select(s => new Trackbed.Piece(s.Part, network.ProfileOf(s), Tunnels: network.TunnelsOf(s))).ToList();
        var grid = Trackbed.Build(Home, pieces, [], []);
        foreach (var far in (ReadOnlySpan<bool>)[false, true])
        {
            var end = far ? "last" : "first";
            var outward = far ? 1.0 : -1.0;
            var s = far ? tunnel.Along.To : tunnel.Along.From;
            var skew = far ? tunnel.SkewTo : tunnel.SkewFrom;
            (double X, double Z) On(double along, double x)
            {
                var (at, way, _) = tunnel.Along.Point(network, along);
                var left = JunctionGeometry.LeftOf(way);
                return (at.X + left.X * (tunnel.Middle + x), at.Z + left.Z * (tunnel.Middle + x));
            }

            // (Its mouth's hole along the turned line, 2.5 m either side of its middle; not where the line would be, turned the other way.)
            var holes = true;
            var squared = false;
            foreach (var x in (ReadOnlySpan<double>)[-2.5, 2.5])
            {
                var on = On(s + x * skew, x);
                var other = On(s - x * skew, x);
                holes &= SampleAt(grid, on.X, on.Z).On == 6;
                squared |= SampleAt(grid, other.X, other.Z).On == 6;
            }

            run.Check(holes && !squared, $"turned box: no ground along its {end} portal's turned line ({holes}), ground where it'd be turned the other way ({!squared})");
            // (Behind each wing wall 6 m and 20 m out along it from where it starts on the turned line: up to its top.)
            foreach (var past in (ReadOnlySpan<double>)[6.0, 20.0])
            {
                var wing = Trackbed.WingAt(past, tunnel.BoreHalf, tunnel.Head)!.Value;
                foreach (var side in (ReadOnlySpan<double>)[-1.0, 1.0])
                {
                    var x = side * (wing.Out + Trackbed.Wing + 1.0);
                    var at = On(tunnel.PortalAt(far, tunnel.Middle + x) + outward * past, x);
                    var level = tunnel.Along.Point(network, tunnel.PortalAt(far, tunnel.Middle + x) + outward * past).Height;
                    var back = Trackbed.Apply(SampleAt(grid, at.X, at.Z), 100f) - level;
                    var front = On(tunnel.PortalAt(far, tunnel.Middle + side * (wing.Out - 1.0)) + outward * past, side * (wing.Out - 1.0));
                    var between = Trackbed.Apply(SampleAt(grid, front.X, front.Z), 100f) - level;
                    run.Check(Math.Abs(back - wing.Top) < 0.3 && Math.Abs(between) < 0.05,
                        $"turned box: {past:0} m out of its {end} portal, behind its {(side > 0 ? "left" : "right")} wall {back:0.00} m up (its top {wing.Top:0.00}), in front of it {between:0.00} m");
                }
            }

            // (Every sample missing at its mouth, and every one beside one (their squares of ground are left out with it), within its
            // floor's and its headwall's top's reach along the track from the turned line.)
            var (pat, pway, _) = tunnel.Along.Point(network, s);
            var pleft = JunctionGeometry.LeftOf(pway);
            var furthest = 0.0;
            for (var dz = -15; dz <= 15; dz++)
                for (var dx = -15; dx <= 15; dx++)
                {
                    var (x, z) = (Math.Round(pat.X) + dx, Math.Round(pat.Z) + dz);
                    var near = false;
                    for (var j = -1; j <= 1; j++)
                        for (var i = -1; i <= 1; i++)
                            near |= SampleAt(grid, x + i, z + j).On == 6;
                    if (!near)
                        continue;
                    var (ex, ez) = (x - pat.X, z - pat.Z);
                    var across = ex * pleft.X + ez * pleft.Z - tunnel.Middle;
                    var along = ex * pway.X + ez * pway.Z;
                    furthest = Math.Max(furthest, Math.Abs(along - (tunnel.PortalAt(far, tunnel.Middle + across) - s)));
                }

            run.Check(furthest <= Trackbed.MouthCover(skew),
                $"turned box: no ground at its {end} portal's mouth as far as {furthest:0.00} m along the track from its line, its floor and headwall over {Trackbed.MouthCover(skew):0.00} m");

            // (Its wing walls as given to the terrain start on the turned line.)
            foreach (var side in (ReadOnlySpan<double>)[-1.0, 1.0])
            {
                var wall = RouteWorld.WallOf(network, tunnel, s, outward, side, q => q);
                var start = On(tunnel.PortalAt(far, tunnel.Middle + side * tunnel.BoreHalf), 0.0);
                var off = Math.Sqrt((wall.Points[0].X - start.X) * (wall.Points[0].X - start.X) + (wall.Points[0].Z - start.Z) * (wall.Points[0].Z - start.Z));
                run.Check(off < 0.01, $"turned box: its {end} portal's {(side > 0 ? "left" : "right")} wall given to the terrain from {off:0.00} m off where it starts");
            }
        }

        // (No step round either portal, walked along the track a metre at a time as for the square box.)
        foreach (var (name, natural, most) in (ReadOnlySpan<(string, float, double)>)[("cut down", 1000f, Trackbed.CutSlope * 1.8), ("held up", -1000f, Trackbed.FillSlope * 1.8)])
        {
            var worst = (Step: 0.0, Past: 0.0, D: 0.0, End: "");
            foreach (var far in (ReadOnlySpan<bool>)[false, true])
                for (var d = 8.0; d <= 40.0; d += 2.0)
                    foreach (var side in (ReadOnlySpan<double>)[-1.0, 1.0])
                    {
                        double? was = null;
                        for (var past = -20.0; past <= Trackbed.WingAlong * tunnel.Head + 12.0; past += 1.0)
                        {
                            var along = tunnel.PortalAt(far, tunnel.Middle + side * d) + (far ? past : -past);
                            var (at, way, _) = tunnel.Along.Point(network, along);
                            var left = JunctionGeometry.LeftOf(way);
                            var h = (double)Trackbed.Apply(SampleAt(grid, at.X + left.X * (tunnel.Middle + side * d), at.Z + left.Z * (tunnel.Middle + side * d)), natural);
                            if (was is { } w && Math.Abs(h - w) > worst.Step)
                                worst = (Math.Abs(h - w), past, side * d, far ? "last" : "first");
                            was = h;
                        }
                    }

            run.Check(worst.Step <= most + 0.05,
                $"turned box: the ground {name} round its portals steps at most {worst.Step:0.00} m a metre along (at its {worst.End}, {worst.Past:0} m out, {worst.D:0} m across; a slope's {most:0.00})");
        }

        Write(run, "turned-box", network, ground, grid, tunnel.Along.Point(network, tunnel.Along.From).At);
        Write(run, "turned-box-last", network, ground, grid, tunnel.Along.Point(network, tunnel.Along.To).At);
    }

    private static void RoadOverBox(Run run)
    {
        Func<double, double, double> ground = (_, _) => 100.0;
        var network = Laid(run, "road-over-box", ground, 400.0);
        var placed = network.PlaceObject(new RouteObject
            { Kind = ObjectKind.Tunnel, Model = "tunnel", X = MidX - 30.0, Y = 100.0, Z = MidZ, EndX = MidX + 30.0, EndZ = MidZ, Bore = TunnelType.Box });
        var tunnel = network.TunnelOf(placed)!;
        var folder = Path.Combine(run.Folder, "route", "road-over-box");
        var roads = new RoadNetwork(folder, Regions.Load(folder));
        roads.Begin();
        // (A collector road straight across it, a little aslant, as the Roads page lays one; then graded as the Tunnels page grades it.)
        var (ra, rb) = ((MidX - 40.0, MidZ - 400.0), (MidX + 40.0, MidZ + 400.0));
        var road = roads.AddSegment(roads.NewNode(ra.Item1, 100.0, ra.Item2), roads.NewNode(rb.Item1, 100.0, rb.Item2), TrackPart.Straight(ra, rb), RoadType.Collector, "Asphalt");
        var bridging = new RoadBridges(network, roads);
        var over = bridging.RoadsOver(tunnel.Along, tunnel.Along.From, tunnel.Along.To);
        run.Check(over.Contains(road), $"road over a box tunnel: {over.Count} road(s) found crossing it");
        roads.Regrade(over, ground, _ => null, bridging.RoadLeast());
        var heights = RoadNetwork.HeightsFor(road);
        var crossing = road.Part.NearestShare((MidX, MidZ));
        var (_, _, formation) = tunnel.Along.Point(network, tunnel.Along.Nearest((MidX, MidZ)).S);
        var surface = RoadNetwork.HeightAlong(heights, crossing);
        run.Check(surface >= formation + tunnel.Top + Trackbed.Cover - 0.05,
            $"road over a box tunnel: its surface {surface - formation:0.00} m over the track there (the fill over the roof: {tunnel.Top + Trackbed.Cover:0.00} m)");
        var steepest = Enumerable.Range(1, heights.Length - 1).Max(k => Math.Abs(heights[k] - heights[k - 1]) / (road.Part.Length / (heights.Length - 1)));
        run.Check(steepest <= GradeRules.Roads.MaxGrade + 1e-6, $"road over a box tunnel: graded up to it no steeper than {steepest * 100.0:0.00}%");

        var pieces = network.Segments.Values.Select(s => new Trackbed.Piece(s.Part, network.ProfileOf(s), Tunnels: network.TunnelsOf(s))).ToList();
        var grid = Trackbed.Build(Home, pieces, [RoadMeshes.BedOf(road, _ => null)], []);
        var (on, way, _) = tunnel.Along.Point(network, tunnel.Along.Nearest((MidX, MidZ)).S);
        var under = Trackbed.Apply(SampleAt(grid, on.X, on.Z), 100f);
        run.Check(under < surface && under >= formation + tunnel.Top, $"road over a box tunnel: the ground under it a pavement under its surface, over the roof ({under - formation:0.00} m over the track)");
        // (Beside the road, over the box: still the fill, not cut down to the box's roof.)
        var (beside, _, height) = tunnel.Along.Point(network, tunnel.Along.Nearest((MidX, MidZ)).S + road.Section.Outer + Crossings.Shoulder + 6.0);
        var fill = Trackbed.Apply(SampleAt(grid, beside.X, beside.Z), 100f);
        run.Check(fill >= height + tunnel.Top + Trackbed.Cover - 0.05, $"road over a box tunnel: the fill beside it over the roof ({fill - height:0.00} m over the track)");
        Write(run, "road-over-box", network, ground, grid, tunnel.Along.Point(network, tunnel.Along.From).At);
    }

    private static void TwoInABox(Run run)
    {
        // (Two tracks 14 ft apart in a cut 9 m deep and 40 m across, a box over them, a road across it on the ground.)
        Func<double, double, double> ground = (_, z) => Math.Abs(z - MidZ - 2.13) < 20.0 ? 100.0 : 109.0;
        var folder = Path.Combine(run.Folder, "route", "two-in-a-box");
        Directory.CreateDirectory(folder);
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Begin();
        foreach (var off in (ReadOnlySpan<double>)[0.0, 4.2672])
            network.LayChain(ground, [TrackPart.Straight((MidX - 400, MidZ + off), (MidX + 400, MidZ + off))], null, null, "Main");
        foreach (var tile in network.TileSegments.Keys.ToList())
        {
            var window = network.GradeWindowAt(tile, ground);
            network.TakeGrades(window, GradeSolver.Solve(window));
        }

        var placed = network.PlaceObject(new RouteObject
            { Kind = ObjectKind.Tunnel, Model = "tunnel", X = MidX - 15.0, Y = 100.0, Z = MidZ, EndX = MidX + 15.0, EndZ = MidZ, Bore = TunnelType.Box });
        var tunnel = network.TunnelOf(placed)!;
        run.Check(tunnel.Members.Count == 2, $"two in a box: {tunnel.Members.Count} track(s) through it");
        // (A road laid across it puts no crossing down over it (TrackNetwork.InTunnel), but does past its portals.)
        var (over, past) = (tunnel.At(network), (MidX - 40.0, MidZ + 2.0));
        run.Check(network.InTunnel(over) && !network.InTunnel(past), $"two in a box: its middle over it {network.InTunnel(over)}, 25 m past its portal {network.InTunnel(past)}");
        var roads = new RoadNetwork(folder, Regions.Load(folder));
        roads.Begin();
        var (ra, rb) = ((MidX, MidZ - 300.0), (MidX, MidZ + 300.0));
        var road = roads.AddSegment(roads.NewNode(ra.Item1, 109.0, ra.Item2), roads.NewNode(rb.Item1, 109.0, rb.Item2), TrackPart.Straight(ra, rb), RoadType.Collector, "Asphalt");
        var bridging = new RoadBridges(network, roads);
        roads.Regrade([road], ground, _ => null, bridging.RoadLeast());
        var pieces = network.Segments.Values.Select(s => new Trackbed.Piece(s.Part, network.ProfileOf(s), Tunnels: network.TunnelsOf(s))).ToList();
        var grid = Trackbed.Build(Home, pieces, [RoadMeshes.BedOf(road, _ => null)], []);
        // (Across each portal: no ground (its mouth) only across the box's inside, none past its sides.)
        foreach (var (s, end) in (ReadOnlySpan<(double, string)>)[(tunnel.Along.From, "first"), (tunnel.Along.To, "last")])
        {
            var (at, way, _) = tunnel.Along.Point(network, s);
            var left = JunctionGeometry.LeftOf(way);
            var (holes, widest) = (0, 0.0);
            for (var x = -15.0; x <= 15.0; x += 0.25)
            {
                var (px, pz) = (at.X + left.X * (tunnel.Middle + x), at.Z + left.Z * (tunnel.Middle + x));
                if (SampleAt(grid, px, pz).On == 6)
                    (holes, widest) = (holes + 1, Math.Max(widest, Math.Abs(x)));
            }

            run.Check(holes > 0 && widest <= tunnel.BoreHalf + 0.75,
                $"two in a box: no ground in its {end} portal's mouth out to {widest:0.00} m from its middle (its inside {tunnel.BoreHalf:0.00} m)");
        }

        Write(run, "two-in-a-box", network, ground, grid, tunnel.Along.Point(network, tunnel.Along.From).At);
    }

    private static void OsmTunnel(Run run)
    {
        Func<double, double, double> ground = (_, _) => 100.0;
        var folder = Path.Combine(run.Folder, "route", "osm-tunnel");
        Directory.CreateDirectory(folder);
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.OsmTunnelAt = (x, z) => Math.Abs(x - MidX) < 40.0 && Math.Abs(z - MidZ) < 6.0;
        network.Begin();
        network.LayChain(ground, [TrackPart.Straight((MidX - 400, MidZ), (MidX + 400, MidZ))], null, null, "Main");
        foreach (var tile in network.TileSegments.Keys.ToList())
        {
            var window = network.GradeWindowAt(tile, ground);
            network.TakeGrades(window, GradeSolver.Solve(window));
        }

        foreach (var tile in network.TileSegments.Keys.ToList())
            network.BridgesRound(tile, ground);
        var found = network.TunnelsNear(Home);
        run.Check(found.Count == 1 && found[0].Object.Id < 0 && found[0].Box,
            $"OpenStreetMap's tunnel: {found.Count} found ({string.Join(", ", found.Select(t => $"{t.Object.Bore}, {t.Along.To - t.Along.From:0.0} m"))}; should be a box about 80 m)");
    }

    private static void Hill(Run run)
    {
        // (A hill 60 m high, its sides falling 1 in 12.5: 1.5 km across.)
        Func<double, double, double> ground = (x, _) => 100.0 + Math.Max(0.0, 60.0 - Math.Abs(x - MidX) / 12.5);
        var network = Laid(run, "hill", ground, 1600.0);
        var bridges = network.TileSegments.Keys.ToList().SelectMany(t => network.BridgesRound(t, ground)).Distinct().ToList();
        run.Check(bridges.Count == 0, $"hill: {bridges.Count} bridge(s) on the track's way to it (should be none)");
        var segments = network.Segments.Values.ToList();
        var (highest, deepest, highAt) = (double.MinValue, double.MinValue, 0.0);
        foreach (var segment in segments)
            for (var k = 0; k <= 100; k++)
            {
                var t = k / 100.0;
                var p = segment.Part.At(t);
                var h = network.ProfileOf(segment).HeightAt(t);
                if (h - ground(p.X, p.Z) > highest)
                    (highest, highAt) = (h - ground(p.X, p.Z), p.X - MidX);
                deepest = Math.Max(deepest, ground(p.X, p.Z) - h);
            }

        // (The track's height over the ground every 100 m, from one end to the other, to look at.)
        var profile = new StringBuilder();
        for (var x = -1600.0; x <= 1600.0; x += 100.0)
        {
            var segment = segments.MinBy(s => s.Part.DistanceTo((MidX + x, MidZ)))!;
            var h = network.ProfileOf(segment).HeightAt(segment.Part.NearestShare((MidX + x, MidZ)));
            profile.Append(CultureInfo.InvariantCulture, $"{x:0}:{h - ground(MidX + x, MidZ):0.0} ");
        }

        File.WriteAllText(Path.Combine(run.Folder, "hill-profile.txt"), profile.ToString());

        var (steepest, steepAt) = (0.0, 0.0);
        foreach (var segment in segments)
        {
            var heights = network.ProfileOf(segment);
            for (var k = 0; k < 100; k++)
            {
                var grade = Math.Abs(heights.HeightAt((k + 1) / 100.0) - heights.HeightAt(k / 100.0)) / (segment.Part.Length / 100.0);
                if (grade > steepest)
                    (steepest, steepAt) = (grade, segment.Part.At((k + 0.5) / 100.0).X - MidX);
            }
        }

        run.Check(steepest <= GradeRules.Track.MaxGrade * 1.05, $"hill: the track {steepest * 100.0:0.00}% at its steepest, {steepAt:0} m from the hill's top (its rules' {GradeRules.Track.MaxGrade * 100.0:0.0}%)");
        run.Check(highest < TrackNetwork.BridgeAbove, $"hill: the track {highest:0.00} m over the ground at most, {highAt:0} m from the hill's top (a bridge from {TrackNetwork.BridgeAbove:0.0} m)");
        run.Check(deepest > GradeRules.Track.HillDepth, $"hill: the track {deepest:0.00} m under the hill at its deepest (through it, not over it)");
        var tunnels = network.TileSegments.Keys.ToList().SelectMany(t => network.TunnelsNear(t)).DistinctBy(t => t.Object.Id).ToList();
        run.Check(tunnels.Count == 1 && !tunnels[0].Box,
            $"hill: {tunnels.Count} tunnel(s) found through it ({string.Join(", ", tunnels.Select(t => $"{t.Object.Bore}, {t.Along.To - t.Along.From:0} m"))})");
        if (tunnels.Count == 1)
        {
            var pieces = segments.Select(s => new Trackbed.Piece(s.Part, network.ProfileOf(s), Tunnels: network.TunnelsOf(s))).ToList();
            Write(run, "hill-tunnel", network, ground, Trackbed.Build(Home, pieces, [], []), tunnels[0].Along.Point(network, tunnels[0].Along.From).At);
        }
    }

    private static void Climb(Run run)
    {
        // (The ground rising 3% the whole way, steeper than track climbs: not a hill.)
        Func<double, double, double> ground = (x, _) => 100.0 + (x - MidX + 1600.0) * 0.03;
        var network = Laid(run, "climb", ground, 1600.0);
        var tunnels = network.TileSegments.Keys.ToList().SelectMany(t => network.TunnelsNear(t)).DistinctBy(t => t.Object.Id).ToList();
        run.Check(tunnels.Count == 0, $"long climb: {tunnels.Count} tunnel(s) found on a climb 3% the whole way (should be none: it's no hill)");
    }

    private static void RoadBridge(Run run)
    {
        var folder = Path.Combine(run.Folder, "route", "road-bridge");
        Directory.CreateDirectory(folder);
        Func<double, double, double> ground = (_, _) => 100.0;
        var roads = new RoadNetwork(folder, Regions.Load(folder));
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Begin();
        network.LayChain(ground, [TrackPart.Straight((MidX - 400, MidZ), (MidX + 400, MidZ))], null, null, "Main");
        for (var pass = 0; pass < 4; pass++)
            foreach (var tile in network.TileSegments.Keys.ToList())
            {
                var window = network.GradeWindowAt(tile, ground);
                network.TakeGrades(window, GradeSolver.Solve(window));
            }

        // (A collector road straight across it, graded on the ground; then made a bridge, as the Roads page's Make bridge does.)
        roads.Begin();
        var (ra, rb) = ((MidX, MidZ - 400.0), (MidX, MidZ + 400.0));
        var road = roads.AddSegment(roads.NewNode(ra.Item1, 100.0, ra.Item2), roads.NewNode(rb.Item1, 100.0, rb.Item2), TrackPart.Straight(ra, rb), RoadType.Collector, "Asphalt");
        roads.Regrade([road], ground, _ => null);
        var bridging = new RoadBridges(network, roads);
        var (from, to, height) = bridging.RoadBridgeOn(road);
        var placed = network.PlaceObject(new RouteObject
            { Kind = ObjectKind.Bridge, Model = RoadBridges.RoadBridgeModel, X = from.X, Y = height, Z = from.Z, EndX = to.X, EndZ = to.Z });
        roads.Regrade(bridging.RoadOf(placed), ground, _ => null, bridging.RoadLeast());

        // (Under its girders, over the track and 8 ft either side of it: 23 ft over the rail.)
        var track = network.Segments.Values.First();
        var rail = network.ProfileOf(track).HeightAt(track.Part.NearestShare((MidX, MidZ)));
        var tunnelLike = new TrackTunnel(placed, new TrackBridge([], 0.0, 0.0), [], [0.0]);
        var railTop = rail + tunnelLike.Crown - TrackTunnel.Clear;
        var heights = RoadNetwork.HeightsFor(road);
        var least = double.MaxValue;
        foreach (var off in (ReadOnlySpan<double>)[-TrackTunnel.SideClear - road.Section.Outer, 0.0, TrackTunnel.SideClear + road.Section.Outer])
        {
            var t = road.Part.NearestShare((MidX, MidZ + off));
            least = Math.Min(least, RoadNetwork.HeightAlong(heights, t) - RoadBridges.RoadBridgeBelow - railTop);
        }

        run.Check(least >= TrackTunnel.Clear - 0.01, $"road bridge: {least / 0.3048:0.00} ft clear over the rail under its girders (should be 23 ft or more)");
        var steepest = Enumerable.Range(1, heights.Length - 1).Max(k => Math.Abs(heights[k] - heights[k - 1]) / (road.Part.Length / (heights.Length - 1)));
        run.Check(steepest <= GradeRules.Roads.MaxGrade + 1e-6, $"road bridge: its road graded up to it no steeper than {steepest * 100.0:0.00}% (its steepest {GradeRules.Roads.MaxGrade * 100.0:0.0}%)");
        var bridged = bridging.RoadBridged(road, ground);
        var crossing = road.Part.NearestShare((MidX, MidZ));
        run.Check(bridged is { Length: 1 } && bridged[0].From < crossing && bridged[0].To > crossing,
            $"road bridge: the ground under it left as it is ({string.Join(", ", (bridged ?? []).Select(b => $"{b.From * road.Part.Length:0.0}-{b.To * road.Part.Length:0.0} m"))} along the road)");
        var decks = bridging.RoadDecksIn(placed.Tile, ground);
        run.Check(decks.Count == 1, $"road bridge: {decks.Count} deck(s) built");
        if (decks.Count == 1)
        {
            var deck = decks[0];
            var length = Math.Sqrt((to.X - from.X) * (to.X - from.X) + (to.Z - from.Z) * (to.Z - from.Z));
            var clear = deck.Piers.All(p => Math.Abs((from.Z + (to.Z - from.Z) * p) - MidZ) > TrackTunnel.SideClear + deck.Half);
            run.Check(clear, $"road bridge: {length:0.0} m long, {deck.Piers.Length} pier(s), each clear of the track");
            var (vertices, indices) = BridgeMeshes.Lay(placed.Tile, [], network, ground, decks).Arrays();
            var obj = new StringBuilder();
            var (x0, z0) = (placed.Tile.I * Tiles.Size, -placed.Tile.J * Tiles.Size);
            foreach (var v in vertices)
                obj.Append(CultureInfo.InvariantCulture, $"v {v.Position.X + x0 - MidX:0.000} {v.Position.Y - 100.0:0.000} {v.Position.Z + z0 - MidZ:0.000}\n");
            for (var k = 0; k + 2 < indices.Length; k += 3)
                obj.Append(CultureInfo.InvariantCulture, $"f {indices[k] + 1} {indices[k + 1] + 1} {indices[k + 2] + 1}\n");
            File.WriteAllText(Path.Combine(run.Folder, "road-bridge.obj"), obj.ToString());
        }
    }
}
