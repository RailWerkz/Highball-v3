using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// An AI crew running a train as it's ordered (Sim.AiEngineer through Simulation.Crew), on a main with a siding built in memory (the
/// game not started): to the end of the track, so far back, to a place, within a track blocked off at both ends each way, onto standing
/// cars to couple, shoved on with them and left there; tied down; and not given an order while it's moving. Each: where it stopped, and
/// never over its speed.
public static class AiEngineerRuns
{
    public const string Name = "ai-engineer";

    private const double Ms = 0.44704, Step = 0.05, CarLength = 18.0;

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(Path.GetTempPath(), "highball-aieng-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try { Play(run, folder); }
        catch (Exception e) { run.Fail($"Threw: {e}"); }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static void Play(Run run, string folder)
    {
        var track = new TrackNetwork(folder, Regions.Load(folder));
        Func<double, double, double> flat = (_, _) => 100.0;
        TrackSegment MainAt(double x) => track.Segments.Values.First(s => s.TrackType == "Main" && !track.IsLeg(s) && s.Part.DistanceTo((x, 0.0)) < 0.5);
        TrackNode FreeEnd(TrackJunction j) => j.Legs.Select(id => track.Segments[id]).SelectMany(s => new[] { s.From, s.To }).First(n => n.Segments.Count == 1);
        track.Begin();
        track.LayChain(flat, [TrackPart.Straight((0.0, 0.0), (4000.0, 0.0))], null, null, "Main");
        track.End();
        track.Begin();
        var west = track.Place(track.PlanTurnout(MainAt(1000.0), (1000.0, 0.0), (1.0, 0.0), 10, Hand.Left, Hand.Left, 4.5)!, flat);
        var east = track.Place(track.PlanTurnout(MainAt(3000.0), (3000.0, 0.0), (-1.0, 0.0), 10, Hand.Right, Hand.Right, 4.5)!, flat);
        var (a, b) = (FreeEnd(west), FreeEnd(east));
        track.LayChain(flat, [TrackPart.Straight((a.X, a.Z), (b.X, b.Z))], a, b, "Siding");
        track.End();
        foreach (var s in track.Segments.Values)
            s.SpeedLimit = 40.0;
        var sim = new Simulation(track);
        var wagon = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads);

        Train Put(double x, int cars, bool engine = true)
        {
            var on = MainAt(x);
            var share = on.Part.NearestShare((x, 0.0));
            var forward = on.Part.At(1.0).X > on.Part.At(0.0).X;
            List<CarSpec> specs = engine ? [new CarSpec("es44ah", 0, false, 0.0, "", "")] : [];
            specs.AddRange(Enumerable.Range(0, cars).Select(_ => new CarSpec(wagon.Id, 0, false, 1.0, "", "")));
            var why = sim.Apply(new PlaceCommand(specs, on.Id, forward, (forward ? share : 1.0 - share) * on.Part.Length, ""), 0);
            run.Check(why is null, $"A train put on at {x:0}{(why is null ? "" : $": {why}")}");
            var put = sim.Trains[^1];
            sim.Apply(new HandbrakesCommand(put.Id, HandbrakesCommand.AllCars, false), 0);
            return put;
        }

        double FrontX(Train t) => sim.Railway.Place(t.Path.FrontLeg, t.Path.Front).At.X - Train.Margin;
        double RearX(Train t) => sim.Railway.Place(t.Path.RearLeg, t.Path.Rear).At.X + Train.Margin;
        var crewed = new Func<Train>(() => sim.Trains.First(t => sim.Crews.ContainsKey(t.Id)));

        // (Run till its crew's done or so long's gone: the most it ran at (mph), how long it took, and the speed it was at when its car
        // count last changed.)
        (double Most, double Took, double Met) Go(double most = 900.0)
        {
            var (top, took, met) = (0.0, 0.0, -1.0);
            var cars = crewed().Cars.Count;
            var before = 0.0;
            for (; took < most; took += Step)
            {
                var train = crewed();
                before = Math.Abs(train.Speed) / Ms;
                sim.Advance(Step);
                train = crewed();
                if (train.Cars.Count != cars)
                    (met, cars) = (before, train.Cars.Count);
                top = Math.Max(top, Math.Abs(train.Speed) / Ms);
                if (sim.Crews[train.Id].State is CrewState.Done or CrewState.TiedDown && Math.Abs(train.Speed) < 0.01)
                    break;
            }

            return (top, took, met);
        }

        void Order(CrewOrder order)
        {
            var why = sim.Crew(crewed(), order);
            if (why is not null)
                run.Fail($"Not ordered: {why}");
        }

        // (Its air charged.)
        var engine = Put(2000.0, 5);
        for (var t = 0.0; t < 300.0; t += Step) sim.Advance(Step);

        run.Note("=== To the limit: the end of the track");
        run.Check(sim.Crew(engine, new CrewOrder(true, CrewHow.ToLimit)) is null, "Crewed, ordered forward to the limit");
        var (top, took, _) = Go();
        var front = FrontX(crewed());
        run.Check(front < 4000.0 && front > 4000.0 - Lookahead.EndShort - CarLength, $"Stopped {4000.0 - front:0.0} m short of the end ({took:0} s)");
        run.Check(top <= 41.0, $"Never over 40 mph: {top:0.0} mph at most");

        run.Note("=== So far: 600 m back");
        var from = crewed().Odometer;
        Order(new CrewOrder(false, CrewHow.Distance, Distance: 600.0));
        (top, took, _) = Go();
        var gone = Math.Abs(crewed().Odometer - from);
        run.Check(Math.Abs(gone - 600.0) < CarLength, $"Went {gone:0.0} m ({took:0} s, {top:0.0} mph at most)");

        run.Note("=== To a place: 2400 to 2600 on the main, going back");
        Order(new CrewOrder(false, CrewHow.ToPlace, Place: ((2600.0, 0.0), (2400.0, 0.0))));
        (top, took, _) = Go();
        var rear = RearX(crewed());
        run.Check(Math.Abs(rear - 2400.0) < CarLength, $"Its rear (leading, backing) stopped at {rear:0.0} ({took:0} s)");

        run.Note("=== A track blocked off at both ends");
        sim.Apply(new BlockCommand(-1, west.Id, true), 0);
        sim.Apply(new BlockCommand(-1, east.Id, true), 0);
        Order(new CrewOrder(false, CrewHow.ToLimit));
        Go();
        rear = RearX(crewed());
        run.Check(rear > 1000.0 && rear < 1000.0 + 120.0 && sim.Crews[crewed().Id].State == CrewState.Done, $"Back: its rear stopped at {rear:0.0}, short of the west switch");
        Order(new CrewOrder(true, CrewHow.ToLimit));
        (top, took, _) = Go();
        front = FrontX(crewed());
        run.Check(front < 3000.0 && front > 3000.0 - 120.0, $"Forward: its front stopped at {front:0.0}, short of the east switch ({took:0} s, {top:0.0} mph at most)");
        sim.Apply(new BlockCommand(-1, west.Id, false), 0);
        sim.Apply(new BlockCommand(-1, east.Id, false), 0);

        run.Note("=== Onto standing cars: coupled, shoved on with them, left");
        var cut = Put(3500.0, 3, engine: false);
        var before = crewed().Cars.Count;
        Order(new CrewOrder(true, CrewHow.Couple));
        var (_, coupleTook, met) = Go();
        run.Check(crewed().Cars.Count == before + 3 && !sim.Trains.Contains(cut), $"Coupled: {crewed().Cars.Count} cars ({coupleTook:0} s)");
        run.Check(met is > 0.0 and <= 4.0, $"Met them at {met:0.0} mph");
        run.Check(crewed().Coupled.All(c => c), "Every coupling made");
        Order(new CrewOrder(true, CrewHow.Distance, CrewThen.Uncouple, Distance: 100.0, Leave: 3));
        Go();
        for (var t = 0.0; t < 2.0; t += Step) sim.Advance(Step);
        var left = sim.Trains.FirstOrDefault(t => !sim.Crews.ContainsKey(t.Id));
        run.Check(crewed().Cars.Count == before && left is { } l && l.Cars.Count == 3 && l.Cars.All(c => c.Handbrake),
            $"Shoved 100 m, 3 cars left: its train {crewed().Cars.Count} cars, {sim.Trains.Count} trains, the cars left tied down");
        Order(new CrewOrder(false, CrewHow.Distance, Distance: 100.0));
        Go();
        run.Check(left is { } l2 && sim.Trains.Contains(l2) && Math.Abs(l2.Speed) < 0.01 && RearX(l2) - FrontX(crewed()) > 90.0,
            $"Pulled away 100 m from them: {(left is null ? 0.0 : RearX(left) - FrontX(crewed())):0.0} m between, the cars left standing");

        run.Note("=== Tied down, and no orders while it's moving");
        Order(new CrewOrder(false, CrewHow.Distance, Distance: 400.0));
        for (var t = 0.0; t < 20.0; t += Step) sim.Advance(Step);
        var moving = sim.Crew(crewed(), new CrewOrder(true, CrewHow.ToLimit));
        run.Check(moving is not null && Math.Abs(crewed().Speed) > 0.1, $"Not ordered while moving: {moving}");
        Go();
        Order(new CrewOrder(true, CrewHow.Distance, CrewThen.TieDown, Distance: 50.0));
        Go();
        run.Check(crewed().Cars.All(c => c.Handbrake) && sim.Crews[crewed().Id].State == CrewState.TiedDown, "Tied down: every handbrake on");
    }
}
