using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The AI dispatcher beside a player's (Sim.AiDispatcher), built in memory (the game not started): a 20 km main in three subdivisions
/// (West Sub to 6000 m, Mid Sub to 14000 m, East Sub), sidings at 3000-5000, 9000-11000 and 15000-17000 m, each with a control point at
/// each end. A player has Mid Sub: an AI crew's train east is lined to its edge, stands at its first control point (the board told it's
/// handed to that dispatcher, the AI not lining it), is lined through by the player, and lined on by the AI beyond. Then no player: cars
/// nobody's crewing stand facing east on the main between the first two sidings: an AI train coming at them from the east is held short
/// of that single track (the board told they're in the way), not let into it; one from the west may follow up behind them; once they're
/// gone, both get there.
public static class AiHandover
{
    public const string Name = "ai-handover";

    private const double Ms = 0.44704, Step = 0.05, Length = 20000.0;

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(Path.GetTempPath(), "highball-aihandover-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var was = RailWerkz.Core.Settings.Settings.Current.AiDispatcher;
        RailWerkz.Core.Settings.Settings.Current.AiDispatcher = true;
        try
        {
            Handover(run, Path.Combine(folder, "handover"));
            InTheWay(run, Path.Combine(folder, "inway"));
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

    private static string SubAt(double x) => x < 6000.0 ? "West Sub" : x < 14000.0 ? "Mid Sub" : "East Sub";

    /// The main and sidings, signalled, each segment named for its subdivision.
    private static TrackNetwork Lay(string folder)
    {
        Directory.CreateDirectory(folder);
        var track = new TrackNetwork(folder, Regions.Load(folder));
        Func<double, double, double> flat = (_, _) => 100.0;
        TrackSegment MainAt(double x) => track.Segments.Values.First(s => s.TrackType == "Main" && !track.IsLeg(s) && s.Part.DistanceTo((x, 0.0)) < 0.5);
        TrackNode FreeEnd(TrackJunction j) => j.Legs.Select(id => track.Segments[id]).SelectMany(s => new[] { s.From, s.To }).First(n => n.Segments.Count == 1);
        track.Begin();
        track.LayChain(flat, [TrackPart.Straight((0.0, 0.0), (Length, 0.0))], null, null, "Main");
        track.End();
        var points = new List<TrackJunction>();
        foreach (var (from, to) in new[] { (3000.0, 5000.0), (9000.0, 11000.0), (15000.0, 17000.0) })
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
        foreach (var x in new[] { 1500.0, 7000.0, 13000.0, 18500.0 })
            track.SignalStretch(MainAt(x), SignalType.ColorLight, flat);
        foreach (var siding in track.Segments.Values.Where(s => s.TrackType == "Siding" && !track.IsLeg(s)).ToList())
            track.SignalStretch(siding, SignalType.ColorLight, flat);
        track.End();
        foreach (var s in track.Segments.Values)
            (s.SpeedLimit, s.Name) = (50.0, SubAt(s.Part.At(0.5).X));
        return track;
    }

    private static Train? Put(Run run, Simulation sim, TrackNetwork track, string symbol, double x, bool east, int units, int cars)
    {
        var on = track.Segments.Values.First(s => s.TrackType == "Main" && !track.IsLeg(s) && s.Part.DistanceTo((x, 0.0)) < 0.5);
        var share = on.Part.NearestShare((x, 0.0));
        var forward = (on.Part.At(1.0).X > on.Part.At(0.0).X) == east;
        var wagon = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads);
        var specs = Enumerable.Range(0, units).Select(_ => new CarSpec("es44ah", 0, false, 0.0, "", ""))
            .Concat(Enumerable.Range(0, cars).Select(_ => new CarSpec(wagon.Id, 0, false, 1.0, "", ""))).ToList();
        var why = sim.Apply(new PlaceCommand(specs, on.Id, forward, (forward ? share : 1.0 - share) * on.Part.Length, symbol), 0);
        if (!run.Check(why is null, $"{symbol} put on at {x:0} m, {units} units and {cars} cars{(why is null ? "" : $": {why}")}"))
            return null;
        var train = sim.Trains[^1];
        sim.Apply(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false), 0);
        return train;
    }

    private static double FrontX(Simulation sim, Train t) => sim.Railway.Place(t.Path.FrontLeg, t.Path.Front).At.X;

    /// Whether the board's HELD page lists a train (as it reads it: AI crewed, running, held, standing).
    private static bool OnBoard(Train t) => t.Ai && t.Crew is { State: CrewState.Running, HeldBy: not null } && Math.Abs(t.Speed) < 0.05;

    private static void Handover(Run run, string folder)
    {
        run.Note("");
        run.Note("=== A player has Mid Sub: lined to its edge, handed over, lined on past it");
        var track = Lay(folder);
        var sim = new Simulation(track);
        var eastward = track.Signals.Values.Where(s => s.Kind == SignalKind.Controlled && track.FacingSegment(s) is { } f
            && TrackNetwork.Other(f, track.Nodes[s.Joint]).X > track.Nodes[s.Joint].X && Math.Abs(track.Nodes[s.Joint].Z) < 0.5)
            .OrderBy(s => track.Nodes[s.Joint].X).ToList();
        string SubOf(TrackSignal s) => Dispatchers.SubdivisionOf(track.FacingSegment(s)!);
        foreach (var s in eastward)
            run.Note($"NOTE  Control point signal east at {track.Nodes[s.Joint].X:0} m: {SubOf(s)}");
        run.Check(sim.Dispatchers.Set("Mid Sub", true, 1, "P") is null, "A player has Mid Sub");
        if (Put(run, sim, track, "MBARKCK1", 500.0, true, 2, 20) is not { } train)
            return;
        for (var t = 0.0; t < 240.0; t += Step)
            sim.Advance(Step);
        run.Check(sim.Crew(train, new CrewOrder(train.LeadFacing > 0, CrewHow.ToPlace, Place: ((19000.0, 0.0), (19500.0, 0.0)))) is null, "Crewed, ordered to 19000-19500 m");

        var edge = eastward.First(s => SubOf(s) == "Mid Sub");
        var cleared = new Dictionary<int, double>();
        var (took, stood, told) = (0.0, 0.0, "");
        var listed = false;
        for (; took < 1800.0; took += Step)
        {
            sim.Advance(Step);
            foreach (var s in eastward)
                if (!cleared.ContainsKey(s.Id) && sim.Signals.ControlOf(s.Id) != SignalControl.Stop)
                    cleared[s.Id] = FrontX(sim, train);
            if (OnBoard(train))
            {
                (stood, told, listed) = (stood + Step, train.Crew.Why, true);
                if (stood > 120.0)
                    break;
            }
        }

        run.Note($"      After {took:0} s: front at {FrontX(sim, train):0} m (the edge's signal at {track.Nodes[edge.Joint].X:0} m), stood {stood:0} s, the board told \"{told}\"");
        run.Check(listed && FrontX(sim, train) is var f && f < track.Nodes[edge.Joint].X && f > track.Nodes[edge.Joint].X - 300.0,
            "Stood at Mid Sub's first control point, listed held on the board");
        run.Check(told == "HANDED TO THE MID SUB DISPATCHER", $"Told it's handed to that dispatcher ({told})");
        run.Check(eastward.Where(s => SubOf(s) == "West Sub").All(s => cleared.ContainsKey(s.Id)), "Every West Sub control point lined for it by the AI");
        run.Check(eastward.Where(s => SubOf(s) == "Mid Sub").All(s => !cleared.ContainsKey(s.Id)), "None of Mid Sub's lined by the AI");

        // (The player lines it through Mid Sub.)
        foreach (var s in eastward.Where(s => SubOf(s) == "Mid Sub"))
            run.Check(sim.Apply(new SignalCommand(s.Id, SignalControl.Fleet), 1) is var refused && refused is null,
                $"The player clears Mid Sub's signal at {track.Nodes[s.Joint].X:0} m{(refused is null ? "" : $": {refused}")}");
        for (took = 0.0; took < 1800.0; took += Step)
        {
            sim.Advance(Step);
            foreach (var s in eastward)
                if (!cleared.ContainsKey(s.Id) && sim.Signals.ControlOf(s.Id) != SignalControl.Stop)
                    cleared[s.Id] = FrontX(sim, train);
            if (sim.Crews[train.Id].State is CrewState.Done && Math.Abs(train.Speed) < 0.01)
                break;
        }

        foreach (var s in eastward)
            run.Note($"      {SubOf(s)} control point at {track.Nodes[s.Joint].X:0} m: {(cleared.TryGetValue(s.Id, out var x) ? $"cleared with its front at {x:0} m" : "never cleared")}");
        run.Check(eastward.Where(s => SubOf(s) == "East Sub").All(s => cleared.TryGetValue(s.Id, out var x) && x > track.Nodes[edge.Joint].X - 300.0),
            "Every East Sub control point lined by the AI once the player had lined it through Mid Sub");
        run.Check(sim.Crews[train.Id].State == CrewState.Done && FrontX(sim, train) > 18900.0, $"Got there ({FrontX(sim, train):0} m, {sim.Crews[train.Id].State})");
    }

    private static void InTheWay(Run run, string folder)
    {
        run.Note("");
        run.Note("=== Cars nobody's crewing stand facing east on the main at 7000 m, AI trains either side");
        var track = Lay(folder);
        var sim = new Simulation(track);
        if (Put(run, sim, track, "XCUT", 7000.0, true, 0, 5) is not { } cut
            || Put(run, sim, track, "MBARKCK1", 500.0, true, 2, 20) is not { } east
            || Put(run, sim, track, "MKCKBAR1", 19500.0, false, 2, 20) is not { } west)
            return;
        for (var t = 0.0; t < 240.0; t += Step)
            sim.Advance(Step);
        run.Check(sim.Crew(east, new CrewOrder(east.LeadFacing > 0, CrewHow.ToPlace, Place: ((19000.0, 0.0), (19500.0, 0.0)))) is null, "MBARKCK1 crewed, ordered east");
        run.Check(sim.Crew(west, new CrewOrder(west.LeadFacing > 0, CrewHow.ToPlace, Place: ((1000.0, 0.0), (500.0, 0.0)))) is null, "MKCKBAR1 crewed, ordered west");

        // (Into the single track they stand on, 5000-9000 m, the main: the one coming at them not let.)
        bool Inside(Train t) => t.Path.Legs.Any(l => l.Segment.TrackType == "Main" && l.Segment.Part.At(0.5).X is > 5050.0 and < 8950.0);
        var (into, took) = (false, 0.0);
        for (; took < 1500.0; took += Step)
        {
            sim.Advance(Step);
            into |= Inside(west);
        }

        foreach (var t in new[] { east, west })
            run.Note($"      {t.Symbol}: front at {FrontX(sim, t):0} m, {Math.Abs(t.Speed) / Ms:0.0} mph, crew {t.Crew.State} {t.Crew.HeldBy}, the board told \"{t.Crew.Why}\"");
        run.Check(!into, "MKCKBAR1, coming at them, not let into the single track they stand on");
        run.Check(OnBoard(west) && west.Crew.Why == "XCUT IS IN THE WAY", $"MKCKBAR1 standing, listed held on the board, told they're in the way ({west.Crew.Why})");
        run.Check(OnBoard(east) && FrontX(sim, east) < 7000.0, $"MBARKCK1 standing behind them, listed held on the board ({FrontX(sim, east):0} m)");

        sim.Apply(new RemoveCommand(cut.Id), 0);
        run.Note("      XCUT taken away");
        var there = new Dictionary<int, double>();
        for (took = 0.0; took < 3600.0 && there.Count < 2; took += Step)
        {
            sim.Advance(Step);
            foreach (var t in new[] { east, west })
                if (!there.ContainsKey(t.Id) && sim.Crews[t.Id].State == CrewState.Done && Math.Abs(t.Speed) < 0.01)
                    there[t.Id] = took;
        }

        foreach (var t in new[] { east, west })
            run.Note($"      {t.Symbol}: {(there.TryGetValue(t.Id, out var at) ? $"there after {at:0} s" : "not there")}, front at {FrontX(sim, t):0} m, crew {t.Crew.State} {t.Crew.HeldBy} \"{t.Crew.Why}\"");
        run.Check(there.Count == 2, "Both got there once it was gone (none locked up)");
    }
}
