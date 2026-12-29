using System.Text.Json;
using System.Text.Json.Serialization;
using Highball.Net;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// Working gates in chain link fences (Plans/ChainLinkFence.md) on a straight track built in memory, the game not started: swung by hand, and
/// not with a car in the way; run into, from both ways; an AI crew waiting at a shut one; a save, a joined player's copy, and fences read in
/// round a train far from the camera.
public static class GateRuns
{
    public const string Name = "gate-runs";
    private const double Step = 0.05, Mph = 0.44704, Length = 1000.0;
    private static readonly Tile Home = new(500, 216);
    private static readonly double X0 = (Home.I + 0.5) * Tiles.Size - Length * 0.5, Z0 = -(Home.J + 0.5) * Tiles.Size;

    public static int Check()
    {
        var run = new Run(Name);
        foreach (var part in new Action[] { () => Worked(run), () => Eased(run), () => Hit(run), () => Crewed(run), () => Kept(run), () => Streamed(run) })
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

    private static string FolderOf(Run run, string name) => Path.Combine(run.Folder, name);

    private static (TrackNetwork Net, TrackSegment Track) Fresh(Run run, string name)
    {
        var folder = FolderOf(run, name);
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(Path.Combine(folder, "All"));
        File.WriteAllText(Path.Combine(folder, "Regions.xml"), "<Regions><Region Name=\"All\" Folder=\"All\" /></Regions>");
        File.WriteAllText(Path.Combine(folder, "All", "Region.xml"), "<Region><Outline><Ring>-9e6,-9e6 9e6,-9e6 9e6,9e6 -9e6,9e6 -9e6,-9e6</Ring></Outline></Region>");
        var net = new TrackNetwork(folder, Regions.Load(folder));
        net.Begin();
        var track = net.LayChain((_, _) => 100.0, [TrackPart.Straight((X0, Z0), (X0 + Length, Z0))], null, null, "Main")[0];
        net.End();
        return (net, track);
    }

    /// A fence north to south across the track so far along it, with a 20 ft track gate over it, numbered 4; its left is west.
    private static (FenceNetwork Fences, Fence Fence) Gated(Run run, string name, double along, bool left = false, bool open = false)
    {
        var folder = FolderOf(run, name);
        var fences = new FenceNetwork(folder, Regions.Load(folder));
        fences.Begin();
        var (x, half) = (X0 + along, GateLine.Apart(20 * 0.3048, 2, 6) * 0.5);
        var fence = fences.Add(new FenceLook([(x, Z0 + 20), (x, Z0 + half), (x, Z0 - half), (x, Z0 - 20)]) { Gates = [new FenceGate(4, 1, GateKind.Track, left, open)] });
        fences.End();
        return (fences, fence);
    }

    private static Simulation With(TrackNetwork net, FenceNetwork fences)
    {
        var sim = new Simulation(net);
        sim.Railway.Gates.Fences = fences;
        return sim;
    }

    private static string? Click(Simulation sim, Fence fence) => sim.Apply(new GateCommand(fence.Id, 4, fence.Tile), 0);

    /// A string of vehicles put down with its front so far along the track, facing east or west, its brakes off, moving.
    private static Train Put(Run run, Simulation sim, TrackSegment track, double front, bool east, double speed, int cars, bool engine = false)
    {
        var wagon = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads);
        List<CarSpec> specs = [.. Enumerable.Range(0, cars).Select(_ => new CarSpec(wagon.Id, 0, false, 0.0, "", ""))];
        if (engine)
            specs.Add(new CarSpec("es44ah", 0, false, 0.0, "", ""));
        var why = sim.Apply(new PlaceCommand(specs, track.Id, east, east ? front : Length - front, Hot: true), 0);
        if (why is not null)
            throw new InvalidOperationException($"not placed: {why}");
        var train = sim.Trains[^1];
        sim.Apply(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false), 0);
        foreach (var car in train.Cars)
            sim.Apply(new BleedCommand(train.Id, train.Cars.IndexOf(car), true), 0);
        for (var t = 0.0; t < 40.0; t += Step)
            sim.Advance(Step);
        Array.Fill(train.Velocity, speed);
        return train;
    }

    /// How far along the track the train's front is.
    private static double Front(Simulation sim, Train train) => sim.Railway.Place(train.Path.FrontLeg, train.Path.Front).At.X - X0;

    /// Run till it stops (or it's gone), a minute at most: how far it went.
    private static double Till(Simulation sim, Train train, Func<bool>? done = null)
    {
        var from = train.Odometer;
        for (var t = 0.0; t < 60.0 && sim.Trains.Contains(train) && done?.Invoke() != true; t += Step)
        {
            sim.Advance(Step);
            if (train.Velocity.All(v => v == 0.0))
                break;
        }

        return Math.Abs(train.Odometer - from);
    }

    private static void Worked(Run run)
    {
        var (net, track) = Fresh(run, "worked");
        var (fences, fence) = Gated(run, "worked", 500.0);
        var sim = With(net, fences);
        GateStands Now() => sim.Railway.Gates.Stands(fence.Id, 4);
        run.Check(sim.Railway.Gates.On(track) is [var at] && Math.Abs(at.Along - 500.0) < 0.01 && !at.ToLeft, "Found across its track");
        run.Check(Now() == GateStands.Shut && Click(sim, fence) is null && Now() == GateStands.Open && Click(sim, fence) is null && Now() == GateStands.Shut, "Swung open, and shut");
        // (A car 3 m short of the gate: west, clear of its leaves, which swing east; and the same east.)
        var length = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads).Length;
        var car = Put(run, sim, track, 497.0, true, 0.0, 1);
        run.Note($"      its front {Front(sim, car):0.0} m along, {car.Path.Length:0.0} m of it");
        run.Check(Click(sim, fence) is null && Now() == GateStands.Open, "Swung away from a car 3 m from it");
        var (east, line) = Fresh(run, "worked");
        var (others, other) = Gated(run, "worked", 500.0);
        var near = With(east, others);
        Put(run, near, line, 503.0 + length, true, 0.0, 1);
        run.Check(Click(near, other) is { } why && near.Railway.Gates.Stands(other.Id, 4) == GateStands.Shut, "Not swung into a car 3 m from it");
        var (over, on) = Fresh(run, "worked");
        var (set, opened) = Gated(run, "worked", 500.0, open: true);
        var under = With(over, set);
        run.Check(under.Railway.Gates.Stands(opened.Id, 4) == GateStands.Open, "Stands open when it's set to");
        Put(run, under, on, 508.0, true, 0.0, 1);
        run.Check(Click(under, opened) is not null && under.Railway.Gates.Stands(opened.Id, 4) == GateStands.Open, "Not shut on a car");
    }

    /// Over the easement into a curve: a fence square across it at each place along found crossing it there, once.
    private static void Eased(Run run)
    {
        var spiral = TrackPart.Clothoid((X0, Z0), 0.3, 0.0, 1.0 / 300.0, 214.0);
        var worst = 0.0;
        for (var k = 1; k < 20; k++)
        {
            var (at, way) = (spiral.At(k / 20.0), spiral.DirectionAt(k / 20.0));
            var found = FenceLine.Crossings(TrackPart.Straight((at.X - way.Z * 4, at.Z + way.X * 4), (at.X + way.Z * 6, at.Z - way.X * 6)), spiral);
            worst = Math.Max(worst, found is [var one] ? Math.Abs(one.At.X - at.X) + Math.Abs(one.At.Z - at.Z) + (90.0 - one.Angle) * 0.01 : 1e9);
        }

        run.Check(worst < 0.001, "Found across a spiral, all along it");
        run.Check(FenceLine.Crossings(TrackPart.Straight((X0 + 50, Z0 - 60), (X0 + 60, Z0 - 60)), spiral).Count == 0, "None beside one");
    }

    private static void Hit(Run run)
    {
        foreach (var east in new[] { true, false })
        {
            var (net, track) = Fresh(run, "hit");
            var (fences, fence) = Gated(run, "hit", 500.0);
            var sim = With(net, fences);
            var train = Put(run, sim, track, east ? 470.0 : 530.0, east, 10.0 * Mph, 2);
            Till(sim, train, () => east ? Front(sim, train) > 499.0 : Front(sim, train) < 501.0);
            run.Check(sim.Railway.Gates.Stands(fence.Id, 4) == GateStands.Shut, $"Going {(east ? "east" : "west")}: shut till the train's at it");
            var speed = train.Velocity[^1];
            Till(sim, train, () => east ? Front(sim, train) > 540.0 : Front(sim, train) < 460.0);
            run.Check(sim.Railway.Gates.Stands(fence.Id, 4) == (east ? GateStands.KnockedRight : GateStands.KnockedLeft), $"Knocked open the way it's going ({sim.Railway.Gates.Stands(fence.Id, 4)})");
            run.Check(sim.Trains.Contains(train) && sim.Wrecks.Shown.Count == 0 && train.Cars.TrueForAll(c => !c.TrucksOff) && Math.Abs(train.Velocity[^1]) > Math.Abs(speed) * 0.7, "The train runs on, on the rails");
            run.Check(Click(sim, fence) is not null, "It stays knocked open");
        }
    }

    private static void Crewed(Run run)
    {
        var (net, track) = Fresh(run, "crewed");
        var (fences, fence) = Gated(run, "crewed", 600.0);
        var sim = With(net, fences);
        var train = Put(run, sim, track, 200.0, true, 0.0, 0, engine: true);
        run.Check(sim.Crew(train, new CrewOrder(true, CrewHow.Distance, Distance: 600.0)) is null, "An AI crew sent forward");
        for (var t = 0.0; t < 150.0; t += Step)
            sim.Advance(Step);
        run.Check(600.0 - Front(sim, train) is > 6.0 and < 40.0 && train.Speed == 0.0 && sim.Railway.Gates.Stands(fence.Id, 4) == GateStands.Shut, $"Stopped {(600.0 - Front(sim, train)) / 0.3048:0} ft short of the shut gate, held by {train.Crew.HeldBy}");
        run.Check(Click(sim, fence) is null, "Opened for it");
        for (var t = 0.0; t < 90.0; t += Step)
            sim.Advance(Step);
        run.Check(Front(sim, train) > 640.0 && sim.Railway.Gates.Stands(fence.Id, 4) == GateStands.Open, $"It runs on through by itself ({Front(sim, train):0} m along)");
    }

    private static void Kept(Run run)
    {
        var (net, track) = Fresh(run, "kept");
        var (fences, fence) = Gated(run, "kept", 500.0);
        var sim = With(net, fences);
        foreach (var knocked in new[] { false, true })
        {
            if (!knocked)
                Click(sim, fence);
            else
                sim.Railway.Gates.Take([(fence.Id, 4, GateStands.KnockedRight)]);
            var stands = sim.Railway.Gates.Stands(fence.Id, 4);
            var copy = new Simulation(net, true);
            copy.Railway.Gates.Fences = fences;
            var w = new MessageWriter();
            Protocol.WriteSnapshot(w, sim, _ => true, _ => false);
            var r = new MessageReader(w.Bytes);
            Protocol.ReadSnapshot(ref r, copy, [], 1, new HostClock(), 0.0, [], true);
            run.Check(stands != GateStands.Shut && copy.Railway.Gates.Stands(fence.Id, 4) == stands, $"{stands}: the same for a joined player");
            var json = new JsonSerializerOptions { IncludeFields = true, Converters = { new JsonStringEnumConverter() } };
            var save = JsonSerializer.Deserialize<WorldSave>(JsonSerializer.Serialize(WorldSaves.Take(sim, "test"), json), json)!;
            var back = With(net, fences);
            run.Check(WorldSaves.Put(back, save) == 0 && back.Railway.Gates.Stands(fence.Id, 4) == stands, "The same from a save");
            run.Check(WorldSaves.Put(back, save with { Gates = null }) == 0 && back.Railway.Gates.Stands(fence.Id, 4) == GateStands.Shut, "A save from before gates opens, with it as it's set");
        }

        var sent = new MessageWriter();
        Protocol.Write(sent, new GateCommand(fence.Id, 4, fence.Tile));
        var read = new MessageReader(sent.Bytes);
        run.Check(Protocol.ReadCommand(ref read) == new GateCommand(fence.Id, 4, fence.Tile), "The command read as sent");
    }

    /// The camera far off: the fences round a train read in, and let go once it's gone.
    private static void Streamed(Run run)
    {
        Fresh(run, "streamed");
        var (_, fence) = Gated(run, "streamed", 500.0);
        var folder = FolderOf(run, "streamed");
        var far = new Tile(Home.I + 40, Home.J);
        FenceNetwork? fences = null;
        for (var k = 0; k < 50 && fences?.Items.Count is not 1; k++, Thread.Sleep(100))
        {
            fences = new FenceNetwork(folder, Regions.Load(folder));
            fences.Open();
            fences.Stream(far, 2, atOnce: true, round: [Home]);
        }

        run.Check(fences!.Items.ContainsKey(fence.Id), "Read in round a train far from the camera");
        fences.Stream(far, 2, atOnce: true, round: [new Tile(Home.I + 20, Home.J)]);
        run.Check(fences.Items.Count == 0, "Let go once it's gone on");
        fences.EnsureLoaded(fence.Tile);
        run.Check(fences.Items.Count == 1, "Read in when it's clicked");
    }
}
