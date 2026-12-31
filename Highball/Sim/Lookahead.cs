using Highball.World;

namespace Highball.Sim;

/// Why an AI train has to stop: a signal at stop, a switch lined against it, a blocked switch or track, track fouled by cars on the
/// track that meets it, cars on its own track, the end of the track, the end of its authority (track and time), a work zone, track
/// ahead not read in, a derail that'd put it off, a shut gate across it, or a men at work sign on it.
public enum StopKind { Signal, Switch, Blocked, Fouled, Cars, EndOfTrack, Authority, WorkZone, Unknown, Derail, Gate, WorkSign }

/// A place an AI train's leading end has to stop at: how far ahead of its leading coupler (metres), why, and the signal's, switch's,
/// segment's, train's or order's id.
public readonly record struct AheadStop(double Distance, StopKind Kind, int Id);

/// A speed its leading end is held to (mph) from one place to another (metres ahead of its leading coupler), and whether it's
/// restricted speed (a signal's).
public readonly record struct AheadLimit(double Start, double End, double Mph, bool Restricted);

/// The track ahead of an AI train's leading end as read: where it has to stop (nearest first), the speeds it's held to, how far ahead
/// it was read (metres, from its leading coupler), and the gap to cars on its own track ahead (none: none within it).
public sealed record Ahead(List<AheadStop> Stops, List<AheadLimit> Limits, double Read, double? Cars)
{
    /// The nearest place it has to stop at (none: none within what's read).
    public AheadStop? First => Stops.Count > 0 ? Stops[0] : null;

    /// The speed its leading end's held to at a place (mph): the lowest of the limits there, else so much.
    public double MphAt(double distance, double otherwise)
    {
        var mph = otherwise;
        foreach (var limit in Limits)
            if (limit.Start <= distance && distance < limit.End)
                mph = Math.Min(mph, limit.Mph);
        return mph;
    }
}

/// What an AI train's crew see ahead of its leading end (the head end going forward, the rear car shoving or backing): the track on as
/// its switches are lined, read again each time it's asked, and what that holds it to. It stops short of:
/// - a signal at stop (one at Stop and Proceed till it's stopped for it, then restricted speed past it);
/// - a switch it'd run through the points of, lined against it;
/// - a blocked switch (short of its fouling point) or blocked track (short of where it starts; not the track it's on);
/// - cars standing on track that meets its own, inside the fouling point;
/// - cars on its own track;
/// - the end of the track;
/// - a derail on its rail that'd put it off;
/// - the end of the track and time it holds, a work zone, the end of its track warrant (dark territory it holds none over);
/// - where the track on isn't read in yet.
/// And it's held to: each segment's speed limit and the line's speed ranges for its class (each held till the whole train's past it),
/// slow orders, yard speed on yard and industry tracks, signals' restricted speed (to the next signal) and the speeds of the routes
/// they clear (till it's through their turnouts). Signals passed are remembered as they were (Memory), as a crew remembers them.
public sealed class Lookahead
{
    /// How far short of a signal, a switch's points or fouling point, the start of blocked track, standing cars or a work zone it stops
    /// (metres), and short of the end of the track.
    public const double StopShort = 10.0, EndShort = 3.0;

    /// Restricted speed on the line, and the most in a yard (mph).
    public const double RestrictedMph = 20.0, YardMph = 10.0;

    /// How close two tracks may come before a car on the one fouls the other (metres: 13 feet, centre to centre).
    public const double Clearance = TrackStretches.Clearance;

    /// How far along a track meeting its own it looks for where the two are clear of each other (metres).
    private const double FoulReach = 120.0;

    /// How close to a Stop and Proceed signal a stop's for it (metres: 2000 feet), and below what it's stopped (metres a second).
    private const double StopProceedWithin = 609.6, Stopped = 0.2;

    /// The most legs it walks.
    private const int MostLegs = 2000;

    private const double Mph = RailWerkz.Core.Settings.Units.MphPerMetrePerSecond;

    /// The track types that are yards' and industries': yard speed on them.
    public static bool YardTrack(TrackSegment segment) => segment.TrackType is "Yard" or "Controlled Yard" or "Industry";

    // --- What it remembers. ---

    /// The way it last read (forward: its head end leading), the signals ahead as last read (each id, and whether it was at restricted
    /// speed, and the speed of the route it cleared and how far that holds past it), the signal it's stopped for at Stop and Proceed,
    /// whether it's in a block at restricted speed, and the speeds of the routes it's passed (mph, and how much further each holds).
    private bool? _forward;
    private Dictionary<int, (double At, bool Slow, double Mph, double Through)> _ahead = [];
    private int _stoppedFor = -1;
    private bool _slowBlock;
    private readonly List<(double Mph, double Left)> _passed = [];

    /// Forgets it all (the train's been taken over, turned, or put somewhere else).
    public void Forget()
    {
        (_forward, _ahead, _stoppedFor, _slowBlock) = (null, [], -1, false);
        _passed.Clear();
    }

    /// A stretch of the walk: the leg, how far along it the stretch starts and ends, and how far from where the walk began its start
    /// and end are.
    private readonly record struct Step(Leg Leg, double From, double To, double Start, double End);

    /// The track ahead of a train's leading end, so far (metres), the way it's to go (forward: its head end leading), read now: every
    /// train there is (for cars on the track), its signals as they're worked; how far it's moved since the last read (metres), and
    /// whether it's stopped.
    public Ahead Read(Railway railway, Interlocking signals, IReadOnlyList<Train> trains, Train train, bool forward, double reach, double moved, bool stopped)
    {
        if (_forward != forward)
            Forget();
        _forward = forward;
        var path = train.Path;
        var (leg, along) = forward ? (path.FrontLeg, path.Front) : (path.RearLeg.Reversed, path.RearLeg.Length - path.Rear);
        // (Distances are from its leading coupler: the path runs Margin past it.)
        var shift = Train.Margin;
        var steps = Walk(railway, leg, along, reach);
        var network = railway.Network;
        var stops = new List<AheadStop>();
        var limits = new List<AheadLimit>();
        var length = Train.LengthOf(train.Cars);
        double D(double walked) => walked + shift;
        var last = steps.Count > 0 ? steps[^1].End : 0.0;

        // (Where the track on ends, or isn't read in.)
        if (last < reach - 0.5 && steps.Count > 0)
        {
            var end = steps[^1];
            var (at, way) = railway.Place(end.Leg, end.To);
            var loaded = network.IsLoaded(Tiles.Under((at.X, at.Z))) && network.IsLoaded(Tiles.Under((at.X + way.X * 50.0, at.Z + way.Z * 50.0)));
            // (At a drawbridge that's open: short of where its parts swing.)
            var bridge = railway.Bridges.AnyOpen ? end.Leg.End.Segments.Find(s => s != end.Leg.Segment && railway.Bridges.Parted(end.Leg.Segment, s)) : null;
            if (bridge is not null && network.MovingOf(bridge) is var (_, model))
                stops.Add(new AheadStop(D(last) - StopShort - model.Swings.Max(s => Math.Max(s.Before, s.After)), StopKind.Blocked, bridge.Id));
            else
                stops.Add(loaded && end.Leg.End.Segments.Count <= 1
                ? new AheadStop(D(last) - EndShort, StopKind.EndOfTrack, end.Leg.Segment.Id)
                : new AheadStop(D(last) - StopShort, StopKind.Unknown, end.Leg.Segment.Id));
        }

        // (Track limits, held till the whole train's past them; yard speed on yard track; slow orders.)
        foreach (var s in steps)
        {
            var (start, end) = (D(s.Start), D(s.End));
            if (s.Leg.Segment.SpeedLimit is { } mph)
                limits.Add(new AheadLimit(start, end + length, mph, false));
            if (YardTrack(s.Leg.Segment))
                limits.Add(new AheadLimit(start, end + length, YardMph, false));
            foreach (var order in signals.OrdersOn(s.Leg.Segment.Id))
                if (order.Kind == OrderKind.Slow)
                    limits.Add(new AheadLimit(start, end + length, order.Mph, false));
                else if (start > 0.0)
                    stops.Add(new AheadStop(start - StopShort, StopKind.WorkZone, order.Id));
            if (start > 0.0 && signals.BlockedSegments.Contains(s.Leg.Segment.Id))
                stops.Add(new AheadStop(start - StopShort, StopKind.Blocked, s.Leg.Segment.Id));
            if (railway.Derails.Any)
                foreach (var derail in railway.Derails.On(s.Leg.Segment))
                {
                    var at = s.Leg.Forward ? derail.Along : s.Leg.Length - derail.Along;
                    if (derail.Forward == s.Leg.Forward && at >= s.From && at <= s.To && railway.Derails.IsOn(derail.Id))
                        stops.Add(new AheadStop(D(s.Start + at - s.From) - StopShort, StopKind.Derail, derail.Id));
                }
            if (railway.Gates.Any)
                foreach (var gate in railway.Gates.On(s.Leg.Segment))
                {
                    var at = s.Leg.Forward ? gate.Along : s.Leg.Length - gate.Along;
                    if (at >= s.From && at <= s.To && railway.Gates.Stands(gate.Fence, gate.Gate) == GateStands.Shut)
                        stops.Add(new AheadStop(D(s.Start + at - s.From) - StopShort, StopKind.Gate, gate.Fence));
                }
            if (railway.WorkSigns.Any)
                foreach (var (sign, far, _) in railway.WorkSigns.On(s.Leg.Segment))
                {
                    var at = s.Leg.Forward ? far : s.Leg.Length - far;
                    if (at >= s.From && at <= s.To && railway.WorkSigns.Stands(sign) == SignStands.Up)
                        stops.Add(new AheadStop(D(s.Start + at - s.From) - StopShort, StopKind.WorkSign, sign));
                }
        }

        var passenger = train.Cars.Any(c => c.Def.Group == VehicleLibrary.Passenger);
        var pieces = steps.Select(s => (s.Leg.Segment, s.Leg.Forward, s.From, D(s.Start), D(s.End))).ToList();
        foreach (var (start, end, mph) in railway.Lines.RangesAlong(pieces, passenger))
            limits.Add(new AheadLimit(start, end + length, mph, false));

        // (Dark territory it holds no warrant over: where it starts.)
        if (signals.Unwarranted(pieces, train.Id) is [var (dark, _), ..])
            stops.Add(new AheadStop(dark - StopShort, StopKind.Authority, -1));

        // (Each node it comes to: the signals there for it, the end of its track and time, the switch.)
        bool Held(Leg l) => signals.TrackTimeOn(l.Segment.Id)?.Train == train.Id;
        var reads = new List<(double At, int Id, SignalShown Shown)>();
        // (Where track it runs onto from the side, a switch trailed, is fouled from: a signal at stop just short of one is stopped for there.)
        var fouls = new List<(double At, double Point)>();
        for (var i = 0; i + 1 < steps.Count; i++)
        {
            var (a, b) = (steps[i], steps[i + 1]);
            var node = a.Leg.End;
            if (a.Leg.Segment == b.Leg.Segment || node.Id != b.Leg.Start.Id)
                continue;
            var at = D(a.End);
            foreach (var signal in network.SignalsAt(node))
                if (network.FacingSegment(signal) == b.Leg.Segment && !Held(b.Leg))
                    reads.Add((at, signal.Id, signals.Shown(signal)));
            if (Held(a.Leg) && !Held(b.Leg) && !network.SignalsAt(node).Any(s => network.FacingSegment(s) == b.Leg.Segment && s.Kind == SignalKind.Controlled && signals.Shown(s).Proceeding))
                stops.Add(new AheadStop(at - StopShort, StopKind.Authority, -1));

            if (network.JunctionAt(node) is not { } junction || junction.Kind == JunctionKind.Diamond)
                continue;
            // (Run through from the route it's set against: a switch lined against it.)
            var against = railway.Branches(b.Leg.Reversed).Count == 2 && railway.Onward(b.Leg.Reversed, look: true)?.Segment != a.Leg.Segment;
            var blocked = signals.BlockedSwitches.Contains(junction.Id);
            // (The other track there: cars on it inside the fouling point foul this.)
            var trailed = railway.Branches(b.Leg.Reversed).Count == 2;
            foreach (var other in node.Segments)
            {
                if (other == a.Leg.Segment || other == b.Leg.Segment)
                    continue;
                var otherLeg = new Leg(other, other.From == node);
                var back = FoulBack(railway, steps, i, otherLeg);
                var point = at - back - StopShort;
                if (trailed)
                    fouls.Add((at, point));
                if (against || blocked)
                {
                    stops.Add(new AheadStop(point, against ? StopKind.Switch : StopKind.Blocked, junction.Id));
                    (against, blocked) = (false, false);
                }

                if (OnFoul(railway, trains, train, steps, i, otherLeg) is { } fouler)
                    stops.Add(new AheadStop(point, StopKind.Fouled, fouler));
            }

            if (against || blocked)
                stops.Add(new AheadStop(at - StopShort, against ? StopKind.Switch : StopKind.Blocked, junction.Id));
        }

        Signals(reads, steps, network, stops, limits, length, moved, stopped);
        for (var k = 0; k < stops.Count; k++)
            if (stops[k].Kind == StopKind.Signal)
                foreach (var (node, point) in fouls)
                    if (node >= stops[k].Distance && node - stops[k].Distance <= FoulReach && point < stops[k].Distance)
                        stops[k] = stops[k] with { Distance = point };

        // (Cars on its own track.)
        double? cars = null;
        foreach (var other in trains)
            if (other != train && FirstOn(other, steps) is { } walked)
            {
                var gap = walked + 2.0 * Train.Margin;
                if (cars is null || gap < cars)
                    cars = gap;
            }

        if (cars is { } nearest)
            stops.Add(new AheadStop(nearest - StopShort, StopKind.Cars, trains.First(t => t != train && FirstOn(t, steps) is { } w && Math.Abs(w + 2.0 * Train.Margin - nearest) < 1e-6).Id));

        // (A stop where it already is or behind it holds it where it is.)
        stops.Sort((x, y) => x.Distance.CompareTo(y.Distance));
        return new Ahead(stops, limits, D(last), cars);
    }

    /// The signals ahead for it, as it makes them out: stop short of one at stop (or Stop and Proceed till it's stopped for it);
    /// restricted speed to the next past one at Restricting (or Stop and Proceed it's stopped for); a route's speed through its
    /// turnouts. Those passed since the last read are remembered as they were.
    private void Signals(List<(double At, int Id, SignalShown Shown)> reads, List<Step> steps, TrackNetwork network, List<AheadStop> stops,
        List<AheadLimit> limits, double length, double moved, bool stopped)
    {
        // (Those passed: gone from ahead.)
        foreach (var (id, was) in _ahead)
            if (!reads.Exists(r => r.Id == id))
            {
                _slowBlock = was.Slow;
                if (double.IsFinite(was.Mph))
                    _passed.Add((was.Mph, Math.Max(was.Through - was.At, 0.0) + length));
                if (_stoppedFor == id)
                    _stoppedFor = -1;
            }

        for (var k = _passed.Count - 1; k >= 0; k--)
        {
            var left = _passed[k].Left - moved;
            if (left <= 0.0)
                _passed.RemoveAt(k);
            else
                _passed[k] = (_passed[k].Mph, left);
        }

        foreach (var (mph, left) in _passed)
            limits.Add(new AheadLimit(double.NegativeInfinity, left, mph, false));
        var first = reads.Count > 0 ? reads[0].At : double.PositiveInfinity;
        if (_slowBlock)
            limits.Add(new AheadLimit(double.NegativeInfinity, first, RestrictedMph, true));

        var now = new Dictionary<int, (double At, bool Slow, double Mph, double Through)>();
        for (var k = 0; k < reads.Count; k++)
        {
            var (at, id, shown) = reads[k];
            if (k == 0 && stopped && shown.Here == HereIndication.StopProceed && at <= StopProceedWithin)
                _stoppedFor = id;
            var stop = shown.Here == HereIndication.Stop || shown.Here == HereIndication.StopProceed && _stoppedFor != id;
            if (stop)
            {
                stops.Add(new AheadStop(at - StopShort, StopKind.Signal, id));
                now[id] = (at, true, double.PositiveInfinity, at);
                break;
            }

            var slow = shown.Here is HereIndication.Restricted or HereIndication.StopProceed;
            var to = k + 1 < reads.Count ? reads[k + 1].At : double.PositiveInfinity;
            if (slow)
                limits.Add(new AheadLimit(at, to, RestrictedMph, true));
            var mph = shown.Route is { } route ? Interlocking.RouteSpeed(route) : double.PositiveInfinity;
            if (double.IsFinite(mph))
                mph = Math.Min(mph, shown.Here switch
                {
                    HereIndication.Limited or HereIndication.Medium or HereIndication.Slow => shown.Rules.SpeedOf(shown.Here.ToString()),
                    HereIndication.Diverging => shown.Aspect?.HereSpeed ?? double.PositiveInfinity,
                    _ => double.PositiveInfinity,
                });
            var through = at;
            if (shown.Route is { } lined && double.IsFinite(mph))
            {
                var turnouts = lined.Switches.Where(s => s.Junction.Kind != JunctionKind.Diamond).Select(s => s.Junction.Id).ToHashSet();
                foreach (var s in steps)
                    if (s.Start + Train.Margin >= at - 0.01 && (network.JunctionOfLeg(s.Leg.Segment) is { } of && turnouts.Contains(of.Id)
                        || network.JunctionAt(s.Leg.End) is { } points && turnouts.Contains(points.Id)))
                        through = s.End + Train.Margin;
                limits.Add(new AheadLimit(at, through + length, mph, false));
            }

            now[id] = (at, slow, mph, through);
        }

        _ahead = now;
    }

    /// How far back from a node along its own way (the walk's step ending there) track meeting it there (a leg off the node) comes
    /// within Clearance of it: where it'd be fouled from.
    private static double FoulBack(Railway railway, List<Step> steps, int index, Leg other)
    {
        var parts = new List<TrackPart>();
        var walked = 0.0;
        for (Leg? l = other; l is { } on && walked < FoulReach; l = railway.Onward(on, look: true))
        {
            parts.Add(on.Segment.Part);
            walked += on.Length;
        }

        var back = 0.0;
        for (var k = index; k >= 0 && back < FoulReach; k--)
        {
            var s = steps[k];
            for (var along = s.To; along >= s.From && back < FoulReach; along -= 0.5, back = steps[index].End - (s.Start + along - s.From))
            {
                var (p, _) = railway.Place(s.Leg, along);
                if (parts.TrueForAll(part => part.DistanceTo((p.X, p.Z)) >= Clearance))
                    return Math.Max(steps[index].End - (s.Start + along - s.From), 0.0);
            }
        }

        return back;
    }

    /// A train (its id) with cars on track meeting its way at a node, inside where they'd foul it: within Clearance of the walk.
    private static int? OnFoul(Railway railway, IReadOnlyList<Train> trains, Train train, List<Step> steps, int index, Leg other)
    {
        var near = new List<TrackPart>();
        for (var k = Math.Max(index - 3, 0); k < Math.Min(index + 4, steps.Count); k++)
            near.Add(steps[k].Leg.Segment.Part);
        var segments = new HashSet<int>();
        var walked = 0.0;
        for (Leg? l = other; l is { } on && walked < FoulReach; l = railway.Onward(on, look: true))
        {
            segments.Add(on.Segment.Id);
            walked += on.Length;
        }

        foreach (var t in trains)
        {
            if (t == train || !t.Path.Legs.Any(l => segments.Contains(l.Segment.Id)))
                continue;
            foreach (var (x, z) in (ReadOnlySpan<(double, double)>)[EndAt(railway, t, true), EndAt(railway, t, false)])
                if (near.Exists(part => part.DistanceTo((x, z)) < Clearance))
                    return t.Id;
        }

        return null;
    }

    /// Where a train's front or rear end is.
    private static (double X, double Z) EndAt(Railway railway, Train t, bool front)
    {
        var (p, _) = front ? railway.Place(t.Path.FrontLeg, t.Path.Front) : railway.Place(t.Path.RearLeg, t.Path.Rear);
        return (p.X, p.Z);
    }

    /// How far along the walk another train's path first is (metres from where it began): none, not on it.
    private static double? FirstOn(Train other, List<Step> steps)
    {
        var legs = other.Path.Legs;
        double? first = null;
        for (var k = 0; k < legs.Count; k++)
        {
            var l = legs[k];
            var (lo, hi) = (k == 0 ? other.Path.Rear : 0.0, k == legs.Count - 1 ? other.Path.Front : l.Length);
            // (As distances along the segment from its own start.)
            var (a, b) = l.Forward ? (lo, hi) : (l.Length - hi, l.Length - lo);
            foreach (var s in steps)
            {
                if (s.Leg.Segment != l.Segment)
                    continue;
                var (from, to) = s.Leg.Forward ? (s.From, s.To) : (l.Length - s.To, l.Length - s.From);
                var (overlapLo, overlapHi) = (Math.Max(a, from), Math.Min(b, to));
                if (overlapLo > overlapHi)
                    continue;
                // (Where along the step, the way it's walked, the overlap's nearest end is.)
                var into = s.Leg.Forward ? overlapLo - s.From : l.Length - overlapHi - s.From;
                var at = s.Start + Math.Max(into, 0.0);
                if (first is null || at < first)
                    first = at;
            }
        }

        return first;
    }

    /// The track on from a place along a leg, so far, as its switches are lined (throwing none), as far as it goes.
    /// How far ahead of a train's leading coupler (metres), the way it's to go, the track as lined passes nearest a place on the map,
    /// within Clearance of it and so far on; none if it doesn't.
    public static double? DistanceTo(Railway railway, Train train, bool forward, (double X, double Z) place, double reach)
    {
        var path = train.Path;
        var (leg, along) = forward ? (path.FrontLeg, path.Front) : (path.RearLeg.Reversed, path.RearLeg.Length - path.Rear);
        var (best, bestAt) = (Clearance * Clearance, (double?)null);
        foreach (var step in Walk(railway, leg, along, reach))
            for (var d = step.From; ; d = Math.Min(d + 1.0, step.To))
            {
                var at = railway.Place(step.Leg, d).At;
                var far = (at.X - place.X) * (at.X - place.X) + (at.Z - place.Z) * (at.Z - place.Z);
                if (far < best)
                    (best, bestAt) = (far, step.Start + (d - step.From) + Train.Margin);
                if (d >= step.To)
                    break;
            }

        return bestAt;
    }

    /// Where a train's way ahead (as lined, from its leading coupler, metres) first runs on dark territory it holds no warrant over, and
    /// the segment there; none within reach.
    internal static (double At, TrackSegment Segment)? DarkAhead(Railway railway, Interlocking signals, Train train, bool forward, double reach)
    {
        var steps = StepsFrom(railway, train, forward, reach);
        var pieces = steps.Select(s => (s.Leg.Segment, s.Leg.Forward, s.From, s.Start + Train.Margin, s.End + Train.Margin)).ToList();
        if (signals.Unwarranted(pieces, train.Id) is not [var (dark, _), ..])
            return null;
        foreach (var s in steps)
            if (dark < s.End + Train.Margin + 0.01)
                return (dark, s.Leg.Segment);
        return null;
    }

    /// How far along a train's way (as lined, from its leading coupler, metres) it passes within so far (Clearance, unless given) of each
    /// of some places on the map: each place's index and its nearest distance; those it doesn't pass left out. Back: the other way from
    /// its leading coupler, over the train itself and on behind it.
    internal static Dictionary<int, double> Along(Railway railway, Train train, bool forward, double reach, IReadOnlyList<(double X, double Z)> places,
        double within = Clearance, bool back = false)
    {
        var found = new Dictionary<int, (double Off, double At)>();
        foreach (var s in StepsFrom(railway, train, forward, reach, back))
        {
            var part = s.Leg.Segment.Part;
            for (var k = 0; k < places.Count; k++)
            {
                var off = part.DistanceTo(places[k]);
                if (off > within || found.TryGetValue(k, out var had) && had.Off <= off)
                    continue;
                var share = part.NearestShare(places[k]);
                var on = (s.Leg.Forward ? share : 1.0 - share) * part.Length;
                if (on >= s.From - 0.01 && on <= s.To + 0.01)
                    found[k] = (off, s.Start + (on - s.From) + Train.Margin);
            }
        }

        return found.ToDictionary(f => f.Key, f => f.Value.At);
    }

    private static List<Step> StepsFrom(Railway railway, Train train, bool forward, double reach, bool back = false)
    {
        var path = train.Path;
        var (leg, along) = (forward, back) switch
        {
            (true, false) => (path.FrontLeg, path.Front),
            (true, true) => (path.FrontLeg.Reversed, path.FrontLeg.Length - path.Front),
            (false, false) => (path.RearLeg.Reversed, path.RearLeg.Length - path.Rear),
            _ => (path.RearLeg, path.Rear),
        };
        return Walk(railway, leg, along, reach);
    }

    private static List<Step> Walk(Railway railway, Leg leg, double along, double reach)
    {
        var steps = new List<Step>();
        var at = 0.0;
        Leg? next = leg;
        while (next is { } l && at < reach && steps.Count < MostLegs)
        {
            var span = Math.Min(l.Length - along, reach - at);
            if (span > 0.0)
                steps.Add(new Step(l, along, along + span, at, at + span));
            at += Math.Max(span, 0.0);
            along = 0.0;
            next = railway.Onward(l, look: true);
        }

        return steps;
    }
}
