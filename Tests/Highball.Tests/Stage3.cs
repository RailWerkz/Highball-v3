using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// Stage 3's scenarios (Plans/Signals-PTC-Dispatch_v3.md) on the real route in the game: single player opened, real trains put on
/// and run, signals worked and switches thrown as a player does (Simulation.Apply, player 0), every signal's aspect and reason logged
/// after each step. The places are the route's own: the Saginaw Sub's double track (mains A and B, signalled both ways) between the
/// control point at J30/J31 (S104-S107) and the wye at J137 (S192-S194), the single track north of the wye, the single track between
/// J36 (S159) and J41 (S167), and the crossovers at J58/J59 (S171-S174).
public sealed class Stage3 : ITest
{
    public string Name => "stage3";
    public TimeSpan Longest => TimeSpan.FromMinutes(15);

    private const string Engine = "es44ah";

    private Run _run = null!;
    private Simulation _sim = null!;
    private TrackNetwork _track = null!;

    public IEnumerable<Step> Run(Run run)
    {
        _run = run;
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        Game.Instance.Push(new GameScreen(GameRole.Alone, TileFiles.Route));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game screen");
        var screen = (GameScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld?>(screen, "_world")!;
        var loading = Peek.Field<LoadingScreen>(screen, "_loading");
        yield return Step.Until(() => world.Ready && !loading.Holding, 240, "the route to load");
        Input.Front();
        _sim = Peek.Field<Simulation>(screen, "_simulation");
        _track = _sim.Railway.Network;
        var source = world.Terrain!.Source;
        var camera = Peek.Field<Camera>(screen, "_camera");
        var fly = Peek.Field<FlyCamera>(screen, "_fly");
        // (Over the middle of the double track, so all of it's read in.)
        var middle = source.FromRoute((1027500.0, -440800.0));
        (camera.X, camera.Y, camera.Z) = (middle.X, 1500.0, middle.Z);
        fly.Stop();
        yield return Step.Until(() => new[] { 104, 159, 167, 174, 190, 192, 193, 194, 205, 214 }.All(_track.Signals.ContainsKey), 120, "the signals to be read in");
        yield return Step.For(2.0);

        foreach (var step in NothingMoves()) yield return step;
        foreach (var step in Reset()) yield return step;
        foreach (var step in AgainstTheCurrent()) yield return step;
        foreach (var step in Reset()) yield return step;
        foreach (var step in Meet()) yield return step;
        foreach (var step in Reset()) yield return step;
        foreach (var step in Following()) yield return step;
        foreach (var step in Reset()) yield return step;
        foreach (var step in Crossover()) yield return step;
        foreach (var step in Reset()) yield return step;
        foreach (var step in BreakIt()) yield return step;
        foreach (var step in Reset()) yield return step;
        if (_failed > 0)
            run.Fail($"{_failed} checks failed");
        else
            run.Pass("Stage 3 scenarios run, every check passed");
    }

    // --- Helpers. ---

    private TrackSignal S(int id) => _track.Signals[id];
    private SignalShown Shown(int id) => _sim.Signals.Shown(S(id));
    private string Aspect(int id) => Shown(id).Aspect?.Name ?? "-";
    private string? Set(int id, SignalControl control) => _sim.Apply(new SignalCommand(id, control), 0);
    private string? Throw(int junction) => _sim.Apply(new ThrowCommand(junction), 0);
    private int SetOf(int junction) => _sim.Railway.SetOf(junction);
    /// A check noted, passed or failed, without stopping the run (so every scenario's run): the failures counted for the end.
    private bool Check(bool ok, string what)
    {
        if (ok)
            _run.Pass(what);
        else
        {
            _failed++;
            _run.Note($"FAIL  {what}");
        }

        return ok;
    }

    private int _failed;

    private void Log(string title, params int[] ids)
    {
        _run.Note($"      {title}");
        foreach (var id in ids)
        {
            var shown = Shown(id);
            _run.Note($"        S{id} {S(id).Kind}: {shown.Aspect?.Name ?? "-"}{(shown.Why.Length > 0 ? $" ({shown.Why})" : "")}  [{_sim.Signals.ControlOf(id)}]");
        }

        _run.Note($"        traffic held by: {(_sim.Signals.Traffic.Count == 0 ? "none" : string.Join(", ", _sim.Signals.Traffic.Select(t => "S" + t)))}");
    }

    private static Step Settle() => Step.For(0.6);

    /// Every controlled signal back to Stop, every train off, the time locks run out, the switches thrown here put back.
    private IEnumerable<Step> Reset()
    {
        foreach (var train in _sim.Trains.ToList())
            _sim.Remove(train);
        foreach (var signal in _track.Signals.Values.Where(x => x.Kind == SignalKind.Controlled))
            if (_sim.Signals.ControlOf(signal.Id) != SignalControl.Stop)
                Set(signal.Id, SignalControl.Stop);
        yield return Step.For(TimeLock + 1.0);
        foreach (var junction in new[] { 58, 137 })
            if (SetOf(junction) != 0 && Throw(junction) is { } refused)
                _run.Note($"      (reset: J{junction} not thrown back: {refused})");
        yield return Step.For(Interlocking.ThrowHeld + 1.0);
        _run.Note($"      (reset: J58 {SetOf(58)}, J137 {SetOf(137)}, {_sim.Trains.Count} trains, traffic {_sim.Signals.Traffic.Count})");
    }

    private const double TimeLock = Interlocking.TimeLocking;

    /// An engine put on, its front a way along a segment from where it's entered (its far end ahead): (segment, the node it's entered
    /// at, how far along from there).
    private Train? Place(TrackSegment segment, TrackNode entered, double along)
    {
        var before = _sim.Trains.Count;
        var why = _sim.Apply(new PlaceCommand([new CarSpec(Engine, 0, false, 0.0, "", "")], segment.Id, segment.From == entered, Math.Clamp(along, 0.0, segment.Part.Length)), 0);
        if (why is not null)
            _run.Note($"      (placing refused: {why})");
        return _sim.Trains.Count > before ? _sim.Trains[^1] : null;
    }

    /// An engine so far back from a signal (metres), coming toward it: walked back from its joint over plain joints.
    private Train? Behind(int id, double back)
    {
        var signal = S(id);
        var joint = _track.Nodes[signal.Joint];
        var onto = _track.FacingSegment(signal)!;
        var (node, from) = (joint, onto);
        var left = back;
        while (true)
        {
            var next = node.Segments.FirstOrDefault(x => x != from);
            if (next is null)
                return null;
            var far = TrackNetwork.Other(next, node);
            if (left <= next.Part.Length || far.Segments.Count != 2)
                return Place(next, far, next.Part.Length - Math.Min(left, next.Part.Length - 1.0));
            left -= next.Part.Length;
            (node, from) = (far, next);
        }
    }

    /// An engine so far on from a signal along the route it's lined for (metres), going away from it.
    private Train? Ahead(int id, double on)
    {
        var signal = S(id);
        var route = _sim.Signals.RouteOf(signal) ?? _sim.Signals.RoutesOf(signal).FirstOrDefault();
        if (route is null)
            return null;
        var node = _track.Nodes[signal.Joint];
        var left = on;
        foreach (var segment in route.Path)
        {
            if (left <= segment.Part.Length)
                return Place(segment, node, left);
            left -= segment.Part.Length;
            node = TrackNetwork.Other(segment, node);
        }

        return null;
    }

    /// A train run at a speed (metres a second, its own way) till something's so, or so long.
    private IEnumerable<Step> Drive(Train train, double speed, Func<bool> until, double longest)
    {
        for (var t = 0.0; t < longest && _sim.Trains.Contains(train) && !until(); t += 0.05)
        {
            for (var k = 0; k < train.Velocity.Length; k++)
                train.Velocity[k] = speed;
            yield return Step.For(0.05);
        }

        if (_sim.Trains.Contains(train))
            for (var k = 0; k < train.Velocity.Length; k++)
                train.Velocity[k] = 0.0;
        yield return Settle();
    }

    /// How far a train's rear is from a node (metres, straight).
    private double RearFrom(Train train, TrackNode node)
    {
        var (leg, along) = train.Path.At(Train.LengthOf(train.Cars));
        var at = _sim.Railway.Place(leg, along).At;
        return Math.Sqrt((at.X - node.X) * (at.X - node.X) + (at.Z - node.Z) * (at.Z - node.Z));
    }

    private double FrontFrom(Train train, TrackNode node)
    {
        var (leg, along) = train.Path.At(0.0);
        var at = _sim.Railway.Place(leg, along).At;
        return Math.Sqrt((at.X - node.X) * (at.X - node.X) + (at.Z - node.Z) * (at.Z - node.Z));
    }

    private bool Against(int id) => Shown(id).Why.Contains("raffic", StringComparison.Ordinal);

    // --- The scenarios. ---

    /// A fresh route: every control point signal at Stop, every automatic showing what the blocks ahead allow, no traffic held.
    private IEnumerable<Step> NothingMoves()
    {
        _run.Note("");
        _run.Note("=== Nothing moves until asked");
        yield return Settle();
        var controlled = _track.Signals.Values.Where(x => x.Kind == SignalKind.Controlled).Select(x => x.Id).OrderBy(x => x).ToArray();
        var automatic = _track.Signals.Values.Where(x => x.Kind == SignalKind.Automatic).Select(x => x.Id).OrderBy(x => x).ToArray();
        Log($"{_sim.Trains.Count} trains; control point signals:", controlled);
        Log("automatics:", automatic);
        Check(_sim.Trains.Count == 0, "No trains on the route");
        Check(controlled.All(id => _sim.Signals.ControlOf(id) == SignalControl.Stop && !Shown(id).Proceeding), $"Every control point signal ({controlled.Length}) at Stop");
        Check(_sim.Signals.Traffic.Count == 0, "No stretch holds traffic");
        // (Each automatic: Restricting into the end of the track, else one step better than the signal ahead: Approach before one at
        // Stop, better than Approach before one that's proceeding.)
        var wrong = new List<string>();
        foreach (var id in automatic)
        {
            var shown = Shown(id);
            // (None lined, over switches set against it: at its Stop, Restricted Proceed.)
            if (shown.Route is not { } route)
            {
                if (shown.Proceeding)
                    wrong.Add($"S{id} {shown.Aspect?.Name} with no route lined");
                continue;
            }

            if (route.Next is not { } next)
            {
                if (shown.Aspect?.Name != "Restricting")
                    wrong.Add($"S{id} {shown.Aspect?.Name} into the end of the track");
                continue;
            }

            var ahead = _sim.Signals.Shown(next);
            var ok = ahead.Proceeding ? shown.Aspect?.Next is not NextIndication.Stop && shown.Proceeding : shown.Aspect?.Next == NextIndication.Stop;
            if (!ok)
                wrong.Add($"S{id} {shown.Aspect?.Name} before S{next.Id} {ahead.Aspect?.Name}");
        }

        Check(wrong.Count == 0, $"Every automatic ({automatic.Length}) shows what the blocks ahead allow{(wrong.Count > 0 ? ": " + string.Join("; ", wrong) : "")}");
    }

    /// Double track: a train cleared onto main A against its northward signalling takes the traffic on main A alone.
    private IEnumerable<Step> AgainstTheCurrent()
    {
        _run.Note("");
        _run.Note("=== Running against the current on double track");
        int[] mainA = [205, 214, 212, 203], mainB = [206, 211, 213, 204];
        var before = mainB.Concat([193]).ToDictionary(id => id, Aspect);
        Check(SetOf(137) == 0, "The wye's lined for main A");
        var why = Set(192, SignalControl.Fleet);
        yield return Settle();
        Log("S192 fleeted south onto main A:", [192, 194, 193, .. mainA, .. mainB]);
        Check(why is null && Shown(192).Proceeding, $"S192 clears onto main A{(why is null ? "" : $" (refused: {why})")}");
        Check(_sim.Signals.Traffic.Count == 1 && _sim.Signals.Traffic.Contains(192), "S192 holds the traffic, alone");
        Check(Against(205) && Against(214) && !Shown(205).Proceeding && !Shown(214).Proceeding, "Main A's northward automatics (S205, S214) at Stop: traffic's against them");
        var refused = Set(194, SignalControl.Fleet);
        yield return Settle();
        Check(refused is not null || !Shown(194).Proceeding, $"Main A's northward control point signal (S194) can't clear{(refused is null ? "" : $": {refused}")}");
        Set(194, SignalControl.Stop);
        Check(before.All(p => Aspect(p.Key) == p.Value), $"Main B's signals unchanged ({string.Join(", ", before.Select(p => $"S{p.Key} {p.Value}→{Aspect(p.Key)}"))})");
        Set(192, SignalControl.Stop);
        yield return Settle();
        Log("S192 back at Stop, no train near:", [192, 205, 214]);
        Check(_sim.Signals.Traffic.Count == 0 && Shown(205).Proceeding, "The traffic's let go, main A's northward automatics up again");
    }

    /// The wye as a passing place: a southbound train off the single track cleared into main B (the wye reversed); a northbound one on
    /// main A held at the wye till it's in clear, then cleared out onto the single track (the wye normal); the traffic flips, and frees
    /// once each stretch is empty. (Not the other way round: S193, main B's way out, has one head, and can't show its diverging aspect.)
    private IEnumerable<Step> Meet()
    {
        _run.Note("");
        _run.Note("=== A meet: single track north of the wye, the double track as the passing track");
        var points = _track.Nodes[_track.Junctions[137].Points[0]];
        var south = Behind(192, 120.0);
        var north = Behind(194, 400.0);
        Check(south is not null && north is not null, "A southbound train on the single track and a northbound one on main A");
        if (south is null || north is null)
            yield break;
        var thrown = Throw(137);
        yield return Settle();
        Check(thrown is null && SetOf(137) == 1, $"The wye reversed for main B{(thrown is null ? "" : $" (refused: {thrown})")}");
        Log("Both trains placed:", 190, 191, 192, 193, 194, 211, 214);
        var why = Set(192, SignalControl.Proceed);
        yield return Settle();
        Log("S192 cleared once into main B:", 190, 192, 193, 194, 206, 211, 214);
        Check(why is null && Shown(192).Proceeding, $"S192 clears into main B: {Aspect(192)}{(why is null ? "" : $" (refused: {why})")}");
        Check(_sim.Signals.Traffic.Contains(192) && Against(211) && Against(206), "It takes main B: its northward automatics (S211, S206) at Stop, traffic against them");
        var held = Set(194, SignalControl.Proceed);
        yield return Settle();
        Check(!Shown(194).Proceeding, $"The northbound train's held at S194{(held is null ? "" : $": {held}")}");
        Set(194, SignalControl.Stop);
        thrown = Throw(137);
        Check(thrown is not null && SetOf(137) == 1, $"The wye can't be thrown under S192's route{(thrown is null ? "" : $": {thrown}")}");

        // (The southbound run in till its rear's well past the wye.)
        foreach (var step in Drive(south, 9.0, () => RearFrom(south, points) > 180.0 && FrontFrom(south, points) > RearFrom(south, points), 90.0)) yield return step;
        Log($"The southbound train in on main B, its rear {RearFrom(south, points):0} m past the wye:", 192, 193, 194, 206, 211);
        Check(!Shown(192).Proceeding && _sim.Signals.ControlOf(192) == SignalControl.Stop, "S192 back at Stop behind it (cleared once)");
        Check(_sim.Signals.Traffic.Contains(192), "Main B's traffic still held while the train's on it");
        thrown = Throw(137);
        yield return Settle();
        Check(thrown is null && SetOf(137) == 0, $"The wye thrown back for main A once the train's in clear{(thrown is null ? "" : $" (refused: {thrown})")}");
        Check(_sim.Signals.Traffic.Contains(192) && Against(211), "Main B's traffic still held, the switch thrown under it not moving it");
        why = Set(194, SignalControl.Proceed);
        yield return Settle();
        Log("S194 cleared once out onto the single track:", 190, 191, 192, 194, 211);
        Check(why is null && Shown(194).Proceeding, $"S194 clears the northbound out: {Aspect(194)}{(why is null ? "" : $" (refused: {why})")}");
        Check(_sim.Signals.Traffic.Contains(194) && !Shown(190).Proceeding, "The single track's traffic flips north: S190 facing it at Stop");
        Check(Set(192, SignalControl.Proceed) is not null || !Shown(192).Proceeding, "S192 can't clear against it");
        Set(192, SignalControl.Stop);

        foreach (var step in Drive(north, 9.0, () => RearFrom(north, points) > 120.0 && FrontFrom(north, points) > RearFrom(north, points), 120.0)) yield return step;
        Log($"The northbound train out on the single track, its rear {RearFrom(north, points):0} m past the wye:", 190, 191, 192, 194);
        Check(!Shown(194).Proceeding && _sim.Signals.Traffic.Contains(194), "S194 back at Stop behind it, the single track's traffic still held while it's on it");
        _sim.Remove(north);
        _sim.Remove(south);
        yield return Step.For(1.0);
        Log("Both trains gone (the stretches empty):", 190, 192, 193, 194, 206, 211);
        Check(_sim.Signals.Traffic.Count == 0, "Both stretches' traffic let go once they're empty");
    }

    /// Two trains the same way on main A: the one behind never gets better than the gap allows; up again as the one ahead goes.
    private IEnumerable<Step> Following()
    {
        _run.Note("");
        _run.Note("=== Following trains, main A northward (3-aspect: the route has no 4-aspect stretch)");
        var first = Ahead(214, 300.0);
        var second = Ahead(104, 600.0);
        Check(first is not null && second is not null, "One train past S214, a second behind it past S104");
        if (first is null || second is null)
            yield break;
        yield return Settle();
        Log("Both placed:", 104, 205, 214, 194);
        Check(!Shown(214).Proceeding, "S214, with the first in its block, at Stop (Stop and Proceed)");
        Check(Shown(205).Aspect?.Next == NextIndication.Stop, $"S205, the second's next signal, at Approach at best ({Aspect(205)})");
        Check(!Shown(104).Proceeding, "S104 at Stop behind the second");
        _sim.Remove(first);
        yield return Step.For(1.0);
        Log("The first gone:", 104, 205, 214, 194);
        Check(Shown(214).Aspect?.Next == NextIndication.Stop && Shown(214).Proceeding, $"S214 up to Approach (S194's at Stop): {Aspect(214)}");
        Check(Shown(205).Proceeding && Shown(205).Aspect?.Next != NextIndication.Stop, $"S205 up past Approach: {Aspect(205)}");
    }

    /// A route across the J58 crossover: a diverging (or medium) aspect, never Clear; the crossover locked under it.
    private IEnumerable<Step> Crossover()
    {
        _run.Note("");
        _run.Note("=== A crossover (J58)");
        var thrown = Throw(58);
        yield return Settle();
        Check(thrown is null && SetOf(58) == 1, $"J58 thrown reverse{(thrown is null ? "" : $" (refused: {thrown})")}");
        var why = Set(174, SignalControl.Fleet);
        yield return Settle();
        Log("S174 fleeted across J58:", 173, 174);
        var shown = Shown(174);
        Check(why is null && shown.Proceeding, $"S174 clears across it{(why is null ? "" : $" (refused: {why})")}");
        Check(shown.Aspect is { } a && !a.Name.Equals("Clear", StringComparison.OrdinalIgnoreCase) && shown.RouteSpeed < 1000.0,
            $"A diverging or medium aspect, not Clear: {shown.Aspect?.Name} ({shown.RouteSpeed:0} mph route)");
        thrown = Throw(58);
        yield return Settle();
        Check(thrown is not null && SetOf(58) == 1, $"J58 (both its switches) can't be thrown under it: {thrown}");
        Check(Set(173, SignalControl.Fleet) is not null || !Shown(173).Proceeding, "S173, the other main's signal over J58, can't clear with it lined across");
        Set(173, SignalControl.Stop);
    }

    /// Throwing a switch under a train, and one a signal's cleared over, each refused with why; a signal knocked down with a train
    /// coming time locks its switch till the lock runs out; both ends of a single-track stretch cleared at once, only one gets it.
    private IEnumerable<Step> BreakIt()
    {
        _run.Note("");
        _run.Note("=== Try to break it");
        var leg = _track.Segments[_track.Junctions[58].Legs[0]];
        var under = Place(leg, leg.From, leg.Part.Length * 0.5);
        yield return Settle();
        var was = SetOf(58);
        var thrown = Throw(58);
        Check(under is not null && thrown is not null && SetOf(58) == was, $"A switch with a train on it can't be thrown: {thrown}");
        if (under is not null)
            _sim.Remove(under);
        yield return Step.For(TimeLock + 1.0);
        if (SetOf(58) != 1)
            Throw(58);
        yield return Settle();

        var why = Set(174, SignalControl.Fleet);
        yield return Settle();
        thrown = Throw(58);
        Check(why is null && Shown(174).Proceeding && thrown is not null && SetOf(58) == 1, $"A switch a signal's cleared over can't be thrown: {thrown}");
        var coming = Behind(174, 250.0);
        yield return Settle();
        _run.Note($"      A train 250 m out from S174: {(coming is null ? "not placed" : $"its front {FrontFrom(coming, _track.Nodes[S(174).Joint]):0} m off")}, S174 {Aspect(174)}");
        Set(174, SignalControl.Stop);
        yield return Settle();
        thrown = Throw(58);
        _run.Note($"      S174 knocked down with the train coming: throwing J58 says \"{thrown}\"");
        Check(coming is not null && thrown is not null && SetOf(58) == 1, "Knocked down with a train coming, the switch is time locked");
        yield return Step.For(TimeLock * 0.5);
        var midway = Throw(58);
        _run.Note($"      Halfway through: \"{midway}\"");
        Check(midway is not null && SetOf(58) == 1, "Still locked halfway through");
        yield return Step.For(TimeLock * 0.5 + 1.0);
        thrown = Throw(58);
        yield return Settle();
        Check(thrown is null && SetOf(58) == 0, $"Thrown once the time lock's run out{(thrown is null ? "" : $" (refused: {thrown})")}");
        if (coming is not null)
            _sim.Remove(coming);
        yield return Settle();

        // (Both ends of the single track between J36 and J41 asked for in the one frame.)
        var first = Set(159, SignalControl.Fleet);
        var second = Set(167, SignalControl.Fleet);
        yield return Settle();
        Log($"S159 and S167 cleared at once (S159: {first ?? "cleared"}; S167: {second ?? "cleared"}):", 159, 167);
        Check(Shown(159).Proceeding != Shown(167).Proceeding && _sim.Signals.Traffic.Count(t => t is 159 or 167) == 1,
            "Only one end of the single track gets the traffic");
    }
}
