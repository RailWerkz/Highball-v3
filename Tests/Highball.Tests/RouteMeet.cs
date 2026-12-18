using Highball.Sim;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The user's own route's 08:00 trains run from 07:59 (Content/Route/NorthAmerica, read and never written): each
/// scheduled train's coming on, what its crew's doing and why the dispatcher holds it, noted as they change, till they've all gone off.
public static class RouteMeet
{
    public const string Name = "route-meet";

    private const double Step = 0.05;

    private static string _sounds = "";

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
            sim.Railway.Lines.Schedule.RemoveAll(e => e.Hour != 8.0);
            var symbols = sim.Railway.Lines.Schedule.Select(e => e.Symbol).ToList();
            run.Note($"      Scheduled: {string.Join(", ", sim.Railway.Lines.Schedule.Select(e => $"{e.Symbol} {e.Hour:00.00}"))}");
            (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour) = (2026, 6, 16, 8.0f - 1.0f / 60.0f);
            for (var t = 0.0; t < 1.5; t += Step)
                sim.Advance(Step);
            (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour) = (2026, 6, 16, 8.0f + 1.0f / 3600.0f);
            var seen = new HashSet<string>();
            var gone = new HashSet<string>();
            var last = new Dictionary<int, string>();
            var t0 = 0.0;
            for (; t0 < 2.0 * 3600.0 && gone.Count < symbols.Count; t0 += Step)
            {
                sim.Advance(Step);
                foreach (var symbol in seen.Where(x => sim.Trains.All(t => t.Symbol != x)))
                    if (gone.Add(symbol))
                        run.Note($"      {t0,6:0} s  {symbol} gone off the route");
                foreach (var train in sim.Trains.Where(t => symbols.Contains(t.Symbol)))
                {
                    // (The first train's horn, bell and lights, as they change.)
                    if (train.Symbol == symbols[0])
                    {
                        var c = train.Controls;
                        var sounds = $"horn {(c.Horn ? "ON " : "off")} bell {(c.Bell ? "on" : "off")} front {c.Front} rear {c.Rear} ditch {(c.Ditch ? "on" : "off")}";
                        if (sounds != _sounds)
                            run.Note($"      {t0,7:0.0} s  {train.Symbol} {Math.Abs(train.Speed) * 2.237,5:0.0} mph  {sounds}");
                        _sounds = sounds;
                    }

                    seen.Add(train.Symbol);
                    var front = sim.Railway.Place(train.Path.FrontLeg, train.Path.Front).At;
                    var state = $"{train.Crew.State} {train.Cars.Count} cars  {sim.AiDispatcher.WhyOf(train.Id)}";
                    if (Math.Floor(t0 / 300.0) != Math.Floor((t0 - Step) / 300.0))
                        last.Remove(train.Id);
                    if (last.GetValueOrDefault(train.Id) == state)
                        continue;
                    last[train.Id] = state;
                    var seg = train.Path.FrontLeg.Segment;
                    run.Note($"      {t0,6:0} s  {train.Symbol}: {state}  front {front.X:0},{front.Z:0} on {seg.TrackType} {seg.Name}");
                }
            }

            run.Check(seen.Count == symbols.Count, $"All came on: {string.Join(", ", seen)}");
            run.Check(gone.Count == symbols.Count, $"All went off the route within two hours ({t0:0} s): {string.Join(", ", gone)}");
            foreach (var train in sim.Trains)
                run.Note($"      Left on the route: {train.Symbol} {train.Cars.Count} cars at {sim.Railway.Place(train.Path.FrontLeg, train.Path.Front).At.X:0}");
        }
        catch (Exception e) { run.Fail($"Threw: {e}"); }
        finally { (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour, s.SkyMatchComputer) = was; }

        run.Write();
        return run.Passed ? 0 : 1;
    }
}
