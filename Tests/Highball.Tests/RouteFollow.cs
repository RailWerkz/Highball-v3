using Highball.Sim;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// On the user's own route (read, never written): a cut of cars left standing on the Detroit Sub's main, and its scheduled westbound
/// (MDTEDTW, the schedule's only train here) run up behind it. It's to stop short of them, never couple on. Noted: its crew, what
/// it's held by, and how far it's from the cars, as they change.
public static class RouteFollow
{
    public const string Name = "route-follow";

    private const double Step = 0.05;

    public static int Check()
    {
        var run = new Run(Name);
        var s = Settings.Current;
        var was = (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour, s.SkyMatchComputer);
        try
        {
            s.SkyMatchComputer = false;
            var folder = ContentPath.Get(Path.Combine("Route", "NorthAmerica"));
            var track = new TrackNetwork(folder, Regions.Load(folder));
            track.Open();
            track.ReadAll();
            var sim = new Simulation(track);
            var lines = sim.Railway.Lines;
            lines.Schedule.RemoveAll(e => e.Symbol != "MDTEDTW");

            var on = track.Segments[8780];
            var wagon = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads);
            var why = sim.Apply(new PlaceCommand([.. Enumerable.Range(0, 10).Select(_ => new CarSpec(wagon.Id, 0, false, 1.0, "", ""))], on.Id, true, on.Part.Length * 0.5, ""), 0);
            if (!run.Check(why is null, $"A cut of 10 cars left on segment 8780{(why is null ? "" : $": {why}")}"))
                return Done(run, s, was);
            var cut = sim.Trains[^1];
            var cars = cut.Cars.Count;

            (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour) = (2026, 6, 16, 8.0f - 1.0f / 60.0f);
            for (var t = 0.0; t < 1.5; t += Step)
                sim.Advance(Step);
            (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour) = (2026, 6, 16, 8.0f + 1.0f / 3600.0f);
            var last = "";
            for (var t0 = 0.0; t0 < 1800.0; t0 += Step)
            {
                sim.Advance(Step);
                if (sim.Trains.Find(x => x.Symbol == "MDTEDTW") is not { } train)
                    continue;
                var front = sim.Railway.Place(train.Path.FrontLeg, train.Path.Front).At;
                var rear = sim.Railway.Place(cut.Path.RearLeg, cut.Path.Rear).At;
                var gap = Math.Sqrt((front.X - rear.X) * (front.X - rear.X) + (front.Z - rear.Z) * (front.Z - rear.Z));
                var state = $"{train.Crew.State} {train.Cars.Count} cars held by {train.Crew.HeldBy}  {sim.AiDispatcher.WhyOf(train.Id)}";
                if (state != last || Math.Floor(t0 / 120.0) != Math.Floor((t0 - Step) / 120.0))
                    run.Note($"      {t0,6:0} s  {state}  {Math.Abs(train.Speed) * 2.237:0.0} mph  {gap:0} m from the cut's end");
                last = state;
            }

            var after = sim.Trains.Find(x => x.Symbol == "MDTEDTW");
            run.Check(after is not null && sim.Trains.Contains(cut) && cut.Cars.Count == cars,
                $"It never coupled onto the cut ({after?.Cars.Count} cars; the cut {(sim.Trains.Contains(cut) ? $"{cut.Cars.Count} cars" : "gone")})");
        }
        catch (Exception e) { run.Fail($"Threw: {e}"); }

        return Done(run, s, was);
    }

    private static int Done(Run run, Settings s, (int, int, int, float, bool) was)
    {
        (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour, s.SkyMatchComputer) = was;
        run.Write();
        return run.Passed ? 0 : 1;
    }
}
