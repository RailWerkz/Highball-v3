using Highball.Sim;
using Highball.World;

namespace Highball.Screens;

/// Its braking: how far the train would go stopping from here, worked out from the consist as its crew have it (PtcConsist: wrong
/// numbers, a wrong distance) and the grade the train's on and coming to; and what it warns of and brakes for (Watch):
///   each lower limit ahead it'd come to OverBy over or more: warned of WarnSeconds before it'd have to be braked for, then a penalty;
///   the limit it's under: WarnOver over it, warned; OverBy over it, a penalty;
///   in restricted mode, RestrictedWarn warned of, and over RestrictedMph a penalty; parked, moving for ParkedFor, a penalty;
///   its position lost, or the way it faces, what it's asked of it not answered in DegradedFor: a penalty;
///   backing up, restricted speed and its block's end; a signal at stop gone by, a penalty in emergency;
///   moving in a work zone it's not been let into for ParkedFor, a penalty;
///   off PTC track, only where it starts again (Ptc.Orders);
///   a stop ahead (a signal at stop, a switch lined wrong, the end of its authority, a work zone, a limit of nothing) close by at a crawl (target approach management): let come closer, braked for in emergency.
public sealed partial class Ptc
{
    /// How long before it'd have to brake it warns (seconds).
    private const double WarnSeconds = 30.0;

    /// How far over the limit it's under it warns, and brakes (mph); and how far over a limit ahead the train must come to it to be
    /// braked for.
    private const double WarnOver = 3.0, OverBy = 5.0;

    /// Restricted speed, and what's warned of short of it (mph); how long a parked train may move, and how long its crew have to
    /// acknowledge that it's lost its place (seconds).
    private const double RestrictedMph = 20.0, RestrictedWarn = 19.0, ParkedFor = 5.0, DegradedFor = 120.0;

    /// How long a parked train's been moving; how long's left to acknowledge it's lost its place (seconds: none, it hasn't), and what's
    /// asked then; and the reverser (1 ahead, -1 back).
    private double _parkedMoving;
    private double? _degrading;
    private PtcPage _then;
    private int _reverser;

    /// What it counts on for brakes: the braking force of a car's, and an engine's, as shares of their weights (a 10% ratio's, and a
    /// 30% one's, at a full service's 64 psi with composition shoes, a little under); the lightest a car with brakes is taken as (tons:
    /// an empty's brakes are a loaded car's); an engine's weight (tons); what the train's rolling holds it back (a share of its weight).
    private const double CarBrakes = 0.0384 * 0.95, EngineBrakes = 0.115 * 0.95, LightestCar = 50.0, EngineTons = 216.0, Rolling = 0.0015;

    /// How long the brakes take to come on (seconds): nothing at first, then this, and this more for a train LongTrain metres long (as
    /// its length squared: the pipe's air drawn through all of it).
    private const double BrakesWait = 1.5, BrakesTake = 8.0, BrakesTakeLong = 14.0, LongTrain = 1592.0;

    /// An emergency's force over full service's, and how long it takes to come on (seconds).
    private const double EmergencyOver = 1.15, EmergencyTakes = 4.0;

    /// How much further it's taken as going than it's worked out to, so it stops short.
    private const double Short = 1.08;

    /// A stop's approach managed: how close to it (metres: 1000 feet), and how slow (mph).
    private const double ApproachWithin = 304.8, ApproachMph = 10.0;

    /// The tons to each brake an NS train's held to HeavyMph from, else LightMph.
    private const double HeavyTons = 105.0, HeavyMph = 50.0, LightMph = 60.0;

    private const double Gravity = 9.80665, Foot = 0.3048;

    /// The furthest it's worked out (metres), and how often its way's height's read along it (metres) and its stop's worked through
    /// (seconds).
    private const double Furthest = 16000.0, HeightEvery = 25.0, Tick = 0.5;

    /// Whether its penalty's on (the controls sent are Sent's, not the driver's), how long it has been (seconds), and whether it's in
    /// emergency.
    public bool Penalty { get; private set; }
    private double _braking;
    private bool _emergency;

    /// How long till it brakes (whole seconds) for a lower limit ahead, while it warns of it, and that limit (mph).
    public int? Warning { get; private set; }
    public double WarnedMph { get; private set; }

    /// Whether it's warning of going over the limit it's under.
    public bool OverSpeed { get; private set; }

    /// How far till it brakes in emergency (feet), coming up to a stop at a crawl.
    public int? Approach { get; private set; }

    /// How far it'd go stopping if it braked now (metres; none, it wouldn't), and that and as far as it goes in the time it warns for:
    /// SD and WD on its screen.
    public double? Stopping => _v < Moving ? 0.0 : Needs(0.0) is var d && double.IsFinite(d) ? d : null;
    public double? Warned => Stopping + (_v < Moving ? 0.0 : _v * WarnSeconds);

    /// The speeds it'd come down through braking from here (metres a second), and how far it'd have gone at each (metres).
    private readonly List<(double Speed, double Gone)> _curve = [];

    /// Its way's height (metres) every HeightEvery from the train's rear.
    private readonly List<double> _heights = [];

    /// Not warning or braking.
    private void Quiet() => (Penalty, _braking, _emergency, Warning, OverSpeed, Approach) = (false, 0.0, false, null, false, null);

    /// The most the train may do whatever the track's limit (mph; none, no more): its consist's restriction, and on NS track its tons
    /// to each brake's.
    private static double? TrainLimit(Look look, PtcConsist consist)
    {
        double? most = consist.Speed > 0 ? consist.Speed : null;
        var here = look.Ahead.FirstOrDefault(s => s.Start <= look.Front && look.Front <= s.End);
        if (consist.Brakes > 0 && here.Leg.Segment is { } segment && RuleSets.Of(segment.RuleSet)?.Railroad == "NS")
            most = Math.Min(most ?? double.MaxValue, (double)consist.Tons / consist.Brakes >= HeavyTons ? HeavyMph : LightMph);
        return most;
    }

    /// The track as read, its limits no more than the train's own.
    private Look Held(Look look)
    {
        if (Consist is not { } consist || TrainLimit(look, consist) is not { } most)
            return look;
        var limits = look.Limits.ConvertAll(l => l with { Mph = Math.Min(l.Mph, most) });
        var current = Math.Min(look.Current ?? most, most);
        return look with { Limits = limits, Current = current, Next = NextOf(limits, look.Stops, current, look.Front) };
    }

    /// The next limit lower than the one it's under, or place to stop, whichever's first.
    private static Target? NextOf(List<Limit> limits, List<StopAt> stops, double? current, double front)
    {
        Target? next = null;
        foreach (var l in limits)
            if (l.Start > front && l.Mph < (current ?? double.MaxValue))
            {
                next = new Target(l.Mph, l.Start - front, l.Restricted ? TargetKind.Restricted : TargetKind.Speed);
                break;
            }

        return stops.Count > 0 && Math.Max(stops[0].Distance - front, 0.0) is var away && (next is not { } speed || away < speed.Distance)
            ? new Target(0.0, away, stops[0].Kind) : next;
    }

    /// The way's height read from the train's rear on.
    private void ReadHeights(Railway railway, Look look)
    {
        _heights.Clear();
        double At(Step s, double along) => railway.ProfileOf(s.Leg.Segment).HeightAt(s.Leg.ShareAt(Math.Clamp(s.From + along - s.Start, s.From, s.To)));
        var (b, a) = (look.Behind.Count - 1, 0);
        var most = Math.Min(look.Ahead.Count > 0 ? look.Ahead[^1].End : 0.0, look.Front + Targets);
        for (var p = look.Rear; p <= most; p += HeightEvery)
            if (p < 0.0 && look.Behind.Count > 0)
            {
                while (b > 0 && look.Behind[b].Start > -p)
                    b--;
                _heights.Add(At(look.Behind[b], -p));
            }
            else if (look.Ahead.Count > 0)
            {
                while (a < look.Ahead.Count - 1 && look.Ahead[a].End < p)
                    a++;
                _heights.Add(At(look.Ahead[a], p));
            }
    }

    private double HeightAt(double fromRear)
    {
        if (_heights.Count == 0)
            return 0.0;
        var k = Math.Clamp(fromRear / HeightEvery, 0.0, _heights.Count - 1);
        var i = Math.Min((int)k, Math.Max(_heights.Count - 2, 0));
        return _heights[i] + (_heights[Math.Min(i + 1, _heights.Count - 1)] - _heights[i]) * (k - i);
    }

    /// Braking worked through from a speed (metres a second): the speeds come down through and how far it's gone at each, into a list.
    private void Work(List<(double Speed, double Gone)> curve, PtcConsist consist, double length, double v, double applied, bool emergency, bool ahead)
    {
        curve.Clear();
        curve.Add((v, 0.0));
        var engines = Math.Max(consist.Locos.Count, 1) * EngineTons;
        var weight = engines + consist.Tons;
        var each = Math.Max(consist.Cars > 0 ? (double)consist.Tons / consist.Cars : 0.0, LightestCar);
        var full = (consist.Brakes * each * CarBrakes + engines * EngineBrakes) / weight * Gravity * (emergency ? EmergencyOver : 1.0);
        var far = consist.Length * Foot / LongTrain;
        var takes = emergency ? EmergencyTakes : BrakesTake + BrakesTakeLong * far * far;
        var (gone, t) = (0.0, applied);
        while (v > 0.0 && gone < Furthest)
        {
            var on = 1.0 - Math.Exp(-Math.Max(t - BrakesWait, 0.0) / takes);
            var grade = ahead ? (HeightAt(gone + length) - HeightAt(gone)) / Math.Max(length, 1.0) : 0.0;
            var slower = full * on + (Rolling + grade) * Gravity;
            var next = v - slower * Tick;
            gone += Math.Max((v + next) * 0.5, 0.0) * Tick;
            (v, t) = (Math.Max(next, 0.0), t + Tick);
            curve.Add((v, gone));
        }
    }

    /// How far a worked-through braking goes before it's down to a speed (metres; endless, it isn't).
    private static double To(List<(double Speed, double Gone)> curve, double speed)
    {
        for (var k = 0; k < curve.Count; k++)
            if (curve[k].Speed <= speed)
            {
                if (k == 0)
                    return curve[k].Gone;
                var (a, b) = (curve[k - 1], curve[k]);
                return a.Gone + (b.Gone - a.Gone) * Math.Clamp((a.Speed - speed) / Math.Max(a.Speed - b.Speed, 1e-9), 0.0, 1.0);
            }

        return double.PositiveInfinity;
    }

    /// How far it'd go slowing to a speed, with that bit more (metres).
    private double Needs(double to) => To(_curve, to) * Short;

    /// Its way read afresh: the limits the train's held to, and how it'd brake from here.
    private void Reckon(Railway railway, Train train)
    {
        if (Last is null || Consist is not { } consist)
            return;
        Last = Held(Last);
        if (_reversing)
            Last = Last with { Reversing = true, Next = FenceRoom is { } room ? new Target(0.0, Math.Max(room, 0.0), TargetKind.Stop) : null };
        ReadHeights(railway, Last);
        var ahead = train.Velocity[train.LeadUnit] * train.Cars[train.LeadUnit].Facing >= 0.0;
        Work(_curve, consist, Last.Front - Last.Rear, _v, Penalty ? _braking : 0.0, _emergency, ahead);
    }

    /// Each frame: what it warns of and brakes for, as its state has it.
    private void Enforce(double dt, Train train)
    {
        if (State is PtcState.SelfTest or PtcState.CutOut)
        {
            Quiet();
            return;
        }

        if (State is (PtcState.Active or PtcState.Restricted) && train.Cars[train.LeadUnit].Derailed != Derailment.None)
            Degrade(PtcPage.Track);
        if (Penalty)
        {
            Hold(dt);
            if (_degrading is { } waiting)
                _degrading = Math.Max(waiting - dt, 0.0);
            return;
        }

        if (State == PtcState.Active)
            Watch();
        else if (State == PtcState.Restricted)
        {
            Quiet();
            _overrun = false;
            OverSpeed = _v * Mph >= RestrictedWarn;
            Penalty = _v * Mph > RestrictedMph;
        }
        else if (State == PtcState.Disengaged && _offTrack && !_reversing && Consist is not null)
        {
            Quiet();
            _overrun = false;
            Watch();
        }
        else
        {
            Quiet();
            _overrun = false;
        }

        _parkedMoving = Parked && !Stopped ? _parkedMoving + dt : 0.0;
        if (_parkedMoving > ParkedFor)
            (Penalty, _parkedMoving) = (true, 0.0);

        if (_zoneMoving > ParkedFor)
            (Penalty, _zoneMoving) = (true, 0.0);

        // (Not acknowledged in time: braked, the once.)
        if (_degrading is { } left and > 0.0)
        {
            _degrading = Math.Max(left - dt, 0.0);
            (Warning, WarnedMph) = ((int)Math.Ceiling(_degrading.Value), 0.0);
            Penalty |= _degrading <= 0.0;
        }

        if (Penalty)
            (_braking, Warning, OverSpeed, Approach) = (0.0, null, false, null);
    }

    /// It's lost where the train is, or which way it's facing: no longer enforcing, its crew told, and what's asked once they've
    /// acknowledged it (which track, or which way).
    private void Degrade(PtcPage then)
    {
        (State, Page, _rolled) = (PtcState.Disengaged, PtcPage.Degraded, 0.0);
        Quiet();
        (_degrading, _then, _alert) = (DegradedFor, then, true);
    }

    /// Through a penalty: till the train's stopped.
    private void Hold(double dt)
    {
        (Warning, OverSpeed, Approach) = (null, false, null);
        _braking += dt;
        if (_v < Moving)
            Quiet();
        // (Full service not going to stop it short of a stop ahead: emergency.)
        else if (State == PtcState.Active && StopRooms().Any(room => room >= -1.0 && To(_curve, 0.0) > room + _moved + 1.0))
            _emergency = true;
    }

    /// While it's enforcing: what it warns of, and brakes for.
    private void Watch()
    {
        if (Last is not { } look || Consist is not { } consist)
            return;
        var mph = _v * Mph;
        var (left, target) = (double.MaxValue, 0.0);
        Approach = null;

        // (A signal at stop gone by.)
        if (_overrun)
            (_overrun, Penalty, _emergency) = (false, true, true);

        // A speed so far on: what it'd warn of, or brake for.
        void Meet(double room, double limit, bool restricted)
        {
            var to = limit / Mph;
            if (room < -1.0 || to >= _v || limit > 0.0 && mph < limit + (restricted ? 0.0 : OverBy))
                return;
            if (limit <= 0.0 && room <= ApproachWithin && mph < ApproachMph)
            {
                var crawl = new List<(double Speed, double Gone)>();
                Work(crawl, consist, look.Front - look.Rear, _v, 0.0, true, !_reversing);
                var before = room - To(crawl, 0.0) * Short;
                Approach = (int)Math.Max(before / Foot, 0.0);
                if (before <= 0.0)
                    (Penalty, _emergency) = (true, true);
                return;
            }

            var seconds = (room - Needs(to)) / _v;
            if (seconds < left)
                (left, target) = (seconds, limit);
        }

        if (_v >= Moving)
        {
            if (!_reversing)
                foreach (var limit in look.Limits)
                    if (limit.Mph > 0.0)
                        Meet(Room(limit), limit.Mph, limit.Restricted);
            foreach (var room in StopRooms())
                // (On past where it's to stop, short of the signal itself: going no further.)
                if (room < -1.0)
                    (Penalty, _emergency) = (true, true);
                else
                    Meet(room, 0.0, false);
        }

        var over = look.Current is { } current ? mph - current : 0.0;
        var slow = look.Restricted || _reversing;
        OverSpeed = over >= WarnOver || slow && mph >= RestrictedWarn;
        Penalty |= left <= 0.0 || (look.Current is not null && over >= OverBy) || slow && mph > RestrictedMph;
        Warning = !Penalty && left <= WarnSeconds ? (int)Math.Ceiling(left) : null;
        WarnedMph = target;
    }

    /// How far on each place to stop is (metres: less than nought, the train's front's past it): the signals and switches to stop for
    /// and limits of nothing ahead, or backing up, its block's end.
    private IEnumerable<double> StopRooms()
    {
        if (Last is not { } look)
            yield break;
        if (_reversing)
        {
            if (FenceRoom is { } back)
                yield return back;
            yield break;
        }

        // (The furthest past one's no further than the signal or switch itself: past that, it's read as passed.)
        foreach (var stop in look.Stops)
            if (stop.Distance - look.Front - _moved is > -StopShort and var room)
                yield return room;
        foreach (var limit in look.Limits)
            if (limit.Mph <= 0.0 && Room(limit) is >= -1.0 and var to)
                yield return to;
    }

    /// How far a limit's start is ahead of the train's front (metres).
    private double Room(Limit limit) => limit.Start - (Last?.Front ?? 0.0) - _moved;
}
