using System.Diagnostics;
using Highball.World;
using RailWerkz.Core.IO;

namespace Highball.Tests;

/// The level gravel pads under signal masts and signal bridges' towers (TrackNetwork.PadsNear, Trackbed.Pad): no route, no window. Track laid at
/// many angles over ground lower and higher than it, near a tile's corner; every corner of the footings', ladders' and towers' models that stands on the
/// ground (read from the models, laid out here as SignalMeshes draws them) on ground at the track's height; none for a dwarf, on a bridge
/// or in a tunnel; other track's bed left; the ground as it was once they're gone; the tiles' edges alike; how long it takes.
public static class SignalPads
{
    public const string Name = "signal-pads";
    private const double Y = 100.0;

    public static int Check()
    {
        var run = new Run(Name);
        try
        {
            foreach (var degrees in new[] { 0.0, 37.0, 90.0, 201.0 })
            {
                Masts(run, degrees);
                foreach (var leg in new[] { -1, 1 })
                    foreach (var tracks in new[] { 1, 4 })
                        Bridge(run, degrees, leg, tracks);
            }

            None(run);
            Lower(run);
            Gone(run);
            Times(run);
        }
        catch (Exception e)
        {
            run.Fail($"Threw: {e}");
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static int _folders;

    private static TrackNetwork Fresh(Run run)
    {
        var folder = Path.Combine(run.Folder, $"net{_folders++}");
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(Path.Combine(folder, "All"));
        File.WriteAllText(Path.Combine(folder, "Regions.xml"), "<Regions><Region Name=\"All\" Folder=\"All\" /></Regions>");
        File.WriteAllText(Path.Combine(folder, "All", "Region.xml"), "<Region><Outline><Ring>-9e6,-9e6 9e6,-9e6 9e6,9e6 -9e6,9e6 -9e6,-9e6</Ring></Outline></Region>");
        return new TrackNetwork(folder, Regions.Load(folder));
    }

    // (Near a tile's corner, so what a mast shapes is in up to four tiles.)
    private static readonly (double X, double Z) Middle = (Tiles.Size * 3.0 + 9.0, -Tiles.Size * 2.0 - 7.0);

    private static (double X, double Z) Way(double degrees) => TrackNetwork.WayOf(degrees);

    /// Straight track through a place a way, 300 m each side of it: the joint there, and the segment on from it.
    private static (TrackNode Joint, TrackSegment On) Lay(TrackNetwork network, (double X, double Z) at, (double X, double Z) way, double y = Y)
    {
        (double X, double Z) a = (at.X - way.X * 300.0, at.Z - way.Z * 300.0), b = (at.X + way.X * 300.0, at.Z + way.Z * 300.0);
        network.Begin();
        var before = network.LayChain((_, _) => y, [TrackPart.Straight(a, at)], null, null, "Main");
        network.LayChain((_, _) => y, [TrackPart.Straight(at, b)], before[^1].To, null, "Main");
        network.End();
        var joint = before[^1].To;
        return (joint, joint.Segments.First(s => s != before[^1]));
    }

    private static IEnumerable<Tile> TilesRound((double X, double Z) at) =>
        from j in new[] { -1, 0, 1 } from i in new[] { -1, 0, 1 } select Tiles.Under(at) is var t ? new Tile(t.I + i, t.J + j) : default;

    private static Trackbed.Piece PieceOf(TrackNetwork network, TrackSegment s, Func<double, double, double> ground) =>
        new(s.Part, network.ProfileOf(s), Bridged: network.BridgedOf(s, ground), Tunnels: network.TunnelsOf(s));

    private static EditGrid<TrackbedSample> Build(TrackNetwork network, Tile tile, Func<double, double, double> ground, bool pads = true) =>
        Trackbed.Build(tile, [.. network.SegmentsNear(tile).Where(s => Trackbed.Near(s.Part, tile)).Select(s => PieceOf(network, s, ground))], [], [], null, null,
            pads ? network.PadsNear(tile, ground) : null);

    /// The ground's height anywhere, between a tile's samples as it's drawn.
    private static Func<double, double, double> Ground(TrackNetwork network, Func<double, double, double> natural, bool pads = true)
    {
        var built = new Dictionary<Tile, EditGrid<TrackbedSample>>();
        return (x, z) =>
        {
            var tile = Tiles.Under((x, z));
            if (!built.TryGetValue(tile, out var grid))
                built[tile] = grid = Build(network, tile, natural, pads);
            var (lx, lz) = (x - tile.I * Tiles.Size, z + (tile.J + 1) * Tiles.Size);
            var (sx, sz) = ((int)Math.Clamp(Math.Floor(lx), 0, Tiles.Size - 1), (int)Math.Clamp(Math.Floor(lz), 0, Tiles.Size - 1));
            double At(int i, int j) => grid.Get(i, j) is { On: > 0 } s ? Trackbed.Apply(s, (float)natural(x, z)) : natural(x, z);
            var (fx, fz) = (lx - sx, lz - sz);
            return (At(sx, sz) * (1 - fx) + At(sx + 1, sz) * fx) * (1 - fz) + (At(sx, sz + 1) * (1 - fx) + At(sx + 1, sz + 1) * fx) * fz;
        };
    }

    /// The places a model stands on the ground at: its vertices under a height (its blocks' sides, its ladder's feet).
    private static List<(double X, double Z)> Feet(string model, double under) =>
        [.. ModelFile.ReadParts(ContentPath.Get($"Meshes/Signals/{model}.glb")).SelectMany(p => p.Value.Positions).Where(p => p.Y < under).Select(p => ((double)p.X, (double)p.Z)).Distinct()];

    private static void Masts(Run run, double degrees)
    {
        var feet = Feet("kit_footing_cl", 0.1).Concat(Feet("kit_footing_sl", 0.1)).ToList();
        foreach (var name in Directory.GetFiles(ContentPath.Get("Meshes/Signals"), "kit_*ladder*.glb").Select(f => Path.GetFileNameWithoutExtension(f)).Where(n => !n.Contains("bridge")))
            feet.AddRange(Feet(name, 0.1));
        foreach (var hand in new[] { Hand.Left, Hand.Right })
            foreach (var out0 in new[] { 0.0, 6.0 })
            {
                var network = Fresh(run);
                var (joint, on) = Lay(network, Middle, Way(degrees));
                network.Begin();
                var signal = network.PlaceSignal(joint, on, hand, SignalType.ColorLight);
                network.Replace(signal, signal with { Out = out0, Side = hand });
                network.End();
                var (foot, way, y, _) = network.MastOf(network.Signals.Values.First())!.Value;
                foreach (var natural in new[] { 98.5, 102.0 })
                {
                    var ground = Ground(network, (_, _) => natural);
                    // (As drawn: its z the way it faces, its x across: SignalMeshes.Place.)
                    var (ax, az) = (-way.X, -way.Z);
                    var off = feet.Max(p => Math.Abs(ground(foot.X + az * p.X + ax * p.Z, foot.Z - ax * p.X + az * p.Z) - y));
                    // (The check itself: without the pad they're off the ground.)
                    var bare = Ground(network, (_, _) => natural, false);
                    var was = feet.Max(p => Math.Abs(bare(foot.X + az * p.X + ax * p.Z, foot.Z - ax * p.X + az * p.Z) - y));
                    run.Check(was > 0.03, $"without its pad: off by {was:0.000} m");
                    // (And from its track's edge to it, level.)
                    var between = Enumerable.Range(0, 11).Max(k => Math.Abs(ground(joint.X + (foot.X - joint.X) * k / 10.0, joint.Z + (foot.Z - joint.Z) * k / 10.0) - y));
                    run.Check(off < 0.01 && between < 0.01, $"mast, track at {degrees:0}, {hand}, {(out0 > 0 ? out0 : TrackNetwork.MastOffset):0.0} m out, ground {natural - Y:+0.0;-0.0}: {feet.Count} places it stands at off by {off:0.000} m, back to its track {between:0.000} m");
                }
            }
    }

    private static void Bridge(Run run, double degrees, int leg, int tracks)
    {
        var network = Fresh(run);
        var way = Way(degrees);
        // (Tracks to the right of the first, 4.3 m apart; the bridge over them all as the editor puts one.)
        (double X, double Z) right = (-way.Z, way.X);
        var joints = Enumerable.Range(0, tracks).Select(k => Lay(network, (Middle.X + right.X * 4.3 * k, Middle.Z + right.Z * 4.3 * k), way)).ToList();
        var past = SignalMeshes.GantryLength * 0.5;
        var bays = SignalGantry.BaysOf(SignalMeshes.GantryLength + (tracks - 1) * 4.3 + (tracks > 1 ? 6.0 : 0.0));
        var centre = (tracks - 1) * 4.3 * 0.5 + (tracks > 1 ? 0.0 : leg * (past - 2.96));
        network.Begin();
        var bridge = network.PlaceObject(new RouteObject { Kind = ObjectKind.SignalBridge, Model = "bridge", X = Middle.X + right.X * centre, Y = Y, Z = Middle.Z + right.Z * centre,
            Heading = degrees, Span = SignalGantry.SpanOf(bays), Leg = leg });
        foreach (var (joint, on) in joints)
        {
            var signal = network.PlaceSignal(joint, on, Hand.Right, SignalType.ColorLight);
            network.Replace(signal, signal with { Bridge = bridge.Id });
        }

        network.End();
        var placed = network.BridgePlacements([.. TilesRound(Middle)]).Single();
        run.Check(placed.Tracks == tracks, $"bridge over {placed.Tracks} tracks");
        // (As drawn: SignalMeshes.Bridge.)
        var feet = Feet("bridge_tower", 0.2);
        var (cx, cz) = (way.Z, -way.X);
        var side = leg < 0 ? -1.0 : 1.0;
        var armEnd = -2.96 - bays * SignalGantry.Bay;
        var middle = (armEnd + 8.85) * 0.5;
        var towers = tracks >= SignalGantry.SpanFrom ? new[] { false, true } : [false];
        foreach (var natural in new[] { 98.5, 102.0 })
        {
            var ground = Ground(network, (_, _) => natural);
            var off = towers.Max(far => feet.Max(p =>
            {
                var x = ((far ? armEnd + 8.85 - p.X : p.X) - middle) * side;
                return Math.Abs(ground(bridge.X + cx * x + way.X * p.Z, bridge.Z + cz * x + way.Z * p.Z) - Y);
            }));
            run.Check(off < 0.01, $"bridge, track at {degrees:0}, leg {leg}, {tracks} tracks, ground {natural - Y:+0.0;-0.0}: {towers.Length} towers' {feet.Count} places off by {off:0.000} m");
        }

        // (Two tiles' samples along the edge they share.)
        var alike = true;
        foreach (var tile in TilesRound(Middle))
        {
            var (here, east, south) = (Build(network, tile, (_, _) => 98.5), Build(network, new Tile(tile.I + 1, tile.J), (_, _) => 98.5), Build(network, new Tile(tile.I, tile.J - 1), (_, _) => 98.5));
            const int Last = TileEdits.HeightSamples - 1;
            static float H(TrackbedSample s) => s.On > 0 ? Trackbed.Apply(s, 98.5f) : 98.5f;
            for (var k = 0; k <= Last; k++)
                alike &= Math.Abs(H(here.Get(Last, k)) - H(east.Get(0, k))) < 1e-3 && Math.Abs(H(here.Get(k, Last)) - H(south.Get(k, 0))) < 1e-3;
        }

        run.Check(alike, "its tiles' edges alike");
    }

    private static void None(Run run)
    {
        foreach (var what in new[] { "mast", "dwarf", "bridge", "tunnel" })
        {
            var network = Fresh(run);
            var way = Way(90.0);
            var (joint, on) = Lay(network, Middle, way);
            network.Begin();
            if (what is "bridge" or "tunnel")
            {
                (double X, double Z) a = (Middle.X - way.X * 60.0, Middle.Z - way.Z * 60.0), b = (Middle.X + way.X * 60.0, Middle.Z + way.Z * 60.0);
                network.PlaceObject(what == "bridge"
                    ? new RouteObject { Kind = ObjectKind.Bridge, Model = "bridge", X = a.X, Y = Y, Z = a.Z, EndX = b.X, EndZ = b.Z, Type = BridgeType.PlateGirder }
                    : new RouteObject { Kind = ObjectKind.Tunnel, Model = "tunnel", X = a.X, Y = Y, Z = a.Z, EndX = b.X, EndZ = b.Z });
            }

            network.PlaceSignal(joint, on, Hand.Right, what == "dwarf" ? SignalType.Dwarf : SignalType.ColorLight);
            network.End();
            double Natural(double x, double z) => what == "bridge" ? 75.0 : what == "tunnel" ? 130.0 : 98.0;
            var pads = TilesRound(Middle).SelectMany(t => network.PadsNear(t, Natural)).Count();
            run.Check(what == "mast" ? pads > 0 : pads == 0, $"{what}: {pads} pads");
        }
    }

    /// Lower track beside a mast: its bed as it is without the mast.
    private static void Lower(Run run)
    {
        var network = Fresh(run);
        var way = Way(90.0);
        var (joint, on) = Lay(network, Middle, way);
        Lay(network, (Middle.X, Middle.Z + 9.0), way, Y - 2.0);
        network.Begin();
        network.PlaceSignal(joint, on, Hand.Right, SignalType.ColorLight);
        network.End();
        var (changed, bed) = (0, 0);
        foreach (var tile in TilesRound(Middle))
        {
            var (with, without) = (Build(network, tile, (_, _) => 98.0), Build(network, tile, (_, _) => 98.0, false));
            for (var z = 0; z < TileEdits.HeightSamples; z++)
                for (var x = 0; x < TileEdits.HeightSamples; x++)
                {
                    var (a, b) = (with.Get(x, z), without.Get(x, z));
                    var same = a.On == b.On && a.Level == b.Level && a.Distance == b.Distance;
                    changed += same ? 0 : 1;
                    bed += !same && b.On == 1 && b.Distance <= Trackbed.Formation ? 1 : 0;
                }
        }

        run.Check(changed > 0 && bed == 0, $"beside lower track: {changed} samples shaped, {bed} of them on track's bed");
    }

    private static void Gone(Run run)
    {
        var network = Fresh(run);
        var (joint, on) = Lay(network, Middle, Way(37.0));
        var heard = network.PadsChanged.Listen();
        var tiles = TilesRound(Middle).ToList();
        int Off(List<EditGrid<TrackbedSample>> a, List<EditGrid<TrackbedSample>> b) => a.Zip(b).Count(p => p.First.Differs(p.Second) is not null);
        List<EditGrid<TrackbedSample>> Now() => [.. tiles.Select(t => Build(network, t, (_, _) => 98.0))];
        bool Heard()
        {
            var any = heard.Count > 0;
            heard.Clear();
            return any;
        }

        var plain = Now();
        network.Begin();
        var signal = network.PlaceSignal(joint, on, Hand.Right, SignalType.ColorLight);
        var added = network.End()!;
        var with = Now();
        run.Check(Off(plain, with) > 0 && Heard(), "a signal put: the ground shaped, and told of");
        network.Begin();
        network.Replace(signal, signal with { Along = 12.0, Out = 5.0 });
        var moved = network.End()!;
        run.Check(Off(with, Now()) > 0 && Heard(), "moved: shaped again");
        network.Undo(moved);
        run.Check(Off(with, Now()) == 0 && Heard(), "moving undone: as it was");
        network.Undo(added);
        run.Check(Off(plain, Now()) == 0 && Heard(), "putting undone: as before it");
        network.Redo(added);
        run.Check(Off(with, Now()) == 0 && Heard(), "redone");
        network.Begin();
        network.RemoveSignal(network.Signals.Values.First());
        network.End();
        run.Check(Off(plain, Now()) == 0 && Heard(), "deleted: as before it");
    }

    private static void Times(Run run)
    {
        var network = Fresh(run);
        var way = Way(90.0);
        for (var k = 0; k < 40; k++)
        {
            var (joint, on) = Lay(network, (Middle.X + 1000.0, Middle.Z - 1900.0 + k * 45.0), way);
            network.Begin();
            network.PlaceSignal(joint, on, Hand.Right, SignalType.ColorLight);
            network.End();
        }

        var tile = Tiles.Under((Middle.X + 1000.0, Middle.Z - 900.0));
        double Time(Action what)
        {
            var best = double.MaxValue;
            for (var k = 0; k < 7; k++)
            {
                var clock = Stopwatch.StartNew();
                what();
                best = Math.Min(best, clock.Elapsed.TotalMilliseconds);
            }

            return best;
        }

        var count = network.PadsNear(tile, (_, _) => 98.0).Count;
        var (gather, without, with) = (Time(() => network.PadsNear(tile, (_, _) => 98.0)), Time(() => Build(network, tile, (_, _) => 98.0, false)), Time(() => Build(network, tile, (_, _) => 98.0)));
        run.Check(count >= 30 && gather < 3.0, $"{count} masts in a tile: gathered in {gather:0.00} ms (main thread); shaping it {without:0.0} ms without them, {with:0.0} ms with (background)");
    }
}
