using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The AI dispatcher's meets and passes on single track (Sim.AiDispatcher), built in memory (the game not started): a 20 km main with two
/// sidings (5000–7000 m and 12000–14000 m), each end a control point, the main between signalled both ways. Trains given AI crews and
/// ordered to the far end: two opposing meet with the lower priority one in the siding; a Z catches a slower manifest and passes it, the
/// manifest in the siding; a manifest too long for the sidings is never sent into one, and meets a Z; three trains don't lock up.
public static class AiMeets
{
    public const string Name = "ai-meets";

    private const double Ms = 0.44704, Step = 0.05, Length = 20000.0, Longest = 4000.0;
    private const string Z = "ZLACCHI1", M = "MBARKCK1", M2 = "MKCKBAR1";

    private sealed record Spec(string Symbol, double Front, bool East, int Units, int Cars, double? Mph = null, double Short = 0.0);

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(Path.GetTempPath(), "highball-aimeets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var was = RailWerkz.Core.Settings.Settings.Current.AiDispatcher;
        RailWerkz.Core.Settings.Settings.Current.AiDispatcher = true;
        try
        {
            var r = Play(run, Path.Combine(folder, "meet"), "A meet: a Z east, a manifest west",
                [new Spec(Z, 1500.0, true, 2, 10), new Spec(M, 18500.0, false, 2, 40)]);
            if (r is not null)
            {
                run.Check(r[M].Siding && !r[Z].Siding, $"The manifest took a siding, the Z didn't ({Sidings(r)})");
                run.Check(r[Z].Held < 1.0, $"The Z never stood ({r[Z].Held:0} s)");
            }

            r = Play(run, Path.Combine(folder, "pass"), "A pass: a slow manifest east ahead of a Z east",
                [new Spec(Z, 1500.0, true, 2, 10), new Spec(M, 4200.0, true, 2, 40, 25.0, 1500.0)]);
            if (r is not null)
            {
                run.Check(r[M].Siding && !r[Z].Siding, $"The manifest took a siding, the Z didn't ({Sidings(r)})");
                run.Check(r[Z].Took < r[M].Took, $"The Z got there first ({r[Z].Took:0} s, the manifest {r[M].Took:0} s)");
            }

            r = Play(run, Path.Combine(folder, "long"), "Too long for the sidings: a 120-car manifest west, a Z east",
                [new Spec(Z, 1500.0, true, 2, 10), new Spec(M, 17000.0, false, 2, 120)]);
            if (r is not null)
                run.Check(!r[M].Siding && r[Z].Siding, $"The manifest kept to the main, the Z waited in a siding ({Sidings(r)})");

            r = Play(run, Path.Combine(folder, "three"), "Three trains: two east, one west",
                [new Spec(Z, 1500.0, true, 2, 10), new Spec(M2, 4200.0, true, 2, 30, 30.0, 1500.0), new Spec(M, 18500.0, false, 2, 40)]);
            if (r is not null)
                run.Note($"      {Sidings(r)}");
        }
        catch (Exception e) { run.Fail($"Threw: {e}"); }
        finally
        {
            RailWerkz.Core.Settings.Settings.Current.AiDispatcher = was;
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    private sealed class Result
    {
        public bool Siding;
        public double Took = double.NaN, Held, Top;
    }

    private static string Sidings(Dictionary<string, Result> r) => string.Join(", ", r.Select(x => $"{x.Key} {(x.Value.Siding ? "in a siding" : "on the main")}"));

    private static Dictionary<string, Result>? Play(Run run, string folder, string title, Spec[] specs)
    {
        run.Note("");
        run.Note($"=== {title}");
        Directory.CreateDirectory(folder);
        var track = new TrackNetwork(folder, Regions.Load(folder));
        Func<double, double, double> flat = (_, _) => 100.0;
        TrackSegment MainAt(double x) => track.Segments.Values.First(s => s.TrackType == "Main" && !track.IsLeg(s) && s.Part.DistanceTo((x, 0.0)) < 0.5);
        TrackNode FreeEnd(TrackJunction j) => j.Legs.Select(id => track.Segments[id]).SelectMany(s => new[] { s.From, s.To }).First(n => n.Segments.Count == 1);
        track.Begin();
        track.LayChain(flat, [TrackPart.Straight((0.0, 0.0), (Length, 0.0))], null, null, "Main");
        track.End();
        var points = new List<TrackJunction>();
        foreach (var (from, to) in new[] { (5000.0, 7000.0), (12000.0, 14000.0) })
        {
            track.Begin();
            var west = track.Place(track.PlanTurnout(MainAt(from), (from, 0.0), (1.0, 0.0), 10, Hand.Left, Hand.Left, 4.5)!, flat);
            var east = track.Place(track.PlanTurnout(MainAt(to), (to, 0.0), (-1.0, 0.0), 10, Hand.Right, Hand.Right, 4.5)!, flat);
            var (a, b) = (FreeEnd(west), FreeEnd(east));
            track.LayChain(flat, [TrackPart.Straight((a.X, a.Z), (b.X, b.Z))], a, b, "Siding");
            track.End();
            points.AddRange([west, east]);
        }

        track.Begin();
        foreach (var point in points)
            track.MakeControlPoint(point, SignalType.ColorLight);
        foreach (var x in new[] { 2500.0, 9500.0, 17000.0 })
            track.SignalStretch(MainAt(x), SignalType.ColorLight, flat);
        foreach (var siding in track.Segments.Values.Where(s => s.TrackType == "Siding" && !track.IsLeg(s)).ToList())
            track.SignalStretch(siding, SignalType.ColorLight, flat);
        track.End();
        foreach (var s in track.Segments.Values)
            s.SpeedLimit = 50.0;

        var sim = new Simulation(track);
        var wagon = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads);
        var trains = new Dictionary<string, Train>();
        foreach (var spec in specs)
        {
            var on = MainAt(spec.Front);
            var share = on.Part.NearestShare((spec.Front, 0.0));
            var eastwards = on.Part.At(1.0).X > on.Part.At(0.0).X;
            var forward = eastwards == spec.East;
            var cars = Enumerable.Range(0, spec.Units).Select(_ => new CarSpec("es44ah", 0, false, 0.0, "", ""))
                .Concat(Enumerable.Range(0, spec.Cars).Select(_ => new CarSpec(wagon.Id, 0, false, 1.0, "", ""))).ToList();
            var why = sim.Apply(new PlaceCommand(cars, on.Id, forward, (forward ? share : 1.0 - share) * on.Part.Length, spec.Symbol), 0);
            if (!run.Check(why is null, $"{spec.Symbol} put on at {spec.Front:0} m, {(spec.East ? "east" : "west")}, {spec.Units} units and {spec.Cars} cars{(why is null ? "" : $": {why}")}"))
                return null;
            trains[spec.Symbol] = sim.Trains[^1];
            sim.Apply(new HandbrakesCommand(sim.Trains[^1].Id, HandbrakesCommand.AllCars, false), 0);
        }

        foreach (var (symbol, t) in trains)
            run.Note($"      {symbol}: {Train.LengthOf(t.Cars):0} m long, priority {Symbols.PriorityOf(Symbols.Read(symbol, sim.Railway.Lines), TrainPriority.Normal)?.ToString() ?? "unread"}");
        for (var t = 0.0; t < 240.0; t += Step)
            sim.Advance(Step);
        foreach (var spec in specs)
        {
            var train = trains[spec.Symbol];
            var place = spec.East ? ((Length - 600.0 - spec.Short, 0.0), (Length - 300.0 - spec.Short, 0.0)) : ((600.0 + spec.Short, 0.0), (300.0 + spec.Short, 0.0));
            var why = sim.Crew(train, new CrewOrder(train.LeadFacing > 0, CrewHow.ToPlace, Place: place, Mph: spec.Mph));
            if (!run.Check(why is null, $"{spec.Symbol} crewed, ordered to the {(spec.East ? "east" : "west")} end{(why is null ? "" : $": {why}")}"))
                return null;
        }

        var results = specs.ToDictionary(s => s.Symbol, _ => new Result());
        var (took, still) = (0.0, 0.0);
        for (; took < Longest; took += Step)
        {
            sim.Advance(Step);
            var moving = false;
            foreach (var (symbol, train) in trains)
            {
                var r = results[symbol];
                if (!double.IsNaN(r.Took))
                    continue;
                var crew = sim.Crews.GetValueOrDefault(train.Id);
                r.Siding |= train.Path.Legs.Any(l => l.Segment.TrackType == "Siding");
                r.Top = Math.Max(r.Top, Math.Abs(train.Speed) / Ms);
                if (Math.Abs(train.Speed) < 0.05)
                    r.Held += r.Top > 1.0 ? Step : 0.0;
                else
                    moving = true;
                if (crew is null || crew.State is CrewState.Done or CrewState.TiedDown)
                    r.Took = took;
            }

            if (results.Values.All(r => !double.IsNaN(r.Took)))
                break;
            still = moving ? 0.0 : still + Step;
            if (still > 600.0)
                break;
        }

        foreach (var (symbol, r) in results)
        {
            var t = trains[symbol];
            var front = sim.Railway.Place(t.Path.FrontLeg, t.Path.Front).At.X;
            run.Note($"      {symbol}: {(double.IsNaN(r.Took) ? "not there" : $"there after {r.Took:0} s")}, front at {front:0} m, stood {r.Held:0} s, " +
                     $"at most {r.Top:0.0} mph, {(r.Siding ? "in a siding" : "on the main")}, crew {sim.Crews.GetValueOrDefault(t.Id)?.State.ToString() ?? "none"}" +
                     $"{(sim.Crews.GetValueOrDefault(t.Id)?.HeldBy is { } by ? $", held by {by}" : "")}");
        }

        run.Check(still <= 600.0, "Never all standing ten minutes (none locked up)");
        run.Check(results.Values.All(r => !double.IsNaN(r.Took)), "Every train got there");
        return results;
    }
}
