using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The interlocking worked through real dispatching scenarios on a small railroad built in memory (a throwaway folder, no route, the game
/// not started): a single main with a passing siding, a control point at each end of it, the stretches between signalled both ways. Each
/// step is what a dispatcher's click or a train does (the host's commands, Simulation.Apply), and the log has what came back and every
/// signal's aspect after it, the traffic held and the switches' locks, in result.txt.
public static class InterlockingScenes
{
    public const string Name = "interlocking";

    private const string Engine = "es44ah";

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(Path.GetTempPath(), "highball-interlocking-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            new Scene(run, folder).Play();
            StaggeredPair(run, Path.Combine(folder, "pair"));
            LiveHeads(run, Path.Combine(folder, "heads"));
            Diamond(run, Path.Combine(folder, "diamond"));
            DarkYard(run, Path.Combine(folder, "yard"));
            HandThrownAndFourLight(run, Path.Combine(folder, "handthrown"));
            DoubleTrack(run, Path.Combine(folder, "double"));
            Following(run, Path.Combine(folder, "following"));
            Kink(run, Path.Combine(folder, "kink"));
        }
        catch (Exception e)
        {
            run.Fail($"Threw: {e}");
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    /// A main with a track beside it each side, staggered (the route's turnouts 30 and 31): two No. 15s facing each other 127 m apart on
    /// the main, the first's diverging track going on east beside it one side, the second's west the other. One control point made round
    /// them: four signals, none on the main between the switches, each side's two abreast on one bridge.
    private static void StaggeredPair(Run run, string folder)
    {
        run.Note("");
        run.Note("=== Staggered pair: one control point");
        Directory.CreateDirectory(folder);
        var track = new TrackNetwork(folder, Regions.Load(folder));
        Func<double, double, double> flat = (_, _) => 100.0;
        const double First = 1436.0, Second = 1563.0, Spacing = 4.572, Length = 3000.0;
        track.Begin();
        track.LayChain(flat, [TrackPart.Straight((0.0, 0.0), (Length, 0.0))], null, null, "Main");
        track.End();
        TrackSegment MainAt(double x) => track.Segments.Values.First(s => s.TrackType == "Main" && !track.IsLeg(s) && s.Part.DistanceTo((x, 0.0)) < 0.5);
        TrackNode FreeEnd(TrackJunction j) => j.Legs.Select(id => track.Segments[id]).SelectMany(s => new[] { s.From, s.To }).First(n => n.Segments.Count == 1);

        track.Begin();
        var a = track.Place(track.PlanTurnout(MainAt(First), (First, 0.0), (1.0, 0.0), 15, Hand.Left, Hand.Left, Spacing)!, flat);
        var b = track.Place(track.PlanTurnout(MainAt(Second), (Second, 0.0), (-1.0, 0.0), 15, Hand.Left, Hand.Left, Spacing)!, flat);
        var (ea, eb) = (FreeEnd(a), FreeEnd(b));
        track.LayChain(flat, [TrackPart.Straight((ea.X, ea.Z), (Length, ea.Z))], ea, null, "Main");
        track.LayChain(flat, [TrackPart.Straight((eb.X, eb.Z), (0.0, eb.Z))], eb, null, "Main");
        track.End();
        run.Note($"NOTE  First's track {ea.Z:0.00} m off from {ea.X:0} m, second's {eb.Z:0.00} m off from {eb.X:0} m");
        if (!run.Check(Math.Sign(ea.Z) == -Math.Sign(eb.Z), "The two tracks are either side of the main"))
            return;

        track.Begin();
        track.MakeControlPoint(a, SignalType.ColorLight);
        track.End();
        var signals = track.Signals.Values.OrderBy(x => track.Nodes[x.Joint].X).ToList();
        foreach (var signal in signals)
        {
            var joint = track.Nodes[signal.Joint];
            var way = track.FacingSegment(signal) is { } onto ? TrackNetwork.Leaving(onto, joint) : (0.0, 0.0);
            run.Note($"      Signal {signal.Id} {signal.Kind} at {joint.X:0.0} m, {joint.Z:0.00} off, governing {(way.Item1 > 0 ? "east" : "west")}, " +
                     $"{signal.Heads.Length} heads, bridge {signal.Bridge}");
        }

        run.Check(signals.Count == 4, $"Four signals ({signals.Count})");
        run.Check(signals.All(x => track.Nodes[x.Joint].X < First || track.Nodes[x.Joint].X > Second), "None on the main between the switches");
        foreach (var side in signals.GroupBy(x => track.Nodes[x.Joint].X < First))
        {
            var xs = side.Select(x => track.Nodes[x.Joint].X).ToList();
            var name = side.Key ? "West" : "East";
            run.Check(xs.Count == 2 && xs.Max() - xs.Min() < 0.5, $"{name} side's two signals abreast ({string.Join(", ", xs.Select(x => x.ToString("0.0")))} m)");
            run.Check(side.All(x => x.Bridge != 0) && side.Select(x => x.Bridge).Distinct().Count() == 1, $"{name} side's two on one bridge");
            run.Check(xs.All(x => Math.Abs(x - (side.Key ? First : Second)) >= 3.0), $"{name} side's clear of the points");
        }

        var bridges = track.Objects.Values.Where(o => o.Kind == ObjectKind.SignalBridge).ToList();
        foreach (var bridge in bridges)
        {
            var on = signals.Where(x => x.Bridge == bridge.Id).ToList();
            var mast = track.MastOf(on[0])!.Value;
            var front = TrackNetwork.WayOf(bridge.Heading);
            run.Note($"      Bridge {bridge.Id} at {bridge.X:0.0} m, {bridge.Z:0.00} off, span {bridge.Span:0.00}, leg {bridge.Leg}, " +
                     $"front {(front.X * mast.Way.X + front.Z * mast.Way.Z < 0.0 ? "toward the trains" : "away")}");
            run.Check(front.X * mast.Way.X + front.Z * mast.Way.Z < 0.0, $"Bridge {bridge.Id}'s heads face the trains coming");
        }
    }

    /// Signals' heads worked out again as the track and signals round them change: an automatic put down near the end of a main, the
    /// main laid on past the end, a second signal put down ahead, a turnout laid in its block, and one set by hand left as it is.
    private static void LiveHeads(Run run, string folder)
    {
        run.Note("");
        run.Note("=== Live heads: changed as the track round them changes");
        Directory.CreateDirectory(folder);
        var track = new TrackNetwork(folder, Regions.Load(folder));
        Func<double, double, double> flat = (_, _) => 100.0;
        TrackSegment MainAt(double x) => track.Segments.Values.First(s => s.TrackType == "Main" && !track.IsLeg(s) && s.Part.DistanceTo((x, 0.0)) < 0.5);
        TrackSignal East(double x)
        {
            var joint = track.PlaceJoint(MainAt(x), (x, 0.0))!;
            var onto = joint.Segments.MaxBy(s => TrackNetwork.Leaving(s, joint).X)!;
            return track.PlaceSignal(joint, onto, Hand.Right, SignalType.ColorLight);
        }
        int Heads(int id) => track.Signals[id].Heads.Length;

        track.Begin();
        track.LayChain(flat, [TrackPart.Straight((0.0, 0.0), (1000.0, 0.0))], null, null, "Main");
        track.End();

        track.Begin();
        var first = East(200.0).Id;
        track.End();
        run.Check(Heads(first) == 2, $"A signal whose route runs to the end of the track: two heads, for Restricting ({Heads(first)})");

        track.Begin();
        var end = track.Nodes.Values.First(n => n.Segments.Count == 1 && n.X > 900.0);
        track.LayChain(flat, [TrackPart.Straight((end.X, end.Z), (3000.0, 0.0))], end, null, "Main");
        track.End();
        run.Check(Heads(first) == 2, $"The main laid on past the end, still running to the end, two heads ({Heads(first)})");

        track.Begin();
        var second = East(2500.0).Id;
        track.End();
        run.Check(Heads(first) == 1, $"A signal put down ahead: the one behind it down to one head ({Heads(first)})");
        run.Check(Heads(second) == 2, $"The new one, to the end of the track: two heads ({Heads(second)})");

        track.Begin();
        var plan = track.PlanTurnout(MainAt(1200.0), (1200.0, 0.0), (1.0, 0.0), 10, Hand.Left, Hand.Left, 4.5);
        if (plan is not null)
            track.Place(plan, flat);
        track.End();
        run.Check(plan is not null && Heads(first) == 3, $"A No. 10 laid in its block: three heads, for its slow diverging route ({Heads(first)})");

        track.Begin();
        track.Replace(track.Signals[first], track.Signals[first] with { HeadsSet = true, Heads = [SignalType.ColorLight] });
        track.End();
        track.Begin();
        var behind = East(100.0).Id;
        track.End();
        run.Check(Heads(first) == 1, $"One set by hand to one head: left so as the track round it changes ({Heads(first)})");
        run.Check(Heads(behind) == 1, $"The one put down behind it: one head ({Heads(behind)})");
        track.Begin();
        track.Replace(track.Signals[first], track.Signals[first] with { HeadsSet = false });
        track.End();
        run.Check(Heads(first) == 3, $"Set back to auto: three heads again ({Heads(first)})");
    }

    /// A main with automatics and a hand-thrown switch off it into a yard (no control point): lined reverse, the block it's in reads
    /// occupied and the automatic behind it drops; a searchlight signal whose route runs to the end of the track gets a four-light
    /// bottom head for Restricting, given back once a signal's put down ahead.
    private static void HandThrownAndFourLight(Run run, string folder)
    {
        run.Note("");
        run.Note("=== Hand-thrown switch on the main, a searchlight's four-light head");
        Directory.CreateDirectory(folder);
        var track = new TrackNetwork(folder, Regions.Load(folder));
        Func<double, double, double> flat = (_, _) => 100.0;
        TrackSegment MainAt(double x) => track.Segments.Values.First(s => s.TrackType == "Main" && !track.IsLeg(s) && s.Part.DistanceTo((x, 0.0)) < 0.5);
        TrackSignal East(double x, SignalType type)
        {
            var joint = track.PlaceJoint(MainAt(x), (x, 0.0))!;
            var onto = joint.Segments.MaxBy(s => TrackNetwork.Leaving(s, joint).X)!;
            return track.PlaceSignal(joint, onto, Hand.Right, type);
        }
        string Heads(int id) => string.Join(" ", track.Signals[id].Heads);

        track.Begin();
        track.LayChain(flat, [TrackPart.Straight((0.0, 0.0), (3000.0, 0.0))], null, null, "Main");
        track.End();
        track.Begin();
        var turnout = track.Place(track.PlanTurnout(MainAt(1500.0), (1500.0, 0.0), (1.0, 0.0), 10, Hand.Left, Hand.Left, 4.5)!, flat);
        var end = turnout.Legs.Select(id => track.Segments[id]).SelectMany(s => new[] { s.From, s.To }).First(n => n.Segments.Count == 1);
        track.LayChain(flat, [TrackPart.Straight((end.X, end.Z), (2400.0, end.Z))], end, null, "Yard");
        track.End();
        track.Begin();
        var behind = East(500.0, SignalType.ColorLight).Id;
        var last = East(2500.0, SignalType.Searchlight).Id;
        track.End();
        // (Put down over a switch's points, a signal's made a control point's: this one's an automatic, the switch hand-thrown.)
        track.Begin();
        track.Replace(track.Signals[behind], track.Signals[behind] with { Kind = SignalKind.Automatic });
        track.End();
        run.Note($"      Signal {behind} {track.Signals[behind].Kind}, signal {last} {track.Signals[last].Kind}");

        run.Check(Heads(last) == "Searchlight ColorLightFour", $"A searchlight running to the end of the track: a four-light under it for Restricting ({Heads(last)})");
        var sim = new Simulation(track);
        Advance(sim, 0.3);
        var shown = sim.Signals.Shown(track.Signals[last]);
        run.Check(shown.Here == HereIndication.Restricted && shown.Display is { } d && d.Lamps[^1] == "L",
            $"And shows Restricting on its lunar ({shown.Aspect?.Name}, {(shown.Display is { } dd ? string.Join(' ', dd.Lamps) : "none")})");

        shown = sim.Signals.Shown(track.Signals[behind]);
        run.Note($"      Signal {behind} behind the switch, lined normal: {shown.Aspect?.Name} ({shown.Why})");
        run.Check(shown.Here is not (HereIndication.Stop or HereIndication.StopProceed), "Switch normal: the automatic behind it doesn't stop");
        sim.Apply(new ThrowCommand(turnout.Id, null, true), 0);
        Advance(sim, 0.5);
        shown = sim.Signals.Shown(track.Signals[behind]);
        run.Note($"      Switch thrown reverse by hand: {shown.Aspect?.Name} ({shown.Why})");
        run.Check(shown.Here is HereIndication.Stop or HereIndication.StopProceed, "Switch lined reverse: its block reads occupied, the automatic behind drops to stop");
        sim.Apply(new ThrowCommand(turnout.Id, null, true), 0);
        Advance(sim, 0.5);
        shown = sim.Signals.Shown(track.Signals[behind]);
        run.Check(shown.Here is not (HereIndication.Stop or HereIndication.StopProceed), $"Thrown back: clears again ({shown.Aspect?.Name})");

        track.Begin();
        var joint = track.Nodes[track.Signals[behind].Joint];
        var west = track.PlaceSignal(joint, joint.Segments.MinBy(sg => TrackNetwork.Leaving(sg, joint).X)!, Hand.Right, SignalType.ColorLight);
        track.End();
        var (m1, m2) = (track.MastOf(track.Signals[behind])!.Value.At, track.MastOf(track.Signals[west.Id])!.Value.At);
        run.Check(Math.Abs(m1.X - m2.X) + Math.Abs(m1.Z - m2.Z) < 0.01, $"A westward signal put at the eastward's joint shares its mast, heads back to back ({west.Side} of its way)");

        track.Begin();
        East(2800.0, SignalType.ColorLight);
        track.End();
        run.Check(Heads(last) == "Searchlight", $"A signal put down ahead of the searchlight: Restricting not needed, the four-light gone ({Heads(last)})");
    }

    /// Double track (two mains 4.5 m apart) with a No. 10 crossover between them made a control point, the mains signalled both ways
    /// each side: cleared onto the other main's way (against the current), it takes the traffic on that main only; lined across the
    /// crossover, a diverging aspect, never Clear, and the crossover locked under it.
    private static void DoubleTrack(Run run, string folder)
    {
        run.Note("");
        run.Note("=== Double track: against the current, across a crossover");
        Directory.CreateDirectory(folder);
        var track = new TrackNetwork(folder, Regions.Load(folder));
        Func<double, double, double> flat = (_, _) => 100.0;
        const double Z0 = 700.0, Apart = 4.5, Middle = 4000.0;
        TrackSegment On(double x, double z) => track.Segments.Values.First(s => !track.IsLeg(s) && s.Part.DistanceTo((x, z)) < 0.5);
        track.Begin();
        track.LayChain(flat, [TrackPart.Straight((0.0, Z0), (8000.0, Z0))], null, null, "Main");
        track.LayChain(flat, [TrackPart.Straight((0.0, Z0 + Apart), (8000.0, Z0 + Apart))], null, null, "Main");
        track.End();
        track.Begin();
        var plan = track.PlanCrossover(On(Middle, Z0), On(Middle, Z0 + Apart), (Middle, Z0), (1.0, 0.0), 10, null);
        if (!run.Check(plan is not null, "Crossover planned"))
        {
            track.End();
            return;
        }

        var crossover = track.Place(plan!, flat);
        track.End();
        track.Begin();
        track.MakeControlPoint(crossover, SignalType.ColorLight);
        foreach (var (x, z) in new[] { (1000.0, Z0), (1000.0, Z0 + Apart), (7000.0, Z0), (7000.0, Z0 + Apart) })
            track.SignalStretch(On(x, z), SignalType.ColorLight, flat);
        track.End();

        var sim = new Simulation(track);
        bool OnA(TrackSignal sg) => Math.Abs(track.Nodes[sg.Joint].Z - Z0) < 1.0;
        bool East(TrackSignal sg) => track.FacingSegment(sg) is { } onto && TrackNetwork.Leaving(onto, track.Nodes[sg.Joint]).X > 0.0;
        TrackSignal? Cp(bool onA, bool east) => track.Signals.Values.FirstOrDefault(sg => sg.Kind == SignalKind.Controlled && OnA(sg) == onA && East(sg) == east);
        var automatics = track.Signals.Values.Where(sg => sg.Kind == SignalKind.Automatic).ToList();
        run.Note($"      {track.Signals.Count} signals: {track.Signals.Values.Count(sg => sg.Kind == SignalKind.Controlled)} control point, {automatics.Count} automatic");
        var (eastA, eastB, westA) = (Cp(true, true), Cp(false, true), Cp(true, false));
        if (!run.Check(eastA is not null && eastB is not null && westA is not null, "The control point's signals found on both mains"))
            return;
        Advance(sim, 0.3);
        var before = automatics.Where(OnA).ToDictionary(sg => sg.Id, sg => sim.Signals.Shown(sg).Aspect?.Name);

        // (Main B's eastward: say B's the westward main, so east on it is against the current.)
        var why = sim.Apply(new SignalCommand(eastB!.Id, SignalControl.Fleet), 0);
        Advance(sim, 0.3);
        run.Check(why is null && sim.Signals.Shown(eastB).Proceeding, $"Cleared east on main B, against the current ({why ?? sim.Signals.Shown(eastB).Aspect?.Name})");
        run.Check(sim.Signals.Traffic.Count == 1 && sim.Signals.Traffic.Contains(eastB.Id), "It holds the traffic, on main B alone");
        var opposing = automatics.Where(sg => !OnA(sg) && !East(sg) && track.Nodes[sg.Joint].X > Middle).ToList();
        run.Check(opposing.Count > 0 && opposing.TrueForAll(sg => !sim.Signals.Shown(sg).Proceeding), $"Main B's westward automatics past it held at Stop ({opposing.Count})");
        var changed = automatics.Where(OnA).Where(sg => sim.Signals.Shown(sg).Aspect?.Name != before[sg.Id]).ToList();
        run.Check(changed.Count == 0, $"Main A's signals don't change ({changed.Count} changed)");
        sim.Apply(new SignalCommand(eastB.Id, SignalControl.Stop), 0);
        Advance(sim, 0.3);

        why = sim.Apply(new ThrowCommand(crossover.Id), 0);
        Advance(sim, 0.3);
        run.Check(why is null, $"Crossover thrown ({why ?? "done"})");
        why = sim.Apply(new SignalCommand(eastA.Id, SignalControl.Fleet), 0);
        Advance(sim, 0.3);
        var shown = sim.Signals.Shown(eastA);
        run.Note($"      East on main A across the crossover: {shown.Aspect?.Name} ({shown.Why})");
        run.Check(why is null && shown.Proceeding && shown.Here != HereIndication.Normal, $"Cleared across it: a diverging aspect, not Clear ({shown.Aspect?.Name}, {shown.Here})");
        why = sim.Apply(new ThrowCommand(crossover.Id), 0);
        run.Check(why is not null, $"The crossover locked under it, both ends ({why})");
    }

    /// Following trains on a plain main signalled both ways: an engine standing in a block, the signals behind it step down to it one
    /// aspect each (Restricted Proceed, Approach, Clear); on four-aspect, Restricted Proceed, Approach, Advance Approach, then Clear.
    private static void Following(Run run, string folder)
    {
        run.Note("");
        run.Note("=== Following trains: the signals behind a train");
        Directory.CreateDirectory(folder);
        var track = new TrackNetwork(folder, Regions.Load(folder));
        Func<double, double, double> flat = (_, _) => 100.0;
        const double Z3 = 300.0, Z4 = 2300.0;
        TrackSegment On(double x, double z) => track.Segments.Values.First(s => s.Part.DistanceTo((x, z)) < 0.5);
        track.Begin();
        track.LayChain(flat, [TrackPart.Straight((0.0, Z3), (16000.0, Z3))], null, null, "Main");
        track.LayChain(flat, [TrackPart.Straight((0.0, Z4), (16000.0, Z4))], null, null, "Main");
        track.End();
        track.Begin();
        track.SignalStretch(On(8000.0, Z3), SignalType.ColorLight, flat, 2000.0);
        track.SignalStretch(On(8000.0, Z4), SignalType.ColorLight, flat, 2000.0);
        track.End();
        // (The second line made four-aspect, each signal given the heads it takes.)
        track.Begin();
        foreach (var sg in track.Signals.Values.Where(sg => Math.Abs(track.Nodes[sg.Joint].Z - Z4) < 1.0).ToList())
            track.Replace(sg, sg with { Aspects = 4 });
        foreach (var sg in track.Signals.Values.Where(sg => Math.Abs(track.Nodes[sg.Joint].Z - Z4) < 1.0).ToList())
            track.Replace(sg, sg with { Heads = track.HeadsOf(sg, track.FacingSegment(sg)!, SignalType.ColorLight) });
        track.End();

        var sim = new Simulation(track);
        foreach (var (z, four) in new[] { (Z3, false), (Z4, true) })
        {
            var behind = track.Signals.Values.Where(sg => Math.Abs(track.Nodes[sg.Joint].Z - z) < 1.0 && track.FacingSegment(sg) is { } onto &&
                    TrackNetwork.Leaving(onto, track.Nodes[sg.Joint]).X > 0.0 && track.Nodes[sg.Joint].X < 13000.0)
                .OrderByDescending(sg => track.Nodes[sg.Joint].X).ToList();
            var train = PlaceEngine(sim, track, (13000.0, z), (1.0, 0.0));
            Advance(sim, 0.5);
            var shown = behind.Select(sg => sim.Signals.Shown(sg)).ToList();
            run.Note($"      {(four ? "Four" : "Three")}-aspect, an engine at 13 km: behind it {string.Join(", ", shown.Take(5).Select(sh => sh.Aspect?.Name ?? "-"))}");
            var steps = four ? 4 : 3;
            var ok = train is not null && shown.Count >= steps && shown[0].Here == HereIndication.StopProceed && shown[1].Aspect?.Next == NextIndication.Stop &&
                (four ? shown[2].Aspect?.Next == NextIndication.Second && shown[3].Here == HereIndication.Normal && shown[3].Aspect?.Next is not (NextIndication.Stop or NextIndication.Second)
                    : shown[2].Here == HereIndication.Normal && shown[2].Aspect?.Next is not (NextIndication.Stop or NextIndication.Second));
            run.Check(ok, four ? "Four-aspect: Restricted Proceed, Approach, Advance Approach, then Clear behind it" : "Three-aspect: Restricted Proceed, Approach, then Clear behind it");
            if (train is not null)
                sim.Remove(train);
            Advance(sim, 0.3);
        }
    }

    /// A straight with a scrap of tight curve in it (0.1 m long, 0.9 m radius: a 6 degree kink, as the route's track has between turnout
    /// 41's leg and the curve beyond): an engine run over it at 5 mph stays on the rails.
    private static void Kink(Run run, string folder)
    {
        run.Note("");
        run.Note("=== Kink: a scrap of tight curve run over at 5 mph");
        Directory.CreateDirectory(folder);
        var track = new TrackNetwork(folder, Regions.Load(folder));
        Func<double, double, double> flat = (_, _) => 100.0;
        const double Z0 = 700.0, R = 0.9, Sweep = 0.111;
        var (mid, end) = ((1000.0 + R * Math.Sin(Sweep / 2), Z0 + R * (1 - Math.Cos(Sweep / 2))), (1000.0 + R * Math.Sin(Sweep), Z0 + R * (1 - Math.Cos(Sweep))));
        track.Begin();
        track.LayChain(flat, [TrackPart.Straight((100.0, Z0), (1000.0, Z0)), TrackPart.Through((1000.0, Z0), mid, end),
            TrackPart.Straight(end, (end.Item1 + 700.0 * Math.Cos(Sweep), end.Item2 + 700.0 * Math.Sin(Sweep)))], null, null, "Main");
        track.End();
        var scrap = track.Segments.Values.FirstOrDefault(sg => sg.Part.Length < 0.5);
        run.Note($"      The scrap: {(scrap is null ? "none" : $"segment {scrap.Id}, {scrap.Part.Length:0.000} m, radius {scrap.Part.Radius:0.00}")}");

        var sim = new Simulation(track);
        var derailed = new List<string>();
        sim.Derailed += (_, car, why, speed) => derailed.Add($"{why} at {speed:0.0} m/s");
        var train = PlaceEngine(sim, track, (960.0, Z0), (1.0, 0.0));
        if (!run.Check(train is not null && scrap is not null, "An engine placed short of the kink"))
            return;
        for (var t = 0.0; t < 40.0 && derailed.Count == 0; t += 0.05)
        {
            for (var k = 0; k < train!.Velocity.Length; k++)
                train.Velocity[k] = 5.0 * 0.44704;
            sim.Advance(0.05);
        }

        var front = sim.Trains.Contains(train!) ? train!.Path.At(0.0).Leg.Segment.Id : -1;
        run.Note($"      After 40 s at 5 mph: {(derailed.Count == 0 ? "on the rails" : string.Join(", ", derailed))}; its front on segment {front}");
        run.Check(derailed.Count == 0, "Run over the kink at 5 mph without derailing");
    }

    /// An engine put on the track nearest a place, facing a way (the track's direction there, or against it).
    private static Train? PlaceEngine(Simulation sim, TrackNetwork track, (double X, double Z) at, (double X, double Z) way)
    {
        var segment = track.Segments.Values.OrderBy(s => s.Part.DistanceTo(at)).First();
        var share = segment.Part.NearestShare(at);
        var d = segment.Part.DirectionAt(share);
        var forward = d.X * way.X + d.Z * way.Z > 0.0;
        var along = (forward ? share : 1.0 - share) * segment.Part.Length;
        var before = sim.Trains.Count;
        sim.Apply(new PlaceCommand([new CarSpec(Engine, 0, false, 0.0, "", "")], segment.Id, forward, along), 0);
        for (var t = 0.0; t < 0.3; t += 0.05)
            sim.Advance(0.05);
        return sim.Trains.Count > before ? sim.Trains[^1] : null;
    }

    private static void Advance(Simulation sim, double seconds)
    {
        for (var t = 0.0; t < seconds; t += 0.05)
            sim.Advance(0.05);
    }

    /// Two mains crossing on a diamond (72 degrees), a control point made round it: clearing across it on one track refuses the other;
    /// a train standing on the diamond holds the other track's signal; put back with a train coming, the diamond time locked against
    /// the other track, then free.
    private static void Diamond(Run run, string folder)
    {
        run.Note("");
        run.Note("=== Diamond: one track cleared across locks out the other");
        Directory.CreateDirectory(folder);
        var track = new TrackNetwork(folder, Regions.Load(folder));
        Func<double, double, double> flat = (_, _) => 100.0;
        var angle = 72.0 * Math.PI / 180.0;
        // (Inside one tile: track's cut at tile edges.)
        const double Middle = 1000.0, Z0 = 700.0;
        var (cx, cz) = (Math.Cos(angle), Math.Sin(angle));
        track.Begin();
        track.LayChain(flat, [TrackPart.Straight((100.0, Z0), (1950.0, Z0))], null, null, "Main");
        track.LayChain(flat, [TrackPart.Straight((Middle - 600.0 * cx, Z0 - 600.0 * cz), (Middle + 600.0 * cx, Z0 + 600.0 * cz))], null, null, "Main");
        track.End();
        // (The pieces of each that pass over where they cross.)
        bool Flat(TrackSegment s) => Math.Abs(s.Part.At(0.0).Z - Z0) < 1.0 && Math.Abs(s.Part.At(1.0).Z - Z0) < 1.0;
        var crossing = track.Segments.Values.Where(s => s.Part.DistanceTo((Middle, Z0)) < 0.5).ToList();
        var (a, b) = (crossing.First(Flat), crossing.First(s => !Flat(s)));
        // (Laying the second across the first may have put the diamond down already.)
        var diamond = track.Junctions.Values.FirstOrDefault(j => j.Kind == JunctionKind.Diamond);
        if (diamond is null)
        {
            track.Begin();
            var plan = track.PlanDiamond(a, b, (Middle, Z0));
            if (plan is not null)
                diamond = track.Place(plan, flat);
            track.End();
        }

        foreach (var sg in track.Segments.Values)
            run.Note($"      Segment {sg.Id} node {sg.From.Id} ({sg.From.X:0},{sg.From.Z:0}) -> node {sg.To.Id} ({sg.To.X:0},{sg.To.Z:0})");
        run.Note($"      {track.Segments.Count} segments, junctions: {string.Join(", ", track.Junctions.Values.Select(j => $"{j.Kind} {j.Id}"))}");
        if (!run.Check(diamond is not null, "A diamond where they cross"))
            return;
        track.Begin();
        track.MakeControlPoint(diamond!, SignalType.ColorLight);
        track.End();

        var sim = new Simulation(track);
        // (Track A's eastward signal, track B's northward: each the one governing toward the diamond from the west or the south.)
        TrackSignal? Toward(bool onA) => track.Signals.Values.FirstOrDefault(sg =>
        {
            var j = track.Nodes[sg.Joint];
            var way = track.FacingSegment(sg) is { } onto ? TrackNetwork.Leaving(onto, j) : (0.0, 0.0);
            return onA ? Math.Abs(j.Z - Z0) < 1.0 && j.X < Middle && way.Item1 > 0.5 : Math.Abs(j.Z - Z0) > 1.0 && j.Z < Z0 && way.Item2 > 0.5;
        });
        foreach (var sg in track.Signals.Values)
            run.Note($"      Signal {sg.Id} at ({track.Nodes[sg.Joint].X:0}, {track.Nodes[sg.Joint].Z:0}), {sg.Kind}");
        var (east, north) = (Toward(true), Toward(false));
        if (!run.Check(track.Signals.Count == 4 && east is not null && north is not null, $"Four signals round it, one on each approach ({track.Signals.Count})"))
            return;
        string? Set(TrackSignal sg, SignalControl c) => sim.Apply(new SignalCommand(sg.Id, c), 0);
        bool Proceeding(TrackSignal sg) => sim.Signals.Shown(sg).Proceeding;

        run.Check(Set(east!, SignalControl.Fleet) is null && Proceeding(east!), "Track A cleared east across the diamond");
        var refused = Set(north!, SignalControl.Fleet);
        run.Check(refused is not null && refused.Contains("diamond"), $"Track B refused across it ({refused})");
        Set(east!, SignalControl.Stop);
        Advance(sim, 0.2);
        run.Check(Set(north!, SignalControl.Fleet) is null && Proceeding(north!), "Track A put back (no train): track B then clears");
        Set(north!, SignalControl.Stop);
        Advance(sim, 0.2);

        var standing = PlaceEngine(sim, track, (Middle, Z0), (1.0, 0.0));
        run.Check(standing is not null, "An engine stood on the diamond, on track A");
        Set(north!, SignalControl.Fleet);
        Advance(sim, 0.2);
        run.Check(!Proceeding(north!), $"Track B's signal held at stop by it ({sim.Signals.Shown(north!).Why})");
        Set(north!, SignalControl.Stop);
        if (standing is not null)
            sim.Remove(standing);
        Advance(sim, 0.2);

        var coming = PlaceEngine(sim, track, (track.Nodes[east!.Joint].X - 60.0, Z0), (1.0, 0.0));
        run.Check(coming is not null, "An engine coming to track A's signal");
        Set(east!, SignalControl.Fleet);
        Advance(sim, 0.2);
        Set(east!, SignalControl.Stop);
        Advance(sim, 0.2);
        refused = Set(north!, SignalControl.Fleet);
        run.Check(refused is not null && refused.Contains("time locked"), $"Put back with it coming: track B refused while the time lock runs ({refused})");
        Advance(sim, Interlocking.TimeLocking + 0.5);
        run.Check(Set(north!, SignalControl.Fleet) is null, "Track B clears once it's run out");
    }

    /// A main with a turnout off it into a yard (Yard track): the yard's track on no circuit; the control point's signal into it shows
    /// Restricting at best, a car standing in the yard not holding it; heads styled by hand short of Restricting said so, and a
    /// four-light bottom head showing it.
    private static void DarkYard(Run run, string folder)
    {
        run.Note("");
        run.Note("=== Dark yard: Yard track on no circuit");
        Directory.CreateDirectory(folder);
        var track = new TrackNetwork(folder, Regions.Load(folder));
        Func<double, double, double> flat = (_, _) => 100.0;
        TrackSegment MainAt(double x) => track.Segments.Values.First(s => s.TrackType == "Main" && !track.IsLeg(s) && s.Part.DistanceTo((x, 0.0)) < 0.5);
        track.Begin();
        track.LayChain(flat, [TrackPart.Straight((0.0, 0.0), (3000.0, 0.0))], null, null, "Main");
        track.End();
        track.Begin();
        var turnout = track.Place(track.PlanTurnout(MainAt(1000.0), (1000.0, 0.0), (1.0, 0.0), 10, Hand.Left, Hand.Left, 4.5)!, flat);
        var end = turnout.Legs.Select(id => track.Segments[id]).SelectMany(s => new[] { s.From, s.To }).First(n => n.Segments.Count == 1);
        track.LayChain(flat, [TrackPart.Straight((end.X, end.Z), (2500.0, end.Z))], end, null, "Yard");
        track.End();
        var yard = track.Segments.Values.First(s => s.TrackType == "Yard");
        run.Check(track.CircuitOf(yard).Dark && !track.CircuitOf(MainAt(500.0)).Dark, "The yard's track is dark, the main's isn't");
        run.Check(!track.CircuitOf(yard).Segments.Any(s => s.TrackType != "Yard"), "The yard's circuit holds only yard track");

        track.Begin();
        track.MakeControlPoint(turnout, SignalType.ColorLight);
        track.End();
        var sim = new Simulation(track);
        var into = track.Signals.Values.First(sg => track.Nodes[sg.Joint].X < 1000.0);
        sim.Apply(new ThrowCommand(turnout.Id), 0);
        sim.Apply(new SignalCommand(into.Id, SignalControl.Fleet), 0);
        Advance(sim, 0.2);
        var shown = sim.Signals.Shown(into);
        run.Note($"      Signal {into.Id} into the yard: {shown.Aspect?.Name} ({shown.Why}), {into.Heads.Length} heads");
        run.Check(shown.Here == HereIndication.Restricted, $"Lined into the yard: Restricting ({shown.Aspect?.Name})");
        var car = PlaceEngine(sim, track, (2000.0, yard.Part.At(0.5).Z), (1.0, 0.0));
        run.Check(car is not null, "An engine stood in the yard");
        run.Check(sim.Signals.Shown(into).Here == HereIndication.Restricted, "Still Restricting: nothing's detected in the yard");
        run.Check(sim.Signals.Locked(turnout) is not null, "The control point's switch still locked under its cleared signal");

        track.Begin();
        track.Replace(track.Signals[into.Id], track.Signals[into.Id] with { HeadsSet = true, Heads = [SignalType.Searchlight] });
        track.End();
        into = track.Signals[into.Id];
        var gaps = sim.Signals.CantShow(into);
        run.Check(gaps.Exists(g => g.Contains("into dark track")), $"One searchlight head: says it can't show Restricting ({string.Join("; ", gaps)})");
        Advance(sim, Interlocking.ThrowHeld + 0.2);
        shown = sim.Signals.Shown(into);
        run.Check(!shown.Proceeding && shown.Why.Contains("can't show"), $"Cleared, it stands at Stop saying why ({shown.Why})");
        run.Check(sim.Signals.Locked(turnout) is null, $"And doesn't hold the switch it can't clear over ({sim.Signals.Locked(turnout)})");
        track.Begin();
        track.Replace(into, into with { Heads = [SignalType.ColorLight, SignalType.Searchlight, SignalType.ColorLightFour] });
        track.End();
        into = track.Signals[into.Id];
        gaps = sim.Signals.CantShow(into);
        Advance(sim, 0.2);
        shown = sim.Signals.Shown(into);
        run.Check(!gaps.Exists(g => g.Contains("into dark track")), $"Styled colour light, searchlight, four-light: Restricting it can show ({string.Join("; ", gaps)})");
        run.Check(shown.Here == HereIndication.Restricted && shown.Display is { } d && d.Lamps[^1].Contains('L'),
            $"And shows it on the four-light's lunar ({(shown.Display is { } dd ? string.Join(' ', dd.Lamps) : "none")})");
        run.Check(track.Signals[into.Id].Heads.Length == 3, "Its three heads kept as styled");

        var main = MainAt(2800.0);
        run.Check(!track.CircuitOf(main).Dark, "The main past the turnout's on a circuit");
        track.Begin();
        track.SetTrackType(main, "Yard");
        track.End();
        run.Check(track.CircuitOf(main).Dark, "Its type changed to Yard where it's laid: dark");

        track.Begin();
        foreach (var segment in track.Segments.Values.Where(s => s.TrackType == "Yard").ToList())
            track.SetTrackType(segment, "Controlled Yard");
        track.End();
        yard = track.Segments.Values.Where(s => s.TrackType == "Controlled Yard").MinBy(s => s.Part.DistanceTo((2000.0, end.Z)))!;
        run.Check(!track.CircuitOf(yard).Dark, "Made a controlled yard: on a circuit");
        Advance(sim, 0.2);
        run.Check(sim.Signals.Shown(into) is { Here: not HereIndication.Restricted, Proceeding: false }, $"The engine standing in it's detected: Stop into it ({sim.Signals.Shown(into).Why})");
        track.Begin();
        track.Replace(track.Junctions[turnout.Id], track.Junctions[turnout.Id] with { Controlled = true });
        track.End();
        run.Check(Highball.Screens.BoardLayout.Build(track).CircuitOf.ContainsKey(yard.Id), "And it's on the board");
    }

    private sealed class Scene
    {
        private readonly Run _run;
        private readonly TrackNetwork _track;
        private readonly Simulation _sim;
        private readonly Func<double, double, double> _flat = (_, _) => 100.0;
        private TrackJunction _west = null!, _east = null!;
        private readonly Dictionary<int, string> _names = [];
        private double _sidingZ;

        /// Where the siding's switches are along the main (metres east), how far apart the tracks are.
        private const double WestSwitch = 2500.0, EastSwitch = 5500.0, Spacing = 4.5, Length = 9500.0;

        public Scene(Run run, string folder)
        {
            _run = run;
            _track = new TrackNetwork(folder, Regions.Load(folder));
            _sim = new Simulation(_track);
        }

        public void Play()
        {
            if (!Build())
                return;
            Run("Siding: nothing moves until asked", NothingMoves);
            Run("Siding: opposing signals over one control point", OpposingAtControlPoint);
            Run("Siding: traffic taken with no train near", TrafficWithNoTrain);
            Run("Siding: a switch under a cleared signal", SwitchUnderSignal);
            Run("Siding: no route lined", NoRoute);
            Run("Siding: knocked down with a train coming", KnockedDown);
            Run("Siding: cleared once, a train passes", ProceedOnce);
            Run("Siding: running time", RunningTime);
            Run("Siding: fleeted for two trains", FleetForTwo);
            Run("Siding: a signal blocked", SignalBlocked);
            Run("Siding: a switch just thrown", JustThrown);
            Run("Siding: a turnout unlocked", Unlocked);
            Run("Siding: track and time", TrackAndTime);
            Run("Siding: told to a joined player", Told);
            Run("Siding: a meet", Meet);
            Run("Four-aspect to the end of the track", FourAspectToTheEnd);
            Run("Approach lighting", ApproachLighting);
            Run("Siding: try to break it", BreakIt);
        }

        /// A fresh railroad, nothing asked: every control point signal at Stop, no traffic held, the automatics showing what the blocks
        /// ahead allow (none at Stop: nothing's in them).
        private void NothingMoves()
        {
            State();
            var controlled = _track.Signals.Values.Where(s => s.Kind == SignalKind.Controlled).ToList();
            Expect(controlled.TrueForAll(s => _sim.Signals.ControlOf(s.Id) == SignalControl.Stop && !Proceeding(s)), "Every control point signal at Stop");
            Expect(_sim.Signals.Traffic.Count == 0, "No stretch holds traffic");
            var automatics = _track.Signals.Values.Where(s => s.Kind == SignalKind.Automatic).ToList();
            Expect(automatics.TrueForAll(Proceeding), $"Every automatic proceeding as the blocks allow ({automatics.Count(Proceeding)} of {automatics.Count})");
        }

        /// Throw a switch with a train standing on it: refused, saying so. Clear the two ends of the stretch between the control points
        /// toward each other: the second refused (only one gets it).
        private void BreakIt()
        {
            var train = Place(WestSwitch + 10.0, false, true);
            Expect(train is not null, "An engine stood on switch W");
            var why = Throw(_west);
            Expect(why is not null && why.Contains("train"), $"Switch W refused under it ({why})");
            if (train is not null)
                Remove(train);
            var (eb, wb) = (Cp("W", "EB", "main"), Cp("E", "WB", "main"));
            Expect(Clear(eb) is null, "CP W eastward cleared into the stretch");
            why = Clear(wb);
            Expect(why is not null, $"CP E westward toward it refused ({why})");
            Expect(!Proceeding(wb), "And stays at Stop");
        }

        private void Run(string name, Action scenario)
        {
            _run.Note("");
            _run.Note($"=== {name}");
            Reset();
            scenario();
        }

        // --- The railroad. ---

        private bool Build()
        {
            _track.Begin();
            _track.LayChain(_flat, [TrackPart.Straight((0.0, 0.0), (Length, 0.0))], null, null, "Main");
            _track.End();

            _track.Begin();
            var west = PlanOn(WestSwitch, (1.0, 0.0), Hand.Left);
            if (!_run.Check(west is not null, "West switch planned"))
                return false;
            _west = _track.Place(west!, _flat);
            var westEnd = FreeEnd(_west);
            var east = PlanOn(EastSwitch, (-1.0, 0.0), Hand.Right);
            if (east is not null)
                _east = _track.Place(east, _flat);
            if (east is null || Math.Abs(FreeEnd(_east).Z - westEnd.Z) > 0.5)
            {
                _track.End();
                return _run.Check(false, "East switch planned to the siding's side");
            }

            var eastEnd = FreeEnd(_east);
            _track.LayChain(_flat, [TrackPart.Straight((westEnd.X, westEnd.Z), (eastEnd.X, eastEnd.Z))], westEnd, eastEnd, "Siding");
            _track.End();
            _sidingZ = westEnd.Z;
            _run.Note($"NOTE  Siding {Math.Abs(westEnd.Z):0.0} m off the main, from {westEnd.X:0} to {eastEnd.X:0} m");

            _track.Begin();
            _track.MakeControlPoint(_west, SignalType.ColorLight);
            _track.MakeControlPoint(_east, SignalType.ColorLight);
            foreach (var x in new[] { 1000.0, 4000.0, 8000.0 })
                _track.SignalStretch(MainAt(x), SignalType.ColorLight, _flat);
            _track.SignalStretch(_track.Segments.Values.First(s => s.TrackType == "Siding" && s.Part.At(0.5).X is > 3000 and < 5000), SignalType.ColorLight, _flat);
            _track.End();

            foreach (var signal in _track.Signals.Values)
                _names[signal.Id] = NameOf(signal);
            _run.Note($"NOTE  {_track.Signals.Count} signals:");
            foreach (var signal in _track.Signals.Values.OrderBy(s => _track.Nodes[s.Joint].X))
                _run.Note($"      {_names[signal.Id],-28} {signal.Heads.Length} {signal.Heads[0]} head{(signal.Heads.Length == 1 ? "" : "s")}, {signal.Aspects}-aspect at {_track.Nodes[signal.Joint].X:0.0} m{(signal.Bridge != 0 ? $", bridge {signal.Bridge}" : "")}");
            return _run.Check(Controlled("W", "EB", "main") is not null && Controlled("W", "WB", "main") is not null && Controlled("E", "WB", "main") is not null
                && Controlled("W", "WB", "siding") is not null, "Each control point has its signals");
        }

        private JunctionPlan? PlanOn(double x, (double X, double Z) way, Hand hand) =>
            _track.PlanTurnout(MainAt(x), (x, 0.0), way, 10, hand, hand, Spacing);

        private TrackSegment MainAt(double x) =>
            _track.Segments.Values.First(s => s.TrackType == "Main" && !_track.IsLeg(s) && s.Part.DistanceTo((x, 0.0)) < 0.5);

        /// A just placed turnout's diverging leg's free end.
        private TrackNode FreeEnd(TrackJunction junction) =>
            junction.Legs.Select(id => _track.Segments[id]).SelectMany(s => new[] { s.From, s.To }).First(n => n.Segments.Count == 1);

        /// A signal's name: its control point (W or E) or automatic's place, which way it governs (EB or WB), which track, its id.
        private string NameOf(TrackSignal signal)
        {
            var joint = _track.Nodes[signal.Joint];
            var onto = _track.FacingSegment(signal);
            var far = onto is null ? joint : TrackNetwork.Other(onto, joint);
            var way = far.X > joint.X ? "EB" : "WB";
            var on = Math.Abs(joint.Z) > 1.0 ? "siding" : "main";
            var where = signal.Kind == SignalKind.Controlled ? (joint.X < 4000.0 ? "CP W" : "CP E") : $"auto {joint.X / 1000.0:0.0} km";
            return $"{where} {way} {on} (#{signal.Id})";
        }

        private TrackSignal? Controlled(string cp, string way, string on) => _track.Signals.Values.FirstOrDefault(s =>
            s.Kind == SignalKind.Controlled && _names[s.Id].StartsWith($"CP {cp} {way} {on} ", StringComparison.Ordinal));

        private TrackSignal Cp(string cp, string way, string on) => Controlled(cp, way, on) ?? throw new InvalidOperationException($"No CP {cp} {way} {on}");

        // --- Doing things, as the dispatcher and the trains do them. ---

        private void Reset()
        {
            foreach (var train in _sim.Trains.ToList())
                _sim.Remove(train);
            foreach (var signal in _track.Signals.Values.Where(s => s.Kind == SignalKind.Controlled))
                _sim.Signals.Set(signal.Id, SignalControl.Stop);
            Wait(TrackNetwork.ControlPointClear + Interlocking.TimeLocking + 1.0);
            foreach (var junction in new[] { _west, _east })
                if (_sim.Railway.SetOf(junction) != 0)
                    _sim.Apply(new ThrowCommand(junction.Id), 0);
            Wait(Interlocking.ThrowHeld + 0.5);
        }

        private string? Clear(TrackSignal signal, SignalControl control = SignalControl.Fleet)
        {
            var why = _sim.Apply(new SignalCommand(signal.Id, control), 0);
            _run.Note($"DO    {control} {_names[signal.Id]} -> {why ?? "done"}");
            Wait(0.2);
            return why;
        }

        private string? Throw(TrackJunction junction)
        {
            var why = _sim.Apply(new ThrowCommand(junction.Id), 0);
            _run.Note($"DO    Throw switch {(junction == _west ? "W" : "E")} -> {why ?? $"done (set {_sim.Railway.SetOf(junction)})"}");
            Wait(0.2);
            return why;
        }

        /// An engine put on the main (or the siding) with its front at a place, facing east or west.
        private Train? Place(double x, bool siding, bool east)
        {
            var z = siding ? _sidingZ : 0.0;
            var segment = _track.Segments.Values.Where(s => s.TrackType == (siding ? "Siding" : "Main")).OrderBy(s => s.Part.DistanceTo((x, z))).First();
            var share = segment.Part.ShareOf((x, z));
            var forward = (segment.Part.At(1.0).X > segment.Part.At(0.0).X) == east;
            var along = (forward ? share : 1.0 - share) * segment.Part.Length;
            var before = _sim.Trains.Count;
            var why = _sim.Apply(new PlaceCommand([new CarSpec(Engine, 0, false, 0.0, "", "")], segment.Id, forward, along), 0);
            _run.Note($"DO    Engine on the {(siding ? "siding" : "main")} at {x:0} m facing {(east ? "east" : "west")} -> {why ?? "done"}");
            Wait(0.2);
            return _sim.Trains.Count > before ? _sim.Trains[^1] : null;
        }

        private void Remove(Train train)
        {
            _sim.Remove(train);
            _run.Note("DO    Engine taken off");
            Wait(0.2);
        }

        private void Wait(double seconds)
        {
            for (var t = 0.0; t < seconds; t += 0.05)
                _sim.Advance(0.05);
        }

        // --- Looking. ---

        private SignalShown Shown(TrackSignal signal) => _sim.Signals.Shown(signal);

        private void State()
        {
            foreach (var signal in _track.Signals.Values.Where(s => s.Kind == SignalKind.Controlled || _sim.Signals.Traffic.Count > 0).OrderBy(s => _track.Nodes[s.Joint].X))
            {
                var shown = Shown(signal);
                if (signal.Kind == SignalKind.Automatic && shown.Proceeding)
                    continue;
                _run.Note($"      {_names[signal.Id],-28} {shown.Aspect?.Name ?? "-",-22} {_sim.Signals.ControlOf(signal.Id),-7} {(_sim.Signals.Lit(signal) ? "lit " : "dark")} {shown.Why}");
            }

            _run.Note($"      traffic: {(_sim.Signals.Traffic.Count == 0 ? "none" : string.Join(", ", _sim.Signals.Traffic.Select(id => _names[id])))}");
            foreach (var junction in new[] { _west, _east })
                if (_sim.Signals.Locked(junction) is { } why)
                    _run.Note($"      switch {(junction == _west ? "W" : "E")}: {why}");
        }

        private bool Proceeding(TrackSignal signal) => Shown(signal).Proceeding;

        private void Expect(bool ok, string what)
        {
            if (ok)
                _run.Pass(what);
            else
                Fail(what);
        }

        /// A failed check noted with the state, but the scenes go on (one failure doesn't hide the rest).
        private void Fail(string what)
        {
            _run.Fail(what);
            State();
        }

        // --- The scenarios. ---

        /// The user's case: at a siding's control point, the eastward signal onto the main and the westward one off it both clear over the
        /// same switch's track. One cleared, the other's refused till it's put back.
        private void OpposingAtControlPoint()
        {
            var (eb, wb) = (Cp("W", "EB", "main"), Cp("W", "WB", "main"));
            Expect(Clear(eb) is null && Proceeding(eb), "CP W eastward clears on an empty railroad");
            State();
            Expect(Clear(wb) is { } why && why.Contains("cleared over"), "CP W westward refused while the eastward's cleared over its track");
            Expect(!Proceeding(wb) && _sim.Signals.ControlOf(wb.Id) == SignalControl.Stop, "CP W westward stays at Stop, nothing kept to clear later");
            Clear(eb, SignalControl.Stop);
            Expect(Clear(wb) is null && Proceeding(wb), "CP W westward clears once the eastward's put back");
            State();
        }

        /// Clearing a control point into the single track takes the traffic at once, with no train anywhere: the far control point can't
        /// clear against it and the automatics facing it drop to stop.
        private void TrafficWithNoTrain()
        {
            var (eb, wb) = (Cp("W", "EB", "main"), Cp("E", "WB", "main"));
            Clear(eb);
            State();
            Expect(_sim.Signals.Traffic.Contains(eb.Id), "CP W eastward holds the traffic with no train near");
            Expect(Clear(wb) is { } why && why.Contains("traffic"), "CP E westward refused: traffic's set against it");
            var facing = _track.Signals.Values.Where(s => s.Kind == SignalKind.Automatic && _names[s.Id].Contains(" WB main") && _track.Nodes[s.Joint].X is > WestSwitch and < EastSwitch).ToList();
            Expect(facing.Count > 0 && facing.All(s => !Proceeding(s)), $"The {facing.Count} automatics facing against it on the main are at stop");
            Clear(eb, SignalControl.Stop);
            Expect(!_sim.Signals.Traffic.Contains(eb.Id), "Put back with no train in the stretch: traffic let go at once");
            Expect(Clear(wb) is null && Proceeding(wb), "CP E westward then clears");
            State();
        }

        /// A switch under a cleared signal can't be thrown, train or not (route locking); put back with no train coming, it's free at once.
        private void SwitchUnderSignal()
        {
            var eb = Cp("W", "EB", "main");
            Clear(eb);
            Expect(Throw(_west) is { } why && why.Contains("cleared over"), "Switch W can't be thrown under the cleared eastward");
            Clear(eb, SignalControl.Stop);
            Expect(Throw(_west) is null, "Put back with no train coming: switch W throws at once");
            State();
        }

        /// A signal whose switch isn't lined its way is refused, not kept to clear when the switch moves.
        private void NoRoute()
        {
            var siding = Cp("W", "WB", "siding");
            Expect(Clear(siding) is { } why && why.Contains("no route"), "CP W westward off the siding refused with switch W normal");
            Throw(_west);
            Expect(Clear(siding) is null && Proceeding(siding), "Switch W reversed: it clears (diverging)");
            State();
        }

        /// Put back to stop with a train coming: the switches time locked, and the traffic held the same time, then let go.
        private void KnockedDown()
        {
            var (eb, wb) = (Cp("W", "EB", "main"), Cp("E", "WB", "main"));
            var westJoint = _track.Nodes[eb.Joint].X;
            var train = Place(westJoint - 60.0, false, true);
            Expect(train is not null, "An engine waits at CP W eastward");
            Clear(eb);
            Expect(Proceeding(eb), "CP W eastward clears for it");
            Clear(eb, SignalControl.Stop);
            State();
            Expect(_sim.Signals.Locked(_west) is { } locked && locked.Contains("time locked"), "Switch W time locked");
            Expect(_sim.Signals.Traffic.Contains(eb.Id), "The traffic's still held while it runs");
            Expect(Clear(wb) is not null, "CP E westward refused while it runs");
            Wait(Interlocking.TimeLocking + 0.5);
            State();
            Expect(_sim.Signals.Locked(_west) is null, "Switch W free once the time's run");
            Expect(!_sim.Signals.Traffic.Contains(eb.Id), "The traffic let go once the time's run");
            Expect(Clear(wb) is null, "CP E westward then clears");
            if (train is not null)
                Remove(train);
        }

        /// Put back to stop with a train coming: it runs time, neither it nor the one facing it over the same switch clearing till it's run;
        /// with no train coming, none.
        private void RunningTime()
        {
            var (eb, opposing) = (Cp("W", "EB", "main"), Cp("W", "WB", "main"));
            Clear(eb);
            Clear(eb, SignalControl.Stop);
            Expect(_sim.Signals.Running.Count == 0, "No train coming: no running time");
            Wait(1.0);
            var train = Place(_track.Nodes[eb.Joint].X - 60.0, false, true);
            Clear(eb);
            Clear(eb, SignalControl.Stop);
            Expect(_sim.Signals.Running.TryGetValue(eb.Id, out var left) && left is > 14.0 and <= Interlocking.TimeLocking, $"A train coming: it runs time ({left:0.0} s)");
            Expect(Clear(eb) is { } why && why.Contains("running time"), "It can't clear again while it runs");
            Expect(Clear(opposing) is { } other && other.Contains("running time"), "Nor the one facing it over the same track");
            Wait(Interlocking.TimeLocking + 0.5);
            Expect(_sim.Signals.Running.Count == 0, "It's run");
            Expect(Clear(eb) is null && Proceeding(eb), "And then it clears");
            if (train is not null)
                Remove(train);
        }

        /// Fleeted for two trains: cleared again after the first, at stop after the second; a block set on the track counts for none.
        private void FleetForTwo()
        {
            var eb = Cp("W", "EB", "main");
            var onto = _track.FacingSegment(eb)!;
            var joint = _track.Nodes[eb.Joint].X;
            Expect(_sim.Apply(new SignalCommand(eb.Id, SignalControl.Fleet, null, 2), 0) is null && Proceeding(eb) && _sim.Signals.FleetLeft(eb.Id) == 2, "CP W eastward fleeted for two");
            Wait(0.3);
            _sim.Apply(new BlockCommand(onto.Id, -1, true), 0);
            Wait(0.3);
            _sim.Apply(new BlockCommand(onto.Id, -1, false), 0);
            Wait(0.3);
            Expect(_sim.Signals.FleetLeft(eb.Id) == 2, "A block counts for none");
            var train = Place(joint + 40.0, false, true);
            Wait(0.5);
            Expect(_sim.Signals.FleetLeft(eb.Id) == 1 && _sim.Signals.ControlOf(eb.Id) == SignalControl.Fleet, $"The first past: one left ({_sim.Signals.FleetLeft(eb.Id)})");
            if (train is not null)
                Remove(train);
            Wait(0.5);
            Expect(Proceeding(eb), "Cleared again for the second");
            train = Place(joint + 40.0, false, true);
            Wait(0.5);
            Expect(_sim.Signals.ControlOf(eb.Id) == SignalControl.Stop && _sim.Signals.FleetLeft(eb.Id) == 0, "The second past: at stop");
            if (train is not null)
                Remove(train);
            Wait(0.5);
            Expect(!Proceeding(eb), "And stays there");
        }

        /// A signal blocked while it's cleared: put to stop, and it won't clear till it's let be.
        private void SignalBlocked()
        {
            var eb = Cp("W", "EB", "main");
            Clear(eb);
            Expect(_sim.Apply(new BlockCommand(-1, -1, true, null, eb.Id), 0) is null && !Proceeding(eb) && _sim.Signals.ControlOf(eb.Id) == SignalControl.Stop, "Blocked: put to stop");
            Wait(1.0);
            Expect(Clear(eb) is { } why && why.Contains("blocked"), "It won't clear");
            _sim.Apply(new BlockCommand(-1, -1, false, null, eb.Id), 0);
            Expect(Clear(eb) is null && Proceeding(eb), "Let be: it clears");
        }

        /// A switch thrown, by itself or lining a route: it can't be again for a while.
        private void JustThrown()
        {
            Expect(Throw(_west) is null && _sim.Railway.SetOf(_west) == 1, "Thrown");
            Expect(Throw(_west) is { } why && why.Contains("just thrown") && _sim.Railway.SetOf(_west) == 1, "Not again at once");
            Wait(Interlocking.ThrowHeld - 1.0);
            Expect(Throw(_west) is not null, "Nor a second short of it");
            Wait(1.5);
            Expect(_sim.Signals.JustThrown.Count == 0 && Throw(_west) is null && _sim.Railway.SetOf(_west) == 0, "Then it's thrown back");
            Wait(Interlocking.ThrowHeld + 0.5);
            var (eb, siding) = (Cp("W", "EB", "main"), Cp("E", "EB", "siding"));
            var routed = _sim.Apply(new RouteCommand(eb.Id, siding.Id, -1, SignalControl.Proceed), 0);
            _run.Note($"      Route into the siding: {routed ?? "done"}");
            Expect(routed is null && _sim.Signals.JustThrown.ContainsKey(_west.Id) && Throw(_west) is not null, "One a route's thrown is held too");
            Clear(eb, SignalControl.Stop);
            Wait(Interlocking.ThrowHeld + 1.0);
            Expect(Throw(_west) is null, "And let go");
        }

        /// A control point's turnout: the crew can't throw it till it's unlocked; then the dispatcher can't, and nothing clears over it.
        private void Unlocked()
        {
            var eb = Cp("W", "EB", "main");
            string? Local(bool on) => _sim.Apply(new LocalCommand(_west.Id, on), 0);
            string? Crew() => _sim.Apply(new ThrowCommand(_west.Id, null, true), 0);
            Expect(Crew() is { } locked && locked.Contains("locked"), "The crew can't throw it locked");
            Clear(eb);
            Expect(Local(true) is { } cleared && cleared.Contains("cleared"), "It isn't unlocked with a signal cleared over it");
            Clear(eb, SignalControl.Stop);
            Wait(1.0);
            Expect(Local(true) is null, "Unlocked");
            Expect(Throw(_west) is { } refused && refused.StartsWith("Cannot throw turnout ", StringComparison.Ordinal) && refused.EndsWith(" as it is in local control!", StringComparison.Ordinal), "The dispatcher's refused, in TMDS's words");
            Expect(Clear(eb) is { } why && why.Contains("local control"), "No signal clears over it");
            Expect(Crew() is null && _sim.Railway.SetOf(_west) == 1, "The crew throws it");
            var train = Place(_track.Nodes[_west.Points[0]].X + 20.0, false, true);
            Expect(train is not null && Crew() is not null, "Not with a car on it");
            if (train is not null)
                Expect(Local(false) is not null, "Nor is it locked with a car on it");
            if (train is not null)
                Remove(train);
            var before = _sim.Railway.SetOf(_west);
            var short_ = Place(_track.Nodes[_west.Points[0]].X - 10.0, false, true);
            Expect(short_ is not null && Crew() is null, "Thrown back with an engine stood just short of the points");
            if (short_ is not null)
                Remove(short_);
            Expect(_sim.Railway.SetOf(_west) != before, "The points moved");
            Expect(Local(false) is null && Crew() is not null && Clear(eb) is null && Proceeding(eb), "Locked: the signal clears again");
        }

        /// Track and time: no signal clears into it, run out or not, till it's reported clear.
        private void TrackAndTime()
        {
            var (eb, wb) = (Cp("W", "EB", "main"), Cp("E", "WB", "main"));
            var middle = _track.Segments.Values.First(s => s.TrackType == "Main" && !_track.IsLeg(s) && s.Part.DistanceTo((4000.0, 0.0)) < 0.5);
            var segments = _track.CircuitOf(middle).Segments.Select(s => s.Id).ToArray();
            var train = Place(_track.Nodes[eb.Joint].X - 400.0, false, true);
            if (train is null)
            {
                Expect(false, "A train to give it to");
                return;
            }

            string? Give(int id, double seconds) => _sim.Apply(new TrackTimeCommand(id, train.Id, "NS 1", "W to E", segments, seconds), 0);
            string? End() => _sim.Apply(new TrackTimeCommand(_sim.Signals.TrackTimes.Keys.FirstOrDefault(), train.Id, "", "", [], 0.0), 0);
            Clear(eb);
            Expect(Give(-1, 600.0) is { } cleared && cleared.Contains("cleared"), "Not given with a signal cleared into it");
            Clear(eb, SignalControl.Stop);
            Wait(Interlocking.TimeLocking + 1.0);
            Expect(Give(-1, 60.0) is null && _sim.Signals.TrackTimes.Count == 1, "Given");
            var id = _sim.Signals.TrackTimes.Keys.First();
            Expect(Give(-1, 60.0) is not null, "Not given twice");
            Expect(!Proceeding(eb) && !Proceeding(wb), "Neither way's signal shows to proceed");
            var (one, other) = (Clear(eb), Clear(wb));
            _run.Note($"      {one ?? "done"} / {other ?? "done"}");
            Expect(!Proceeding(eb) && !Proceeding(wb) && one is not null && other is not null, "Nor clears");
            Wait(62.0);
            Expect(_sim.Signals.TimeLeft(id) < 0.0 && !Proceeding(eb), "Run out: overdue, still held");
            Expect(Give(id, 300.0) is null && _sim.Signals.TimeLeft(id) > 200.0 && _sim.Signals.TrackTimes[id].Name == "NS 1", "Changed: more time");
            Remove(train);
            var inside = Place(4000.0, false, true);
            Expect(inside is not null, "A train in it");
            if (inside is not null)
                Remove(inside);
            Expect(End() is null && _sim.Signals.TrackTimes.Count == 0, "Reported clear");
            Expect(Clear(eb) is null && Proceeding(eb), "The signal clears again");
            Clear(eb, SignalControl.Stop);
            Wait(1.0);
            train = Place(4000.0, false, true);
            if (train is null)
                return;
            segments = [.. segments, .. train.Path.Legs.Select(l => l.Segment.Id).Where(s => !segments.Contains(s))];
            Expect(Give(-1, 60.0) is null && End() is { } still && still.Contains("still in"), "Not reported clear with its train still in it");
            Remove(train);
            Expect(End() is null, "Reported clear once it's out");
        }

        /// The host's running time, blocks and fleet counts as a joined player's copy has them, and their commands as the host reads them.
        private void Told()
        {
            var (eb, wb) = (Cp("W", "EB", "main"), Cp("E", "WB", "main"));
            var writer = new Highball.Net.MessageWriter();
            foreach (var sent in new Command[] { new SignalCommand(eb.Id, SignalControl.Fleet, null, 3), new SignalCommand(eb.Id, SignalControl.Stop, new Tile(4, -5)),
                         new BlockCommand(-1, -1, true, null, wb.Id), new BlockCommand(7, -1, false, new Tile(1, 2)),
                         new ThrowCommand(4, null, true), new LocalCommand(4, true, new Tile(1, 2)) })
            {
                Highball.Net.Protocol.Write(writer, sent);
                var reader = new Highball.Net.MessageReader(writer.Bytes);
                var read = Highball.Net.Protocol.ReadCommand(ref reader);
                Expect(read is not null && read.Equals(sent), $"{sent} read back the same");
            }

            var time = new TrackTimeCommand(-1, 3, "NS 1", "W to E", [5, 6, 7], 600.0);
            Highball.Net.Protocol.Write(writer, time);
            var timeReader = new Highball.Net.MessageReader(writer.Bytes);
            Expect(Highball.Net.Protocol.ReadCommand(ref timeReader) is TrackTimeCommand told && told.Segments.SequenceEqual(time.Segments) && (told with { Segments = time.Segments }) == time, "Track and time read back the same");

            var train = Place(_track.Nodes[eb.Joint].X - 60.0, false, true);
            Clear(eb);
            Clear(eb, SignalControl.Stop);
            _sim.Apply(new BlockCommand(-1, -1, true, null, wb.Id), 0);
            var copy = new Interlocking(_sim.Railway);
            var host = _sim.Signals;
            copy.Take([.. host.Controls.Select(c => (c.Key, c.Value))], [.. host.Traffic], [.. host.BlockedSegments], [.. host.BlockedSwitches], [.. host.BlockedSignals],
                [.. host.Running.Select(x => (x.Key, x.Value))], [.. host.FleetFor.Select(x => (x.Key, x.Value))]);
            Expect(copy.Running.ContainsKey(eb.Id) && copy.BlockedSignals.Contains(wb.Id), "A joined player's copy has the running time and the block");
            _sim.Apply(new BlockCommand(-1, -1, false, null, wb.Id), 0);
            if (train is not null)
                Remove(train);
        }

        /// Cleared once (Proceed): it drops back to stop as the train enters its route; the traffic's held till the train's out of the
        /// stretch.
        private void ProceedOnce()
        {
            var eb = Cp("W", "EB", "main");
            var joint = _track.Nodes[eb.Joint].X;
            Clear(eb, SignalControl.Proceed);
            Expect(Proceeding(eb), "CP W eastward cleared once");
            var train = Place(joint + 40.0, false, true);
            Wait(0.3);
            State();
            Expect(_sim.Signals.ControlOf(eb.Id) == SignalControl.Stop && !Proceeding(eb), "Back to stop as the engine enters its route");
            Expect(_sim.Signals.Traffic.Contains(eb.Id), "The traffic's held with the engine in the stretch");
            if (train is not null)
                Remove(train);
            Wait(0.3);
            Expect(!_sim.Signals.Traffic.Contains(eb.Id), "Let go once the stretch is empty");
            State();
        }

        /// The automatics eastward on the main past CP E, in order out to the end of the track.
        private List<TrackSignal> EastEnd() => [.. _track.Signals.Values
            .Where(s => s.Kind == SignalKind.Automatic && _names[s.Id].Contains(" EB main") && _track.Nodes[s.Joint].X > EastSwitch)
            .OrderBy(s => _track.Nodes[s.Joint].X)];

        /// The user's case (their signals 95, 76, 74): a control point into a four-aspect stretch whose last automatic leads onto track that
        /// just ends. The last shows Restricting, the one before it Approach, the control point Advance Approach (CSX: yellow over yellow,
        /// so each has the two heads it takes).
        private void FourAspectToTheEnd()
        {
            var cp = Cp("E", "EB", "main");
            var autos = EastEnd();
            if (!_run.Check(autos.Count == 2 && autos.All(a => a.Aspects == 4), $"Two four-aspect automatics east of CP E ({autos.Count})"))
                return;
            var (first, last) = (autos[0], autos[1]);
            Expect(Clear(cp) is null, "CP E eastward clears");
            State();
            Expect(Shown(last).Aspect?.Name == "Restricting" && Shown(last).Why.Contains("ends"), $"Last automatic onto the end of track: Restricting ({Shown(last).Aspect?.Name})");
            Expect(Shown(first).Aspect?.Name == "Approach", $"The one before it: Approach ({Shown(first).Aspect?.Name})");
            Expect(Shown(cp).Aspect?.Name == "Advance Approach", $"CP E eastward reads four-aspect: Advance Approach ({Shown(cp).Aspect?.Name})");
            Expect(last.Heads.Length >= 2 && first.Heads.Length >= 2 && cp.Heads.Length >= 2,
                $"Each has the two heads its aspects take ({cp.Heads.Length}, {first.Heads.Length}, {last.Heads.Length})");
        }

        /// Automatics dark till a train's coming to them, what they show worked out either way; a control point's always lit.
        private void ApproachLighting()
        {
            var cp = Cp("E", "EB", "main");
            var first = EastEnd()[0];
            Expect(!_sim.Signals.Lit(first) && _sim.Signals.Show(first).Lamps.Split(' ').All(l => l == "-"), "An automatic with no train coming is dark");
            Expect(_sim.Signals.Lit(cp) && _sim.Signals.Show(cp).Lamps.Contains('R'), "A control point at stop with no train coming is lit (red)");
            Expect(Shown(first).Proceeding, "... but still worked out (the signal behind reads it)");
            Clear(cp);
            var train = Place(_track.Nodes[first.Joint].X - 100.0, false, true);
            State();
            Expect(_sim.Signals.Lit(first) && _sim.Signals.Show(first).Lamps.Split(' ').Any(l => l != "-"), "A train in its approach circuit: lit");
            if (train is not null)
                Remove(train);
            Expect(!_sim.Signals.Lit(first), "Dark again once it's gone");
        }

        /// A meet: an eastbound into the siding at CP W, a westbound held at CP E; the eastbound in the clear, the westbound's lined down
        /// the main, then the eastbound's let out at CP E behind it.
        private void Meet()
        {
            var (wEbSiding, eWbMain, eEbSiding) = (Cp("W", "EB", "main"), Cp("E", "WB", "main"), Cp("E", "EB", "siding"));
            Throw(_west);
            Expect(Clear(wEbSiding) is null && Proceeding(wEbSiding), "CP W eastward lined into the siding clears");
            Expect(Shown(wEbSiding).RouteSpeed < double.PositiveInfinity, $"... diverging ({Shown(wEbSiding).Aspect?.Name})");
            Expect(Clear(eWbMain) is null && Proceeding(eWbMain), "CP E westward down the main clears too (the siding's a different track)");
            State();
            var eastbound = Place(EastSwitch - 400.0, true, true);
            var westbound = Place(EastSwitch + 300.0, false, false);
            State();
            Expect(!Proceeding(eEbSiding) || Clear(eEbSiding) is not null, "CP E eastward off the siding can't clear over the westward's route");
            Clear(eWbMain, SignalControl.Stop);
            State();
            Expect(Throw(_east) is { } why && why.Contains("time locked"), "Switch E time locked: the westward was put back with a train coming");
            if (westbound is not null)
                Remove(westbound);
            Wait(Interlocking.TimeLocking + 0.5);
            Expect(Throw(_east) is null, "Switch E thrown for the siding once free");
            Expect(Clear(eEbSiding) is null && Proceeding(eEbSiding), "CP E eastward off the siding clears");
            State();
            if (eastbound is not null)
                Remove(eastbound);
        }
    }
}
