using Highball.World;

namespace Highball.Sim;

/// How the dispatcher has a controlled signal (one at a control point): Fleet, it clears for the route its switches are lined for
/// whenever that's free, and again after each train (the dispatcher's set it to fleet); Proceed, it clears the same way once and drops
/// back to stop when a train passes it; Stop, held at stop; CallOn, it shows Restricting for the route lined even with a train in it
/// (to couple on, or follow one in).
public enum SignalControl : byte { Fleet, Proceed, Stop, CallOn }

/// What's happened on the railroad (Interlocking.Happened): a control point's signal cleared (Value: its SignalControl) or held at stop,
/// one cleared once put back as a train passed it, traffic taken or let go (Id: the signal holding it), a switch thrown (Value: its
/// route), a circuit (Id: its key, Value 0), a switch (Value 1) or a signal (Value 2) blocked or let be, a
/// switch given to the crew or taken back, track and time given or ended (Id: its own).
public enum SignalEventKind : byte { Cleared, Held, Passed, TrafficTaken, TrafficFreed, Thrown, Blocked, Unblocked, Unlocked, Locked, TimeGiven, TimeEnded, OrderGiven, OrderEnded, PtcPenalty, PtcPermitted }

public readonly record struct SignalEvent(SignalEventKind Kind, int Id, int Value);

/// Track and time: a stretch of track (its segments) a train has to itself, to work in either way with no signals; its name, what the
/// stretch is called, and how long it was given for (seconds: how long's left, Interlocking.TimeLeft).
public sealed record TrackTime(int Id, int Train, string Name, string Limits, int[] Segments, double Given);

/// What a signal shows and why: the aspect chosen (from its rule set) and how it's shown on its heads, the route it's cleared for, its
/// indication as the next signal back reads it (Here; the route's speed, mph, infinite on a normal route; how many signals on from it
/// clear: 0 at stop, 1 the next at stop, and so on), and why it's at stop where it is.
public sealed record SignalShown(RuleSet Rules, SignalAspect? Aspect, AspectDisplay? Display, SignalRoute? Route, HereIndication Here, double RouteSpeed, int Clear,
    string Why, bool CantShow = false)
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
///   - a controlled signal stands at Stop till its dispatcher clears it (SignalControl: Unset till they set it); one that clears into
///     track signalled the other way takes the traffic on it (out to the next control point: the automatics on the way the same way),
///     so the opposing control point can't clear into it and the automatics facing it drop to stop (absolute permissive block), until
///     the train's through and the signal's back at stop. Clearing a control point's signal is what sets which way trains go.
///     (The editor's shows each as it would cleared: Unset Fleet.)
/// A signal whose route runs to the end of the track (no signal past it, the track just ending) shows Restricting: there's nothing at
/// the end to stop at but the end itself.
///
/// Automatic signals are approach lit (Show): dark till a train's in the circuit coming to them. A control point's signals are always lit
/// (as the editor's every signal is). What a signal shows is worked out lit or dark: the signal behind reads it either way.
///
/// What it shows is the most favourable aspect its rule set (the track's: TrackSegment.RuleSet) has that its heads can show and that
/// says no more than is so: of its route (normal, or diverging at the speed its turnouts' frog numbers allow, as Limited, Medium, Slow
/// or a route signalling railroad's Diverging) and of the next signal (its indication, worked out the same way, to Depth signals on:
/// three-aspect, Clear needs the next not at stop; four-aspect, not at Approach either; a signal into four-aspect signals reads as four-aspect
/// itself, its block being one of theirs).
///
/// The dispatcher's request to clear a signal is refused, as a real interlocking refuses it, where no route's lined for it, where another
/// controlled signal's cleared over any of the same track (the opposing signal at the other end of a control point, a crossover's
/// other route), or where the single track it'd clear into is held the other way (traffic).
///
/// Turnouts are locked while a train's on their circuit (detector locking), or while a controlled signal's cleared over them (route
/// locking); put back to stop with a train coming, the signal's route (and the traffic it holds) stays locked TimeLocking seconds more
/// (time locking): it's running time, and neither it nor any other over its route clears till that's run.
///
/// A control point's turnout is thrown by the dispatcher, till it's unlocked: given to the crew, in local control, thrown on the spot
/// (only a car on it stops them) and by nobody else, no signal clearing over it till it's locked again. Track and time gives a train
/// track: no signal clears into it, till it's reported clear (its time run out or not).
///
/// Nothing's kept per signal but what the dispatcher's set and the traffic taken: every signal's worked out when it's asked for, from
/// what's occupied and how the switches lie, and kept till either changes (Version), so it's as cheap at any map size as the signals
/// round the trains and the camera make it.
public sealed partial class Interlocking(Railway railway)
{
    // --- Blocks. ---

    /// The segments blocked (every one of each circuit blocked, as it was when it was: a circuit's blocked if any of its segments is),
    /// and the switches blocked: nothing's routed over them, and the signals into blocked track see it occupied.
    private readonly HashSet<int> _blockedSegments = [], _blockedSwitches = [];

    /// The control point signals blocked: held at stop till they're let be.
    private readonly HashSet<int> _blockedSignals = [];

    public IReadOnlyCollection<int> BlockedSegments => _blockedSegments;
    public IReadOnlyCollection<int> BlockedSwitches => _blockedSwitches;
    public IReadOnlyCollection<int> BlockedSignals => _blockedSignals;

    /// Whether a circuit's blocked.
    public bool Blocked(TrackCircuit circuit) => _blockedSegments.Count > 0 && circuit.Segments.Any(s => _blockedSegments.Contains(s.Id));

    /// Whether a circuit has a drawbridge in it that isn't shut and locked.
    public bool Open(TrackCircuit circuit) => railway.Bridges.AnyOpen && circuit.Segments.Any(s => railway.Bridges.IsOpen(s.Building));

    /// What's lined over some track, or has it (a signal cleared or running time, traffic, track and time, a warrant), so a drawbridge there
    /// can't be opened. None: nothing.
    public string? Holding(IReadOnlyList<TrackSegment> track, IReadOnlyList<Train> trains)
    {
        var over = track.ToHashSet();
        foreach (var id in Cleared())
            if (Network.Signals.TryGetValue(id, out var signal) && RouteOf(signal) is { } route && route.Path.Any(over.Contains))
                return $"Signal {id}'s cleared over the bridge";
        foreach (var (id, left) in _running)
            if (Network.Signals.TryGetValue(id, out var signal) && RouteOf(signal) is { } route && route.Path.Any(over.Contains))
                return $"Signal {id}'s running time over the bridge for {Math.Ceiling(left):0} s";
        foreach (var segment in track)
            if (TrackTimeOn(segment.Id) is { } time)
                return $"The bridge's track is out to {time.Name}";
        foreach (var segment in track)
            if (_warrantOn.TryGetValue(segment.Id, out var held) && held.Count > 0)
                return $"{(trains.FirstOrDefault(t => t.Id == held[0].Warrant.Train) is { Symbol.Length: > 0 } train ? train.Symbol : $"Train {held[0].Warrant.Train}")} has a warrant over the bridge";
        var circuits = track.Select(s => Network.CircuitOf(s).Key).ToHashSet();
        foreach (var id in _traffic)
            if (Network.Signals.TryGetValue(id, out var signal) && TrafficOf(signal).Circuits.Overlaps(circuits))
                return $"Signal {id} has the traffic lined over the bridge";
        return null;
    }

    /// Whether a switch is blocked.
    public bool Blocked(TrackJunction junction) => _blockedSwitches.Contains(junction.Id);

    /// A circuit (any of its segments), a switch or a control point's signal (put to stop if it's cleared) blocked, or let be again (the host's: BlockCommand). Why not, if it can't be.
    public string? Block(int segmentId, int junctionId, bool on, int signalId = -1)
    {
        if (signalId >= 0)
        {
            if (!Network.Signals.TryGetValue(signalId, out var signal))
                return "That signal isn't read in";
            if (signal.Kind != SignalKind.Controlled)
                return "Only a control point's signal is worked by the dispatcher";
            if (on ? _blockedSignals.Add(signalId) : _blockedSignals.Remove(signalId))
                _changes++;
            return on && ControlOf(signalId) != SignalControl.Stop ? Set(signalId, SignalControl.Stop) : null;
        }

        if (junctionId >= 0)
        {
            if (!Network.Junctions.TryGetValue(junctionId, out var junction))
                return "That switch isn't read in";
            if (on ? _blockedSwitches.Add(junction.Id) : _blockedSwitches.Remove(junction.Id))
                _changes++;
            return null;
        }

        if (!Network.Segments.TryGetValue(segmentId, out var segment))
            return "That track isn't read in";
        var circuit = Network.WholeCircuit(segment);
        if (circuit.Dark)
            return "Yard track isn't blocked: it isn't signalled";
        var changed = false;
        foreach (var s in circuit.Segments)
            changed |= on ? _blockedSegments.Add(s.Id) : _blockedSegments.Remove(s.Id);
        if (changed)
            _changes++;
        return null;
    }

    // --- Turnouts just thrown. ---

    /// How long a turnout the dispatcher's thrown can't be thrown again (seconds); how long each has left of it.
    public const double ThrowHeld = 15.0;
    private readonly Dictionary<int, double> _thrown = [];

    /// The turnouts the dispatcher's just thrown, and how many seconds more each can't be again.
    public IReadOnlyDictionary<int, double> JustThrown => _thrown;

    /// A turnout thrown by the dispatcher.
    public void Throw(TrackJunction junction, int set)
    {
        railway.Throw(junction, set);
        _thrown[junction.Id] = ThrowHeld;
    }

    /// Why a turnout just thrown can't be again yet (none, it can).
    private string? JustThrew(TrackJunction junction) =>
        _thrown.TryGetValue(junction.Id, out var left) && left > 0.0 ? $"That switch was just thrown: {Math.Ceiling(left):0} s more" : null;

    // --- Turnouts in local control. ---

    private readonly HashSet<int> _unlocked = [];

    /// The control points' turnouts unlocked: in local control.
    public IReadOnlyCollection<int> Unlocked => _unlocked;

    /// Whether a turnout's a control point's (its circuit governed into by one's signal).
    public bool AtControlPoint(TrackJunction junction)
    {
        HandThrown();
        return _atControlPoints.Contains(junction.Id);
    }

    /// What a turnout's called: its control point's name, as the board has it (the one given any of its turnouts, else CP and the
    /// lowest of their ids).
    private string CallOf(TrackJunction junction)
    {
        var circuits = LegsOf(junction).Select(s => Network.CircuitOf(s).Key).ToHashSet();
        var all = Network.Junctions.Values.Where(j => j.Kind != JunctionKind.Diamond && LegsOf(j).Any(s => circuits.Contains(Network.CircuitOf(s).Key)))
            .Append(junction).OrderBy(j => j.Id).ToList();
        return (all.Select(j => j.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? $"CP {all[0].Id}").ToUpperInvariant();
    }

    /// A control point's turnout unlocked (given to the crew), or locked again (the host's: LocalCommand). Why not, if it can't be.
    public string? Unlock(int junctionId, bool on, IReadOnlyList<Train> trains)
    {
        if (!Network.Junctions.TryGetValue(junctionId, out var junction))
            return "That switch isn't read in";
        if (on == _unlocked.Contains(junctionId))
            return null;
        if (!on)
        {
            if (CarOn(junction, trains))
                return $"A car's on turnout {CallOf(junction)}";
            _unlocked.Remove(junctionId);
            _changes++;
            return null;
        }

        if (!AtControlPoint(junction))
            return "Only a control point's turnout is unlocked";
        if (_blockedSwitches.Contains(junctionId))
            return "That switch is blocked";
        if (_timeLocked.TryGetValue(junctionId, out var left) && left > 0.0)
            return $"That switch is time locked for {Math.Ceiling(left):0} s";
        foreach (var id in Cleared())
            if (Network.Signals.TryGetValue(id, out var signal) && RouteOf(signal) is { } route && route.Switches.Exists(s => s.Junction.Id == junctionId))
                return $"Signal {id}'s cleared over that switch";
        var circuits = LegsOf(junction).Select(s => Network.CircuitOf(s).Key).ToHashSet();
        foreach (var train in trains)
            if (Math.Abs(train.Speed) > 0.3 && train.Path.Legs.Any(l => circuits.Contains(Network.CircuitOf(l.Segment).Key)))
                return "A train's moving over that switch";
        _unlocked.Add(junctionId);
        _changes++;
        return null;
    }

    /// How near a turnout's points a car can stand, short of them (metres).
    private const double PointsClear = 2.0;

    /// Whether a car's on a turnout itself: on its legs, beside them on the track straight on, or right up to its points.
    private bool CarOn(TrackJunction junction, IReadOnlyList<Train> trains)
    {
        var long_ = junction.Legs.Where(Network.Segments.ContainsKey).Sum(id => Network.Segments[id].Part.Length) / Math.Max(junction.Points.Length, 1);
        foreach (var train in trains)
        {
            var (path, legs) = (train.Path, train.Path.Legs);
            for (var k = 0; k < legs.Count; k++)
            {
                var leg = legs[k];
                if (junction.Legs.Contains(leg.Segment.Id))
                    return true;
                var (from, to) = (k == 0 ? path.Rear : 0.0, k == legs.Count - 1 ? path.Front : leg.Length);
                foreach (var node in (TrackNode[])[leg.Start, leg.End])
                    if (junction.Points.Contains(node.Id) && (node == leg.Start ? from : leg.Length - to) < (Toe(junction, node, leg.Segment) ? PointsClear : long_))
                        return true;
            }
        }

        return false;
    }

    /// Whether a segment at a junction's points is the track in (its toe): the one leaving them the other way from its leg.
    private static bool Toe(TrackJunction junction, TrackNode node, TrackSegment segment)
    {
        if (node.Segments.FirstOrDefault(s => junction.Legs.Contains(s.Id)) is not { } leg)
            return false;
        var ((ax, az), (bx, bz)) = (TrackNetwork.Leaving(segment, node), TrackNetwork.Leaving(leg, node));
        return ax * bx + az * bz < 0.0;
    }

    /// Why a crew can't throw a turnout on the spot (none, they can): a control point's that isn't unlocked, or with a car on it; one out
    /// on the line, as Locked.
    public string? CrewLocked(TrackJunction junction, IReadOnlyList<Train> trains)
    {
        if (!AtControlPoint(junction) && !_unlocked.Contains(junction.Id))
            return Locked(junction);
        if (!_unlocked.Contains(junction.Id))
            return $"Turnout {CallOf(junction)} is locked: the dispatcher unlocks it";
        return _blockedSwitches.Contains(junction.Id) ? "That switch is blocked" : JustThrew(junction) is { } thrown ? thrown : CarOn(junction, trains) ? "A car's on that switch" : null;
    }

    // --- Track and time. ---

    /// The track and time out, by its id, how long each has left (seconds; under nought, overdue), and which has each segment.
    private readonly Dictionary<int, TrackTime> _trackTimes = [];
    private readonly Dictionary<int, double> _timeLeft = [];
    private readonly Dictionary<int, int> _timeOn = [];

    /// The most track and time covers (segments), and is given for (seconds).
    private const int MostTimeSegments = 4096;
    private const double LeastTime = 60.0, MostTime = 86400.0;

    public IReadOnlyDictionary<int, TrackTime> TrackTimes => _trackTimes;

    /// How long track and time has left (seconds; under nought, it's overdue).
    public double TimeLeft(int id) => _timeLeft.GetValueOrDefault(id);

    /// The track and time a segment's in (none, it's in none).
    public TrackTime? TrackTimeOn(int segment) => _timeOn.TryGetValue(segment, out var id) ? _trackTimes.GetValueOrDefault(id) : null;

    /// Track and time given to a train (id -1), or what's out changed (its track, how long it has from now), the host's:
    /// TrackTimeCommand. Why not, if it can't be.
    public string? GiveTime(int id, int train, string name, string limits, int[] segments, double seconds, IReadOnlyList<Train> trains)
    {
        TrackTime? was = null;
        if (id >= 0 && !_trackTimes.TryGetValue(id, out was))
            return "That track and time's ended";
        if (segments.Length is 0 or > MostTimeSegments || !double.IsFinite(seconds))
            return "No track's picked";
        if (was is null && !trains.Any(t => t.Id == train))
            return "That train's gone";
        var (all, had) = (segments.ToHashSet(), was?.Segments.ToHashSet() ?? []);
        var holder = was?.Train ?? train;
        var added = all.Where(s => !had.Contains(s)).ToHashSet();
        foreach (var segment in added)
        {
            if (TrackTimeOn(segment) is { } other)
                return $"That track's out to {other.Name}";
            if (_blockedSegments.Contains(segment))
                return "That track's blocked";
        }

        foreach (var t in trains)
        {
            if (t.Id != holder && t.Path.Legs.Any(l => added.Contains(l.Segment.Id)))
                return "Another train's in that track";
            if (t.Id == holder && t.Path.Legs.Any(l => had.Contains(l.Segment.Id) && !all.Contains(l.Segment.Id)))
                return "The train's still in the track taken off";
        }

        bool Over(int key) => CircuitByKey(key) is { } circuit && circuit.Segments.Any(s => added.Contains(s.Id));
        foreach (var signalId in Cleared().Concat(_running.Keys).Concat(_traffic).Distinct())
        {
            if (!Network.Signals.TryGetValue(signalId, out var signal) || TrafficOf(signal).Circuits is var stretch && !stretch.Any(Over))
                continue;
            if (ControlOf(signalId) != SignalControl.Stop)
                return $"Signal {signalId}'s cleared into it";
            if (_running.ContainsKey(signalId))
                return $"Signal {signalId}'s running time into it";
            // (Its traffic still held, a train on its way in it.)
            if (trains.Any(t => t.Id != holder && t.Path.Legs.Any(l => stretch.Contains(Network.CircuitOf(l.Segment).Key))))
                return "Another train's coming to that track";
        }

        if (was is null)
            id = _trackTimes.Count == 0 ? 1 : _trackTimes.Keys.Max() + 1;
        else
            foreach (var segment in had)
                _timeOn.Remove(segment);
        seconds = Math.Clamp(seconds, LeastTime, MostTime);
        _trackTimes[id] = new TrackTime(id, holder, was?.Name ?? name, limits, segments, seconds);
        _timeLeft[id] = seconds;
        NoteTime(id, seconds);
        foreach (var segment in segments)
            _timeOn[segment] = id;
        _changes++;
        return null;
    }

    /// Track and time reported clear. Why not, if it can't be: its train still in it, or a turnout in it still unlocked.
    public string? EndTime(int id, IReadOnlyList<Train> trains)
    {
        if (!_trackTimes.TryGetValue(id, out var time))
            return null;
        var segments = time.Segments.ToHashSet();
        if (trains.Any(t => t.Id == time.Train && t.Path.Legs.Any(l => segments.Contains(l.Segment.Id))))
            return $"{time.Name} is still in that track";
        foreach (var junctionId in _unlocked)
            if (Network.Junctions.TryGetValue(junctionId, out var junction) && junction.Legs.Any(segments.Contains))
                return $"Turnout {CallOf(junction)} is still unlocked";
        _trackTimes.Remove(id);
        _timeLeft.Remove(id);
        ForgetTime(id);
        foreach (var segment in time.Segments)
            _timeOn.Remove(segment);
        _changes++;
        return null;
    }

    // --- Routes to a place. ---

    /// A route asked for from a control point's signal to a place (the host's: RouteCommand): the signal at its far end (toSignal), or a
    /// track it runs over (toSegment); its switches lined and the signal cleared (to fleet, or once), or nothing changed and why not.
    /// (Each switch it needs checked first; thrown, then the signal cleared; refused there, the switches thrown back as they were.)
    public string? Route(int signalId, int toSignal, int toSegment, SignalControl control)
    {
        if (!Network.Signals.TryGetValue(signalId, out var signal))
            return "That signal isn't read in";
        if (signal.Kind != SignalKind.Controlled)
            return "Only a control point's signal is worked by the dispatcher";
        var routes = RoutesOf(signal);
        var to = routes.Where(r => Reaches(r, toSignal, toSegment)).ToList();
        if (to.Count == 0)
            return toSignal >= 0 ? $"Signal {signalId} has no route to signal {toSignal}" : $"Signal {signalId} has no route onto that track";
        // (The one lined already, or needing fewest switches thrown.)
        var route = to.MinBy(r => r.Switches.Count(s => railway.SetOf(s.Junction) != s.Set))!;
        var throws = route.Switches.Where(s => railway.SetOf(s.Junction) != s.Set).ToList();
        foreach (var (junction, _) in throws)
            if (Locked(junction) is { } locked)
                return _unlocked.Contains(junction.Id) ? locked : $"Switch {junction.Id}: {locked}";
        if (BlockedOn(route) is { } blocked)
            return $"Signal {signalId}: {blocked}";
        var was = throws.Select(s => (s.Junction, railway.SetOf(s.Junction))).ToList();
        foreach (var (junction, set) in throws)
            railway.Throw(junction, set);
        if (Set(signalId, control) is { } why)
        {
            foreach (var (junction, set) in was)
                railway.Throw(junction, set);
            return why;
        }

        foreach (var (junction, set) in throws)
            Throw(junction, set);
        return null;
    }

    /// Whether a route gets to a place: the signal (or a track) on it, or on through the automatics after it the same way to the next
    /// control point (each automatic's own route, which no switch sets).
    private bool Reaches(SignalRoute route, int toSignal, int toSegment)
    {
        for (var k = 0; k < MostStretch; k++)
        {
            if (toSegment >= 0 && route.Path.Exists(x => x.Id == toSegment))
                return true;
            if (route.Next is not { } next)
                return false;
            if (next.Id == toSignal)
                return true;
            if (next.Kind != SignalKind.Automatic || RoutesOf(next) is not [var onward, ..])
                return false;
            route = onward;
        }

        return false;
    }

    /// Why a route's blocked (none, it isn't): a switch of its blocked, or track it runs over.
    private string? BlockedOn(SignalRoute route)
    {
        foreach (var (junction, _) in route.Switches)
            if (_blockedSwitches.Contains(junction.Id))
                return $"switch {junction.Id}'s blocked";
        if (_blockedSegments.Count > 0)
            foreach (var segment in route.Path)
                if (Blocked(Network.CircuitOf(segment)))
                    return "the track's blocked";
        if (railway.Bridges.AnyOpen)
            foreach (var segment in route.Path)
                if (Open(Network.CircuitOf(segment)))
                    return "the bridge is open";
        return null;
    }

    // --- Reading. ---

    /// How many seconds more a switch is time locked (0: it isn't).
    public double TimeLockLeft(TrackJunction junction) => _timeLocked.TryGetValue(junction.Id, out var left) ? Math.Max(left, 0.0) : 0.0;

    /// The signals running time (put back to stop with a train coming), and how many seconds more each has.
    public IReadOnlyDictionary<int, double> Running => _running;

    /// How many more trains a fleeted signal clears for before it's held at stop (0: every one).
    public int FleetLeft(int signalId) => _fleetFor.GetValueOrDefault(signalId);

    /// Every signal fleeted for so many trains, and how many more, for the host to tell its players.
    public IReadOnlyDictionary<int, int> FleetFor => _fleetFor;

    /// The stretch a signal holding traffic holds (its circuits, by key, in order from it; empty, it holds none).
    public IReadOnlyCollection<int> HeldBy(int signalId) => _traffic.Contains(signalId) && Network.Signals.TryGetValue(signalId, out var signal)
        ? TrafficOf(signal).Circuits : [];

    /// The tiles kept read while the interlocking needs them: each cleared signal's, and its route's; each holding traffic's; each time
    /// locked switch's.
    public HashSet<Tile> Tiles()
    {
        var tiles = _heldTiles;
        tiles.Clear();
        foreach (var id in _controls.Where(c => c.Value != SignalControl.Stop).Select(c => c.Key).Concat(_traffic).Concat(_running.Keys))
            if (Network.Signals.TryGetValue(id, out var signal))
            {
                tiles.Add(signal.Tile);
                if (RouteOf(signal) is { } route)
                    foreach (var segment in route.Path)
                        tiles.Add(segment.Tile);
            }

        foreach (var id in _timeLocked.Keys.Concat(_unlocked))
            if (Network.Junctions.TryGetValue(id, out var junction))
                foreach (var segment in LegsOf(junction))
                    tiles.Add(segment.Tile);
        return tiles;
    }

    private readonly HashSet<Tile> _heldTiles = [];

    // --- Events. ---

    /// What's happened on the railroad, as each is seen (Notice): the board's log, the AI's to know. The same on the host and every
    /// joined player, worked out from what changed.
    public event Action<SignalEvent>? Happened;

    private readonly Dictionary<int, SignalControl> _seenControls = [];
    private readonly HashSet<int> _seenTraffic = [], _seenBlockedSegments = [], _seenBlockedSwitches = [], _seenBlockedSignals = [], _seenUnlocked = [], _seenTimes = [], _passed = [];
    private readonly Dictionary<int, int> _seenThrown = [];
    private int _noticedAt = int.MinValue;

    /// What's changed since it was last looked at told (Happened). Cheap when nothing has: the interlocking's Version unchanged.
    public void Notice()
    {
        if (_noticedAt == Version)
            return;
        _noticedAt = Version;
        if (Happened is not { } happened)
        {
            Remember();
            return;
        }

        foreach (var (id, control) in _controls)
            if (!_seenControls.TryGetValue(id, out var was) || was != control)
                happened(new SignalEvent(control == SignalControl.Stop ? SignalEventKind.Held : SignalEventKind.Cleared, id, (int)control));
        foreach (var (id, was) in _seenControls)
            if (!_controls.ContainsKey(id) && was != Unset)
                happened(new SignalEvent(_passed.Contains(id) ? SignalEventKind.Passed : Unset == SignalControl.Stop ? SignalEventKind.Held : SignalEventKind.Cleared, id, (int)Unset));
        foreach (var id in _traffic)
            if (!_seenTraffic.Contains(id))
                happened(new SignalEvent(SignalEventKind.TrafficTaken, id, 0));
        foreach (var id in _seenTraffic)
            if (!_traffic.Contains(id))
                happened(new SignalEvent(SignalEventKind.TrafficFreed, id, 0));
        foreach (var (id, set) in railway.Thrown)
            if (_seenThrown.GetValueOrDefault(id, -1) != set && (_seenThrown.ContainsKey(id) || set != (Network.Junctions.TryGetValue(id, out var j) ? j.Set : 0)))
                happened(new SignalEvent(SignalEventKind.Thrown, id, set));
        foreach (var id in _blockedSwitches)
            if (!_seenBlockedSwitches.Contains(id))
                happened(new SignalEvent(SignalEventKind.Blocked, id, 1));
        foreach (var id in _seenBlockedSwitches)
            if (!_blockedSwitches.Contains(id))
                happened(new SignalEvent(SignalEventKind.Unblocked, id, 1));
        foreach (var id in _blockedSignals)
            if (!_seenBlockedSignals.Contains(id))
                happened(new SignalEvent(SignalEventKind.Blocked, id, 2));
        foreach (var id in _seenBlockedSignals)
            if (!_blockedSignals.Contains(id))
                happened(new SignalEvent(SignalEventKind.Unblocked, id, 2));
        foreach (var id in _unlocked)
            if (!_seenUnlocked.Contains(id))
                happened(new SignalEvent(SignalEventKind.Unlocked, id, 0));
        foreach (var id in _seenUnlocked)
            if (!_unlocked.Contains(id))
                happened(new SignalEvent(SignalEventKind.Locked, id, 0));
        foreach (var id in _trackTimes.Keys)
            if (!_seenTimes.Contains(id))
                happened(new SignalEvent(SignalEventKind.TimeGiven, id, 0));
        foreach (var id in _seenTimes)
            if (!_trackTimes.ContainsKey(id))
                happened(new SignalEvent(SignalEventKind.TimeEnded, id, 0));
        NoticeOrders(happened);
        // (A circuit blocked told once, by its lowest segment.)
        foreach (var id in _blockedSegments)
            if (!_seenBlockedSegments.Contains(id) && Network.Segments.TryGetValue(id, out var segment) && Network.CircuitOf(segment).Key == id)
                happened(new SignalEvent(SignalEventKind.Blocked, id, 0));
        foreach (var id in _seenBlockedSegments)
            if (!_blockedSegments.Contains(id) && Network.Segments.TryGetValue(id, out var segment) && Network.CircuitOf(segment).Key == id)
                happened(new SignalEvent(SignalEventKind.Unblocked, id, 0));
        Remember();
    }

    private void Remember()
    {
        _seenControls.Clear();
        foreach (var (id, control) in _controls)
            _seenControls[id] = control;
        _seenTraffic.Clear();
        _seenTraffic.UnionWith(_traffic);
        _seenThrown.Clear();
        foreach (var (id, set) in railway.Thrown)
            _seenThrown[id] = set;
        _seenBlockedSegments.Clear();
        _seenBlockedSegments.UnionWith(_blockedSegments);
        _seenBlockedSwitches.Clear();
        _seenBlockedSwitches.UnionWith(_blockedSwitches);
        _seenBlockedSignals.Clear();
        _seenBlockedSignals.UnionWith(_blockedSignals);
        _seenUnlocked.Clear();
        _seenUnlocked.UnionWith(_unlocked);
        _seenTimes.Clear();
        _seenTimes.UnionWith(_trackTimes.Keys);
        RememberOrders();
        _passed.Clear();
    }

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

    /// The controlled signals put back to stop with a train coming, and how long more the traffic each holds is kept (seconds).
    private readonly Dictionary<int, double> _trafficLocked = [];

    /// The signals running time (Running).
    private readonly Dictionary<int, double> _running = [];

    /// The signals fleeted for so many trains, and how many more; whether a train was on the track just past each when last looked at.
    private readonly Dictionary<int, int> _fleetFor = [];
    private readonly Dictionary<int, bool> _fleetOver = [];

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

    /// The stretch each signal holding traffic took it on, kept as it was till it's let go: its switches thrown after (the train in
    /// clear, the control point lined for another) don't move it onto other track.
    private readonly Dictionary<int, (HashSet<int> Circuits, HashSet<int> Signals)> _held = [];

    private readonly Dictionary<int, SignalShown> _shown = [];
    private TrackCache<int, List<SignalRoute>>? _routes;
    private int _shownAt = -1, _routesAt = -1, _changes;
    private double _owed;

    public TrackNetwork Network => railway.Network;

    /// Changes whenever any signal might show something else: the circuits occupied, the switches, the dispatcher's controls, the traffic
    /// or the track changing.
    public int Version => HashCode.Combine(_changes, railway.Network.Version, railway.ThrownHash, railway.Bridges.Version, railway.Derails.Version);

    /// How a controlled signal stands till its dispatcher sets it: at Stop (the game's), or cleared (Fleet: the editor's, showing each
    /// as it would cleared).
    public SignalControl Unset { get; init; } = SignalControl.Stop;

    /// How the dispatcher has a controlled signal (Unset, unless they've set otherwise).
    public SignalControl ControlOf(int signal) => _controls.GetValueOrDefault(signal, Unset);

    /// Every controlled signal set other than Unset, for the host to tell its players.
    public IReadOnlyDictionary<int, SignalControl> Controls => _controls;

    /// The controlled signals holding traffic on single track, for the host to tell its players.
    public IReadOnlyCollection<int> Traffic => _traffic;

    /// Where anything off the rails lies (a wreck's cars: Wrecks), each place's track within FoulingReach occupied as a train's is, so no
    /// signal clears into it.
    public Func<IEnumerable<(double X, double Z)>>? Fouling { get; set; }

    private const double FoulingReach = 3.0;

    /// Whether a circuit's occupied.
    public bool Occupied(TrackCircuit circuit) => _occupied.Contains(circuit.Key);

    /// Whether a circuit's got a train (or a wreck) in it: occupied, not just shunted by a hand-thrown switch lined reverse.
    private bool Trained(TrackCircuit circuit) => _trained.Contains(circuit.Key);

    private readonly HashSet<int> _trained = [];

    // --- The dispatcher. ---

    /// The most trains a signal's fleeted for at once.
    public const int MostFleet = 99;

    /// A controlled signal set as the dispatcher asks (the host's: SignalCommand); fleeted, for so many trains (0: every one). Why not,
    /// if it can't be.
    public string? Set(int signalId, SignalControl control, int trains = 0)
    {
        if (!Network.Signals.TryGetValue(signalId, out var signal))
            return "That signal isn't read in";
        if (signal.Kind != SignalKind.Controlled)
            return "Only a control point's signal is worked by the dispatcher";
        if (control != SignalControl.Stop && ControlOf(signalId) == SignalControl.Stop && Refused(signal) is { } why)
            return why;
        // (Put back to stop with a train coming: its route's turnouts, and the traffic it holds, held a while.)
        if (control == SignalControl.Stop && ControlOf(signalId) != SignalControl.Stop && RouteOf(signal) is { } route && Approached(signal))
        {
            foreach (var (junction, _) in route.Switches)
                _timeLocked[junction.Id] = TimeLocking;
            foreach (var segment in route.Path)
                foreach (var (diamond, _, _, _) in DiamondsOn(segment) ?? [])
                {
                    _timeLocked[diamond.Id] = TimeLocking;
                    _diamondHeldFor[diamond.Id] = segment.Id;
                }
            if (_traffic.Contains(signalId))
                _trafficLocked[signalId] = TimeLocking;
            _running[signalId] = TimeLocking;
        }

        _fleetFor.Remove(signalId);
        _fleetOver.Remove(signalId);
        if (control == SignalControl.Fleet && trains > 0)
            _fleetFor[signalId] = Math.Min(trains, MostFleet);
        Change(signalId, control);
        TakeTraffic(signal);
        return null;
    }

    /// Why a controlled signal at stop can't be cleared (none, it can): it's blocked, or it or another over any of the same track is
    /// running time, no route lined, another controlled signal cleared over any of
    /// the same track, or the track it'd clear into held the other way.
    private string? Refused(TrackSignal signal)
    {
        if (_blockedSignals.Contains(signal.Id))
            return $"Signal {signal.Id}'s blocked";
        if (_running.TryGetValue(signal.Id, out var left))
            return $"Signal {signal.Id}'s running time for {Math.Ceiling(left):0} s";
        if (RouteOf(signal) is not { } route)
            return $"Signal {signal.Id}: no route's lined";
        // (Over the same track: any segment both routes run over. A crossover's two straight routes share none, so parallel moves through
        // one control point's circuit are let be.)
        var path = route.Path.ToHashSet();
        foreach (var id in Cleared())
            if (id != signal.Id && Network.Signals.TryGetValue(id, out var other) && RouteOf(other) is { } theirs && theirs.Path.Any(path.Contains))
                return $"Signal {signal.Id}: signal {id}'s cleared over that track";
        foreach (var (junction, _) in route.Switches)
            if (_unlocked.Contains(junction.Id))
                return $"Signal {signal.Id}: turnout {CallOf(junction)} is in local control";
        if ((TimeOver(route) ?? TimeInto(signal)) is { } time)
            return $"Signal {signal.Id}: the track's out to {time.Name}";
        foreach (var (id, seconds) in _running)
            if (Network.Signals.TryGetValue(id, out var other) && RouteOf(other) is { } theirs && theirs.Path.Any(path.Contains))
                return $"Signal {signal.Id}: signal {id}'s running time over that track for {Math.Ceiling(seconds):0} s";
        if (TrafficAgainst(signal, route) is { } holder)
            return $"Signal {signal.Id}: traffic's set against it (signal {holder})";
        if (BlockedOn(route) is { } blocked)
            return $"Signal {signal.Id}: {blocked}";
        if (AcrossDiamond(signal, route) is { } across)
            return $"Signal {signal.Id}: {across}";
        return null;
    }

    /// The track and time a route runs into, if it does.
    private TrackTime? TimeOver(SignalRoute route)
    {
        if (_timeOn.Count > 0)
            foreach (var segment in route.Path)
                if (TrackTimeOn(segment.Id) is { } time)
                    return time;
        return null;
    }

    /// The track and time anywhere in the stretch a signal clears into (TrafficOf), if there's any.
    private TrackTime? TimeInto(TrackSignal signal)
    {
        if (_timeOn.Count == 0)
            return null;
        var circuits = TrafficOf(signal).Circuits;
        foreach (var (segment, id) in _timeOn)
            if (Network.Segments.TryGetValue(segment, out var on) && circuits.Contains(Network.CircuitOf(on).Key))
                return _trackTimes.GetValueOrDefault(id);
        return null;
    }

    // --- Diamonds. ---

    /// Each diamond's crossing as the segments it crosses have it: for each segment, the diamonds on it, the one it's crossed by there,
    /// how far along it the crossing is (metres from its From) and how far either way of it a train fouls the other track; kept till the
    /// track changes.
    private readonly Dictionary<int, List<(TrackJunction Diamond, int Other, double At, double Fouls)>> _diamonds = [];
    private int _diamondsAt = -1, _handThrownAt = -1;

    // --- Hand-thrown switches. ---

    /// The switches thrown by hand out on the line (turnouts and crossovers whose circuit no control point signal governs into: not a
    /// control point's) with the circuited track they're on, kept till the track changes. One lined reverse shunts its circuits, as a
    /// main track hand-thrown switch is wired in: the signals over it see the block occupied.
    private readonly List<(TrackJunction Switch, List<int> Circuits)> _handThrown = [];

    /// The turnouts at control points, found with them.
    private readonly HashSet<int> _atControlPoints = [];

    private List<(TrackJunction Switch, List<int> Circuits)> HandThrown()
    {
        if (_handThrownAt == Network.Version)
            return _handThrown;
        _handThrown.Clear();
        _atControlPoints.Clear();
        _controlPointIn.Clear();
        _handThrownAt = Network.Version;
        var governed = new HashSet<int>();
        foreach (var signal in Network.Signals.Values)
            if (signal.Kind == SignalKind.Controlled && Network.FacingSegment(signal) is { } onto)
                governed.Add(Network.CircuitOf(onto).Key);
        foreach (var junction in Network.Junctions.Values)
        {
            if (junction.Kind == JunctionKind.Diamond)
                continue;
            var circuits = junction.Legs.Where(Network.Segments.ContainsKey).Select(id => Network.CircuitOf(Network.Segments[id]))
                .Where(c => !c.Dark).Select(c => c.Key).Distinct().ToList();
            if (circuits.Exists(governed.Contains))
            {
                _atControlPoints.Add(junction.Id);
                foreach (var circuit in circuits.Where(governed.Contains))
                    _controlPointIn.TryAdd(circuit, junction.Id);
            }
            else if (circuits.Count > 0 && junction.Kind != JunctionKind.Wye)
                _handThrown.Add((junction, circuits));
        }

        return _handThrown;
    }

    /// The diamond held against the other track a while after a signal across it was put back with a train coming: the segment it's
    /// held for (the TimeLocking's in _timeLocked, by the diamond's id).
    private readonly Dictionary<int, int> _diamondHeldFor = [];

    private List<(TrackJunction Diamond, int Other, double At, double Fouls)>? DiamondsOn(TrackSegment segment)
    {
        if (_diamondsAt != Network.Version)
        {
            _diamonds.Clear();
            _diamondsAt = Network.Version;
            foreach (var junction in Network.Junctions.Values)
            {
                if (junction.Kind != JunctionKind.Diamond || junction.Crossing.Length != 2)
                    continue;
                var fouls = TrackNetwork.DiamondFouls(junction);
                for (var k = 0; k < 2; k++)
                    if (Network.Segments.TryGetValue(junction.Crossing[k], out var on))
                    {
                        if (!_diamonds.TryGetValue(on.Id, out var list))
                            _diamonds[on.Id] = list = [];
                        list.Add((junction, junction.Crossing[1 - k], on.Part.NearestShare(junction.At) * on.Part.Length, fouls));
                    }
            }
        }

        return _diamonds.GetValueOrDefault(segment.Id);
    }

    /// Why a route can't be had across a diamond (none, it can): a signal cleared across it on the other track, or the diamond held
    /// against this track a while after one was put back with a train coming.
    private string? AcrossDiamond(TrackSignal signal, SignalRoute route)
    {
        foreach (var segment in route.Path)
        {
            if (DiamondsOn(segment) is not { } diamonds)
                continue;
            foreach (var (diamond, other, _, _) in diamonds)
            {
                if (_timeLocked.TryGetValue(diamond.Id, out var left) && left > 0.0 && _diamondHeldFor.TryGetValue(diamond.Id, out var held) && held != segment.Id)
                    return $"diamond {diamond.Id}'s time locked for {Math.Ceiling(left):0} s";
                foreach (var id in Cleared())
                    if (id != signal.Id && Network.Signals.TryGetValue(id, out var theirs) && RouteOf(theirs) is { } crossing &&
                        crossing.Path.Exists(s => s.Id == other))
                        return $"signal {id}'s cleared across diamond {diamond.Id}";
            }
        }

        return null;
    }

    /// The controlled signals the dispatcher has cleared (every one, where they stand cleared till set: the editor's).
    private IEnumerable<int> Cleared() => Unset == SignalControl.Stop
        ? _controls.Where(c => c.Value != SignalControl.Stop).Select(c => c.Key)
        : Network.Signals.Values.Where(s => s.Kind == SignalKind.Controlled && ControlOf(s.Id) != SignalControl.Stop).Select(s => s.Id);

    /// The controlled signal holding the traffic on track a signal's route runs into, facing against it, if one is. (Not in its own
    /// switches' circuits: route locking keeps those, and a route out of the control point crosses the stretch another took the traffic
    /// on from it. One leading on to the stretch's own signals is going its way, as a train following out of a siding: not against it.)
    private int? TrafficAgainst(TrackSignal signal, SignalRoute route)
    {
        foreach (var holder in _traffic)
            if (holder != signal.Id && Network.Signals.TryGetValue(holder, out var other) && TrafficOf(other) is var held
                && !held.Signals.Contains(signal.Id) && !(route.Next is { } next && held.Signals.Contains(next.Id))
                && route.Path.Any(s => !OnSwitch(route, s) && held.Circuits.Contains(Network.CircuitOf(s).Key)))
                return holder;
        return null;
    }

    private void Change(int signalId, SignalControl control)
    {
        if (control == Unset)
            _controls.Remove(signalId);
        else
            _controls[signalId] = control;
        _changes++;
    }

    /// Why the dispatcher can't throw a turnout now (none, they can): it's in local control, a train on it, a signal cleared over it with a train coming, or held after one
    /// was put back.
    public string? Locked(TrackJunction junction)
    {
        if (_unlocked.Contains(junction.Id))
            return $"Cannot throw turnout {CallOf(junction)} as it is in local control!";
        foreach (var leg in LegsOf(junction))
            if (Trained(Network.CircuitOf(leg)))
                return "A train's on that switch";
        if (_timeLocked.TryGetValue(junction.Id, out var left) && left > 0.0)
            return $"That switch is time locked for {Math.Ceiling(left):0} s";
        if (_blockedSwitches.Contains(junction.Id))
            return "That switch is blocked";
        foreach (var id in Cleared())
            if (Network.Signals.TryGetValue(id, out var signal) && RouteOf(signal) is { } route && route.Switches.Exists(s => s.Junction.Id == junction.Id) &&
                !Shown(signal).CantShow)
                return $"Signal {signal.Id}'s cleared over that switch";
        return JustThrew(junction);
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
            if (segment != onto && Trained(Network.CircuitOf(segment)))
                return true;
        return false;
    }

    // --- The host's step. ---

    /// The host's step: every LookEvery seconds, the circuits the trains occupy found; a signal cleared once (Proceed) put back once a
    /// train's passed it; traffic taken and let go; time locks run down.
    public void Step(double seconds, IReadOnlyList<Train> trains)
    {
        foreach (var locks in (ReadOnlySpan<Dictionary<int, double>>)[_timeLocked, _trafficLocked, _running, _thrown])
        {
            if (locks.Count == 0)
                continue;
            _ids.Clear();
            _ids.AddRange(locks.Keys);
            foreach (var id in _ids)
                if ((locks[id] -= seconds) <= 0.0)
                {
                    locks.Remove(id);
                    _changes++;
                }
        }

        foreach (var id in _trackTimes.Keys)
            _timeLeft[id] = TimeLeft(id) - seconds;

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
            {
                Change(id, SignalControl.Stop);
                _passed.Add(id);
            }

        CountFleeted(trains);
        TakeTraffic(trains);
        NoticeOs(trains);
    }

    /// Each train onto the track just past a signal fleeted for so many counted; its last one's, put back to stop.
    private void CountFleeted(IReadOnlyList<Train> trains)
    {
        if (_fleetFor.Count == 0)
            return;
        _ids.Clear();
        _ids.AddRange(_fleetFor.Keys);
        foreach (var id in _ids)
        {
            if (!Network.Signals.TryGetValue(id, out var signal) || Network.FacingSegment(signal) is not { } onto)
                continue;
            var over = false;
            foreach (var train in trains)
                foreach (var leg in train.Path.Legs)
                    over |= leg.Segment.Id == onto.Id;
            var entered = over && _fleetOver.TryGetValue(id, out var was) && !was;
            _fleetOver[id] = over;
            if (!entered)
                continue;
            if (--_fleetFor[id] > 0)
            {
                _changes++;
                continue;
            }

            _fleetFor.Remove(id);
            _fleetOver.Remove(id);
            Change(id, SignalControl.Stop);
            _passed.Add(id);
        }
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
                if (b <= a)
                    continue;
                if (Network.CircuitOf(legs[i].Segment) is { Dark: false } circuit)
                    occupied.Add(circuit.Key);
                // (Over a diamond, within its fouling either way of the crossing: the other track's circuit too.)
                if (DiamondsOn(legs[i].Segment) is { } diamonds)
                {
                    var length = legs[i].Segment.Part.Length;
                    var (lo, hi) = legs[i].Forward ? (a, b) : (length - b, length - a);
                    foreach (var (_, other, at, fouls) in diamonds)
                        if (hi > at - fouls && lo < at + fouls && Network.Segments.TryGetValue(other, out var crossed) &&
                            Network.CircuitOf(crossed) is { Dark: false } across)
                            occupied.Add(across.Key);
                }
            }
        }

        if (Fouling is { } fouling)
            foreach (var at in fouling())
                foreach (var segment in Network.SegmentsNear(at, FoulingReach))
                    if (Network.CircuitOf(segment) is { Dark: false } circuit)
                        occupied.Add(circuit.Key);

        _trained.Clear();
        _trained.UnionWith(occupied);
        foreach (var id in _blockedSegments)
            if (Network.Segments.TryGetValue(id, out var blocked) && Network.CircuitOf(blocked) is { Dark: false } circuit)
                occupied.Add(circuit.Key);
        foreach (var (bridge, tile) in railway.Bridges.Open)
            foreach (var segment in Network.SegmentsNear(tile))
                if (segment.Building == bridge && Network.CircuitOf(segment) is { Dark: false } circuit)
                    occupied.Add(circuit.Key);
        foreach (var (handThrown, circuits) in HandThrown())
            if (railway.SetOf(handThrown) != 0)
                occupied.UnionWith(circuits);
        // (A derail on its rail, wired in as a hand-thrown switch is.)
        if (railway.Derails.Any)
            foreach (var segment in railway.Derails.Guarded())
                if (Network.CircuitOf(segment) is { Dark: false } circuit)
                    occupied.Add(circuit.Key);

        if (!occupied.SetEquals(_occupied))
        {
            (_occupied, _spare) = (occupied, _occupied);
            _changes++;
        }
    }

    /// Traffic on single track: each controlled signal the dispatcher's cleared (lined) into a stretch signalled both ways takes it, the
    /// moment it's cleared, near a train or not; one that holds it lets it go once it's back at stop, no train's in the stretch and its
    /// time lock's run out. Looked at: the signals cleared, those holding traffic, and the controlled signals round the trains.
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
        foreach (var (id, control) in _controls)
            if (control != SignalControl.Stop)
                near.Add(id);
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
                Let(id);
            else
                TakeTraffic(signal);
        }
    }

    /// One controlled signal's traffic taken (cleared and lined into a stretch signalled the other way too) or let go.
    private void TakeTraffic(TrackSignal signal)
    {
        var id = signal.Id;
        var cleared = ControlOf(id) != SignalControl.Stop && RouteOf(signal) is not null;
        if (_traffic.Contains(id))
        {
            if (!cleared && !_trafficLocked.ContainsKey(id) && !TrafficOf(signal).Circuits.Overlaps(_occupied))
                Let(id);
        }
        else if (cleared && Opposing(signal).Count > 0)
        {
            // (It clears into track others are signalled into: it takes the traffic, on that stretch as it's lined now.)
            _stretches.Remove(id);
            _held.Remove(id);
            _traffic.Add(id);
            TrafficOf(signal);
            _changes++;
        }
    }

    private void Let(int id)
    {
        if (_traffic.Remove(id))
            _changes++;
        _stretches.Remove(id);
        _held.Remove(id);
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

    /// Whether a segment's in the circuit of one of a route's switches (its control point's track).
    private bool OnSwitch(SignalRoute route, TrackSegment segment)
    {
        var key = Network.CircuitOf(segment).Key;
        foreach (var (junction, _) in route.Switches)
            foreach (var leg in junction.Legs)
                if (Network.Segments.TryGetValue(leg, out var on) && Network.CircuitOf(on).Key == key)
                    return true;
        return false;
    }

    private TrackCircuit? CircuitByKey(int key) => Network.Segments.TryGetValue(key, out var segment) ? Network.CircuitOf(segment) : null;

    /// The stretch a controlled signal clears into: the circuits of its route lined and on through each automatic signal the same way
    /// (each one's route lined), to the next controlled signal or the end of the track; and the signals that way in it. One holding the
    /// traffic: the stretch it took it on.
    private (HashSet<int> Circuits, HashSet<int> Signals) TrafficOf(TrackSignal signal)
    {
        if (_held.TryGetValue(signal.Id, out var held))
            return held;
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

        if (_traffic.Contains(signal.Id))
            _held[signal.Id] = (circuits, signals);
        return _stretches[signal.Id] = (circuits, signals);
    }

    /// The traffic a host's snapshot says its control points hold, and how the dispatcher has its controlled signals, taken in.
    public void Take(IReadOnlyList<(int Signal, SignalControl Control)> controls, IReadOnlyList<int> traffic, IReadOnlyList<int>? blockedSegments = null,
        IReadOnlyList<int>? blockedSwitches = null, IReadOnlyList<int>? blockedSignals = null, IReadOnlyList<(int Signal, double Left)>? running = null,
        IReadOnlyList<(int Signal, int Left)>? fleetFor = null, IReadOnlyList<int>? unlocked = null, IReadOnlyList<(TrackTime Time, double Left)>? times = null,
        IReadOnlyList<(int Junction, double Left)>? thrown = null)
    {
        if (thrown is not null)
        {
            _thrown.Clear();
            foreach (var (junction, left) in thrown)
                _thrown[junction] = left;
        }

        if (unlocked is not null && !_unlocked.SetEquals(unlocked))
        {
            _unlocked.Clear();
            _unlocked.UnionWith(unlocked);
            _changes++;
        }

        if (times is not null)
        {
            if (_trackTimes.Count != times.Count || !times.All(t => _trackTimes.TryGetValue(t.Time.Id, out var had) && had.Given == t.Time.Given && had.Segments.SequenceEqual(t.Time.Segments)))
            {
                _trackTimes.Clear();
                _timeOn.Clear();
                foreach (var (time, _) in times)
                {
                    _trackTimes[time.Id] = time;
                    foreach (var segment in time.Segments)
                        _timeOn[segment] = time.Id;
                }

                _changes++;
            }

            _timeLeft.Clear();
            foreach (var (time, left) in times)
                _timeLeft[time.Id] = left;
        }

        if (blockedSignals is not null && !_blockedSignals.SetEquals(blockedSignals))
        {
            _blockedSignals.Clear();
            _blockedSignals.UnionWith(blockedSignals);
            _changes++;
        }

        if (running is not null)
        {
            if (_running.Count != running.Count || !running.All(x => _running.ContainsKey(x.Signal)))
                _changes++;
            _running.Clear();
            foreach (var (signal, left) in running)
                _running[signal] = left;
        }

        if (fleetFor is not null)
        {
            _fleetFor.Clear();
            foreach (var (signal, left) in fleetFor)
                _fleetFor[signal] = left;
        }

        if (blockedSegments is not null && blockedSwitches is not null && (!_blockedSegments.SetEquals(blockedSegments) || !_blockedSwitches.SetEquals(blockedSwitches)))
        {
            _blockedSegments.Clear();
            _blockedSegments.UnionWith(blockedSegments);
            _blockedSwitches.Clear();
            _blockedSwitches.UnionWith(blockedSwitches);
            _changes++;
        }

        var changed = !(_controls.Count == controls.Count && controls.All(c => _controls.TryGetValue(c.Signal, out var was) && was == c.Control))
                      || !_traffic.SetEquals(traffic);
        if (!changed)
            return;
        _controls.Clear();
        foreach (var (signal, control) in controls)
            if (control != Unset && Enum.IsDefined(control))
                _controls[signal] = control;
        _traffic.Clear();
        _traffic.UnionWith(traffic);
        _stretches.Clear();
        _held.Clear();
        _changes++;
    }

    // --- What a signal shows. ---

    /// What a signal shows, as SignalMeshes lights it.
    public SignalShow Show(TrackSignal signal)
    {
        if (!Lit(signal))
            return SignalShow.Dark(signal.Heads);
        var shown = Shown(signal);
        return shown.Display is { } display
            ? new SignalShow(string.Join(' ', display.Lamps), display.Orbit ?? "")
            : SignalShow.Stop(signal.Heads);
    }

    /// Whether a signal's lit: a control point's always; an automatic (approach lit) with a train in the circuit coming to it; every one in
    /// the editor (where they stand cleared till set).
    public bool Lit(TrackSignal signal) => Unset != SignalControl.Stop || signal.Kind == SignalKind.Controlled || Approached(signal);

    /// The routes a signal can clear (TrackNetwork.RoutesOf), kept till the track changes, or a tile round the signal or its routes is
    /// read in or let go (TrackCache: then only those).
    public List<SignalRoute> RoutesOf(TrackSignal signal)
    {
        if (_routesAt != Network.EditVersion)
        {
            _stretches.Clear();
            _routesAt = Network.EditVersion;
        }

        _routes ??= new TrackCache<int, List<SignalRoute>>(Network);
        if (_routes.TryGetValue(signal.Id, out var routes))
            return routes;
        var stamp = _routes.Stamp;
        routes = Network.RoutesOf(signal);
        _routes.Set(signal.Id, routes, RouteTiles(signal, routes), stamp);
        return routes;
    }

    /// The tiles a signal's routes are worked out from: its own, and those of the track and switches on them and the signals they end at.
    private static IEnumerable<Tile> RouteTiles(TrackSignal signal, List<SignalRoute> routes)
    {
        yield return signal.Tile;
        foreach (var route in routes)
        {
            foreach (var segment in route.Path)
                yield return segment.Tile;
            foreach (var (junction, _) in route.Switches)
                yield return junction.Tile;
            if (route.Next is { } next)
                yield return next.Tile;
        }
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
        if (TrafficAgainst(signal, route) is { } holder)
            return AtStop($"Traffic's against it (signal {holder})", route);

        if (TimeOver(route) is { } out_)
            return Choose(signal, rules, HereIndication.Stop, route, double.PositiveInfinity, null, $"The track's out to {out_.Name}");
        var speed = RouteSpeed(route);
        var occupied = route.Path.Select(Network.CircuitOf).Any(Occupied);
        if (control == SignalControl.CallOn)
            return Choose(signal, rules, HereIndication.Restricted, route, speed, null, "");
        if (occupied)
            return AtStop(railway.Bridges.AnyOpen && route.Path.Select(Network.CircuitOf).Any(Open) ? "The bridge is open" : "A train's in the block", route);
        // (Across a diamond the other track has: held at stop, as the plant locks it.)
        if (Unset == SignalControl.Stop && AcrossDiamond(signal, route) is { } across)
            return AtStop(char.ToUpperInvariant(across[0]) + across[1..], route);
        if (Network.EndsAtTrackEnd(signal, route))
            return Choose(signal, rules, HereIndication.Restricted, route, speed, null, "The track ends ahead");
        if (route.IntoDark)
            return Choose(signal, rules, HereIndication.Restricted, route, speed, null, "Into dark track (a yard's)");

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
        var four = signal.Aspects >= 4 || route?.Next is { Aspects: >= 4 };
        (SignalAspect Aspect, AspectDisplay Display, double Score)? best = null;
        foreach (var aspect in rules.Aspects)
        {
            if (aspect.Purpose.Length > 0 || !Admits(aspect, rules, most, speed, next, four) || Display(aspect, signal, lenses) is not { } display)
                continue;
            var score = HereScore(aspect, rules) * 1000.0 + NextScore(aspect, rules);
            if (best is null || score > best.Value.Score)
                best = (aspect, display, score);
        }

        // (None its heads can show: at stop, saying what it can't show, and so not holding its route's switches.)
        var cantShow = false;
        if (best is null)
        {
            if (most is not (HereIndication.Stop or HereIndication.StopProceed) &&
                rules.Aspects.FirstOrDefault(a => a.Purpose.Length == 0 && Admits(a, rules, most, speed, next, four)) is { } wanted)
            {
                why = $"Its heads can't show {wanted.Name} ({why})";
                cantShow = true;
            }

            foreach (var aspect in rules.Aspects)
                if (aspect.Purpose.Length == 0 && aspect.Here is HereIndication.Stop or HereIndication.StopProceed && Display(aspect, signal, lenses) is { } display)
                {
                    best = (aspect, display, 0.0);
                    break;
                }
        }

        var here = best?.Aspect.Here ?? HereIndication.Stop;
        var clear = here is HereIndication.Stop or HereIndication.StopProceed or HereIndication.Restricted ? 0
            : 1 + (next is { Proceeding: true, Here: not HereIndication.Restricted } ? Math.Min(next.Clear, 3) : 0);
        return new SignalShown(rules, best?.Aspect, best?.Display, route, here, speed, clear, why, cantShow);
    }

    /// Whether an aspect says no more than is so: its Here within the most the signal may give, and its Next within what the next signal
    /// gives (none: the track ends, or the route's not followed so far: at stop).
    private static bool Admits(SignalAspect aspect, RuleSet rules, HereIndication most, double speed, SignalShown? next, bool four)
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
            // (Stop at the second signal: the next at track speed through it, only its own Next short of Normal.)
            NextIndication.Second => proceeding && !restricted && double.IsPositiveInfinity(next!.RouteSpeed),
            NextIndication.Normal => proceeding && !restricted && double.IsPositiveInfinity(next!.RouteSpeed) && (!four || next.Clear >= 2),
            NextIndication.Limited or NextIndication.Medium or NextIndication.Slow => proceeding && !restricted && nextSpeed >= rules.SpeedOf(aspect.Next.ToString()),
            NextIndication.Diverging or NextIndication.Speed => proceeding && !restricted && nextSpeed >= (aspect.NextSpeed ?? 0.0),
            _ => false,
        };
    }

    /// The fewest heads of a type (one to three) that show any of a rule set's aspects that are so (none: one): Advance Approach's,
    /// Restricting's... for a signal to be given as many as the aspects it'll need take.
    public static int HeadsToShow(RuleSet rules, SignalType type, Func<SignalAspect, bool> which)
    {
        for (var n = 1; n <= 3; n++)
            if (CanShow(rules, [.. Enumerable.Repeat(type, n)], which))
                return n;
        return 1;
    }

    /// Whether heads (an automatic's, as they're drawn; a dwarf's, a controlled signal's) show any of a rule set's aspects that are so.
    public static bool CanShow(RuleSet rules, SignalType[] heads, Func<SignalAspect, bool> which, bool dwarf = false)
    {
        // (A dwarf's as a controlled signal's: a dwarf's never an automatic.)
        var probe = new TrackSignal { Heads = heads, Kind = dwarf ? SignalKind.Controlled : SignalKind.Automatic };
        var lenses = SignalMeshes.LensesOf(heads);
        return rules.Aspects.Any(a => a.Purpose.Length == 0 && which(a) && Display(a, probe, lenses) is not null);
    }

    /// The aspects a signal's routes call for that its heads can't show (none: it shows all of them): Restricting, where a route runs
    /// to the end of the track or into dark track; Advance Approach, where it or the next signal's four-aspect; for a diverging route,
    /// an aspect for its speed. Each by its rule set's name, and why.
    public List<string> CantShow(TrackSignal signal)
    {
        var gaps = new List<string>();
        var rules = RulesOf(signal);
        var lenses = SignalMeshes.LensesOf(signal.Heads);
        var routes = RoutesOf(signal);
        void Need(Func<SignalAspect, bool> which, string why)
        {
            var wanted = rules.Aspects.Where(a => a.Purpose.Length == 0 && which(a)).ToList();
            if (wanted.Count > 0 && !wanted.Exists(a => Display(a, signal, lenses) is not null))
                gaps.Add($"{wanted[0].Name} ({why})");
        }

        if (routes.Exists(r => r.IntoDark || Network.EndsAtTrackEnd(signal, r)))
            Need(a => a.Here == HereIndication.Restricted, routes.Exists(r => r.IntoDark) ? "into dark track" : "the track ends");
        if (signal.Aspects >= 4 || routes.Exists(r => r.Next is { Aspects: >= 4 }))
            Need(a => a.Here == HereIndication.Normal && a.Next == NextIndication.Second, "four-aspect");
        foreach (var speed in routes.Select(RouteSpeed).Where(double.IsFinite).Distinct())
            Need(a => a.Here switch
            {
                HereIndication.Limited or HereIndication.Medium or HereIndication.Slow => speed >= rules.SpeedOf(a.Here.ToString()),
                HereIndication.Diverging => speed >= (a.HereSpeed ?? 0.0),
                _ => false,
            }, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"diverging, {speed:0} mph"));
        return gaps;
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
