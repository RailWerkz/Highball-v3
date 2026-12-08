using Highball.World;

namespace Highball.Sim;

/// How the dispatcher has a controlled signal (one at a control point): Fleet, it clears for the route its switches are lined for
/// whenever that's free, and again after each train (the dispatcher's set it to fleet); Proceed, it clears the same way once and drops
/// back to stop when a train passes it; Stop, held at stop; CallOn, it shows Restricting for the route lined even with a train in it
/// (to couple on, or follow one in).
public enum SignalControl : byte { Fleet, Proceed, Stop, CallOn }

/// What a signal shows and why: the aspect chosen (from its rule set) and how it's shown on its heads, the route it's cleared for, its
/// indication as the next signal back reads it (Here; the route's speed, mph, infinite on a normal route; how many signals on from it
/// clear: 0 at stop, 1 the next at stop, and so on), and why it's at stop where it is.
public sealed record SignalShown(RuleSet Rules, SignalAspect? Aspect, AspectDisplay? Display, SignalRoute? Route, HereIndication Here, double RouteSpeed, int Clear,
    string Why)
{
    public bool Proceeding => Here is not (HereIndication.Stop or HereIndication.StopProceed);
}

/// The signals worked as real track circuits and interlockings work them. Plain code, the host's (a single player's game is its own host;
/// a joined player's copy works the same from what it has: its trains, the host's switches, and the host's control points and traffic in
/// its snapshots), and the editor's (no trains: each signal as it'd show on empty track).
///
/// Track circuits are occupied where a train's wheels are on them (TrackNetwork.CircuitOf). A signal's route is the one its switches
/// are lined for (TrackNetwork.RoutesOf); none lined, it's at stop. On a route clear of trains:
///   - an automatic signal clears; one with a train in its block ahead shows its rule set's Stop and Proceed (StopProceed);
///   - a controlled signal clears as its dispatcher has it (SignalControl), else shows Stop; one that clears into single track takes
///     the traffic on it (out to the next control point: the automatics on the way the same way), so the opposing control point can't
///     clear into it and the automatics facing it drop to stop (absolute permissive block), until the train's through and the signal's
///     back at stop.
/// What it shows is the most favourable aspect its rule set (the track's: TrackSegment.RuleSet) has that its heads can show and that
/// says no more than is so: of its route (normal, or diverging at the speed its turnouts' frog numbers allow, as Limited, Medium, Slow
/// or a route signalling railroad's Diverging) and of the next signal (its indication, worked out the same way, to Depth signals on:
/// three-aspect, Clear needs the next not at stop; four-aspect, not at Approach either).
///
/// Turnouts are locked while a train's on their circuit (detector locking), or a controlled signal's cleared over them with a train coming
/// to it (approach locking), and for TimeLocking seconds after such a signal's put back to stop with one coming (time locking).
///
/// Nothing's kept per signal but what the dispatcher's set and the traffic taken: every signal's worked out when it's asked for, from
/// what's occupied and how the switches lie, and kept till either changes (Version), so it's as cheap at any map size as the signals
/// round the trains and the camera make it.
public sealed class Interlocking(Railway railway)
{
    /// How often the trains are looked at for the circuits they occupy (seconds); how long a turnout's held after a signal over it's
    /// put back with a train coming (seconds).
    public const double LookEvery = 0.1, TimeLocking = 15.0;

    /// How many signals on a signal's indication looks.
    private const int Depth = 4;

    /// How many signals on a stretch of single track's traffic's followed at most.
    private const int MostStretch = 64;

    private readonly Dictionary<int, SignalControl> _controls = [];
    private HashSet<int> _occupied = [];
    private readonly Dictionary<int, double> _timeLocked = [];

    /// Kept to be filled again each look (Look's circuits found, swapped with _occupied when they differ; the turnouts time locked;
    /// the controls set; the trains' tiles and the controlled signals near them: TakeTraffic).
    private HashSet<int> _spare = [];
    private readonly List<int> _ids = [];
    private readonly List<KeyValuePair<int, SignalControl>> _setControls = [];
    private readonly HashSet<Tile> _tiles = [];
    private readonly SortedSet<int> _near = [];

    /// The controlled signals holding traffic on the single track they clear into (by id), and the circuits each holds (worked out as
    /// they're wanted: TrafficOf).
    private readonly HashSet<int> _traffic = [];
    private readonly Dictionary<int, (HashSet<int> Circuits, HashSet<int> Signals)> _stretches = [];

    private readonly Dictionary<int, SignalShown> _shown = [];
    private readonly Dictionary<int, List<SignalRoute>> _routes = [];
    private int _shownAt = -1, _routesAt = -1, _changes;
    private double _owed;

    public TrackNetwork Network => railway.Network;

    /// Changes whenever any signal might show something else: the circuits occupied, the switches, the dispatcher's controls, the traffic
    /// or the track changing.
    public int Version => HashCode.Combine(_changes, railway.Network.Version, railway.ThrownHash);

    /// How the dispatcher has a controlled signal (Fleet, unless they've set otherwise).
    public SignalControl ControlOf(int signal) => _controls.GetValueOrDefault(signal, SignalControl.Fleet);

    /// Every controlled signal set other than to fleet, for the host to tell its players.
    public IReadOnlyDictionary<int, SignalControl> Controls => _controls;

    /// The controlled signals holding traffic on single track, for the host to tell its players.
    public IReadOnlyCollection<int> Traffic => _traffic;

    /// Where anything off the rails lies (a wreck's cars: Wrecks), each place's track within FoulingReach occupied as a train's is, so no
    /// signal clears into it.
    public Func<IEnumerable<(double X, double Z)>>? Fouling { get; set; }

    private const double FoulingReach = 3.0;

    /// Whether a circuit's occupied.
    public bool Occupied(TrackCircuit circuit) => _occupied.Contains(circuit.Key);

    // --- The dispatcher. ---

    /// A controlled signal set as the dispatcher asks (the host's: SignalCommand). Why not, if it can't be.
    public string? Set(int signalId, SignalControl control)
    {
        if (!Network.Signals.TryGetValue(signalId, out var signal))
            return "That signal isn't read in";
        if (signal.Kind != SignalKind.Controlled)
            return "Only a control point's signal is worked by the dispatcher";
        // (Put back to stop with a train coming: its route's turnouts held a while.)
        if (control == SignalControl.Stop && Shown(signal) is { Proceeding: true, Route: { } route } && Approached(signal))
            foreach (var (junction, _) in route.Switches)
                _timeLocked[junction.Id] = TimeLocking;
        Change(signalId, control);
        return null;
    }

    private void Change(int signalId, SignalControl control)
    {
        if (control == SignalControl.Fleet)
            _controls.Remove(signalId);
        else
            _controls[signalId] = control;
        _changes++;
    }

    /// Why a turnout can't be thrown now (none, it can): a train on it, a signal cleared over it with a train coming, or held after one
    /// was put back.
    public string? Locked(TrackJunction junction)
    {
        foreach (var leg in LegsOf(junction))
            if (Occupied(Network.CircuitOf(leg)))
                return "A train's on that switch";
        if (_timeLocked.TryGetValue(junction.Id, out var left) && left > 0.0)
            return $"That switch is time locked for {Math.Ceiling(left):0} s";
        foreach (var signal in Network.Signals.Values)
            if (signal.Kind == SignalKind.Controlled && Shown(signal) is { Proceeding: true, Route: { } route } && route.Switches.Exists(s => s.Junction.Id == junction.Id)
                && Approached(signal))
                return $"Signal {signal.Id}'s cleared over that switch with a train coming";
        return null;
    }

    /// A junction's track at its points (its legs, and the segments at its points nodes).
    private IEnumerable<TrackSegment> LegsOf(TrackJunction junction)
    {
        foreach (var id in junction.Legs)
            if (Network.Segments.TryGetValue(id, out var leg))
                yield return leg;
        foreach (var id in junction.Points)
            if (Network.Nodes.TryGetValue(id, out var node))
                foreach (var segment in node.Segments)
                    yield return segment;
    }

    /// Whether a train's coming to a signal: in the circuit behind it (its approach).
    private bool Approached(TrackSignal signal)
    {
        if (!Network.Nodes.TryGetValue(signal.Joint, out var joint) || Network.FacingSegment(signal) is not { } onto)
            return false;
        foreach (var segment in joint.Segments)
            if (segment != onto && Occupied(Network.CircuitOf(segment)))
                return true;
        return false;
    }

    // --- The host's step. ---

    /// The host's step: every LookEvery seconds, the circuits the trains occupy found; a signal cleared once (Proceed) put back once a
    /// train's passed it; traffic taken and let go; time locks run down.
    public void Step(double seconds, IReadOnlyList<Train> trains)
    {
        if (_timeLocked.Count > 0)
        {
            _ids.Clear();
            _ids.AddRange(_timeLocked.Keys);
            foreach (var id in _ids)
                if ((_timeLocked[id] -= seconds) <= 0.0)
                {
                    _timeLocked.Remove(id);
                    _changes++;
                }
        }

        _owed += seconds;
        if (_owed < LookEvery)
            return;
        _owed = 0.0;
        var before = _occupied;
        Look(trains);

        // (A signal cleared once put back as a train enters its route.)
        _setControls.Clear();
        _setControls.AddRange(_controls);
        foreach (var (id, control) in _setControls)
            if (control == SignalControl.Proceed && Network.Signals.TryGetValue(id, out var signal) && Network.FacingSegment(signal) is { } onto
                && Network.CircuitOf(onto) is var first && _occupied.Contains(first.Key) && !before.Contains(first.Key))
                Change(id, SignalControl.Stop);

        TakeTraffic(trains);
    }

    /// A joined player's: the circuits their copy's trains occupy found (the controls and traffic are the host's: Take).
    public void Follow(double seconds, IReadOnlyList<Train> trains)
    {
        _owed += seconds;
        if (_owed < LookEvery)
            return;
        _owed = 0.0;
        Look(trains);
    }

    /// The circuits the trains occupy: each under any of a train's length (its path from its rear to its front).
    private void Look(IReadOnlyList<Train> trains)
    {
        var occupied = _spare;
        occupied.Clear();
        foreach (var train in trains)
        {
            var legs = train.Path.Legs;
            for (var i = 0; i < legs.Count; i++)
            {
                var (a, b) = (i == 0 ? train.Path.Rear : 0.0, i == legs.Count - 1 ? train.Path.Front : legs[i].Length);
                if (b > a)
                    occupied.Add(Network.CircuitOf(legs[i].Segment).Key);
            }
        }

        if (Fouling is { } fouling)
            foreach (var at in fouling())
                foreach (var segment in Network.SegmentsNear(at, FoulingReach))
                    occupied.Add(Network.CircuitOf(segment).Key);

        if (!occupied.SetEquals(_occupied))
        {
            (_occupied, _spare) = (occupied, _occupied);
            _changes++;
        }
    }

    /// Traffic on single track: each controlled signal round the trains (or holding traffic) that'd clear into a stretch no other holds
    /// takes it (the lowest id first, so it's the same on every machine); one that holds it lets it go once it's at stop with no train in
    /// the stretch.
    private void TakeTraffic(IReadOnlyList<Train> trains)
    {
        var tiles = _tiles;
        tiles.Clear();
        foreach (var train in trains)
            foreach (var leg in train.Path.Legs)
                tiles.Add(leg.Segment.Tile);
        var near = _near;
        near.Clear();
        near.UnionWith(_traffic);
        foreach (var tile in tiles)
            for (var dj = -2; dj <= 2; dj++)
                for (var di = -2; di <= 2; di++)
                    if (Network.TileSignals.TryGetValue(new Tile(tile.I + di, tile.J + dj), out var filed))
                        foreach (var signal in filed.Values)
                            if (signal.Kind == SignalKind.Controlled)
                                near.Add(signal.Id);

        foreach (var id in near)
        {
            if (!Network.Signals.TryGetValue(id, out var signal))
            {
                Let(id);
                continue;
            }

            var holding = _traffic.Contains(id);
            var shown = Shown(signal);
            if (holding)
            {
                if (!shown.Proceeding && !TrafficOf(signal).Circuits.Overlaps(_occupied))
                    Let(id);
            }
            else if (shown.Proceeding && Opposing(signal).Count > 0)
            {
                // (It clears into track others are signalled into: it takes the traffic.)
                _traffic.Add(id);
                _stretches.Remove(id);
                _changes++;
            }
        }
    }

    private void Let(int id)
    {
        if (_traffic.Remove(id))
            _changes++;
        _stretches.Remove(id);
    }

    /// The signals facing against a controlled signal in the stretch it clears into (to the next control point): none, it's not single
    /// track (or not signalled both ways).
    private List<TrackSignal> Opposing(TrackSignal signal)
    {
        var stretch = TrafficOf(signal);
        var opposing = new List<TrackSignal>();
        foreach (var key in stretch.Circuits)
            if (CircuitByKey(key) is { } circuit)
                foreach (var joint in circuit.Joints)
                    foreach (var other in Network.SignalsAt(joint))
                        if (!stretch.Signals.Contains(other.Id) && Network.FacingSegment(other) is { } onto && stretch.Circuits.Contains(Network.CircuitOf(onto).Key))
                            opposing.Add(other);
        return opposing;
    }

    private TrackCircuit? CircuitByKey(int key) => Network.Segments.TryGetValue(key, out var segment) ? Network.CircuitOf(segment) : null;

    /// The stretch a controlled signal clears into: the circuits of its route lined and on through each automatic signal the same way
    /// (each one's route lined), to the next controlled signal or the end of the track; and the signals that way in it.
    private (HashSet<int> Circuits, HashSet<int> Signals) TrafficOf(TrackSignal signal)
    {
        if (_stretches.TryGetValue(signal.Id, out var known) && _shownAt == Version)
            return known;
        var (circuits, signals) = (new HashSet<int>(), new HashSet<int> { signal.Id });
        var at = signal;
        for (var k = 0; k < MostStretch && RouteOf(at) is { } route; k++)
        {
            foreach (var segment in route.Path)
                circuits.Add(Network.CircuitOf(segment).Key);
            if (route.Next is not { Kind: SignalKind.Automatic } next || !signals.Add(next.Id))
                break;
            at = next;
        }

        return _stretches[signal.Id] = (circuits, signals);
    }

    /// The traffic a host's snapshot says its control points hold, and how the dispatcher has its controlled signals, taken in.
    public void Take(IReadOnlyList<(int Signal, SignalControl Control)> controls, IReadOnlyList<int> traffic)
    {
        var changed = !(_controls.Count == controls.Count && controls.All(c => _controls.TryGetValue(c.Signal, out var was) && was == c.Control))
                      || !_traffic.SetEquals(traffic);
        if (!changed)
            return;
        _controls.Clear();
        foreach (var (signal, control) in controls)
            if (control != SignalControl.Fleet && Enum.IsDefined(control))
                _controls[signal] = control;
        _traffic.Clear();
        _traffic.UnionWith(traffic);
        _stretches.Clear();
        _changes++;
    }

    // --- What a signal shows. ---

    /// What a signal shows, as SignalMeshes lights it.
    public SignalShow Show(TrackSignal signal)
    {
        var shown = Shown(signal);
        return shown.Display is { } display
            ? new SignalShow(string.Join(' ', display.Lamps), display.Orbit ?? "")
            : SignalShow.Stop(signal.Heads);
    }

    /// The routes a signal can clear (TrackNetwork.RoutesOf), kept till the track changes.
    public List<SignalRoute> RoutesOf(TrackSignal signal)
    {
        if (_routesAt != Network.Version)
        {
            _routes.Clear();
            _stretches.Clear();
            _routesAt = Network.Version;
        }

        if (!_routes.TryGetValue(signal.Id, out var routes))
            _routes[signal.Id] = routes = Network.RoutesOf(signal);
        return routes;
    }

    /// The route a signal's switches are lined for (the first of its routes whose every junction's set its way), or none.
    public SignalRoute? RouteOf(TrackSignal signal) =>
        RoutesOf(signal).FirstOrDefault(r => r.Switches.TrueForAll(s => railway.SetOf(s.Junction) == s.Set));

    /// The rule set a signal works by: the track it governs's (its facing segment's, else the first set on its route), else the default.
    public RuleSet RulesOf(TrackSignal signal)
    {
        if (Network.FacingSegment(signal) is { RuleSet: { } id } && RuleSets.Of(id) is { } rules)
            return rules;
        foreach (var route in RoutesOf(signal))
            foreach (var segment in route.Path)
                if (segment.RuleSet is { } on && RuleSets.Of(on) is { } found)
                    return found;
        return RuleSets.Default;
    }

    /// What a signal shows now (worked out as it's asked for, kept till anything it hangs on changes: Version).
    public SignalShown Shown(TrackSignal signal) => Shown(signal, 0);

    private readonly HashSet<int> _working = [];

    private SignalShown Shown(TrackSignal signal, int depth)
    {
        var version = Version;
        if (_shownAt != version)
        {
            _shown.Clear();
            _stretches.Clear();
            _shownAt = version;
        }

        if (_shown.TryGetValue(signal.Id, out var known))
            return known;
        // (Past Depth signals on, or round a ring back to one being worked out: taken as clear.)
        var rules = RulesOf(signal);
        if (depth > Depth || !_working.Add(signal.Id))
            return new SignalShown(rules, null, null, null, HereIndication.Normal, double.PositiveInfinity, 3, "");
        try
        {
            var shown = Work(signal, rules, depth);
            if (depth == 0 || shown.Here is HereIndication.Stop or HereIndication.StopProceed)
                _shown[signal.Id] = shown;
            return shown;
        }
        finally
        {
            _working.Remove(signal.Id);
        }
    }

    private SignalShown Work(TrackSignal signal, RuleSet rules, int depth)
    {
        var automatic = signal.Kind == SignalKind.Automatic;
        var stop = automatic ? HereIndication.StopProceed : HereIndication.Stop;
        SignalShown AtStop(string why, SignalRoute? lined) => Choose(signal, rules, stop, lined, double.PositiveInfinity, null, why);

        if (RouteOf(signal) is not { } route)
            return AtStop("No route's lined", null);
        var control = automatic ? SignalControl.Fleet : ControlOf(signal.Id);
        if (control == SignalControl.Stop)
            return AtStop("Held at stop by the dispatcher", route);

        // (Traffic on single track: one holding it facing against this one.)
        foreach (var holder in _traffic)
            if (holder != signal.Id && Network.Signals.TryGetValue(holder, out var other) && TrafficOf(other) is var held
                && !held.Signals.Contains(signal.Id) && route.Path.Any(s => held.Circuits.Contains(Network.CircuitOf(s).Key)))
                return AtStop($"Traffic's against it (signal {holder})", route);

        var speed = RouteSpeed(route);
        var occupied = route.Path.Select(Network.CircuitOf).Any(Occupied);
        if (control == SignalControl.CallOn)
            return Choose(signal, rules, HereIndication.Restricted, route, speed, null, "");
        if (occupied)
            return AtStop("A train's in the block", route);

        // (The next signal's indication, as this one's aspect says it.)
        var next = route.Next is { } n ? Shown(n, depth + 1) : null;
        return Choose(signal, rules, speed < double.PositiveInfinity ? HereIndication.Diverging : HereIndication.Normal, route, speed, next, "");
    }

    /// The fastest a route's turnouts let a train through (mph): over each set reverse, its frog number's speed (TurnoutSpeed), the
    /// slowest of them; a route set straight through all of them, infinite.
    public static double RouteSpeed(SignalRoute route)
    {
        var speed = double.PositiveInfinity;
        foreach (var (junction, set) in route.Switches)
            if (set != 0 && junction.Kind != JunctionKind.Diamond)
                speed = Math.Min(speed, TurnoutSpeed(junction.Number));
        return speed;
    }

    /// The speed a turnout's diverging route allows by its frog number (mph), as AREMA's practice has it: a No. 8 15, a No. 10 20, a No.
    /// 15 30, a No. 20 40, a No. 24 50, a No. 32 60 (between, in proportion).
    public static double TurnoutSpeed(int number)
    {
        ReadOnlySpan<(int Number, double Mph)> table = [(6, 10.0), (8, 15.0), (10, 20.0), (12, 25.0), (15, 30.0), (20, 40.0), (24, 50.0), (32, 60.0)];
        if (number <= table[0].Number)
            return table[0].Mph;
        for (var k = 1; k < table.Length; k++)
            if (number <= table[k].Number)
                return table[k - 1].Mph + (table[k].Mph - table[k - 1].Mph) * (number - table[k - 1].Number) / (table[k].Number - table[k - 1].Number);
        return table[^1].Mph;
    }

    /// The aspect a signal shows: of those its rule set has for any signal (no Purpose of their own) that its heads can show, the most
    /// favourable whose indication's so (Admits): its Here no more than the signal may give (at stop: Stop, or an automatic's Stop and
    /// Proceed; called on, Restricted; clear, its route's), its Next no more than the next signal gives. None its heads can show, the
    /// rule set's Stop as far as it can, else red.
    private SignalShown Choose(TrackSignal signal, RuleSet rules, HereIndication most, SignalRoute? route, double speed, SignalShown? next, string why)
    {
        var lenses = SignalMeshes.LensesOf(signal.Heads);
        (SignalAspect Aspect, AspectDisplay Display, double Score)? best = null;
        foreach (var aspect in rules.Aspects)
        {
            if (aspect.Purpose.Length > 0 || !Admits(aspect, signal, rules, most, speed, next) || Display(aspect, signal, lenses) is not { } display)
                continue;
            var score = HereScore(aspect, rules) * 1000.0 + NextScore(aspect, rules);
            if (best is null || score > best.Value.Score)
                best = (aspect, display, score);
        }

        if (best is null)
            foreach (var aspect in rules.Aspects)
                if (aspect.Purpose.Length == 0 && aspect.Here is HereIndication.Stop or HereIndication.StopProceed && Display(aspect, signal, lenses) is { } display)
                {
                    best = (aspect, display, 0.0);
                    break;
                }

        var here = best?.Aspect.Here ?? HereIndication.Stop;
        var clear = here is HereIndication.Stop or HereIndication.StopProceed or HereIndication.Restricted ? 0
            : 1 + (next is { Proceeding: true, Here: not HereIndication.Restricted } ? Math.Min(next.Clear, 3) : 0);
        return new SignalShown(rules, best?.Aspect, best?.Display, route, here, speed, clear, why);
    }

    /// Whether an aspect says no more than is so: its Here within the most the signal may give, and its Next within what the next signal
    /// gives (none: the track ends, or the route's not followed so far: at stop).
    private static bool Admits(SignalAspect aspect, TrackSignal signal, RuleSet rules, HereIndication most, double speed, SignalShown? next)
    {
        switch (most)
        {
            case HereIndication.Stop:
                return aspect.Here == HereIndication.Stop;
            case HereIndication.StopProceed:
                return aspect.Here == HereIndication.StopProceed;
            case HereIndication.Restricted:
                return aspect.Here == HereIndication.Restricted;
        }

        // (Clear: normal or diverging as the route is, or restricted; never stop.)
        var hereOk = aspect.Here switch
        {
            HereIndication.Normal => most == HereIndication.Normal,
            HereIndication.Limited or HereIndication.Medium or HereIndication.Slow => most == HereIndication.Diverging && speed >= rules.SpeedOf(aspect.Here.ToString()),
            HereIndication.Diverging => most == HereIndication.Diverging && speed >= (aspect.HereSpeed ?? 0.0),
            HereIndication.Restricted => true,
            _ => false,
        };
        if (!hereOk)
            return false;

        var proceeding = next is { Proceeding: true };
        var restricted = next is { Here: HereIndication.Restricted };
        var nextSpeed = next is null ? 0.0 : restricted ? rules.SpeedOf("Restricted") : next.RouteSpeed;
        return aspect.Next switch
        {
            NextIndication.Any or NextIndication.Stop => true,
            NextIndication.Restricted => proceeding,
            NextIndication.Second => proceeding && !restricted,
            NextIndication.Normal => proceeding && !restricted && double.IsPositiveInfinity(next!.RouteSpeed) && (signal.Aspects < 4 || next.Clear >= 2),
            NextIndication.Limited or NextIndication.Medium or NextIndication.Slow => proceeding && !restricted && nextSpeed >= rules.SpeedOf(aspect.Next.ToString()),
            NextIndication.Diverging or NextIndication.Speed => proceeding && !restricted && nextSpeed >= (aspect.NextSpeed ?? 0.0),
            _ => false,
        };
    }

    /// How favourable an aspect's Here is: Normal most; a speed through the route (its rule set's Limited, Medium, Slow, or a Diverging's
    /// speed, 25 where it gives none); Restricted; Stop and Proceed; Stop least.
    private static double HereScore(SignalAspect aspect, RuleSet rules) => aspect.Here switch
    {
        HereIndication.Normal => 1000.0,
        HereIndication.Limited or HereIndication.Medium or HereIndication.Slow => rules.SpeedOf(aspect.Here.ToString()),
        HereIndication.Diverging => aspect.HereSpeed ?? 25.0,
        HereIndication.Restricted => 5.0,
        HereIndication.StopProceed => 1.0,
        _ => 0.0,
    };

    /// How favourable an aspect's Next is, the same way: Normal most, then Second, then a speed at the next signal, Restricted, Stop.
    private static double NextScore(SignalAspect aspect, RuleSet rules) => aspect.Next switch
    {
        NextIndication.Normal => 100.0,
        NextIndication.Second => 70.0,
        NextIndication.Limited or NextIndication.Medium or NextIndication.Slow => rules.SpeedOf(aspect.Next.ToString()),
        NextIndication.Diverging or NextIndication.Speed => aspect.NextSpeed ?? 25.0,
        NextIndication.Restricted => 5.0,
        _ => 0.0,
    };

    /// The first way an aspect's shown that a signal's heads can show (a chart author's own additions after the rule book's): a high
    /// signal's on a mast, a dwarf's on a dwarf; of its heads' type; a lamp for each head, each one its head has (dark always); no low
    /// head, lit letter or plate but an automatic signal's number plate.
    private static AspectDisplay? Display(SignalAspect aspect, TrackSignal signal, string[] lenses)
    {
        AspectDisplay? author = null;
        foreach (var display in aspect.Displays)
        {
            if (display.Dwarf != signal.Dwarf || display.Low.Length > 0 || display.Lit is not null || display.Lamps.Length != lenses.Length)
                continue;
            if (display.Plates.Any(p => p != "Number") || (display.Plates.Contains("Number") && signal.Kind != SignalKind.Automatic))
                continue;
            var fits = true;
            for (var k = 0; k < lenses.Length && fits; k++)
                fits = Fits(display.Lamps[k], display.Type, lenses[k]);
            if (!fits)
                continue;
            if (!display.Author)
                return display;
            author ??= display;
        }

        return author;
    }

    /// Whether a head can show a lamp: dark always; a colour light's or searchlight's letter if it has that lens; a position light's or
    /// colour position light's target, its own type's.
    private static bool Fits(string lamp, string type, string lenses)
    {
        if (lamp == "-")
            return true;
        if (lenses is "PL" or "CPL")
            return type == lenses;
        if (type.Length > 0)
            return false;
        var letter = lamp.StartsWith('f') ? lamp[1..] : lamp;
        return letter.Length == 1 && lenses.Contains(letter[0]);
    }
}
