using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The AI dispatcher (Sim.AiDispatcher) lining routes ahead of an AI crew's train, on a signalled main with two sidings built in memory
/// (the game not started), each siding's switches a control point, the main between signalled both ways: a train ordered to a place at
/// the far end runs there without being held at a control point, each control point on its way cleared for it; with the subdivision a
/// player's, none's cleared and it's held at the first.
public static class AiDispatch
{
    public const string Name = "ai-dispatch";

    private const double Ms = 0.44704, Step = 0.05, Length = 14000.0;
    private const string Sub = "Test Sub";

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(Path.GetTempPath(), "highball-aidisp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var was = RailWerkz.Core.Settings.Settings.Current.AiDispatcher;
        RailWerkz.Core.Settings.Settings.Current.AiDispatcher = true;
        try
        {
            Play(run, Path.Combine(folder, "a"), false);
            Play(run, Path.Combine(folder, "b"), true);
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

    private static void Play(Run run, string folder, bool playerHasIt)
    {
        run.Note("");
        run.Note(playerHasIt ? "=== The subdivision a player's: left alone" : "=== One train run end to end");
        Directory.CreateDirectory(folder);
        var track = new TrackNetwork(folder, Regions.Load(folder));
        Func<double, double, double> flat = (_, _) => 100.0;
        TrackSegment MainAt(double x) => track.Segments.Values.First(s => s.TrackType == "Main" && !track.IsLeg(s) && s.Part.DistanceTo((x, 0.0)) < 0.5);
        TrackNode FreeEnd(TrackJunction j) => j.Legs.Select(id => track.Segments[id]).SelectMany(s => new[] { s.From, s.To }).First(n => n.Segments.Count == 1);
        track.Begin();
        track.LayChain(flat, [TrackPart.Straight((0.0, 0.0), (Length, 0.0))], null, null, "Main");
        track.End();
        var points = new List<TrackJunction>();
        foreach (var (from, to) in new[] { (3000.0, 5000.0), (8000.0, 10000.0) })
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
        foreach (var x in new[] { 1500.0, 6500.0, 12000.0 })
            track.SignalStretch(MainAt(x), SignalType.ColorLight, flat);
        track.End();
        foreach (var s in track.Segments.Values)
            (s.SpeedLimit, s.Name) = (50.0, Sub);
        var eastward = track.Signals.Values.Where(s => s.Kind == SignalKind.Controlled && track.FacingSegment(s) is { } f
            && TrackNetwork.Other(f, track.Nodes[s.Joint]).X > track.Nodes[s.Joint].X && Math.Abs(track.Nodes[s.Joint].Z) < 0.5).ToList();
        run.Note($"NOTE  {track.Signals.Count} signals, {track.Signals.Values.Count(s => s.Kind == SignalKind.Controlled)} at control points, " +
                 $"{eastward.Count} eastward on the main");

        var sim = new Simulation(track);
        if (playerHasIt)
            run.Check(sim.Dispatchers.Set(Sub, true, 1, "P") is null, "A player has the subdivision");
        var wagon = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads);
        var on = MainAt(500.0);
        var share = on.Part.NearestShare((500.0, 0.0));
        var forward = on.Part.At(1.0).X > on.Part.At(0.0).X;
        List<CarSpec> specs = [new CarSpec("es44ah", 0, false, 0.0, "", ""), new CarSpec("es44ah", 0, false, 0.0, "", "")];
        specs.AddRange(Enumerable.Range(0, 20).Select(_ => new CarSpec(wagon.Id, 0, false, 1.0, "", "")));
        run.Check(sim.Apply(new PlaceCommand(specs, on.Id, forward, (forward ? share : 1.0 - share) * on.Part.Length, "Q100"), 0) is null, "A train put on at 500 m");
        var train = sim.Trains[^1];
        sim.Apply(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false), 0);
        for (var t = 0.0; t < 240.0; t += Step)
            sim.Advance(Step);
        // (Its path's front's east: forward's east where the lead unit faces its front.)
        var east1 = train.LeadFacing > 0;
        var why = sim.Crew(train, new CrewOrder(east1, CrewHow.ToPlace, Place: ((13000.0, 0.0), (13500.0, 0.0))));
        if (!run.Check(why is null, $"Crewed, ordered to 13000–13500 m{(why is null ? "" : $": {why}")}"))
            return;

        double FrontX() => Math.Max(sim.Railway.Place(train.Path.FrontLeg, train.Path.Front).At.X, sim.Railway.Place(train.Path.RearLeg, train.Path.Rear).At.X);
        var cleared = new Dictionary<int, double>();
        var (held, top, took, standing) = (false, 0.0, 0.0, 0.0);
        for (; took < 1500.0; took += Step)
        {
            sim.Advance(Step);
            foreach (var s in eastward)
                if (!cleared.ContainsKey(s.Id) && sim.Signals.ControlOf(s.Id) != SignalControl.Stop)
                    cleared[s.Id] = FrontX();
            var crew = sim.Crews[train.Id];
            top = Math.Max(top, Math.Abs(train.Speed) / Ms);
            if (took > 60.0 && crew.HeldBy == StopKind.Signal && Math.Abs(train.Speed) < 0.05)
                held = true;
            if (crew.State is CrewState.Done or CrewState.TiedDown && Math.Abs(train.Speed) < 0.01)
                break;
            if (playerHasIt && held && (standing += Step) > 30.0)
                break;
        }

        var front = FrontX();
        foreach (var s in eastward.OrderBy(s => track.Nodes[s.Joint].X))
            run.Note($"      CP signal at {track.Nodes[s.Joint].X:0} m: {(cleared.TryGetValue(s.Id, out var x) ? $"cleared with the front at {x:0} m" : "never cleared")}");
        run.Note($"      Front at {front:0} m after {took:0} s, at most {top:0.0} mph, crew {sim.Crews[train.Id].State}, held by {sim.Crews[train.Id].HeldBy?.ToString() ?? "nothing"}");

        if (playerHasIt)
        {
            run.Check(cleared.Count == 0, $"No control point cleared ({cleared.Count})");
            var first = eastward.Min(s => track.Nodes[s.Joint].X);
            run.Check(held && front < first && front > first - 300.0, $"Held at the first control point ({front:0} m, its signal at {first:0} m)");
            run.Check(sim.AiDispatcher.WayOf(train.Id) is null || sim.AiDispatcher.WayOf(train.Id)!.Count > 0, "Its way still found");
            return;
        }

        run.Check(sim.AiDispatcher.WayOf(train.Id) is null, "Its way forgotten once it's there");
        run.Check(cleared.Count == eastward.Count, $"Every eastward control point on its way cleared for it ({cleared.Count} of {eastward.Count})");
        run.Check(cleared.All(c => c.Value < track.Nodes[track.Signals[c.Key].Joint].X - 1000.0),
            "Each cleared with the train at least 1000 m short of it");
        run.Check(!held, "Never held at a signal");
        run.Check(sim.Crews[train.Id].State is CrewState.Done && front is > 13000.0 and < 13520.0, $"Stopped at its place ({front:0} m, 13000–13500)");
        run.Check(top <= 50.5, $"Never over the track's 50 mph ({top:0.0})");
    }
}
