using Highball.Sim;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The user's own route's made-up trains (Content/Route/NorthAmerica, read and never written), with a coal industry (COAL) put on its
/// track near DTY for the run, taking loaded hoppers and making empties: each kind made up 20 times to DTE and to DTY, each in its
/// length and the room there, with the power and DP its weight on the steepest grade takes, its loaded hoppers tagged for COAL; a unit
/// train with no DP allowed; set tags; Q399 made up as it comes on; and a loaded hopper tagged COAL left on the industry's track,
/// emptied and tagged for the yard once its hours have run on the route's clock (one tagged for DTY beside it left as it is).
public static class IndustryDemand
{
    public const string Name = "industry-demand";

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
            var dte = lines.Locations.First(l => l.Code == "DTE");
            var dty = lines.Locations.First(l => l.Code == "DTY");

            // (The coal industry: 200 m of the track nearest DTY's point, taking loaded hoppers two at a time, two hours each.)
            var hopper = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && Industries.Carries("Coal", v));
            var near = track.SegmentsNear(Tiles.Under(dty.At)).MinBy(g => g.Part.DistanceTo(dty.At))!;
            var share = near.Part.NearestShare(dty.At);
            var (ahead, back) = (TrackNetwork.Along(near, share, true, 100.0)!.Value.At, TrackNetwork.Along(near, share, false, 100.0)!.Value.At);
            lines.Industries.RemoveAll(i => i.Code == "COAL");
            lines.Industries.Add(new Industry(9001, "Coal", "COAL", "", near.Name ?? "", [new IndustryCar(hopper.KindName, 2, 2.0, false, [])]));
            lines.IndustryTracks.Add(new IndustryTrack(9002, 9001, near.Name ?? "", back, ahead, []));
            var wants = Industries.Demand(lines);
            run.Note($"      Demand: {string.Join(", ", wants.Select(w => $"{w.Kind} {(w.Loaded ? "loaded" : "empty")} for {w.To} ({w.Weight}/day)"))}");
            if (!run.Check(wants.Exists(w => w.To == "COAL" && w.Loaded), "The industry wants loaded hoppers"))
                return Done(run, s, was);

            // (Made-up trains of each kind, made many times over, to DTE (only the route's siding holds them) and to DTY.)
            var grade = MakeUp.Steepest(sim.Railway, "Detroit Subdivision");
            run.Note($"      Steepest main grade {grade * 100.0:0.00}%; room to DTE {MakeUp.Room(sim, dte):0} m, to DTY {MakeUp.Room(sim, dty):0} m");
            var random = new Random(7);
            ScheduledTrain Entry(ScheduledMade made) => new(900, "T", 7.0, RunDays.Daily, "", "", [new ScheduledUnits("es44ah", 1)], "", [], Made: made);
            (ScheduledType Kind, double Hp, double Least, double Most)[] kinds =
            [
                (ScheduledType.MixedFreight, 1.5, 4000.0, 8000.0),
                (ScheduledType.UnitCoal, 1.0, 6000.0, 8000.0),
                (ScheduledType.Intermodal, 2.5, 5000.0, 9000.0),
            ];
            foreach (var (kind, hp, least, most) in kinds)
                foreach (var (to, room) in new[] { (dte, MakeUp.Room(sim, dte)), (dty, MakeUp.Room(sim, dty)) })
                {
                    var bad = new List<string>();
                    for (var n = 0; n < 20; n++)
                    {
                        var made = new ScheduledMade(kind, [], true, true, "", true, true);
                        var all = MakeUp.Made(sim, Entry(made), made, to, _ => 0, random);
                        if (all is null) { bad.Add("not made"); continue; }
                        var units = all.Where(c => c.Systems is not null).ToList();
                        var cars = all.Where(c => c.Systems is null).ToList();
                        var length = Train.LengthOf(all);
                        var mass = all.Sum(c => c.Mass);
                        var head = all.TakeWhile(c => c.Systems is not null).Count();
                        var pull = cars.Sum(c => c.Mass) * 9.81 * (grade + 0.0025) * head / units.Count;
                        if (length > Math.Min(most * 0.3048, room ?? double.MaxValue) + 1.0)
                            bad.Add($"{length:0} m too long");
                        if (units.Sum(u => u.Def.Power) / 745.7 < hp * mass / 907.185 * 0.999 && units.Count < MakeUp.MostUnits)
                            bad.Add($"{units.Sum(u => u.Def.Power) / 745.7 / (mass / 907.185):0.00} hp/t");
                        if (units.Sum(u => u.Def.StartingEffort) < mass * 9.81 * (grade + 0.004) && units.Count < MakeUp.MostUnits)
                            bad.Add("can't start");
                        if (pull > 1_557_000.0)
                            bad.Add($"head pull {pull / 4.4482:0} lbf");
                        if (kind == ScheduledType.UnitCoal && cars.Select(c => c.Commodity).Distinct().Count() > 1)
                            bad.Add("unit mixed");
                        if (cars.Any(c => c.Lading > 0.5 && c.Def.KindName == hopper.KindName ? c.Destination != "COAL" : c.Destination != to.Code))
                            bad.Add("tags: " + string.Join(" ", cars.Select(c => c.Destination).Distinct()));
                        if (n == 0)
                            run.Note($"      {kind} to {to.Code}: {cars.Count} cars, {length / 0.3048:0} ft, {mass / 907.185:0} t, {units.Count} units "
                                + $"({string.Join("", all.Select(c => c.Systems is not null ? "L" : "."))[..Math.Min(all.Count, 200)]})");
                    }

                    run.Check(bad.Count == 0, $"{kind} to {to.Code}: 20 made, each in its length, power, pull and tags{(bad.Count > 0 ? ": " + string.Join("; ", bad.Distinct().Take(5)) : "")}");
                }

            // (DP not allowed: all its units at its head, its pull still under the couplers'; set tags.)
            {
                var made = new ScheduledMade(ScheduledType.UnitCoal, [], true, false, "AAA BBB", false, false);
                var all = MakeUp.Made(sim, Entry(made), made, dte, _ => 0, random)!;
                var units = all.Count(c => c.Systems is not null);
                var head = all.TakeWhile(c => c.Systems is not null).Count();
                var pull = all.Where(c => c.Systems is null).Sum(c => c.Mass) * 9.81 * (grade + 0.0025);
                run.Note($"      No DP: {all.Count - units} cars, {units} units, head pull {pull / 4.4482:0} lbf");
                run.Check(head == units && pull <= 1_557_000.0, "DP not allowed: every unit at the head, its pull under the couplers' most");
                run.Check(all.Where(c => c.Systems is null).All(c => c.Destination is "AAA" or "BBB"), "Set tags: each car tagged AAA or BBB");
            }

            // (A unit coal train over Cajon's grade (a place beyond the route on its line): its DP put where its pull calls for it, rear only,
            // rear and middle, or none allowed (shortened).)
            {
                var cajon = new LineLocation(990, LocationKind.Beyond, "Cajon", "Cajon Subdivision", (0.0, 0.0), "CJN");
                var steep = MakeUp.Steepest(sim.Railway, cajon.Line);
                foreach (var (rear, inMid) in new[] { (true, true), (true, false), (false, false) })
                {
                    var made = new ScheduledMade(ScheduledType.UnitCoal, [], true, true, "", rear, inMid);
                    var all = MakeUp.Made(sim, Entry(made), made, cajon, _ => 0, random)!;
                    var units = all.Count(c => c.Systems is not null);
                    var groups = all.Select((c, k) => (c, k)).Where(x => x.c.Systems is not null && (x.k == 0 || all[x.k - 1].Systems is null)).Count();
                    var atRear = all[^1].Systems is not null;
                    var head = all.TakeWhile(c => c.Systems is not null).Count();
                    var pull = all.Where(c => c.Systems is null).Sum(c => c.Mass) * 9.81 * (steep + 0.0025) * head / units;
                    run.Note($"      Cajon {steep * 100.0:0.00}%, rear {rear} mid {inMid}: {all.Count - units} cars, {units} units, head pull {pull / 4.4482:0} lbf "
                        + $"({string.Join("", all.Select(c => c.Systems is not null ? "L" : "."))})");
                    run.Check(pull <= 1_557_000.0 && (inMid || groups <= (rear ? 2 : 1)) && (rear || !atRear || groups == 1),
                        $"Cajon unit train, rear DP {(rear ? "allowed" : "not")}, mid {(inMid ? "allowed" : "not")}: head pull under the couplers' most, DP only where allowed");
                }
            }

            // (Only the cars included; light power, engines only.)
            {
                var one = MakeUp.CarsFor(ScheduledType.MixedFreight).First(v => v.KindName == "Boxcar");
                var made = new ScheduledMade(ScheduledType.MixedFreight, [one.Id], false, false, "", true, false);
                var all = MakeUp.Made(sim, Entry(made), made, dte, _ => 0, random)!;
                run.Check(all.Where(c => c.Systems is null).All(c => c.Def.Id == one.Id && c.Lading < 0.5), $"Only {one.Name} included: every car one, empty");
                var light = new ScheduledMade(ScheduledType.LightPower, [], true, true, "", true, false);
                var engines = MakeUp.Made(sim, Entry(light), light, dte, _ => 0, random)!;
                run.Check(engines.Count is >= 2 and <= 4 && engines.All(c => c.Systems is not null), $"Light power: {engines.Count} engines, no cars");
            }

            // (Q399 generated as it comes on, through the schedule.)
            lines.Schedule.RemoveAll(e => e.Symbol != "Q399");
            var q399Made = new ScheduledMade(ScheduledType.MixedFreight, [], true, true, "", true, false);
            lines.Schedule[0] = lines.Schedule[0] with { Made = q399Made };
            (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour) = (2026, 6, 16, 7.0f - 1.0f / 60.0f);
            for (var t = 0.0; t < 1.5; t += Step)
                sim.Advance(Step);
            (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour) = (2026, 6, 16, 7.0f + 1.0f / 3600.0f);
            for (var t = 0.0; t < 5.0 && sim.Trains.All(x => x.Symbol != "Q399"); t += Step)
                sim.Advance(Step);
            var train = sim.Trains.Find(x => x.Symbol == "Q399");
            run.Note($"      Q399: {(train is null ? "none" : $"{train.Cars.Count} ({string.Join(" ", train.Cars.Select(c => c.Systems is not null ? "L" : c.Destination))})")}");
            run.Check(train is not null && train.Cars.Any(c => c.Destination == "COAL") && Train.LengthOf(train.Cars) <= (MakeUp.Room(sim, dty) ?? 1e9) + 1.0,
                "Q399 made up as it comes on: its coal for COAL, no longer than DTY's receiving tracks");
            if (train is not null)
                sim.Apply(new RemoveCommand(train.Id), 0);

            // (A loaded hopper tagged for the industry, and one tagged for DTY, left on its track.)
            var why = sim.Apply(new PlaceCommand([new CarSpec(hopper.Id, 0, false, 1.0, "", "COAL", 0, "Coal"), new CarSpec(hopper.Id, 0, false, 1.0, "", dty.Code, 0, "Coal")],
                near.Id, true, share * near.Part.Length, ""), 0);
            if (!run.Check(why is null, $"Two loaded hoppers left on the industry's track{(why is null ? "" : $": {why}")}"))
                return Done(run, s, was);
            var cut = sim.Trains[^1];
            var (mine, other) = (cut.Cars[0], cut.Cars[1]);

            // (The route's clock run on half an hour at a time, past the industry's hours.)
            var hour = 7.0;
            for (var n = 0; n < 2 * 2 + 4; n++)
            {
                hour += 0.5;
                (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour) = (2026, 6, 16, (float)hour);
                for (var t = 0.0; t < 6.0; t += Step)
                    sim.Advance(Step);
            }

            run.Note($"      After {hour - 7.0:0.0} h: {mine.Commodity} {mine.Lading:0.0} {mine.Destination}; other {other.Commodity} {other.Lading:0.0} {other.Destination}");
            run.Check(mine.Lading < 0.5 && mine.Commodity.Length == 0 && lines.Locations.Any(l => l.Kind == LocationKind.Yard && l.Code == mine.Destination),
                $"The car tagged COAL emptied and tagged for the yard ({mine.Destination})");
            run.Check(other.Lading > 0.5 && other.Destination == dty.Code, $"The car tagged {dty.Code} left as it was");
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
