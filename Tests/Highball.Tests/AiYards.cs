using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The AI dispatcher's yard track choice (Sim.AiDispatcher), built in memory (the game not started): a signalled main, a control point
/// at a turnout into a dark yard of two receiving tracks, the longer on the lead and the shorter off a turnout on it. A train ordered to
/// the yard is given the shortest empty track it fits, run onto it and tied down there; with both tracks taken, it's held on the main short
/// of the control point, and let in once one's free.
public static class AiYards
{
    public const string Name = "ai-yards";

    private const double Ms = 0.44704, Step = 0.05, Length = 9000.0;
    private const string Line = "TEST";

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(Path.GetTempPath(), "highball-aiyards-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var was = RailWerkz.Core.Settings.Settings.Current.AiDispatcher;
        RailWerkz.Core.Settings.Settings.Current.AiDispatcher = true;
        try
        {
            Play(run, Path.Combine(folder, "empty"), false);
            Play(run, Path.Combine(folder, "full"), true);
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

    private static void Play(Run run, string folder, bool full)
    {
        run.Note("");
        run.Note(full ? "=== Both tracks taken: held on the main, then let in" : "=== An empty yard: the shortest track it fits");
        Directory.CreateDirectory(folder);
        var track = new TrackNetwork(folder, Regions.Load(folder));
        Func<double, double, double> flat = (_, _) => 100.0;
        TrackSegment At(string type, double x, double z) => track.Segments.Values.Where(s => s.TrackType == type && !track.IsLeg(s)).MinBy(s => s.Part.DistanceTo((x, z)))!;
        TrackNode FreeEnd(TrackJunction j) => j.Legs.Select(id => track.Segments[id]).SelectMany(s => new[] { s.From, s.To }).First(n => n.Segments.Count == 1);
        track.Begin();
        track.LayChain(flat, [TrackPart.Straight((0.0, 0.0), (Length, 0.0))], null, null, "Main");
        track.End();
        track.Begin();
        var into = track.Place(track.PlanTurnout(At("Main", 4000.0, 0.0), (4000.0, 0.0), (1.0, 0.0), 10, Hand.Left, Hand.Left, 4.5)!, flat);
        var lead = FreeEnd(into);
        track.LayChain(flat, [TrackPart.Straight((lead.X, lead.Z), (7000.0, lead.Z))], lead, null, "Yard");
        track.End();
        var z1 = lead.Z;
        track.Begin();
        var ladder = track.Place(track.PlanTurnout(At("Yard", 4400.0, z1), (4400.0, z1), (1.0, 0.0), 10, Hand.Left, Hand.Left, 4.5)!, flat);
        var second = FreeEnd(ladder);
        track.LayChain(flat, [TrackPart.Straight((second.X, second.Z), (6000.0, second.Z))], second, null, "Yard");
        track.End();
        var z2 = second.Z;
        track.Begin();
        track.MakeControlPoint(into, SignalType.ColorLight);
        foreach (var x in new[] { 2000.0, 7000.0 })
            track.SignalStretch(At("Main", x, 0.0), SignalType.ColorLight, flat);
        track.End();
        foreach (var s in track.Segments.Values)
            (s.SpeedLimit, s.Name) = (40.0, Line);
        var signal = track.Signals.Values.Where(s => s.Kind == SignalKind.Controlled && track.Nodes[s.Joint].X < 4000.0).MaxBy(s => track.Nodes[s.Joint].X)!;
        var signalX = track.Nodes[signal.Joint].X;

        var lines = new LineData();
        lines.Locations.Add(new LineLocation(1, LocationKind.Yard, "Yard", Line, (5600.0, z1), "YYY"));
        lines.YardTracks.Add(new YardTrack(2, 1, "Rec 1", Line, (4700.0, z1), (6950.0, z1), YardRole.Receiving, null));
        lines.YardTracks.Add(new YardTrack(3, 1, "Rec 2", Line, (4700.0, z2), (5950.0, z2), YardRole.Receiving, null));
        lines.NextId = 4;
        lines.Save(folder);
        var sim = new Simulation(track);
        foreach (var t in sim.Railway.Lines.YardTracks)
            run.Note($"NOTE  {t.Name}: clear {TrackStretches.ClearLength(track, t):0} m");
        run.Note($"NOTE  The control point's signal into the yard at {signalX:0} m");

        var wagon = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads);
        Train Put(string type, double x, double z, int units, int cars, string symbol)
        {
            var on = At(type, x, z);
            var share = on.Part.NearestShare((x, z));
            var forward = on.Part.At(1.0).X > on.Part.At(0.0).X;
            var specs = Enumerable.Range(0, units).Select(_ => new CarSpec("es44ah", 0, false, 0.0, "", ""))
                .Concat(Enumerable.Range(0, cars).Select(_ => new CarSpec(wagon.Id, 0, false, 1.0, "", ""))).ToList();
            var why = sim.Apply(new PlaceCommand(specs, on.Id, forward, (forward ? share : 1.0 - share) * on.Part.Length, symbol), 0);
            run.Check(why is null, $"{(units > 0 ? symbol : $"{cars} cars")} put on at {x:0} m{(why is null ? "" : $": {why}")}");
            return sim.Trains[^1];
        }

        Train? cut1 = null;
        if (full)
        {
            cut1 = Put("Yard", 6000.0, z1, 0, 10, "");
            Put("Yard", 5500.0, z2, 0, 10, "");
        }

        var train = Put("Main", 1500.0, 0.0, 2, 30, "MBARKCK1");
        sim.Apply(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false), 0);
        run.Note($"NOTE  The train's {Train.LengthOf(train.Cars):0} m long");
        for (var t = 0.0; t < 240.0; t += Step)
            sim.Advance(Step);
        var yard = sim.Railway.Lines.Locations[0];
        var why = sim.Crew(train, new CrewOrder(train.LeadFacing > 0, CrewHow.ToPlace, CrewThen.TieDown, Place: (yard.At, yard.At)));
        if (!run.Check(why is null, $"Crewed, ordered to the yard{(why is null ? "" : $": {why}")}"))
            return;

        (double X, double Z) Front() { var p = sim.Railway.Place(train.Path.FrontLeg, train.Path.Front).At; return (p.X, p.Z); }
        (double X, double Z) Rear() { var p = sim.Railway.Place(train.Path.RearLeg, train.Path.Rear).At; return (p.X, p.Z); }
        string? Given() => sim.Crews.GetValueOrDefault(train.Id)?.Order?.Place is { } p
            ? sim.Railway.Lines.YardTracks.FirstOrDefault(y => y.From == p.From && y.To == p.To)?.Name ?? (p == (yard.At, yard.At) ? "the yard" : "elsewhere")
            : null;

        var took = 0.0;
        if (full)
        {
            for (; took < 900.0; took += Step)
                sim.Advance(Step);
            var crew = sim.Crews[train.Id];
            run.Note($"      After {took:0} s: front at {Front().X:0} m, {Math.Abs(train.Speed) / Ms:0.0} mph, crew {crew.State}, held by {crew.HeldBy?.ToString() ?? "nothing"}, ordered to {Given()}");
            run.Check(Given() == "the yard", $"No track given it ({Given()})");
            run.Check(Math.Abs(train.Speed) < 0.05 && Math.Abs(Front().Z) < 0.5 && Front().X < signalX && Front().X > signalX - 300.0,
                $"Held on the main short of the control point ({Front().X:0} m, its signal at {signalX:0} m)");
            run.Check(sim.Signals.ControlOf(signal.Id) == SignalControl.Stop, "The control point's signal not cleared");
            sim.Apply(new RemoveCommand(cut1!.Id), 0);
            run.Note("      The cars on Rec 1 taken away");
        }

        for (took = 0.0; took < 1200.0; took += Step)
        {
            sim.Advance(Step);
            if (sim.Crews.GetValueOrDefault(train.Id)?.State is CrewState.TiedDown or CrewState.Done && Math.Abs(train.Speed) < 0.01)
                break;
        }

        var (front, rear) = (Front(), Rear());
        var last = sim.Crews.GetValueOrDefault(train.Id);
        run.Note($"      After {took:0} s: front at {front.X:0},{front.Z:0.0}, rear at {rear.X:0},{rear.Z:0.0}, crew {last?.State}, ordered to {Given()}");
        var want = full ? "Rec 1" : "Rec 2";
        var z = full ? z1 : z2;
        run.Check(Given() == want, $"Given {want} ({Given()})");
        run.Check(last?.State == CrewState.TiedDown, $"Tied down ({last?.State})");
        run.Check(Math.Abs(front.Z - z) < 0.5 && Math.Abs(rear.Z - z) < 0.5 && rear.X > 4650.0, $"All of it on {want} (front {front.X:0},{front.Z:0.0}, rear {rear.X:0},{rear.Z:0.0})");
    }
}
