using Highball.Screens;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The AI dispatcher's track warrants (Sim.AiDispatcher), built in memory (the game not started): a 12 km main, dark from 1000 m to
/// 11500 m, places Alpha, Bravo, Charlie and Delta on it, West and East off its ends. An AI crew's train ordered West to East is issued a
/// warrant place to place as it comes up to each, obeyed by PTC and the crew, each reported clear behind it, and gets there without
/// stopping; with another train standing at Delta, it's held at the end of its warrant till that one's gone; on a subdivision a player
/// has, none's issued. Meets: a 16 km main dark from 1000 m to 15000 m with sidings at 4000-6000 and 9000-11000 m (hand-thrown
/// switches), a Z east against a manifest west: the manifest waits in a siding, the Z goes by on the main; a manifest too long for either
/// siding: the Z waits in one.
public static class AiWarrants
{
    public const string Name = "ai-warrants";

    private const double Ms = 0.44704, Step = 0.05;
    private const string Sub = "Test Sub";

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(Path.GetTempPath(), "highball-aiwarrants-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var was = RailWerkz.Core.Settings.Settings.Current.AiDispatcher;
        RailWerkz.Core.Settings.Settings.Current.AiDispatcher = true;
        try
        {
            Play(run, Path.Combine(folder, "clear"), 0);
            Play(run, Path.Combine(folder, "blocked"), 1);
            Play(run, Path.Combine(folder, "player"), 2);
            Meet(run, Path.Combine(folder, "meet"), false);
            Meet(run, Path.Combine(folder, "long"), true);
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

    private static void Play(Run run, string folder, int scenario)
    {
        run.Note("");
        run.Note(scenario switch
        {
            0 => "=== West to East on warrants",
            1 => "=== Another train standing at Delta: held, then let on",
            _ => "=== A player has the subdivision: no warrant",
        });
        Directory.CreateDirectory(folder);
        var track = new TrackNetwork(folder, Regions.Load(folder));
        track.Begin();
        track.LayChain((_, _) => 100.0, [TrackPart.Straight((0.0, 0.0), (12000.0, 0.0))], null, null, "Main");
        track.End();
        foreach (var s in track.Segments.Values)
            (s.SpeedLimit, s.Name) = (40.0, Sub);
        var lines = new LineData();
        lines.Locations.Add(new LineLocation(1, LocationKind.Beyond, "West", Sub, (100.0, 0.0), "WWW"));
        lines.Locations.Add(new LineLocation(2, LocationKind.Station, "Alpha", Sub, (950.0, 0.0), "AAA"));
        lines.Locations.Add(new LineLocation(3, LocationKind.Station, "Bravo", Sub, (3250.0, 0.0), "BBB"));
        lines.Locations.Add(new LineLocation(4, LocationKind.Station, "Charlie", Sub, (6250.0, 0.0), "CCC"));
        lines.Locations.Add(new LineLocation(5, LocationKind.Station, "Delta", Sub, (9250.0, 0.0), "DDD"));
        lines.Locations.Add(new LineLocation(6, LocationKind.Beyond, "East", Sub, (11800.0, 0.0), "EEE"));
        lines.Dark.Add(new DarkStretch(7, Sub, (1000.0, 0.0), (11500.0, 0.0)));
        lines.NextId = 8;
        lines.Save(folder);
        var sim = new Simulation(track);

        var wagon = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads);
        Train Put(double x, int units, int cars)
        {
            var on = track.Segments.Values.MinBy(s => s.Part.DistanceTo((x, 0.0)))!;
            var share = on.Part.NearestShare((x, 0.0));
            var forward = on.Part.At(1.0).X > on.Part.At(0.0).X;
            var specs = Enumerable.Range(0, units).Select(_ => new CarSpec("es44ah", 0, false, 0.0, "", ""))
                .Concat(Enumerable.Range(0, cars).Select(_ => new CarSpec(wagon.Id, 0, false, 1.0, "", ""))).ToList();
            var why = sim.Apply(new PlaceCommand(specs, on.Id, forward, (forward ? share : 1.0 - share) * on.Part.Length, ""), 0);
            run.Check(why is null, $"{units} units, {cars} cars put on at {x:0} m{(why is null ? "" : $": {why}")}");
            return sim.Trains[^1];
        }

        var train = Put(500.0, 2, 20);
        sim.Apply(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false), 0);
        Train? blocker = scenario == 1 ? Put(9300.0, 0, 5) : null;
        if (scenario == 2)
            run.Check(sim.Dispatchers.Set(Sub, true, 1, "P") is null, "A player has the subdivision");
        for (var t = 0.0; t < 120.0; t += Step)
            sim.Advance(Step);
        var east = sim.Railway.Lines.Locations[^1];
        var why = sim.Crew(train, new CrewOrder(train.LeadFacing > 0, CrewHow.ToPlace, CrewThen.Wait, Place: (east.At, east.At)));
        if (!run.Check(why is null, $"Crewed, ordered to East{(why is null ? "" : $": {why}")}"))
            return;

        double Front() => sim.Railway.Place(train.Path.FrontLeg, train.Path.Front).At.X;
        var issued = new List<string>();
        var seen = new HashSet<int>();
        var (stood, most, ptcChecked, ptcOff) = (0.0, 0, false, 0.0);
        double? heldAt = null;
        var took = 0.0;
        var limit = scenario == 2 ? 600.0 : 2400.0;
        for (; took < limit; took += Step)
        {
            sim.Advance(Step);
            foreach (var w in sim.Signals.Warrants.Values.Where(w => w.Train == train.Id))
                if (seen.Add(w.Id))
                {
                    issued.Add($"{w.FromName} TO {w.ToName} at {took:0} s, front at {Front():0} m");
                    // (PTC's stop at the end of the warrant just issued: its far place, 10 m short.)
                    if (!ptcChecked && sim.Railway.Lines.Locations.Find(l => l.Id == w.To) is { } to)
                    {
                        var look = Ptc.Read(sim.Railway, train, train.LeadUnit, sim.Signals);
                        var stop = look.Stops.Find(s => s.Kind == TargetKind.Authority);
                        var end = to.At.X;
                        ptcOff = stop.Kind == TargetKind.Authority ? Front() + stop.Distance - look.Front - (end - 10.0) : double.NaN;
                        ptcChecked = true;
                    }
                }

            most = Math.Max(most, sim.Signals.Warrants.Values.Count(w => w.Train == train.Id));
            var crew = sim.Crews.GetValueOrDefault(train.Id);
            if (Math.Abs(train.Speed) < 0.05 && Front() is > 900.0 and < 11700.0)
            {
                stood += Step;
                if (crew?.HeldBy == StopKind.Authority)
                    heldAt ??= Front();
            }

            if (scenario == 1 && blocker is not null && heldAt is not null && stood > 60.0)
            {
                sim.Apply(new RemoveCommand(blocker.Id), 0);
                run.Note($"      Held at {heldAt:0} m for {stood:0} s; the train at Delta taken away");
                blocker = null;
            }

            if (crew?.State is CrewState.Done or CrewState.Waiting && Math.Abs(train.Speed) < 0.01)
                break;
        }

        foreach (var line in issued)
            run.Note($"      Issued {line}");
        var last = sim.Crews.GetValueOrDefault(train.Id);
        run.Note($"      After {took:0} s: front at {Front():0} m, {Math.Abs(train.Speed) / Ms:0.0} mph, crew {last?.State} {last?.HeldBy}, stood {stood:0} s, {sim.Signals.Warrants.Count} warrants out");
        if (scenario == 2)
        {
            run.Check(issued.Count == 0, $"None issued ({issued.Count})");
            run.Check(Front() is > 900.0 and < 1000.0 && last?.HeldBy == StopKind.Authority, $"Held short of dark territory ({Front():0} m, {last?.HeldBy})");
            return;
        }

        run.Check(issued.Count >= 4, $"A warrant place to place ({issued.Count} issued)");
        run.Check(ptcChecked && Math.Abs(ptcOff) < 15.0, $"PTC's stop at the first warrant's end ({ptcOff:0.0} m off)");
        run.Check(most <= 2, $"At most its own two out at once, the one it's in and the next ({most})");
        run.Check(last?.State is CrewState.Done or CrewState.Waiting && Front() > 11700.0, $"Got to East ({Front():0} m, {last?.State})");
        run.Check(sim.Signals.Warrants.Values.ToList() is [{ ToName: "EAST (EEE)" } kept] && sim.Signals.Within(train, kept),
            $"All reported clear behind it but the last, it standing in that at East ({string.Join(", ", sim.Signals.Warrants.Values.Select(v => v.FromName + " TO " + v.ToName))})");
        if (scenario == 0)
            run.Check(stood < 1.0, $"Never stood for a warrant ({stood:0.0} s)");
        else
            run.Check(heldAt is > 6050.0 and < 6250.0, $"Held at the end of its warrant short of Delta, at Charlie (6250 m: {heldAt:0} m)");
    }

    private static void Meet(Run run, string folder, bool longOne)
    {
        run.Note("");
        run.Note(longOne ? "=== A meet: a 120-car manifest west, too long for the sidings, a Z east" : "=== A meet: a Z east, a manifest west");
        Directory.CreateDirectory(folder);
        const double length = 16000.0;
        var track = new TrackNetwork(folder, Regions.Load(folder));
        Func<double, double, double> flat = (_, _) => 100.0;
        TrackSegment MainAt(double x) => track.Segments.Values.First(s => s.TrackType == "Main" && !track.IsLeg(s) && s.Part.DistanceTo((x, 0.0)) < 0.5);
        TrackNode FreeEnd(TrackJunction j) => j.Legs.Select(id => track.Segments[id]).SelectMany(s => new[] { s.From, s.To }).First(n => n.Segments.Count == 1);
        track.Begin();
        track.LayChain(flat, [TrackPart.Straight((0.0, 0.0), (length, 0.0))], null, null, "Main");
        track.End();
        var sidingZ = new List<double>();
        var switches = new List<TrackJunction>();
        foreach (var (from, to) in new[] { (4000.0, 6000.0), (9000.0, 11000.0) })
        {
            track.Begin();
            var west = track.Place(track.PlanTurnout(MainAt(from), (from, 0.0), (1.0, 0.0), 10, Hand.Left, Hand.Left, 4.5)!, flat);
            var east = track.Place(track.PlanTurnout(MainAt(to), (to, 0.0), (-1.0, 0.0), 10, Hand.Right, Hand.Right, 4.5)!, flat);
            var (a, b) = (FreeEnd(west), FreeEnd(east));
            track.LayChain(flat, [TrackPart.Straight((a.X, a.Z), (b.X, b.Z))], a, b, "Siding");
            track.End();
            sidingZ.Add(a.Z);
            switches.AddRange([west, east]);
        }

        foreach (var s in track.Segments.Values)
            (s.SpeedLimit, s.Name) = (40.0, Sub);
        var lines = new LineData();
        lines.Locations.Add(new LineLocation(1, LocationKind.Beyond, "West", Sub, (100.0, 0.0), "WWW"));
        lines.Locations.Add(new LineLocation(2, LocationKind.Station, "Alpha", Sub, (950.0, 0.0), "AAA"));
        lines.Locations.Add(new LineLocation(3, LocationKind.Siding, "Bravo", Sub, (5000.0, sidingZ[0]), "BBB"));
        lines.Locations.Add(new LineLocation(4, LocationKind.Station, "Charlie", Sub, (7500.0, 0.0), "CCC"));
        lines.Locations.Add(new LineLocation(5, LocationKind.Siding, "Delta", Sub, (10000.0, sidingZ[1]), "DDD"));
        lines.Locations.Add(new LineLocation(6, LocationKind.Station, "Echo", Sub, (14650.0, 0.0), "EEE"));
        lines.Locations.Add(new LineLocation(7, LocationKind.Beyond, "East", Sub, (15900.0, 0.0), "XXX"));
        lines.Dark.Add(new DarkStretch(8, Sub, (1000.0, 0.0), (15000.0, 0.0)));
        lines.NextId = 9;
        lines.Save(folder);
        var sim = new Simulation(track);
        var normal = switches.Select(j => sim.Railway.SetOf(j)).ToList();

        var wagon = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads);
        Train Put(string symbol, double x, bool east, int cars)
        {
            var on = MainAt(x);
            var share = on.Part.NearestShare((x, 0.0));
            var forward = (on.Part.At(1.0).X > on.Part.At(0.0).X) == east;
            var specs = Enumerable.Range(0, 2).Select(_ => new CarSpec("es44ah", 0, false, 0.0, "", ""))
                .Concat(Enumerable.Range(0, cars).Select(_ => new CarSpec(wagon.Id, 0, false, 1.0, "", ""))).ToList();
            var why = sim.Apply(new PlaceCommand(specs, on.Id, forward, (forward ? share : 1.0 - share) * on.Part.Length, symbol), 0);
            run.Check(why is null, $"{symbol} put on at {x:0} m, {(east ? "east" : "west")}, {cars} cars{(why is null ? "" : $": {why}")}");
            var t = sim.Trains[^1];
            sim.Apply(new HandbrakesCommand(t.Id, HandbrakesCommand.AllCars, false), 0);
            return t;
        }

        var z = Put("ZLACCHI1", 500.0, true, 10);
        var m = Put("MBARKCK1", 15500.0, false, longOne ? 120 : 40);
        foreach (var t in new[] { z, m })
            run.Note($"      {t.Symbol}: {Train.LengthOf(t.Cars):0} m long");
        for (var t = 0.0; t < 240.0; t += Step)
            sim.Advance(Step);
        var ends = sim.Railway.Lines.Locations;
        foreach (var (t, to) in new[] { (z, ends[^1]), (m, ends[0]) })
            run.Check(sim.Crew(t, new CrewOrder(t.LeadFacing > 0, CrewHow.ToPlace, CrewThen.Wait, Place: (to.At, to.At))) is null, $"{t.Symbol} crewed, ordered to {to.Name}");

        var (sided, stood, there) = (new Dictionary<int, bool>(), new Dictionary<int, double>(), new Dictionary<int, double>());
        var took = 0.0;
        var fronts = new Dictionary<int, double>();
        for (; took < 3600.0 && there.Count < 2; took += Step)
        {
            sim.Advance(Step);
            foreach (var t in new[] { z, m })
            {
                if (there.ContainsKey(t.Id))
                    continue;
                sided[t.Id] = sided.GetValueOrDefault(t.Id) || t.Path.Legs.Any(l => l.Segment.TrackType == "Siding");
                var x = sim.Railway.Place(t.Path.FrontLeg, t.Path.Front).At.X;
                if (Math.Abs(t.Speed) < 0.05 && x is > 1000.0 and < 15000.0)
                    stood[t.Id] = stood.GetValueOrDefault(t.Id) + Step;
                if (sim.Crews.GetValueOrDefault(t.Id)?.State is CrewState.Done or CrewState.Waiting && Math.Abs(t.Speed) < 0.01)
                {
                    there[t.Id] = took;
                    // (Off the route there, as a scheduled train's taken off at a place beyond it.)
                    fronts[t.Id] = sim.Railway.Place(t.Path.FrontLeg, t.Path.Front).At.X;
                    sim.Apply(new RemoveCommand(t.Id), 0);
                }
            }
        }

        foreach (var t in new[] { z, m })
        {
            var crew = sim.Crews.GetValueOrDefault(t.Id);
            run.Note($"      {t.Symbol}: {(there.TryGetValue(t.Id, out var at) ? $"there after {at:0} s" : "not there")}, front at {(fronts.TryGetValue(t.Id, out var f) ? f : sim.Railway.Place(t.Path.FrontLeg, t.Path.Front).At.X):0} m, " +
                     $"stood {stood.GetValueOrDefault(t.Id):0} s, {(sided.GetValueOrDefault(t.Id) ? "in a siding" : "on the main")}, crew {crew?.State} {crew?.HeldBy}");
        }

        run.Check(there.Count == 2, "Both got there (none locked up)");
        var (waiter, by) = longOne ? (z, m) : (m, z);
        run.Check(sided.GetValueOrDefault(waiter.Id) && !sided.GetValueOrDefault(by.Id), $"{waiter.Symbol} waited in a siding, {by.Symbol} kept to the main");
        if (!longOne)
            run.Check(stood.GetValueOrDefault(z.Id) < 1.0, $"The Z never stood ({stood.GetValueOrDefault(z.Id):0.0} s)");
        run.Check(switches.Select(j => sim.Railway.SetOf(j)).SequenceEqual(normal), "Every siding switch put back for the main");
    }
}
