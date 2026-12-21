using Highball.Net;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The schedule (built in memory, the game not started): saved and read back from Operations/Schedule.xml; a train due at 10:00 coming
/// on from a place beyond the route at track speed, run by its AI crew to the place beyond the other end and taken off there; another
/// due standing at a station and run to a station further on, tied down there; nothing due again the same day; the schedule's state
/// saved and put back.
public static class Schedule
{
    public const string Name = "schedule";

    private const double Step = 0.05;

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(Path.GetTempPath(), "highball-schedule-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var s = Settings.Current;
        var was = (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour, s.SkyMatchComputer);
        try { Play(run, folder, s); }
        catch (Exception e) { run.Fail($"Threw: {e}"); }
        finally
        {
            (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour, s.SkyMatchComputer) = was;
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static void Play(Run run, string folder, Settings s)
    {
        const string line = "TEST";
        var track = new TrackNetwork(folder, Regions.Load(folder));
        track.Begin();
        track.LayChain((_, _) => 100.0, [TrackPart.Straight((0.0, 0.0), (6000.0, 0.0))], null, null, "Main");
        track.End();
        foreach (var segment in track.Segments.Values)
            (segment.SpeedLimit, segment.Name) = (40.0, line);

        var wagon = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads && v.KindName.Length > 0);
        var lines = new LineData();
        lines.Locations.Add(new LineLocation(1, LocationKind.Beyond, "West", line, (20.0, 0.0), "WWW"));
        lines.Locations.Add(new LineLocation(2, LocationKind.Beyond, "East", line, (5900.0, 0.0), "EEE"));
        lines.Locations.Add(new LineLocation(3, LocationKind.Station, "Mid", line, (2300.0, 0.0), "MMM"));
        lines.Locations.Add(new LineLocation(4, LocationKind.Station, "Far", line, (4200.0, 0.0), "FFF"));
        lines.Schedule.Add(new ScheduledTrain(5, "THRU", 10.0, RunDays.Daily, "", "", [new ScheduledUnits("es44ah", 1)], "",
            [new ScheduledBlock(5, wagon.KindName, true, "")]));
        lines.Schedule.Add(new ScheduledTrain(6, "LOCAL", 10.0 + 5.0 / 60.0, RunDays.Weekdays, "", "", [new ScheduledUnits("es44ah", 1)], "",
            [new ScheduledBlock(3, wagon.KindName, false, "FFF")]));
        lines.Locations.Add(new LineLocation(7, LocationKind.Station, "Last", line, (4950.0, 0.0), "LLL"));
        lines.Schedule.Add(new ScheduledTrain(8, "HELP", 11.0, RunDays.Daily, "", "", [new ScheduledUnits("es44ah", 1)], "",
            [new ScheduledBlock(5, wagon.KindName, true, "")],
            Stops: [new ScheduledStop(3, StopWork.CrewChange, 2, []), new ScheduledStop(4, StopWork.AddHelpers, 0, [new ScheduledUnits("es44ah", 1)]),
                new ScheduledStop(7, StopWork.CutHelpers, 0, [])]));
        // (Where each comes on and goes: its in and out points on the route's symbol list.)
        lines.SymbolList.Add(new ListedSymbol(9, "THRU", "", "", "", "", "", 1, "", 2, ""));
        lines.SymbolList.Add(new ListedSymbol(10, "LOCAL", "", "", "", "", "", 3, "", 4, ""));
        lines.SymbolList.Add(new ListedSymbol(11, "HELP", "", "", "", "", "", 1, "", 2, ""));
        lines.NextId = 12;
        lines.Save(folder);
        var back = LineData.Load(folder);
        run.Check(back.Schedule.Count == 3 && back.SymbolList.Count == 3 && back.Schedule[2].Stopping is [{ Place: 3, Work: StopWork.CrewChange, Minutes: 2 }, { Work: StopWork.AddHelpers, Helpers: [{ Model: "es44ah", Count: 1 }] }, { Place: 7, Work: StopWork.CutHelpers }] && back.Schedule[0] is { Symbol: "THRU", Hour: 10.0, Units: [{ Model: "es44ah", Count: 1 }], Blocks: [{ Cars: 5, Loaded: true }] }
                  && back.Schedule[1] is { Days: RunDays.Weekdays, Blocks: [{ Loaded: false, To: "FFF" }] },
            $"Schedule saved and read back: {back.Schedule.Count} trains");

        var sim = new Simulation(track);
        s.SkyMatchComputer = false;
        void At(double hour) => (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour) = (2026, 12, 15, (float)hour);
        void Go(double seconds, Func<bool>? until = null)
        {
            for (var t = 0.0; t < seconds && until?.Invoke() != true; t += Step)
                sim.Advance(Step);
        }

        double Front(Train t) => sim.Railway.Place(t.Path.FrontLeg, t.Path.Front).At.X;
        At(10.0 - 2.0 / 3600.0);
        Go(1.5);
        run.Check(sim.Trains.Count == 0, "Nothing on before it's due");
        List<LineupRow> Rows() { Thread.Sleep(600); return Lineup.Rows(sim); }
        var due = Rows();
        run.Check(due is [{ Symbol: "THRU", Late: null, Train: -1 }, { Symbol: "LOCAL", From: "Mid", To: "Far" }, { Symbol: "HELP" }] && due[0].Due == new DateTime(2026, 12, 15, 10, 0, 0) && due[1].Due == new DateTime(2026, 12, 15, 10, 5, 0),
            $"Lineup before 10:00: {string.Join(", ", due.Select(r => $"{r.Due:HH:mm} {r.Symbol} {r.From}-{r.To}"))}");
        At(10.0 + 1.0 / 3600.0);
        Go(1.5);
        var thru = sim.Trains.FirstOrDefault(t => t.Symbol == "THRU");
        if (!run.Check(thru is not null, $"THRU on at 10:00{(thru is null ? "" : $": {thru.Cars.Count} cars, front at {Front(thru):0} m, {Math.Abs(thru.Speed) * 2.2369:0} mph, AI {thru.Ai}")}") || thru is null)
            return;
        run.Check(thru.Ai && Math.Abs(thru.Speed) * 2.2369 > 20.0 && thru.Owner < 0, "Came on running, crewed, nobody's");
        Go(60.0);
        var on = Rows();
        run.Check(on is [{ Symbol: "THRU", Late: null, Where.Length: > 0 }, { Symbol: "LOCAL", Train: -1 }, { Symbol: "HELP" }] && on[0].Train == thru.Id,
            $"Lineup with THRU on: {string.Join(", ", on.Select(r => $"{r.Due:HH:mm} {r.Symbol} late {Lineup.LateText(r.Late)} {r.Where}"))}");

        var writer = new MessageWriter();
        Protocol.WriteSchedule(writer, sim);
        var reader = new MessageReader(writer.Bytes);
        var copy = new Simulation(track, remote: true);
        Protocol.ReadSchedule(ref reader, copy.Scheduler);
        var told = copy.Scheduler.Entries(copy);
        run.Check(told.Count == 3 && told[2].Stopping.Length == 3 && told.Zip(sim.Railway.Lines.Schedule).All(p => p.First with { Units = [], Blocks = [], Stops = null } == p.Second with { Units = [], Blocks = [], Stops = null }
                  && p.First.Stopping.Length == p.Second.Stopping.Length
                  && p.First.Units.SequenceEqual(p.Second.Units) && p.First.Blocks.SequenceEqual(p.Second.Blocks)),
            $"Schedule told to a joined player: {string.Join(", ", told.Select(e => $"{e.Symbol} {e.Hour:0.00} {e.Units.Length}u {e.Blocks.Length}b"))}");
        var (sent, got) = (sim.Scheduler.Save(), copy.Scheduler.Save());
        run.Check(got.Ran.SequenceEqual(sent.Ran) && got.Running is [{ } r] && r with { Standing = 0.0 } == sent.Running[0] with { Standing = 0.0 } && got.Checked == sent.Checked,
            $"Schedule sent over the wire: {got.Ran.Length} run, {got.Running.Length} on, checked {got.Checked:HH:mm:ss}");

        Go(900.0, () => !sim.Trains.Contains(thru));
        run.Check(!sim.Trains.Contains(thru), $"THRU taken off past East{(sim.Trains.Contains(thru) ? $": still on, front at {Front(thru):0} m, {thru.Crew.State}" : "")}");

        // (15 December 2026 is a Tuesday: LOCAL runs.)
        At(10.0 + 6.0 / 60.0);
        Go(1.5);
        var local = sim.Trains.FirstOrDefault(t => t.Symbol == "LOCAL");
        if (!run.Check(local is not null, $"LOCAL on at 10:05{(local is null ? "" : $": front at {Front(local):0} m, standing {Math.Abs(local.Speed) < 0.05}")}") || local is null)
            return;
        run.Check(Front(local) is > 2000.0 and < 2600.0 && local.Cars.Skip(1).All(c => c.Destination == "FFF"), "Standing at Mid, its cars for FFF");
        var saved = sim.Scheduler.Save();
        Go(1200.0, () => local.Crew.State == CrewState.TiedDown);
        run.Check(local.Crew.State == CrewState.TiedDown && Front(local) is > 3900.0 and < 4500.0, $"LOCAL tied down at Far: front at {Front(local):0} m, {local.Crew.State}");

        At(10.5);
        Go(2.0);
        run.Check(sim.Trains.Count == 1, $"Nothing due again: {sim.Trains.Count} trains");

        // (HELP: a crew change at Mid, a helper put on at Far and cut off at Last, the clock running as the train does.)
        sim.Remove(local);
        At(11.0 + 1.0 / 3600.0);
        Go(1.5);
        var helpId = sim.Trains.FirstOrDefault(t => t.Symbol == "HELP")?.Id ?? -1;
        Train? Help() => sim.Trains.Find(t => t.Id == helpId);
        ScheduledRunning? Running() => sim.Scheduler.Running.TryGetValue(helpId, out var r) ? r : null;
        void Clocked(double seconds, Func<bool> until)
        {
            for (var t = 0.0; t < seconds && !until(); t += Step)
            {
                s.SkyHour += (float)(Step / 3600.0);
                sim.Advance(Step);
            }
        }

        if (!run.Check(Help() is not null, "HELP on at 11:00"))
            return;
        Clocked(900.0, () => Running()?.Until is not null);
        var stoodAt = s.SkyHour;
        run.Check(Running() is { Stop: 0, Until: not null } && Help() is { } atMid && Front(atMid) is > 2000.0 and < 2650.0,
            $"HELP stood at Mid for its crew change: front at {(Help() is { } h1 ? Front(h1) : 0):0} m");
        Clocked(600.0, () => Running()?.Stop > 0);
        run.Check(Running()?.Stop == 1 && (s.SkyHour - stoodAt) * 60.0 >= 1.98, $"Left Mid after {(s.SkyHour - stoodAt) * 60.0:0.0} min on the clock");
        var cars = Help()?.Cars.Count ?? 0;
        Clocked(900.0, () => Running()?.Stop > 1);
        run.Check(Help() is { } helped && helped.Cars.Count == cars + 1 && helped.Cars[^1].Def.Kind == VehicleKind.Locomotive && sim.Trains.Count == 1,
            $"A helper put on at Far: {Help()?.Cars.Count} cars, front at {(Help() is { } h2 ? Front(h2) : 0):0} m, {sim.Trains.Count} trains");
        Clocked(900.0, () => Running()?.Stop > 2 || Help() is { Crew.State: CrewState.Done } && Running()?.Until is not null && Help()!.Cars.Count == cars);
        Clocked(30.0, () => Running()?.Stop > 2);
        run.Check(Help() is { } cut && cut.Cars.Count == cars && sim.Trains.Count == 1 && Front(cut) is > 4700.0 and < 5200.0,
            $"The helper cut off at Last and taken away: {Help()?.Cars.Count} cars, {sim.Trains.Count} trains, front at {(Help() is { } h3 ? Front(h3) : 0):0} m");
        Clocked(900.0, () => Help() is null);
        run.Check(Help() is null, $"HELP taken off past East{(Help() is { } h4 ? $": still on, front at {Front(h4):0} m, {h4.Crew.State} {h4.Crew.HeldBy}, {Math.Abs(h4.Speed) * 2.2369:0} mph, AI {h4.Ai}, {Running()}" : "")}");

        var other = new Simulation(track);
        other.Scheduler.Take(saved);
        var again = other.Scheduler.Save();
        run.Check(again.Ran.Length == 2 && again.Running.Length == saved.Running.Length && again.Checked == saved.Checked,
            $"Schedule state put back: {again.Ran.Length} run, {again.Running.Length} on the route");
    }
}
