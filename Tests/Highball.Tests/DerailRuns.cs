using System.Text.Json;
using System.Text.Json.Serialization;
using Highball.Net;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// Derails (Plans/Derails.md) on a straight track built in memory, the game not started: a loose car rolled into each hand on each rail,
/// from both ways, at a walk and faster; one flopped over; one just short of the end of the track; cars pushed over one by an engine; an
/// AI crew stopping short of one; the signals; a save, a joined player's copy, the route's files; and a car put back.
public static class DerailRuns
{
    public const string Name = "derail-runs";
    private const double Step = 0.05, Mph = 0.44704, Length = 1000.0;
    private static readonly Tile Home = new(500, 216);
    private static readonly double X0 = (Home.I + 0.5) * Tiles.Size - Length * 0.5, Z0 = -(Home.J + 0.5) * Tiles.Size;

    public static int Check()
    {
        var run = new Run(Name);
        foreach (var part in new Action[] { () => Rolled(run), () => Off(run), () => PastEnd(run), () => Stops(run, 1), () => Stops(run, 0), () => Fast(run), () => Pushed(run), () => Crewed(run), () => Kept(run), () => Signalled(run) })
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

    /// A derail so far along the track, on the rail left of its running east or right, catching what runs east or west.
    private static RouteObject Derail(TrackNetwork net, TrackSegment track, double along, bool left, bool east, bool off = false)
    {
        var (derail, why) = net.PlanDerail(track, along / Length, left, east, off);
        if (derail is null)
            throw new InvalidOperationException($"not placed: {why}");
        net.Begin();
        var placed = net.PlaceObject(derail);
        net.End();
        return placed;
    }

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

    private static void Rolled(Run run)
    {
        foreach (var left in new[] { true, false })
            foreach (var catches in new[] { true, false })
                foreach (var mph in new[] { 5.0, 10.0 })
                {
                    var what = $"{(left ? "north" : "south")} rail, catching {(catches ? "east" : "west")}, {mph:0} mph";
                    var (net, track) = Fresh(run, "rolled");
                    Derail(net, track, 500.0, left, catches);
                    var sim = new Simulation(net);
                    // (Its leading truck about 5 m short of the derail; every other one backing up, so its rear leads.)
                    var backing = mph > 5.0;
                    var length = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads).Length;
                    var front = catches ? backing ? 495.0 - length : 495.0 : backing ? 505.0 + length : 505.0;
                    var train = Put(run, sim, track, front, catches != backing, (backing ? -1 : 1) * mph * Mph, 1);
                    // (The front's put down where the coupler is, a couple of metres ahead of its truck.)
                    var went = Till(sim, train);
                    var car = train.Cars[0];
                    var (a, b) = (car.FrontOff, car.RearOff);
                    // (North's the left of east: off to that side of the car as it faces.)
                    var faces = catches != backing;
                    var side = left == faces ? 1 : -1;
                    run.Note($"      {what}: went {went:0.0} m, trucks off {a.Out:0.00} and {b.Out:0.00} m");
                    var lead = backing ? b : a;
                    run.Check(sim.Trains.Contains(train) && sim.Wrecks.Shown.Count == 0 && lead.Off && lead.Side == side && lead.Way == (backing ? -1 : 1), $"{what}: leading truck off, on the derail's side");
                    run.Check(train.Velocity[0] == 0.0 && went < (mph > 5.0 ? 45.0 : 22.0), $"{what}: dragged to a stand");
                }

        // Coming the other way it rolls over it.
        var (over, on) = Fresh(run, "rolled");
        Derail(over, on, 500.0, true, true);
        var against = new Simulation(over);
        var passing = Put(run, against, on, 510.0, false, 3.0, 1);
        Till(against, passing, () => Front(against, passing) < 440.0);
        run.Check(!passing.Cars[0].TrucksOff && Front(against, passing) < 470.0, $"The other way: rolled over it, on the rails ({Front(against, passing):0} m along)");
    }

    private static void Off(Run run)
    {
        var (net, track) = Fresh(run, "off");
        var derail = Derail(net, track, 500.0, true, true, off: true);
        var sim = new Simulation(net);
        run.Check(!sim.Railway.Derails.IsOn(derail.Id), "Starts off");
        var train = Put(run, sim, track, 495.0, true, 3.0, 1);
        Till(sim, train, () => Front(sim, train) > 508.0);
        run.Check(sim.Apply(new DerailCommand(derail.Id, derail.Tile), 0) is { } why && !sim.Railway.Derails.IsOn(derail.Id), "Refused with a car over it");
        Till(sim, train, () => Front(sim, train) > 560.0);
        run.Check(!train.Cars[0].TrucksOff && Front(sim, train) > 540.0, "Off: rolled past, on the rails");
        run.Check(sim.Apply(new DerailCommand(derail.Id, derail.Tile), 0) is null && sim.Railway.Derails.IsOn(derail.Id), "Put on with the car past it");
    }

    /// Cars run into the end of the track, with a buffer stop, a building's own stop and neither, from both ends, leading and pushed:
    /// held to 15 mph by a stop (22 with Gentle wrecks), to 5.6 without.
    private static void Stops(Run run, int wrecks)
    {
        Tuning.Take(new RailWerkz.Core.Settings.PhysicsTuning(), wrecks);
        try
        {
            StopsRun(run);
        }
        finally
        {
            Tuning.Release();
        }
    }

    private static void StopsRun(Run run)
    {
        run.Note($"=== Into the end of the track ({(Tuning.Gentle ? "Gentle" : "Realistic")} wrecks)");
        var holds = Tuning.Gentle ? 22.0 : 15.0;
        foreach (var stop in new[] { "buffer stop", "building's stop", "nothing" })
            foreach (var east in new[] { true, false })
                foreach (var backing in new[] { false, true })
                    foreach (var mph in new[] { 4.0, 8.0, holds - 2.0, holds + 3.0 })
                    {
                        var (net, track) = Fresh(run, "stops");
                        var end = east != backing ? track.To : track.From;
                        net.Begin();
                        if (stop == "buffer stop")
                            net.SetBufferStop(end, true);
                        end.Closed = stop == "building's stop";
                        net.End();
                        var sim = new Simulation(net);
                        var why = new List<Derailment>();
                        sim.Derailed += (_, _, how, _) => why.Add(how);
                        const int cars = 5;
                        var length = 5.0 + cars * VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads).Length;
                        var front = backing ? (east ? length + 8.0 : Length - length - 8.0) : east ? Length - 12.0 : 12.0;
                        var train = Put(run, sim, track, front, east, (backing ? -mph : mph) * Mph, cars);
                        Till(sim, train);
                        var held = mph < (stop == "nothing" ? 5.6 : holds);
                        run.Check(held == (why.Count == 0) && (held || why[0] == Derailment.EndOfTrack),
                            $"{stop}, {(east ? "east" : "west")}{(backing ? " backing" : "")}, {mph:0} mph: {(why.Count == 0 ? "held" : string.Join(", ", why))}");
                    }
    }

    private static void PastEnd(Run run)
    {
        var (net, track) = Fresh(run, "end");
        Derail(net, track, Length - 14.0, true, true);
        var sim = new Simulation(net);
        var why = new List<Derailment>();
        sim.Derailed += (_, _, how, speed) =>
        {
            why.Add(how);
            run.Note($"      off the end at {speed:0.00} m/s");
        };
        var train = Put(run, sim, track, Length - 18.0, true, 15.0 * Mph, 1);
        Till(sim, train);
        for (var t = 0.0; t < 6.0; t += Step)
            sim.Advance(Step);
        run.Check(why.SequenceEqual([Derailment.Derail]) && sim.Wrecks.Shown.Count == 1, "Ran on past the end of the track, not stopped by it");
        if (sim.Wrecks.Shown.Count > 0)
        {
            var at = sim.Wrecks.Shown[0].At;
            run.Check(at.X - X0 + train.Cars[0].Def.Length * 0.5 > Length + 0.5 && double.IsFinite(at.Y), $"Came to rest with its front {at.X - X0 + train.Cars[0].Def.Length * 0.5 - Length:0.0} m past it, {at.Z - Z0:0.00} m aside");
        }
    }

    private static void Fast(Run run)
    {
        var (net, track) = Fresh(run, "fast");
        Derail(net, track, 500.0, false, true);
        var sim = new Simulation(net);
        var train = Put(run, sim, track, 495.0, true, Tuning.Now.WreckSpeed + 3.0, 1);
        Till(sim, train);
        run.Check(sim.Wrecks.Shown.Count == 1, "Too fast: thrown into a wreck");
    }

    private static void Pushed(Run run)
    {
        var (net, track) = Fresh(run, "pushed");
        Derail(net, track, 500.0, true, true);
        var sim = new Simulation(net);
        var train = Put(run, sim, track, 490.0, true, 2.2, 3, engine: true);
        for (var t = 0.0; t < 12.0 && sim.Trains.Contains(train); t += Step)
        {
            for (var k = 0; k < train.Velocity.Length; k++)
                train.Velocity[k] = Math.Max(train.Velocity[k], k == train.Velocity.Length - 1 ? 2.2 : 0.0);
            sim.Advance(Step);
        }

        foreach (var t in sim.Trains)
            run.Note($"      {string.Join(" | ", t.Cars.Select(c => $"{c.FrontOff.Out:0.00} {c.RearOff.Out:0.00}"))}, coupled {string.Join(" ", t.Coupled)}");
        var cars = sim.Trains.SelectMany(t => t.Cars).ToList();
        run.Check(cars.Count == 4 && cars.Count(c => c.TrucksOff) >= 1 && cars.TrueForAll(c => double.IsFinite(c.FrontOff.Out + c.RearOff.Out)), "Pushed over it: put off one after another, all still there");
        run.Check(cars.TrueForAll(c => Math.Abs(c.FrontOff.Out) <= 1.3 && Math.Abs(c.RearOff.Out) <= 1.3), "None further off than they go");

        // Drawn: finite, aside and down.
        var poses = new List<VehiclePose>();
        foreach (var t in sim.Trains)
            TrainPoses.Add(t, sim.Railway, 1.0, poses);
        var lead = poses.First();
        run.Note($"      drawn at {lead.FrontTruck.At.Y - 100.0:0.00} over the grade, {lead.FrontTruck.At.Z - Z0:0.00} m aside");
        run.Check(poses.TrueForAll(p => double.IsFinite(p.Body.At.X + p.Body.At.Y + p.Body.At.Z + p.Body.Turn.W)) && Math.Abs(lead.FrontTruck.At.Z - Z0) > 0.8, "Drawn aside of the track");
        var last = poses.Last();
        run.Check(last.FrontTruck.At.Y - lead.FrontTruck.At.Y is > 0.15 and < 0.25, $"Drawn {last.FrontTruck.At.Y - lead.FrontTruck.At.Y:0.00} m lower, down on the ties");
    }

    private static void Crewed(Run run)
    {
        var (net, track) = Fresh(run, "crewed");
        var derail = Derail(net, track, 600.0, true, true);
        var sim = new Simulation(net);
        var train = Put(run, sim, track, 200.0, true, 0.0, 0, engine: true);
        run.Check(sim.Crew(train, new CrewOrder(true, CrewHow.ToLimit)) is null, "An AI crew sent forward");
        for (var t = 0.0; t < 150.0; t += Step)
            sim.Advance(Step);
        run.Note($"      stopped {600.0 - Front(sim, train):0.0} m short, held by {train.Crew.HeldBy}");
        run.Check(!train.Cars[0].TrucksOff && Front(sim, train) is > 400.0 and < 600.0 && train.Speed == 0.0, "Stopped short of the derail");
        sim.Apply(new DerailCommand(derail.Id, derail.Tile), 0);
        sim.Crew(train, new CrewOrder(true, CrewHow.ToLimit));
        for (var t = 0.0; t < 90.0; t += Step)
            sim.Advance(Step);
        run.Check(!train.Cars[0].TrucksOff && Front(sim, train) > 640.0, $"Taken off, it runs on ({Front(sim, train):0} m along)");
    }

    private static void Kept(Run run)
    {
        var (net, track) = Fresh(run, "kept");
        var derail = Derail(net, track, 500.0, true, true);
        var second = Derail(net, track, 700.0, false, false, off: true);
        run.Check(net.PlanDerail(track, 0.5, false, true).Derail is null, "Refused where there's one there already");
        var sim = new Simulation(net);
        sim.Apply(new DerailCommand(second.Id, second.Tile), 0);
        var train = Put(run, sim, track, 495.0, true, 4.0, 1);
        var car = train.Cars[0];
        Till(sim, train, () => car.TrucksOff);
        run.Check(sim.Apply(new PutBackCommand(train.Id, 0), 0) is not null && car.TrucksOff, "Not put back while it's moving");
        Till(sim, train);

        // Sent to a joined player's copy.
        var copy = new Simulation(net, true);
        copy.Add(new Train(train.Id, 0, [.. train.Cars.Select(c => c.Copy())], train.Path));
        var w = new MessageWriter();
        Protocol.WriteSnapshot(w, sim, _ => true, _ => false);
        void Hear()
        {
            var r = new MessageReader(w.Bytes);
            Protocol.ReadSnapshot(ref r, copy, [], 1, new HostClock(), 0.0, [], true);
        }

        Hear();
        var theirs = copy.Trains[0].Cars[0];
        run.Check(copy.Railway.Derails.IsOn(second.Id) && Math.Abs(theirs.FrontOff.Out - car.FrontOff.Out) < 0.01 && theirs.RearOff.Way == car.RearOff.Way, "The same for a joined player");

        // Saved, as text, and put back.
        var json = new JsonSerializerOptions { IncludeFields = true, Converters = { new JsonStringEnumConverter() } };
        var save = JsonSerializer.Deserialize<WorldSave>(JsonSerializer.Serialize(WorldSaves.Take(sim, "test"), json), json)!;
        var back = new Simulation(net);
        run.Check(WorldSaves.Put(back, save) == 0 && back.Railway.Derails.IsOn(second.Id) && back.Trains[0].Cars[0].FrontOff == car.FrontOff && back.Trains[0].Cars[0].RearOff == car.RearOff, "The same from a save");
        run.Check(WorldSaves.Put(new Simulation(net), save with { Derails = null, Trains = [.. save.Trains.Select(t => t with { Cars = [.. t.Cars.Select(c => c with { Off = null })] })] }) == 0, "A save from before derails opens");

        // Put back on.
        run.Check(sim.Apply(new PutBackCommand(train.Id, 0), 0) is null && !car.TrucksOff, "Put back on the track, standing");
        w = new MessageWriter();
        Protocol.WriteSnapshot(w, sim, _ => true, _ => false);
        Hear();
        run.Check(!theirs.TrucksOff, "And for the joined player");
        Array.Fill(train.Velocity, 2.0);
        Till(sim, train, () => train.Odometer > 60.0);
        run.Check(!car.TrucksOff, "It rolls on, on the rails");

        // The commands as sent.
        foreach (var command in new Command[] { new DerailCommand(derail.Id, derail.Tile), new PutBackCommand(7, 3) })
        {
            w = new MessageWriter();
            Protocol.Write(w, command);
            var r = new MessageReader(w.Bytes);
            run.Check(Protocol.ReadCommand(ref r) == command, $"{command.GetType().Name} read as sent");
        }

        // The route's files, and the track split and taken away under them.
        net.Flush();
        var again = new TrackNetwork(FolderOf(run, "kept"), Regions.Load(FolderOf(run, "kept")));
        again.Open();
        again.SegmentsNear(derail.Tile);
        again.SegmentsNear(second.Tile);
        run.Check(again.Derails.TryGetValue(derail.Id, out var read) && read.Model == derail.Model && Math.Abs(read.X - derail.X) < 0.002 && !read.StartsOff
            && again.Derails.TryGetValue(second.Id, out var other) && other.StartsOff, "Read back from the route's files");
        net.Begin();
        net.SplitHere(track, (X0 + 600.0, Z0));
        net.End();
        run.Check(net.Derails.Count == 2 && net.DerailTrack(net.Derails[derail.Id]) is var (_, _, forward) && forward && new Simulation(net).Railway.Derails.Guarded().Count() == 1, "Both there with the track split, still the same way");
        net.Begin();
        foreach (var segment in net.Segments.Values.ToList())
            net.RemoveSegment(segment);
        net.End();
        run.Check(net.Derails.Count == 0, "Gone with their track");
    }

    private static void Signalled(Run run)
    {
        var (net, track) = Fresh(run, "signalled");
        net.Begin();
        var made = net.Place(net.PlanTurnout(track, (X0 + 300.0, Z0), (1.0, 0.0), 15, Hand.Left, Hand.Left, 4.572)!, (_, _) => 100.0);
        net.End();
        net.Begin();
        net.MakeControlPoint(made, SignalType.ColorLight);
        net.End();
        var on = net.SegmentsNear((X0 + 800.0, Z0), 0.5).First();
        var (planned, why) = net.PlanDerail(on, on.Part.NearestShare((X0 + 800.0, Z0)), true, true, true);
        net.Begin();
        var derail = net.PlaceObject(planned!);
        net.End();
        run.Check(net.PlanDerail(net.Segments[made.Legs[0]], 0.5, true, true).Derail is null, "None in a turnout");
        var sim = new Simulation(net);
        sim.Advance(0.5);
        if (net.CircuitOf(on) is not { Dark: false } circuit)
        {
            run.Fail("No track circuit to test");
            return;
        }

        var before = sim.Signals.Occupied(circuit);
        sim.Apply(new DerailCommand(derail.Id, derail.Tile), 0);
        sim.Advance(0.5);
        run.Check(!before && sim.Signals.Occupied(circuit), "On its rail, its circuit shows occupied; off, clear");
    }
}
