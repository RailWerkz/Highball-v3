using System.Collections;
using System.Reflection;
using System.Text.Json;
using Highball.Net;
using Highball.Screens;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The drawbridges and turntables worked on an empty route (built in memory, the game not started): each drawbridge opened, stopped and
/// shut, its track cut while it isn't shut and locked, refused with a train on it or coming; a turntable with tracks on its rim, lined up,
/// turned to each, by hand and end for end, an engine driven on, turned and driven off another way; and both sent to a joined player's copy
/// and saved.
public static class MovingBridgeRuns
{
    public const string Name = "moving-bridges";
    private const double Step = 0.05;
    private static readonly Tile Home = new(500, 216);
    private static readonly double MidX = (Home.I + 0.5) * Tiles.Size, MidZ = -(Home.J + 0.5) * Tiles.Size;

    public static int Check()
    {
        var run = new Run(Name);
        foreach (var part in new Action[]
                 {
                     () => Drawbridge(run, "rw_bridge_zug"), () => Drawbridge(run, "rw_bridge_conrail"), () => Drawbridge(run, "rw_bridge_ns"), () => Turntable(run),
                 })
            try
            {
                part();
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

    private static void Go(Simulation sim, double seconds)
    {
        for (var t = 0.0; t < seconds - 1e-9; t += Step)
            sim.Advance(Step);
    }

    private static Train Engine(Run run, Simulation sim, TrackSegment on, bool forward, double along)
    {
        sim.Derailed += (_, _, how, speed) => run.Note($"derailed: {how} at {speed:0.00} m/s");
        var why = sim.Apply(new PlaceCommand([new("es44ah", 0, false, 0.0, "", "")], on.Id, forward, along), 0);
        run.Note($"placed: {sim.Trains.Count} trains, {sim.Wrecks.Shown.Count} wrecks");
        Go(sim, 0.3);
        run.Note($"0.3 s on, {sim.Trains.Count} trains, {sim.Wrecks.Shown.Count} wrecks");
        run.Check(why is null && sim.Trains.Count > 0, $"an engine placed {why}");
        return sim.Trains[^1];
    }

    /// An engine run at a speed on what track there is ahead (its brakes off), for so long.
    private static void Roll(Simulation sim, Train train, double speed, double seconds)
    {
        sim.Apply(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false), 0);
        for (var t = 0.0; t < seconds; t += Step)
        {
            if (!sim.Trains.Contains(train))
                return;
            Array.Fill(train.Velocity, speed);
            sim.Advance(Step);
        }
    }

    private static void Drawbridge(Run run, string model)
    {
        using var buildings = new BuildingMeshes();
        var tracks = buildings.TracksOf(model);
        var net = Fresh(run, model);
        net.Begin();
        var bridge = net.PlaceBuilding(new RouteObject { Kind = ObjectKind.Structure, Model = model, X = MidX, Y = 100.0, Z = MidZ, Heading = 90.0 }, tracks);
        var legs = new List<TrackSegment>();
        foreach (var node in net.Nodes.Values.Where(TrackNetwork.TakesTrack).ToList())
        {
            var way = Math.Sign(node.X - MidX);
            var parts = new List<TrackPart> { TrackPart.Straight((node.X, node.Z), (node.X + way * 700.0, node.Z)) };
            legs.AddRange(net.LayChain((_, _) => 100.0, parts, node, null, "Main"));
        }

        net.End();

        // (A control point on each track west of it, so it's on the dispatch board.)
        foreach (var z in tracks.Select(t => t.X + MidZ).ToList())
        {
            net.Begin();
            var main = net.Segments.Values.First(s => s.Building == 0 && Math.Abs(s.From.Z - z) < 0.5 && s.Part.DistanceTo((MidX - 400.0, z)) < 0.5);
            var hand = tracks.Any(t => t.X + MidZ > z + 1.0) ? Hand.Right : Hand.Left;
            var made = net.Place(net.PlanTurnout(main, (MidX - 400.0, z), (-1.0, 0.0), 15, hand, hand, 4.572)!, (_, _) => 100.0);
            net.End();
            net.Begin();
            net.MakeControlPoint(made, SignalType.ColorLight);
            net.End();
        }

        legs = [.. net.Segments.Values.Where(s => s.Building == 0)];
        var own = net.TrackOf(bridge);
        var sim = new Simulation(net);
        var b = sim.Railway.Bridges;
        run.Check(net.MovingOf(own[0]) is { Model.Turntable: false } && legs.Count >= 2 * tracks.Count, $"{model}: {tracks.Count} track(s) laid on from both ends");
        var lead = legs.Where(l => Math.Max(l.From.X, l.To.X) < MidX).MaxBy(l => Math.Max(l.From.X, l.To.X))!;
        var east = lead.To.X > lead.From.X;
        var toward = new Leg(lead, east);
        run.Check(sim.Railway.Onward(toward) is { } on && on.Segment.Building == bridge.Id, $"{model}: shut, its track runs through");

        run.Check(sim.Apply(new BridgeCommand(bridge.Id, BridgeOrder.Open, Near: bridge.Tile), 0) is null && b.IsOpen(bridge.Id), $"{model}: told to open");
        run.Check(sim.Railway.Onward(toward) is null, $"{model}: unlocked, its track's cut");
        Go(sim, 30.0);
        var half = b.StateOf(bridge.Id)!.At;
        sim.Apply(new BridgeCommand(bridge.Id, BridgeOrder.Stop, Near: bridge.Tile), 0);
        Go(sim, 20.0);
        var stopped = b.StateOf(bridge.Id)!;
        run.Check(half is > 0.1 and < 0.6 && stopped.Speed == 0.0 && stopped.At - half < 0.12, $"{model}: {half:0.00} open after 30 s, stopped at {stopped.At:0.00}");
        sim.Apply(new BridgeCommand(bridge.Id, BridgeOrder.Open, Near: bridge.Tile), 0);
        Go(sim, 90.0);
        run.Check(b.StateOf(bridge.Id) is { At: 1.0, Speed: 0.0 }, $"{model}: open ({b.StateOf(bridge.Id)!.At:0.000})");

        // Sent to a joined player's copy, and saved.
        var w = new MessageWriter();
        Protocol.WriteSnapshot(w, sim, _ => true, _ => true);
        var copy = new Simulation(net, true);
        var r = new MessageReader(w.Bytes);
        Protocol.ReadSnapshot(ref r, copy, [], 1, new HostClock(), 0.0, [], true);
        run.Note($"told: {copy.Railway.Bridges.StateOf(bridge.Id)}, {copy.Railway.Onward(toward)?.Segment.Building}");
        run.Check(copy.Railway.Bridges.IsOpen(bridge.Id) && copy.Railway.Onward(toward) is null, $"{model}: open for a joined player too");
        var saved = JsonSerializer.Deserialize<BridgeState[]>(JsonSerializer.Serialize(b.States.ToArray()))!;
        var again = new Simulation(net);
        again.Railway.Bridges.Take(saved, 0, []);
        run.Check(again.Railway.Bridges.StateOf(bridge.Id) is { At: 1.0 }, $"{model}: open from a save");

        Board(run, model, net, sim, bridge, tracks.Count, true);
        run.Check(sim.Apply(new BridgeCommand(bridge.Id, BridgeOrder.Close, Near: bridge.Tile), 0) is null, $"{model}: told to close");
        Go(sim, 95.0);
        run.Check(b.StateOf(bridge.Id) is null && sim.Railway.Onward(toward) is not null, $"{model}: shut and locked, its track runs through again");
        Board(run, model, net, sim, bridge, tracks.Count, false);
        w = new MessageWriter();
        Protocol.WriteSnapshot(w, sim, _ => true, _ => true);
        r = new MessageReader(w.Bytes);
        Protocol.ReadSnapshot(ref r, copy, [], 1, new HostClock(), 0.0, [], true);
        run.Check(!copy.Railway.Bridges.IsOpen(bridge.Id), $"{model}: and for the joined player");

        // A train coming too fast to stop; then one on it.
        var train = Engine(run, sim, lead, east, lead.Part.Length - 60.0);
        run.Check(sim.Apply(new BridgeCommand(bridge.Id, BridgeOrder.Open, Near: bridge.Tile), 0) is null, $"{model}: opens with an engine standing 60 m off");
        sim.Apply(new BridgeCommand(bridge.Id, BridgeOrder.Close, Near: bridge.Tile), 0);
        Go(sim, 95.0);
        run.Check(b.StateOf(bridge.Id) is null, $"{model}: shut again");
        Roll(sim, train, 10.0, 1.0);
        var coming = sim.Apply(new BridgeCommand(bridge.Id, BridgeOrder.Open, Near: bridge.Tile), 0);
        run.Check(coming is not null, $"{model}: refused with it coming: {coming}");
        Roll(sim, train, 10.0, 6.0);
        var there = sim.Apply(new BridgeCommand(bridge.Id, BridgeOrder.Open, Near: bridge.Tile), 0);
        run.Check(there?.Contains("on the bridge") == true, $"{model}: refused with it on: {there}");
    }

    /// The dispatch board's symbol for it, and its track's colour.
    private static void Board(Run run, string model, TrackNetwork net, Simulation sim, RouteObject bridge, int tracks, bool open)
    {
        var pages = BoardLayout.Build(net).Pages(net);
        var board = new DispatchBoard();
        var page = pages.FirstOrDefault(p => p.Items.Exists(i => i.Segments.Any(s => net.Segments[s].Building == bridge.Id)));
        if (!run.Check(page is not null, $"{model}: on the board"))
            return;
        Peek.Set(board, "_copy", net);
        object? Call(string name, params object[] args) => typeof(DispatchBoard).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(board, args);
        var marks = ((IEnumerable)Call("BridgesOf", page!, net)!).Cast<object>().ToList();
        run.Note($"      {string.Join(" ", marks)}");
        var on = page!.Items.FindAll(i => i.Kind == BoardItemKind.Track && i.Segments.Any(s => net.Segments[s].Building == bridge.Id));
        run.Note($"      {tracks} track(s) on {string.Join(", ", on.Select(i => $"{i.X0},{i.Y0}..{i.X1},{i.Y1}"))}");
        run.Check(marks.Count is > 0 && marks.Count <= tracks, $"{model}: {marks.Count} symbol(s) on the board");
        Call("Light", net, sim);
        Call("FindOpen", net, sim);
        Call("FindApart", page, sim);
        Call("FindAhead", page, sim);
        var red = on.TrueForAll(i => Call("Colour", i, sim)!.Equals(BoardCanvas.Occupied));
        run.Check(red == open, $"{model}: {(open ? "open, its track's red" : "shut, its track isn't red")}");
    }

    private static void Turntable(Run run)
    {
        const string model = "rw_turntable";
        using var buildings = new BuildingMeshes();
        var rim = MovingModels.Of(model)!.Rim!.Value;
        var net = Fresh(run, model);
        net.Begin();
        var table = net.PlaceBuilding(new RouteObject { Kind = ObjectKind.Structure, Model = model, X = MidX, Y = 100.0, Z = MidZ, Heading = 0.0 }, buildings.TracksOf(model));
        // (Lead at 180, stalls at 0, 10, 30 and 200.)
        var stalls = new Dictionary<double, TrackSegment>();
        foreach (var bearing in new[] { 180.0, 0.0, 10.0, 30.0, 200.0 })
        {
            var (x, z) = TrackNetwork.WayOf(bearing);
            stalls[bearing] = net.LayChain((_, _) => 100.0, [TrackPart.Straight((MidX + x * rim, MidZ + z * rim), (MidX + x * (rim + 90.0), MidZ + z * (rim + 90.0)))], null, null, "Yard")[0];
        }

        net.End();
        var sim = new Simulation(net);
        var b = sim.Railway.Bridges;
        string? Tell(BridgeOrder order, double bearing = 0.0) => sim.Apply(new BridgeCommand(table.Id, order, bearing, table.Tile), 0);
        double Turned() => b.StateOf(table.Id)?.At ?? 0.0;
        run.Check(b.RimOf(table).Count == 5, $"turntable: {b.RimOf(table).Count} tracks on its rim");
        Leg In(double bearing) => new(stalls[bearing], false);
        run.Check(sim.Railway.Onward(In(180.0)) is { } on && on.Segment.Building == table.Id, "turntable: lined up as placed, its lead runs on to it");
        run.Check(sim.Railway.Onward(In(10.0)) is null, "turntable: a track not lined up ends at the rim");
        Tell(BridgeOrder.To, 10.0);
        Go(sim, 0.5);
        run.Check(sim.Railway.Onward(In(180.0)) is null, "turntable: let go of its lead as it turns");
        Go(sim, 20.0);
        run.Check(Math.Abs(Turned() - 10.0) < 0.05 && sim.Railway.Onward(In(10.0)) is not null, $"turntable: turned to 10 ({Turned():0.000}), locked in line");
        Tell(BridgeOrder.To, 200.0);
        Go(sim, 20.0);
        run.Check(Math.Abs(Turned() - 20.0) < 0.05 && sim.Railway.Onward(In(200.0)) is not null, $"turntable: the nearer end to 200 ({Turned():0.000})");
        for (var t = 0; t < 24; t++)
        {
            Tell(BridgeOrder.Right);
            Go(sim, 0.25);
        }

        Tell(BridgeOrder.Stop);
        Go(sim, 15.0);
        run.Check(Turned() > 21.0 && b.StateOf(table.Id)!.Speed == 0.0, $"turntable: by hand, right to {Turned():0.00}, then stopped");
        Tell(BridgeOrder.To, 0.0);
        Go(sim, 40.0);
        run.Check(Math.Abs(Math.IEEERemainder(Turned(), 180.0)) < 0.05, $"turntable: back to 0 ({Turned():0.000})");

        // An engine on from the lead, turned, and off at 30.
        var lead = stalls[180.0];
        var engine = Engine(run, sim, lead, false, lead.Part.Length - 30.0);
        for (var t = 0; t < 600 && engine.Path.Legs.Any(l => l.Segment.Building != table.Id); t++)
        {
            Roll(sim, engine, 1.5, 0.1);
            if (t % 20 == 0 && engine.Path.Legs is { Count: 2 })
                run.Check(Tell(BridgeOrder.To, 30.0) is { } why && why.Contains("all the way") || engine.Path.Legs.All(l => l.Segment.Building == table.Id), "turntable: won't turn with it half on");
        }

        Roll(sim, engine, 1.5, 0.6);
        Array.Clear(engine.Velocity);
        run.Check(sim.Trains.Contains(engine) && engine.Path.Legs.All(l => l.Segment.Building == table.Id), "turntable: an engine wholly on it");
        run.Note($"told with its brakes off: {Tell(BridgeOrder.To, 30.0)}");
        sim.Apply(new HandbrakesCommand(engine.Id, HandbrakesCommand.AllCars, true), 0);
        for (var t = 0; t < 1200; t++)
        {
            Array.Clear(engine.Velocity);
            sim.Advance(Step);
        }

        var before = sim.Railway.Place(engine.Path.FrontLeg, engine.Path.Front);
        var refused = Tell(BridgeOrder.To, 30.0);
        run.Check(refused is null, $"turntable: turns with it aboard, braked {refused}");
        Go(sim, 25.0);
        var after = sim.Railway.Place(engine.Path.FrontLeg, engine.Path.Front);
        var swung = TrackNetwork.BearingOf((after.Way.X, after.Way.Z)) - TrackNetwork.BearingOf((before.Way.X, before.Way.Z));
        run.Check(Math.Abs(Math.IEEERemainder(swung - 30.0, 360.0)) < 0.1, $"turntable: the engine's turned with it ({swung:0.00} degrees)");
        Roll(sim, engine, 1.5, 25.0);
        run.Check(sim.Trains.Contains(engine) && engine.Path.FrontLeg.Segment == stalls[30.0] && engine.Path.Legs.Count == 1, "turntable: driven off on to 30");
        Tell(BridgeOrder.Round);
        Go(sim, 80.0);
        run.Check(Math.Abs(Math.IEEERemainder(Turned() - 210.0, 360.0)) < 0.05, $"turntable: end for end ({Turned():0.00})");

        var w = new MessageWriter();
        Protocol.WriteSnapshot(w, sim, _ => false, _ => false);
        var copy = new Simulation(net, true);
        var r = new MessageReader(w.Bytes);
        Protocol.ReadSnapshot(ref r, copy, [], 1, new HostClock(), 0.0, [], true);
        run.Check(Math.Abs((copy.Railway.Bridges.StateOf(table.Id)?.At ?? 0.0) - Turned()) < 0.01, "turntable: turned so for a joined player");

        // Each command across the network and back.
        foreach (var command in new[] { new BridgeCommand(7, BridgeOrder.To, 123.4, Home), new BridgeCommand(9, BridgeOrder.Open) })
        {
            Protocol.Write(w, command);
            r = new MessageReader(w.Bytes);
            run.Check(Protocol.ReadCommand(ref r) is BridgeCommand back && back == command, $"{command.Order} sent and read back");
        }
    }
}
