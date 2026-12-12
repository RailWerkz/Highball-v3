using Highball.Sim;
using Highball.World;

namespace Highball.Screens;

/// What a target ahead is: a lower speed limit, restricted speed, a signal at stop, a switch, the end of its authority, a work zone, or
/// an order not acknowledged.
public enum TargetKind { Speed, Restricted, Stop, Switch, Authority, WorkZone, Directive }

/// The signals and switches along the way (Interlocking.Shown), as its PTC goes by them: a signal at stop, a place to stop short of; one
/// at Stop and Proceed the same, till the train's stopped for it, then restricted speed past it; Restricting, restricted speed to the
/// next signal; one clear over a diverging route, its speed through the turnouts, till the whole train's through. What a signal showed
/// is kept as the train passes it (it drops behind it), and goes on holding. A switch that isn't a control point's, lined against the
/// train, a place to stop short of; lined off the main, one too till its crew say it's right. Track and time the train has is its own:
/// the signals into it aren't gone by, and where it ends is a place to stop short of (unless a signal there's cleared out of it).
public sealed partial class Ptc
{
    /// A signal by the way: how far from the cab, whether it's for trains going the way it looks, its id, whether it's a control point's
    /// or the blocks', the side of its track it stands (looking the way it governs), and what it shows.
    public readonly record struct SignalMark(double Distance, bool Ours, int Id, SignalKind Kind, Hand Side, HereIndication Here);

    /// A place to stop at: how far from the cab, what for, and the signal's or the switch's id.
    public readonly record struct StopAt(double Distance, TargetKind Kind, int Id);

    /// How far short of a signal or switch it stops the train (metres).
    public const double StopShort = 10.0;

    /// How far from a switch, or the block's end backing up, it asks about it, and how close to a Stop and Proceed signal a stop's for it
    /// (metres: 2000 feet).
    private const double AskWithin = 609.6;

    /// A stretch of the way held to a speed (mph): from and to (metres from the cab), whether it's restricted speed, and how far past
    /// its end it's held (the train's length, or nothing).
    private readonly record struct Keep(double Start, double End, double Mph, bool Restricted, double Tail);

    /// What it makes of a signal: to stop for, restricted speed past it, or clear; the most over its turnouts (mph), and those set
    /// reverse.
    private enum Reading { Stop, Slow, Clear }

    private readonly record struct Sign(Reading Reading, double Mph, HashSet<int> Turnouts);

    /// What it remembers of the signals: those ahead as last read; the speeds of those passed, till the train's through their turnouts;
    /// the block the train's in (its signal, and whether it's at restricted speed in it); the Stop and Proceed signal it's stopped for;
    /// the switches ahead its crew say are right, as they're set.
    private sealed class Memory
    {
        public Dictionary<int, Sign> Ahead = [];
        public readonly Dictionary<int, Sign> Passed = [];
        public (int Id, bool Slow)? Block;
        public int StoppedFor = -1;
        public readonly HashSet<(int Switch, int Set)> Right = [];
    }

    private Memory _memory = new();

    /// Whether a signal at stop's been passed, not yet braked for.
    private bool _overrun;

    /// Whether the train's going back (its reverser back, or rolling so), and the signal backing up past it has permission for.
    private bool _reversing;
    private int _reverseOk = -1;

    /// The switch its crew said isn't right (its id), not to be asked of again.
    private int _notRight = -1;

    /// What the way's signals and switches come to.
    private sealed record Seen(List<SignalMark> Marks, List<Keep> Holds, List<StopAt> Stops, List<(double Start, double End)> Slow, (double Distance, int Id)? Fence);

    /// The signals and switches along the way (its path from behind the cab on, each leg the way it looks), the train on it from rear to
    /// front; what the PTC remembers of them (none: nothing), brought up to date.
    private static Seen See(Railway railway, Interlocking signals, List<(Leg Leg, double Start, double End)> path, double rear, double front, int train, Ptc? on)
    {
        var seen = new Seen([], [], [], [], null);
        if (path.Count == 0)
            return seen;
        var network = railway.Network;
        var memory = on?._memory ?? new Memory();
        var (first, last) = (path[0].Start, path[^1].End);

        bool Held(Leg leg) => signals.TrackTimeOn(leg.Segment.Id)?.Train == train;
        var ours = new List<(TrackSignal Signal, double At)>();
        var switches = new List<(int Id, int Set)>();
        for (var i = 0; i + 1 < path.Count; i++)
        {
            var (a, b) = (path[i], path[i + 1]);
            var node = a.Leg.End;
            if (a.Leg.Segment == b.Leg.Segment || node.Id != b.Leg.Start.Id)
                continue;
            var at = a.End;
            foreach (var signal in network.SignalsAt(node))
                if (network.FacingSegment(signal) is { } onto && (onto == b.Leg.Segment || onto == a.Leg.Segment))
                {
                    seen.Marks.Add(new SignalMark(at, onto == b.Leg.Segment, signal.Id, signal.Kind, signal.Side, signals.Shown(signal).Here));
                    if (onto == b.Leg.Segment ? Held(b.Leg) : Held(a.Leg))
                        continue;
                    if (onto == b.Leg.Segment)
                        ours.Add((signal, at));
                    else if (at < rear && on is { _reversing: true } && signal.Id != on._reverseOk)
                        seen = seen with { Fence = (at, signal.Id) };
                }

            // (Where its track and time ends: ahead, or backing up.)
            if (at > front && Held(a.Leg) && !Held(b.Leg) && !network.SignalsAt(node).Any(s => network.FacingSegment(s) == b.Leg.Segment && s.Kind == SignalKind.Controlled && signals.Shown(s).Proceeding))
                seen.Stops.Add(new StopAt(at - StopShort - 0.01, TargetKind.Authority, -1));
            if (at < rear && on is { _reversing: true } && Held(b.Leg) && !Held(a.Leg))
                seen = seen with { Fence = (at, AuthorityFence) };

            // (A switch out on the line.)
            if (at <= front || a.Leg.Segment.TrackType is not ("Main" or "Siding")
                || network.JunctionAt(node) is not { Kind: JunctionKind.Turnout or JunctionKind.Crossover } junction || signals.AtControlPoint(junction))
                continue;
            var set = railway.SetOf(junction);
            var against = railway.Branches(b.Leg.Reversed).Count == 2 && railway.Onward(b.Leg.Reversed, look: true)?.Segment != a.Leg.Segment;
            var off = a.Leg.Segment.TrackType == "Main" && set != 0 && railway.Branches(a.Leg).Count == 2;
            if (off)
                switches.Add((junction.Id, set));
            if (against || off && !memory.Right.Contains((junction.Id, set)))
                seen.Stops.Add(new StopAt(at - StopShort, TargetKind.Switch, junction.Id));
        }

        memory.Right.IntersectWith(switches);

        // (The signals passed since they were last read ahead: as they were then.)
        var passed = ours.FindAll(s => s.At <= front);
        foreach (var (signal, _) in passed)
            if (memory.Ahead.Remove(signal.Id, out var was))
            {
                memory.Block = (signal.Id, was.Reading != Reading.Clear);
                if (was.Reading == Reading.Stop && on is not null)
                    on._overrun = true;
                if (was.Reading == Reading.Clear && double.IsFinite(was.Mph))
                    memory.Passed[signal.Id] = was;
            }

        if (passed.Count > 0 && memory.Block?.Id != passed[^1].Signal.Id)
            memory.Block = null;

        // The far end of the turnouts of a route past a place.
        double Through(double from, HashSet<int> turnouts)
        {
            var end = from;
            foreach (var (leg, start, to) in path)
                if (start >= from - 0.01 && (network.JunctionOfLeg(leg.Segment) is { } of && turnouts.Contains(of.Id)
                    || network.JunctionAt(leg.End) is { } points && turnouts.Contains(points.Id)))
                    end = to;
            return end;
        }

        // (Those ahead.)
        var ahead = ours.FindAll(s => s.At > front);
        var reads = new List<(double At, int Id, Sign Sign)>();
        for (var k = 0; k < ahead.Count; k++)
        {
            var (signal, at) = ahead[k];
            var shown = signals.Shown(signal);
            if (k == 0 && on is not null && shown.Here == HereIndication.StopProceed && on._v < Moving && at - front <= AskWithin)
                memory.StoppedFor = signal.Id;
            var reading = shown.Here switch
            {
                HereIndication.Stop => Reading.Stop,
                HereIndication.StopProceed => memory.StoppedFor == signal.Id ? Reading.Slow : Reading.Stop,
                HereIndication.Restricted => Reading.Slow,
                _ => Reading.Clear,
            };
            var mph = shown.Route is { } route ? Interlocking.RouteSpeed(route) : double.PositiveInfinity;
            if (double.IsFinite(mph))
                mph = Math.Min(mph, shown.Here switch
                {
                    HereIndication.Limited or HereIndication.Medium or HereIndication.Slow => shown.Rules.SpeedOf(shown.Here.ToString()),
                    HereIndication.Diverging => shown.Aspect?.HereSpeed ?? double.PositiveInfinity,
                    _ => double.PositiveInfinity,
                });
            var sign = new Sign(reading, mph, shown.Route is { } lined
                ? [.. lined.Switches.Where(s => s.Set != 0 && s.Junction.Kind != JunctionKind.Diamond).Select(s => s.Junction.Id)] : []);
            // (Right at it, the train's on the track past it already as the circuits have it: as it was.)
            if (at - front < Train.Margin + 2.0 && memory.Ahead.TryGetValue(signal.Id, out var before))
                sign = before;
            reads.Add((at, signal.Id, sign));
        }

        memory.Ahead = reads.DistinctBy(r => r.Id).ToDictionary(r => r.Id, r => r.Sign);
        if (!memory.Ahead.ContainsKey(memory.StoppedFor))
            memory.StoppedFor = -1;

        var length = front - rear;
        foreach (var id in memory.Passed.Keys.ToList())
            if (passed.FindIndex(p => p.Signal.Id == id) is >= 0 and var k)
            {
                var was = memory.Passed[id];
                seen.Holds.Add(new Keep(passed[k].At, Through(passed[k].At, was.Turnouts), was.Mph, false, length));
            }
            else
                memory.Passed.Remove(id);

        if (memory.Block is { Slow: true })
        {
            var (from, to) = (passed.Count > 0 ? passed[^1].At : first, reads.Count > 0 ? reads[0].At : last);
            seen.Holds.Add(new Keep(from, to, RestrictedMph, true, 0.0));
            seen.Slow.Add((from, to));
        }

        for (var k = 0; k < reads.Count; k++)
        {
            var (at, id, sign) = reads[k];
            if (sign.Reading == Reading.Stop)
            {
                seen.Stops.Add(new StopAt(at - StopShort, TargetKind.Stop, id));
                break;
            }

            if (sign.Reading == Reading.Slow)
            {
                var to = k + 1 < reads.Count ? reads[k + 1].At : last;
                seen.Holds.Add(new Keep(at, to, RestrictedMph, true, 0.0));
                seen.Slow.Add((at, to));
            }

            if (double.IsFinite(sign.Mph))
                seen.Holds.Add(new Keep(at, Through(at, sign.Turnouts), sign.Mph, false, length));
        }

        seen.Stops.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        return seen;
    }

    /// Whether the train's going back, as its controls and its wheels have it.
    private void Way(Train train, TrainControls c)
    {
        var v = train.Velocity[train.LeadUnit] * train.Cars[train.LeadUnit].Facing;
        _reversing = v < -Moving || v < Moving && (c.Reverser < 0 || _reversing && c.Reverser == 0);
        if (!_reversing)
            _reverseOk = -1;
    }

    /// A fence where its track and time ends (its id): not one its crew can have leave to back out past.
    private const int AuthorityFence = -2;

    /// How far it is from backing out of its block (metres: none, it isn't backing up, or nothing's there).
    private double? FenceRoom => _reversing && Last is { Fence: { } fence } look ? look.Rear - fence.Distance - _moved : null;

    /// The switch ahead its crew are to be asked of: lined off the main, and close enough (a minute before it'd be braked for, at least).
    private int? SwitchAsked
    {
        get
        {
            if (Last is not { } look || look.Stops.Find(s => s.Kind == TargetKind.Switch) is not { Kind: TargetKind.Switch } stop)
                return null;
            var room = stop.Distance - look.Front - _moved;
            return room >= -StopShort && room <= Math.Max(AskWithin, Needs(0.0) + _v * 60.0) && Lined(stop.Id) is not null ? stop.Id : null;
        }
    }

    /// How a switch ahead that's lined off the main is set.
    private int? Lined(int id) => _railway is { } railway && Last is { } look
        && look.Ahead.Exists(s => s.Leg.Segment.TrackType == "Main" && railway.Network.JunctionAt(s.Leg.End)?.Id == id && railway.Branches(s.Leg).Count == 2)
        && railway.SetOf(id) is var set and not 0 ? set : null;

    /// What its crew are to be asked of, put up over the map, or taken down as it's no longer so.
    private void Asks()
    {
        var map = State == PtcState.Active;
        var running = Consist is not null && State is PtcState.Active or PtcState.Restricted or PtcState.Disengaged;
        switch (Page)
        {
            case PtcPage.Map or PtcPage.Menu or PtcPage.Consist or PtcPage.Directives when running && NewOrder is not null:
                (Page, _alert) = (PtcPage.Directive, true);
                break;
            case PtcPage.Map or PtcPage.Menu or PtcPage.Consist or PtcPage.Directives when running && NewPermit is not null:
                (Page, _alert) = (PtcPage.Permit, true);
                break;
            case PtcPage.Map when map && ZoneAsked is not null:
                (Page, _alert) = (PtcPage.Zone, true);
                break;
            case PtcPage.Map when (map || State == PtcState.Restricted) && NewSharing is not null:
                Page = PtcPage.Sharing;
                break;
            case PtcPage.Map when map && FenceRoom is <= AskWithin && Last is { Fence.Id: not AuthorityFence }:
                Page = PtcPage.Reverse;
                break;
            case PtcPage.Map when map && !_reversing && SwitchAsked is { } asked && asked != _notRight:
                Page = PtcPage.Switch;
                break;
            case PtcPage.Directive when !running || NewOrder is null:
            case PtcPage.Permit when !running || NewPermit is null:
            case PtcPage.Zone or PtcPage.ZoneConfirm when !map || ZoneAsked is null:
            case PtcPage.Sharing when !(map || State == PtcState.Restricted) || NewSharing is null:
            case PtcPage.Reverse or PtcPage.ReverseConfirm when !map || FenceRoom is null:
            case PtcPage.Switch when !map || _reversing || SwitchAsked is null:
                Page = PtcPage.Map;
                break;
        }

        if (SwitchAsked is null)
            _notRight = -1;
    }
}
