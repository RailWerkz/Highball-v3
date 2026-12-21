using Highball.Sim;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The user's own route's schedule (Content/Route/NorthAmerica, read and never written), a stage at a time (its argument; none: all):
///   q399  Q399 into Detroit Yard: tied down inside a receiving track, its crew off, let go by the schedule; then sent out as Q398
///         (the outbound entry) and taken off beyond the route.
///   full  the receiving tracks taken by cuts: Q399 held short of the yard; one cut taken away, it goes in.
///   m     the two M trains.
///   q143, q216  each through train alone.
///   all   the whole schedule.
/// From each train's hour (the clock set to it: it doesn't run on in a test), run on a while. Noted: each train's crew and why the
/// dispatcher holds it, as they change.
public static class RouteDay
{
    public const string Name = "route-day";

    private const double Step = 0.05;

    public static int Check(string[] args)
    {
        var stage = args is [var a, ..] ? a.ToLowerInvariant() : "all";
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
            var keep = stage switch
            {
                "q399" or "full" => ["Q399", "Q398"],
                "m" => ["MDTWDTE", "MDTEDTW"],
                "q143" => ["Q143"],
                "mq143" => ["MDTWDTE", "MDTEDTW", "Q399", "Q143"],
                "q216" => ["Q216"],
                _ => lines.Schedule.Select(e => e.Symbol).ToArray(),
            };
            lines.Schedule.RemoveAll(e => !keep.Contains(e.Symbol));
            run.Note($"      Stage {stage}: {string.Join(", ", lines.Schedule.Select(e => $"{e.Symbol} {e.Hour:00.00}"))}");
            var receiving = lines.YardTracks.Where(y => y.Role == YardRole.Receiving).ToList();

            var cuts = new List<Train>();
            if (stage == "full")
                foreach (var y in receiving)
                {
                    var mid = ((y.From.X + y.To.X) * 0.5, (y.From.Z + y.To.Z) * 0.5);
                    var seg = track.SegmentsNear(Tiles.Under(mid)).MinBy(g => g.Part.DistanceTo(mid))!;
                    var wagon = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads);
                    var why = sim.Apply(new PlaceCommand([.. Enumerable.Range(0, 6).Select(_ => new CarSpec(wagon.Id, 0, false, 1.0, "", ""))], seg.Id, true,
                        seg.Part.NearestShare(mid) * seg.Part.Length, ""), 0);
                    run.Check(why is null, $"A cut left on yard track {y.Name}{(why is null ? "" : $": {why}")}");
                    cuts.Add(sim.Trains[^1]);
                }

            (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour) = (2026, 6, 16, 5.0f);
            for (var t = 0.0; t < 2.5; t += Step)
                sim.Advance(Step);
            var last = new Dictionary<int, string>();
            var seen = new HashSet<string>();
            var left = new HashSet<string>();
            var hours = lines.Schedule.Where(e => !e.Outbound).Select(e => e.Hour).Distinct().Order().ToList();

            void Watch(double seconds, Func<bool>? until = null)
            {
                for (var t0 = 0.0; t0 < seconds; t0 += Step)
                {
                    var before = sim.Trains.Where(t => t.Symbol.Length > 0).Select(t => t.Symbol).ToHashSet();
                    sim.Advance(Step);
                    foreach (var gone in before.Where(b => sim.Trains.All(t => t.Symbol != b)))
                    {
                        left.Add(gone);
                        run.Note($"      {t0,6:0} s  {gone}: off the route");
                    }

                    foreach (var train in sim.Trains.Where(t => t.Symbol.Length > 0))
                    {
                        seen.Add(train.Symbol);
                        var front = sim.Railway.Place(train.Path.FrontLeg, train.Path.Front).At;
                        var state = $"{(train.Ai ? train.Crew.State.ToString() : "NO CREW")} {train.Cars.Count} cars held {train.Crew.HeldBy}  {sim.AiDispatcher.WhyOf(train.Id)}";
                        if (Math.Floor(t0 / 600.0) != Math.Floor((t0 - Step) / 600.0))
                            last.Remove(train.Id);
                        if (last.GetValueOrDefault(train.Id) == state)
                            continue;
                        last[train.Id] = state;
                        var seg = train.Path.FrontLeg.Segment;
                        run.Note($"      {t0,6:0} s  {train.Symbol}: {state}  {Math.Abs(train.Speed) * 2.237:0} mph  front {front.X:0},{front.Z:0} on {seg.Id} {seg.TrackType} {seg.Name}");
                    }

                    if (t0 > 60.0 && until?.Invoke() == true)
                        return;
                }
            }

            foreach (var (hour, k) in hours.Select((h, k) => (h, k)))
            {
                (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour) = (2026, 6, 16, (float)(hour - 1.0 / 60.0));
                for (var t = 0.0; t < 1.5; t += Step)
                    sim.Advance(Step);
                (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour) = (2026, 6, 16, (float)(hour + 1.0 / 3600.0));
                run.Note($"      -- from {hour:00.00}");
                if (stage == "full")
                {
                    Watch(1800.0);
                    var q = sim.Trains.Find(t => t.Symbol == "Q399");
                    run.Check(q is not null && Math.Abs(q.Speed) < 0.1 && TrackCircuit.IsDark(q.Path.FrontLeg.Segment) == false
                              && sim.AiDispatcher.WhyOf(q.Id).Length > 0,
                        $"Q399 held short of the full yard: {(q is null ? "not on" : sim.AiDispatcher.WhyOf(q.Id))}");
                    var why = sim.Apply(new RemoveCommand(cuts[0].Id), 0);
                    run.Check(why is null, $"The cut on track {receiving[0].Name} taken away{(why is null ? "" : $": {why}")}");
                }

                Watch(k + 1 < hours.Count ? Math.Min((hours[k + 1] - hour) * 3600.0, 2.0 * 3600.0) : 2.0 * 3600.0,
                    k + 1 < hours.Count ? null : () => sim.Trains.Count > 0 && sim.Scheduler.Running.Count == 0 && sim.Scheduler.Waiting.Count == 0 && sim.Trains.All(t => !t.Ai));
            }

            foreach (var train in sim.Trains)
                run.Note($"      Left on the route: {train.Symbol} {train.Cars.Count} cars {(train.Ai ? train.Crew.State.ToString() : "NO CREW")}");

            foreach (var e in lines.Schedule.Where(e => !e.Outbound))
                run.Check(seen.Contains(e.Symbol), $"{e.Symbol} came on");
            foreach (var e in lines.Schedule.Where(e => !e.Outbound))
            {
                var to = Scheduler.EndsOf(lines, e).To;
                if (to is null || to.Kind == LocationKind.Beyond)
                    run.Check(left.Contains(e.Symbol), $"{e.Symbol} ran off the route{(to is null ? "" : $" at {to.Code}")}");
                else if (to?.Kind == LocationKind.Yard)
                {
                    var q = sim.Trains.Find(t => t.Symbol == e.Symbol);
                    var at = q is null ? [] : new[] { Freight.CarAt(sim.Railway, q, 0), Freight.CarAt(sim.Railway, q, q.Cars.Count - 1) };
                    var inside = receiving.Find(y => at.Length > 0 && at.All(p => Along(y, p) is var (off, share) && off <= 5.0 && share is >= -0.2 and <= 1.2));
                    run.Check(inside is not null, $"{e.Symbol} stands all inside a receiving track{(inside is null ? "" : $" ({inside.Name})")}");
                    run.Check(q is { Ai: false } && !sim.Scheduler.Running.ContainsKey(q.Id),
                        $"{e.Symbol}'s crew off and the schedule let it go");

                    // (Sent out again as the outbound entry from the yard.)
                    if (lines.Schedule.Find(x => x.Outbound && Scheduler.EndsOf(lines, x).From?.Id == to.Id) is { } outbound && q is not null)
                    {
                        sim.Apply(new ControlCommand(q.Id, true), 0);
                        sim.Apply(new ControlCommand(q.Id, false), 0);
                        var why = sim.Apply(new OutboundCommand(q.Id, outbound.Id), 0);
                        run.Check(why is null, $"{e.Symbol} sent out as {outbound.Symbol}{(why is null ? "" : $": {why}")}");
                        run.Note($"      -- {outbound.Symbol} departs");
                        var stood = 0.0;
                        Watch(2.0 * 3600.0, () => left.Contains(outbound.Symbol) || (stood = Math.Abs(q.Speed) < 0.05 ? stood + Step : 0.0) > 900.0);
                        run.Check(left.Contains(outbound.Symbol), $"{outbound.Symbol} ran off the route");
                    }
                }
            }
        }
        catch (Exception e) { run.Fail($"Threw: {e}"); }
        finally { (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour, s.SkyMatchComputer) = was; }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    /// How far a point is off a yard track's line (metres), and how far along it it is (0 at From, 1 at To).
    private static (double Off, double Share) Along(YardTrack y, (double X, double Z) p)
    {
        var (dx, dz) = (y.To.X - y.From.X, y.To.Z - y.From.Z);
        var share = ((p.X - y.From.X) * dx + (p.Z - y.From.Z) * dz) / (dx * dx + dz * dz);
        var (cx, cz) = (y.From.X + dx * share, y.From.Z + dz * share);
        return (Math.Sqrt((p.X - cx) * (p.X - cx) + (p.Z - cz) * (p.Z - cz)), share);
    }
}
