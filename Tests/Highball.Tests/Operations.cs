using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// Phase 1 of operations, on a main with a siding built in memory (the game not started): symbols read by BNSF's, UP's, CSX's and NS's
/// rules (and ones that can't be); spots' and yard tracks' lengths and clear lengths, and what's left of them after the track's edited;
/// and the world saved and loaded back.
public static class Operations
{
    public const string Name = "operations";

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(Path.GetTempPath(), "highball-operations-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try { Play(run, folder); }
        catch (Exception e) { run.Fail($"Threw: {e}"); }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static void Play(Run run, string folder)
    {
        var lines = new LineData();
        foreach (var (code, name) in new[] { ("ALT", "Alliance"), ("LPC", "Logistics Park Chicago"), ("BAR", "Barstow"), ("LB", "Long Beach"), ("NP", "North Platte"),
                     ("SBD", "San Bernardino") })
            lines.Locations.Add(new LineLocation(lines.NextId++, LocationKind.Beyond, name, "Test", (0.0, 0.0), code));

        run.Note("=== Symbols");
        void Reads(string symbol, string? railroad, string expectRailroad, string? cls, int? priority, string? from, string? to, int problems)
        {
            var r = Symbols.Read(symbol, lines, railroad);
            run.Check(r is not null && r.Railroad == expectRailroad && r.Class == cls && r.Priority == priority && r.From == from && r.To == to && r.Problems.Count == problems,
                $"{symbol}{(railroad is null ? "" : $" on {railroad}")}: {r?.Railroad} {r?.Class} p{r?.Priority} {r?.From}({r?.FromName})-{r?.To}({r?.ToName}) day {r?.Day} [{string.Join("; ", r?.Problems ?? [])}]");
        }

        run.Check(Symbols.All.Count == 4, $"Rules read: {string.Join(", ", Symbols.All.Select(s => s.Railroad))}");
        Reads("Z-LPCSBD9-14L", "BNSF", "BNSF", "Premium intermodal", 1, "LPC", "SBD", 0);
        Reads("M-BARALT1-21", "BNSF", "BNSF", "Manifest", 6, "BAR", "ALT", 0);
        Reads("C-ALTSBD123", "BNSF", "BNSF", "Coal", 7, "ALT", "SBD", 0);
        Reads("ZLBNP 14", "UP", "UP", "Premium intermodal", 1, "LB", "NP", 0);
        Reads("MNPLBX 21", "UP", "UP", "Manifest", 5, "NP", "LB", 0);
        Reads("Q016-14", "CSX", "CSX", "Premium intermodal", 1, null, null, 1);
        Reads("Q416-14", "CSX", "CSX", "Manifest", 4, null, null, 1);
        Reads("21Z", "NS", "NS", "Intermodal", 2, null, null, 1);
        Reads("M79", "NS", "NS", "Extra manifest", 5, null, null, 1);
        Reads("PC06", "NS", "NS", "Yard or transfer job", 10, null, null, 1);
        Reads("Z-LPCXXX9-14", "BNSF", "BNSF", "Premium intermodal", 1, "LPC", "XXX", 1);
        Reads("?!", null, "", null, null, null, null, 1);
        run.Check(Symbols.Read("  ", lines) is null, "A blank symbol isn't read");
        var z = Symbols.Read("Z-LPCSBD9-14L", lines, "BNSF");
        var m = Symbols.Read("M-BARALT1-21", lines, "BNSF");
        run.Check(Symbols.PriorityOf(z, TrainPriority.Normal) == 1 && Symbols.PriorityOf(z, TrainPriority.High) == 1 && Symbols.PriorityOf(m, TrainPriority.High) == 5
                  && Symbols.PriorityOf(m, TrainPriority.Low) == 7, "A sheet's High and Low move its priority a step, within 1 to 10");

        run.Note("=== Stretches");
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

        var length = TrackStretches.LengthOf(track, (500.0, 0.0), (3500.0, 0.0));
        run.Check(length is { } l && Math.Abs(l - 3000.0) < 1.0, $"The main's stretch over both turnouts: {length:0.0} m");
        var yard = new YardTrack(1, 0, "1", "Test", (1000.5, 0.0), (2999.5, 0.0), YardRole.Classification, null);
        var clear = TrackStretches.ClearLength(track, yard);
        run.Check(clear is { } c && c < 1999.0 - 30.0 && c > 1500.0, $"The main between the points: its clear length, short of the turnouts' fouling points: {clear:0.0} m");
        run.Check(TrackStretches.ClearLength(track, yard with { From = (500.0, 0.0), To = (900.0, 0.0) }) is { } open && Math.Abs(open - 400.0) < 1.0,
            "Where nothing meets it, all of it's clear");
        run.Check(TrackStretches.ClearLength(track, yard with { Clear = 1234.0 }) == 1234.0, "A clear length set is kept");
        run.Check(TrackStretches.LengthOf(track, (500.0, 0.0), (500.0, 200.0)) is null, "Ends off the same track aren't a stretch");
        track.Begin();
        track.TakeUp([MainAt(3500.0)]);
        track.End();
        run.Check(TrackStretches.LengthOf(track, (500.0, 0.0), (3500.0, 0.0)) is null && TrackStretches.LengthOf(track, (500.0, 0.0), (900.0, 0.0)) is { },
            $"Its east end taken up, it's no longer a stretch ({TrackStretches.LengthOf(track, (500.0, 0.0), (3500.0, 0.0)):0.0}); what's left of the track still is ({TrackStretches.LengthOf(track, (500.0, 0.0), (900.0, 0.0)):0.0})");

        run.Note("=== Saves");
        var route = Path.Combine(folder, "route-" + Guid.NewGuid().ToString("N")[..8]);
        var track2 = new TrackNetwork(folder, Regions.Load(folder));
        track2.Begin();
        track2.LayChain(flat, [TrackPart.Straight((0.0, 100.0), (4000.0, 100.0))], null, null, "Main");
        track2.End();
        var sim = new Simulation(track2);
        var on = track2.Segments.Values.First(s => !track2.IsLeg(s) && s.Part.DistanceTo((2000.0, 100.0)) < 0.5);
        var wagon = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads);
        var why = sim.Apply(new PlaceCommand([new CarSpec("es44ah", 0, false, 0.0, "", ""), .. Enumerable.Range(0, 6).Select(_ => new CarSpec(wagon.Id, 0, false, 1.0, "", ""))],
            on.Id, true, 1000.0, "Z-LPCSBD9-14"), 0);
        run.Check(why is null, $"A train put on{(why is null ? "" : $": {why}")}");
        for (var t = 0.0; t < 5.0; t += 0.05)
            sim.Advance(0.05);
        var before = sim.Trains.Select(t => (t.Id, t.Symbol, t.Cars.Count, Front: t.Path.At(0.0).Along)).ToList();
        var save = WorldSaves.Take(sim, route);
        var wrote = WorldSaves.Write(route, "Test save", save);
        run.Check(wrote is null, $"Written{(wrote is null ? "" : $": {wrote}")}");
        run.Check(WorldSaves.All(route).Any(s => s.Name == "Test save"), "Listed");
        var (read, readWhy) = WorldSaves.Read(route, "Test save");
        run.Check(read is not null, $"Read back{(readWhy is null ? "" : $": {readWhy}")}");
        foreach (var t in sim.Trains.ToList())
            sim.Remove(t);
        var missed = read is null ? -1 : WorldSaves.Put(sim, read);
        var after = sim.Trains.Select(t => (t.Id, t.Symbol, t.Cars.Count, Front: t.Path.At(0.0).Along)).ToList();
        run.Check(missed == 0 && after.Count == before.Count && after.Zip(before).All(p => p.First.Id == p.Second.Id && p.First.Symbol == p.Second.Symbol
            && p.First.Count == p.Second.Count && Math.Abs(p.First.Front - p.Second.Front) < 0.01), $"Put back as it was: {string.Join(", ", before)} / {string.Join(", ", after)}");
        try { Directory.Delete(Path.GetDirectoryName(Path.Combine(RailWerkz.Core.IO.ContentPath.UserData, "Saves", Path.GetFileName(route), "x"))!, true); }
        catch (IOException) { }
    }
}
