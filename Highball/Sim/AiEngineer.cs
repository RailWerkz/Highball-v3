namespace Highball.Sim;

/// How far a crew's to take its train: to the first thing it mustn't pass (stopping short of it), so far (metres), to a place (its
/// leading end at the far end of it), or onto the cars ahead (coupling to them); or to stop where it is now, moving or not; or to where
/// its symbol goes (Symbols.Ends: made a place order when given, whichever way that lies).
public enum CrewHow { ToLimit, Distance, ToPlace, Couple, Stop, Symbol }

/// What a crew does once it's there: stops and waits, uncouples (leaving so many cars, counted from its leading end), or ties the train
/// down.
public enum CrewThen { Wait, Uncouple, TieDown }

/// An order to an AI crew: which way (forward: the way its lead unit faces; else reverse, shoving or backing), how far (Distance: metres;
/// Place: a stretch of track on the map, from one end to the other), then what, and at most how fast (mph; none: the track's speed,
/// yard speed in a yard); Leave: the cars it leaves uncoupling, counted from its leading end.
public sealed record CrewOrder(bool Forward, CrewHow How, CrewThen Then = CrewThen.Wait, double Distance = 0.0,
    ((double X, double Z) From, (double X, double Z) To)? Place = null, int Leave = 0, double? Mph = null);

/// Where an AI crew is with its order: waiting for one, running, closing on cars to couple, stretching the joint to prove it, done
/// (stopped, waiting), tied down, or stopping (told to stop).
public enum CrewState { Waiting, Running, Coupling, Stretching, Done, TiedDown, Stopping }

/// What an AI crew's doing, what it's stopped short of (none: nothing), and why the AI dispatcher's holding it (empty: it isn't).
public readonly record struct CrewStatus(CrewState State, StopKind? HeldBy, string Why = "");

/// An AI train's engineer (Train.Ai): runs it as it's ordered with its own controls, as a crew would. It reads the track ahead of its
/// leading end (Lookahead) and runs at the lowest of the speeds it's held to and a braking curve back from each place it has to stop
/// or slow for; it holds speed with the throttle and the dynamic brake, and uses the air for stops and anything the dynamic can't
/// hold; at yard speeds it brakes with the independent. Stopped where it's to stop, it holds the train on the independent.
public sealed class AiEngineer
{
    /// The braking it plans on (metres a second squared, on the level) and how long its air takes to apply (seconds: the curve starts
    /// that far short), and the gentler braking it closes the last of a stop with, at no more than Crawl.
    private const double PlanBraking = 0.2, AirLag = 6.0, FinalBraking = 0.08, Crawl = 1.0;

    /// How close to a stop it brakes as hard as it needs to (metres), the least braking that needs (metres a second squared), and the
    /// braking it reckons full service and the independent give it at a walk.
    private const double CloseIn = 40.0, CloseBraking = 0.03, HardBraking = 0.3;

    /// The longest train the air's lag is for: a longer one's lag is longer as it is, the reduction taking that much longer to get
    /// down the train.
    private const double LagLength = 700.0;

    /// How often it reads the track ahead (steps), how often it moves the throttle a notch (seconds), and below what it's stopped
    /// (metres a second).
    private const int ReadEvery = 30;
    private const double NotchEvery = 1.5, Stopped = 0.05;

    /// How it holds a speed: the rate it aims to gain or lose speed at, so much a second for each metre a second it's off (Firm), at
    /// most Gentle (metres a second squared); how far off that rate it lets its speed change go before a notch on or off (Band), and how
    /// long its rate is read over (AccelEase, seconds). Its dynamic eased on or off at most DynamicRate a second, by DynamicGain for each
    /// metre a second squared it's off that rate; and how long it waits in idle between power and the dynamic (Transition, seconds).
    private const double Firm = 0.04, Gentle = 0.12, Band = 0.02, AccelEase = 2.0, DynamicRate = 0.12, DynamicGain = 2.0, Transition = 4.0;

    /// How close to its stop it's there (metres), the speed it couples at (metres a second: 3 mph), and how far it stretches a joint.
    private const double There = 2.0, CoupleSpeed = 1.34, StretchBy = 0.6;

    /// The longest it stretches a joint (seconds), and the cars' brake cylinders below which their brakes are off (psi).
    private const double StretchFor = 5.0, ReleasedAt = 5.0;

    private const double Mph = RailWerkz.Core.Settings.Units.MphPerMetrePerSecond, Gravity = 9.81;

    public CrewOrder? Order { get; private set; }
    public CrewState State { get; private set; } = CrewState.Waiting;

    /// What it's stopped short of, while it's held there before it's done (none: nothing).
    public StopKind? HeldBy { get; private set; }

    /// Uncouple here (the coupling: its train's cars k and k + 1), asked of the simulation (it splits the train; -1: nothing).
    internal int Uncoupling { get; set; } = -1;

    private readonly Lookahead _look = new();
    private Ahead? _ahead;
    private int _sinceRead = ReadEvery;
    private double _readAt, _goalAt, _notchWait, _stretchFrom, _stretching;

    /// How far it's run since it was crewed, either way (metres).
    private double _run;

    /// Whether it's waiting for its cars' reservoirs to fill, and how near full they're to be (psi).
    private bool _charging;
    private const double NearlyFull = 8.0;

    /// Whether it's starting its engines up (asked once, till they all run).
    private bool _startingUp;

    /// Ordered to a place the track as lined doesn't reach yet: how many steps till it looks for it again (it runs on meanwhile, held
    /// as for the limit, and goes on as the dispatcher lines it).
    private int _seekIn = -1;

    /// How often it looks again for a place it's ordered to that it hasn't found (steps: every couple of seconds).
    private const int SeekEvery = 240;
    private int _cars;

    /// How far into the blasts before moving off (seconds; below 0, none to blow); how long it's been moving, or standing, and whether
    /// it's sounded off since it stood; how far into a crossing's
    /// blasts (below 0: not blowing), and the crossing last blown for.
    private double _starting = -1.0, _moving, _stood, _blowing = -1.0;
    private bool _sounded;
    private (int, double) _blownFor = (-1, 0.0);

    /// How long its air takes to apply (seconds), for its length.
    private double _lag = AirLag;

    /// Its speed a step ago and how fast it's gaining speed (metres a second squared, smoothed over AccelEase); whether it's braking
    /// (the dynamic or the air) or under power, whether it used the dynamic this time, and how long it's to wait in idle yet before power.
    private double _lastV = double.NaN, _accel, _switchWait;
    private bool _braking, _usedDynamic;

    /// What's left of its order, as an order given from here (none: it's done, or has none).
    public CrewOrder? Left => State is CrewState.Running or CrewState.Coupling or CrewState.Stretching && Order is { } order
        ? order.How == CrewHow.Distance ? order with { Distance = Math.Max(_goalAt - _run, 0.0) } : order
        : null;

    /// Told to stop: it brings the train to a stand where it is (as it would for a stop ahead, not in emergency) and waits; none of its
    /// order's then done.
    public void Stop()
    {
        if (State is CrewState.Running or CrewState.Coupling or CrewState.Stretching)
            (State, HeldBy) = (CrewState.Stopping, null);
    }

    /// Given an order: its brakes let off and the order begun from where it stands.
    public void Give(CrewOrder order, Train train, Railway railway)
    {
        Order = order;
        State = CrewState.Running;
        HeldBy = null;
        Uncoupling = -1;
        _lastV = double.NaN;
        _look.Forget();
        (_sinceRead, _readAt, _cars) = (ReadEvery, _run, train.Cars.Count);
        foreach (var car in train.Cars)
            car.Handbrake = false;
        train.Controls.Reverser = order.Forward ? 1 : -1;
        // (How far to go, as the odometer will read there.)
        var way = Way(train) > 0;
        _goalAt = order.How switch
        {
            CrewHow.Distance => _run + Math.Max(order.Distance, 0.0),
            CrewHow.ToPlace when order.Place is { } place => _run + FarEnd(railway, train, way, place),
            _ => double.PositiveInfinity,
        };
        _seekIn = -1;
        if (order.How == CrewHow.ToPlace && double.IsNaN(_goalAt))
            (_goalAt, _seekIn) = (double.PositiveInfinity, SeekEvery);
    }

    /// The far end of a place, along the track as lined from the leading end (metres; NaN: the track doesn't pass it).
    private static double FarEnd(Railway railway, Train train, bool forward, ((double X, double Z) From, (double X, double Z) To) place)
    {
        const double reach = 20000.0;
        var (a, b) = (Lookahead.DistanceTo(railway, train, forward, place.From, reach), Lookahead.DistanceTo(railway, train, forward, place.To, reach));
        return a is null && b is null ? double.NaN : Math.Max(a ?? 0.0, b ?? 0.0);
    }

    /// Which way it's running along its path (+1: towards its path's front), as its reverser's thrown and its lead unit faces.
    private static int Way(Train train) => (train.Controls.Reverser >= 0 ? 1 : -1) * train.LeadFacing;

    /// Its controls set for a step of h seconds: the train driven as its order says, and its lights, horn and bell worked as a crew
    /// would.
    internal void Drive(Simulation sim, Train train, double h)
    {
        var c = train.Controls;
        var going = Order is not null && State is CrewState.Running or CrewState.Coupling or CrewState.Stretching;
        // (Held while it sounds off before moving.)
        if (_starting >= 0.0 && going)
        {
            _starting += h;
            Sounding(train, c);
            if (Blowing(StartBlasts, _starting) is null)
                (_starting, _sounded) = (-1.0, true);
            return;
        }

        _starting = -1.0;
        Work(sim, train, h);
        var moving = Math.Abs(train.Speed) > Stopped;
        (_moving, _stood, _sounded) = moving ? (_moving + h, 0.0, false) : (0.0, _stood + h, _sounded);
        // (About to move off from a stand (power on): held, the bell rung and two short blasts first.)
        if (!moving && going && !_sounded && _stood >= Settled && c.Notch > 0)
        {
            _starting = 0.0;
            Sounding(train, c);
            return;
        }

        // (Sounded off and getting under way: rung and lit as moving till it is.)
        var off = moving || _sounded && going;
        c.Bell = moving ? _moving < BellFor : off;
        Lights(train, c, off);
        c.Horn = moving && Crossing(sim.Railway, train, h);
    }

    /// Held standing, sounding off before it moves: the bell rung and the start blasts blown.
    private void Sounding(Train train, TrainControls c)
    {
        Hold(c);
        c.Horn = Blowing(StartBlasts, _starting) is true;
        c.Bell = true;
        Lights(train, c, false);
    }

    /// The lead's lights: standing, its leading headlight dim, the other off, no ditch lights; moving, its leading headlight bright and
    /// (its front leading) the ditch lights on, the other headlight dim. The other only where an engine's the train's far end (a rear
    /// DPU, its own end lit through the trainline: Train.SetUpMuLights); else none.
    private static void Lights(Train train, TrainControls c, bool moving)
    {
        var front = c.Reverser >= 0;
        var (leading, trailing) = moving ? (Headlight.Bright, Headlight.Dim) : (Headlight.Dim, Headlight.Off);
        if (!EndEngine(train))
            trailing = Headlight.Off;
        (c.Front, c.Rear) = front ? (leading, trailing) : (trailing, leading);
        c.Ditch = moving && front;
    }

    /// Whether the car at the far end of the train from its lead is an engine other than the lead.
    private static bool EndEngine(Train train)
    {
        var lead = train.LeadUnit;
        if (lead < 0 || train.Cars.Count < 2)
            return false;
        var end = lead < train.Cars.Count - 1 - lead ? train.Cars.Count - 1 : 0;
        return end != lead && train.Cars[end].Systems is not null;
    }

    /// Two short blasts (seconds on, off, on, off), and a crossing's long, long, short, long (the last held on to the crossing).
    private static readonly double[] StartBlasts = [0.6, 0.5, 0.6, 0.6], CrossingBlasts = [2.5, 0.7, 2.5, 0.7, 1.0, 0.5, 2.5];

    /// How long it's to have stood before it sounds off to move (seconds); how long the bell rings once it's moving; how long before it's at a crossing it starts blowing for it (seconds), and
    /// the furthest ahead a crossing's looked for (metres); the longest the last blast's held.
    private const double Settled = 1.0, BellFor = 5.0, LastBefore = 2.0, CrossingReach = 700.0;

    /// Whether the horn's blowing a time into blasts (on, off, on, ...; seconds): none once they're done.
    private static bool? Blowing(double[] blasts, double at)
    {
        for (var k = 0; k < blasts.Length; k++)
        {
            if (at < blasts[k])
                return k % 2 == 0;
            at -= blasts[k];
        }

        return null;
    }

    /// Whether it's blowing for a crossing ahead: begun so the last long starts LastBefore out at its speed (once a crossing), the blasts blown (long, long,
    /// short, long).
    private bool Crossing(Railway railway, Train train, double h)
    {
        var ahead = CrossingAhead(railway, train);
        var speed = Math.Abs(train.Speed);
        if (_blowing < 0.0)
        {
            if (ahead is not var (distance, key) || key == _blownFor || distance > speed * (CrossingBlasts[..^1].Sum() + LastBefore))
                return false;
            (_blowing, _blownFor) = (0.0, key);
        }

        _blowing += h;
        if (Blowing(CrossingBlasts, _blowing) is { } blasts)
            return blasts;
        _blowing = -1.0;
        return false;
    }

    /// The nearest grade crossing ahead of its leading end along the track as lined: how far to its road (metres), and which it is
    /// (its segment and where along it); none within CrossingReach.
    private static (double Distance, (int Segment, double At) Key)? CrossingAhead(Railway railway, Train train)
    {
        var path = train.Path;
        var (leg, along) = Way(train) > 0 ? (path.FrontLeg, path.Front) : (path.RearLeg.Reversed, path.RearLeg.Length - path.Rear);
        var walked = -along;
        for (var n = 0; n < 50 && walked < CrossingReach; n++)
        {
            var length = leg.Length;
            (double Lo, double Hi, double Key)? best = null;
            foreach (var (lo, hi) in railway.CrossedSpans(leg.Segment))
            {
                var (from, to) = leg.Forward ? (lo, hi) : (length - hi, length - lo);
                // (Its road still ahead, or under the leading end: on the road's counted as there.)
                if (walked + to > 0.0 && (best is null || from < best.Value.Lo))
                    best = (from, to, lo);
            }

            if (best is var (bestFrom, _, at))
                return (Math.Max(walked + bestFrom, 0.0), (leg.Segment.Id, at));
            walked += length;
            if (railway.Onward(leg, look: true) is not { } next)
                return null;
            leg = next;
        }

        return null;
    }

    /// Its controls set for a step as its order says.
    private void Work(Simulation sim, Train train, double h)
    {
        _run += Math.Abs(train.LastMoved);
        // (A car off the rails: stopped, its order done with.)
        if (train.Cars.Exists(car => car.TrucksOff))
            Stop();
        var c = train.Controls;
        (c.Horn, c.Emergency, c.Bail, c.Sand) = (false, false, false, false);
        if (Order is not { } order || State is CrewState.Waiting or CrewState.Done or CrewState.TiedDown)
        {
            Hold(c);
            return;
        }

        var way = Way(train);
        var v = train.Speed * way;

        // (Standing with an engine not running (put on cold and dark): every engine started up, one after another, StartApart between,
        // and held till they all run.)
        if (Math.Abs(v) < Stopped && train.Cars.Exists(car => car.Systems is { State: not EngineState.Running }))
        {
            if (!_startingUp)
            {
                var engines = train.Cars.Select(car => car.Systems).OfType<LocoSystems>().ToList();
                for (var k = 0; k < engines.Count; k++)
                    engines[k].StartUp(k * LocoSystems.StartApart);
                _startingUp = true;
            }

            Hold(c);
            return;
        }

        _startingUp = false;

        // (Told to stop: braked to a stand as for a stop just ahead, then waiting.)
        if (State == CrewState.Stopping)
        {
            if (Math.Abs(v) < Stopped)
            {
                Hold(c);
                State = CrewState.Done;
            }
            else
            {
                c.Reverser = order.Forward ? 1 : -1;
                Run(c, Math.Abs(v), 0.0, v * v / (2.0 * PlanBraking), double.PositiveInfinity, PlanBraking, h, train);
            }

            return;
        }

        // (Coupled: the air laced up across the joint (its hose joined, both angle cocks opened), then the joint stretched to prove it,
        // the other way, a notch, till it's drawn out or StretchFor's gone.)
        if (State == CrewState.Coupling && train.Cars.Count > _cars)
        {
            (State, _stretchFrom, _stretching, c.Notch, c.Dynamic, c.Automatic) = (CrewState.Stretching, _run, 0.0, 0, 0.0, 0.0);
            LaceUp(train);
        }

        if (State == CrewState.Stretching)
        {
            c.Reverser = order.Forward ? -1 : 1;
            c.Independent = 0.0;
            _stretching += h;
            if (Math.Abs(_run - _stretchFrom) < StretchBy && _stretching < StretchFor)
                c.Notch = 1;
            else
            {
                c.Notch = 0;
                c.Independent = 1.0;
                if (Math.Abs(train.Speed) < Stopped)
                {
                    c.Reverser = order.Forward ? 1 : -1;
                    Finish(train);
                }
            }

            return;
        }

        // (Standing, it waits for the cars' brakes to let off (their air charged) before it moves: any joint coupled with its air not
        // laced up (cars run into, not coupled to), laced up. And, put on cold, for the
        // cars' reservoirs to fill, and its power, cut off till its brake pipe's charged and the throttle's in idle.)
        if (Math.Abs(v) < Stopped && (train.Air.PowerCutOff || train.Cars.Any(car => car.Systems is null && car.Cylinder > ReleasedAt) || Charging(train)))
        {
            LaceUp(train);
            Hold(c);
            return;
        }

        // (A place it's ordered to looked for again, till the track as lined reaches it.)
        if (_seekIn >= 0 && --_seekIn < 0 && order.Place is { } seeking)
        {
            var far = FarEnd(sim.Railway, train, way > 0, seeking);
            (_goalAt, _seekIn) = double.IsNaN(far) ? (double.PositiveInfinity, SeekEvery) : (_run + far, -1);
        }

        // (The track ahead read again every so often; between, the distances to what it read brought on by how far it's gone.)
        if (++_sinceRead >= ReadEvery)
        {
            var reach = Math.Max(v * v / (2.0 * FinalBraking) * 0.5 + v * _lag + 300.0, 400.0);
            _ahead = _look.Read(sim.Railway, sim.Signals, sim.Trains, train, way > 0, reach, Math.Abs(_run - _readAt), Math.Abs(v) < Stopped);
            (_sinceRead, _readAt) = (0, _run);
        }

        if (_ahead is not { } ahead)
            return;
        var gone = _run - _readAt;

        // (The braking it can plan on here: less going down a grade, more climbing.)
        var grade = train.GradeOf(way > 0 ? 0 : train.Cars.Count - 1, sim.Railway) * way;
        var braking = Math.Clamp(PlanBraking + Gravity * grade, 0.06, 0.4);
        _lag = AirLag * Math.Max(1.0, Train.LengthOf(train.Cars) / LagLength);

        // (The speed it's held to now, and the most it may run at to slow or stop in time for each thing ahead.)
        var yard = order.Mph ?? double.PositiveInfinity;
        var set = Math.Min(ahead.MphAt(gone + 0.5, 79.0), yard) / Mph;
        foreach (var limit in ahead.Limits)
            if (limit.Start - gone > 0.0)
                set = Math.Min(set, Curve(limit.Mph / Mph, limit.Start - gone, v, braking));
        HeldBy = null;
        var (stop, cars) = (double.PositiveInfinity, double.PositiveInfinity);
        foreach (var s in ahead.Stops)
        {
            if (s.Kind == StopKind.Cars && order.How == CrewHow.Couple)
            {
                // (Onto the cars: closing at coupling speed, not stopping short, its knuckle at that end opened to couple.)
                cars = Math.Min(cars, s.Distance + Lookahead.StopShort - gone);
                set = Math.Min(set, Curve(CoupleSpeed, cars, v, braking));
                State = CrewState.Coupling;
                if (Way(train) > 0)
                    train.Cars[0].SetKnuckleOpen(rear: false, true);
                else
                    train.Cars[^1].SetKnuckleOpen(rear: true, true);
                continue;
            }

            if (s.Distance - gone < stop)
                (stop, HeldBy) = (s.Distance - gone, s.Kind);
        }

        if (_goalAt - _run < stop)
            (stop, HeldBy) = (_goalAt - _run, null);
        if (double.IsFinite(stop))
            set = Math.Min(set, Curve(0.0, stop, v, braking));

        // (There: stopped where it's to stop.)
        if (stop < There && Math.Abs(v) < Stopped)
        {
            Hold(c);
            if (HeldBy is null || order.How == CrewHow.ToLimit)
                Finish(train);
            return;
        }

        Run(c, v, set, stop, cars, braking, h, train);
    }

    /// The most it may run at so far short of a place it's to be at a speed (metres a second): its braking curve back from there, the
    /// air's lag for its length allowed for; the last of it closed at no more than Crawl.
    private double Curve(double at, double distance, double v, double braking)
    {
        if (distance <= 0.0)
            return at;
        var curve = Math.Sqrt(at * at + 2.0 * braking * Math.Max(distance - Math.Abs(v) * _lag, 0.0));
        var last = Math.Min(Math.Max(Crawl, at), Math.Sqrt(at * at + 2.0 * FinalBraking * distance));
        return Math.Max(curve, last);
    }

    /// Its throttle, dynamic, automatic and independent worked to run at a speed (metres a second), a stop so far ahead, cars to couple to so far (cars);
    /// braking: what it plans on here.
    private void Run(TrainControls c, double v, double set, double stop, double cars, double braking, double h, Train train)
    {
        var over = v - set;
        _notchWait -= h;

        // (The last of a stop: braked as hard as it needs to stop in what's left, with the air and the independent, so it's never run
        // past.)
        if (stop < CloseIn && v > Stopped)
        {
            var need = v * v / (2.0 * Math.Max(stop - 1.0, 0.5));
            if (need > CloseBraking)
            {
                var share = Math.Clamp(need / HardBraking, 0.0, 1.0);
                (c.Notch, c.Dynamic, _notchWait, _braking) = (0, 0.0, 0.0, true);
                c.Automatic = Handle(AirBrake.MinimumReduction + (AirBrake.FullService - AirBrake.MinimumReduction) * share);
                c.Independent = Math.Clamp(share + 0.3, 0.3, 1.0);
                return;
            }
        }

        // (How fast it's gaining speed, read over a couple of seconds, and the rate it'd like: gently towards the speed it's to run at.)
        if (h > 0.0)
        {
            _accel = double.IsNaN(_lastV) ? 0.0 : _accel + ((v - _lastV) / h - _accel) * Math.Min(h / AccelEase, 1.0);
            _lastV = v;
        }

        _switchWait -= h;
        var want = Math.Clamp(-over * Firm, -Gentle, Gentle);
        var dynamic = train.Cars.Any(car => car.Systems is not null && car.Def.DynamicEffort > 0.0);

        // (The air: well over the speed, for a stop close ahead, at a walk, or rolling back; kept on for a stop close ahead till it's
        // nearly stopped, not let off and set again, as a crew brakes for a stop.)
        var forStop = stop < v * v / (2.0 * FinalBraking);
        var air = over > 1.5 || (forStop && over > 0.3) || (v <= 3.0 && over > 0.5) || v < -Stopped || (c.Automatic > 0.0 && v > Crawl && forStop);
        if (air || over > 0.4 && (c.Notch == 0 || over > 1.0) && _switchWait <= 0.0)
            _braking = true;

        if (_braking)
        {
            // (Braking: off the throttle; the dynamic eased on and off to lose speed at the rate it'd like, over walking pace; the air
            // where it's needed; the independent at yard speeds.)
            (c.Notch, _notchWait) = (0, 0.0);
            if (dynamic && v > 3.0)
            {
                c.Dynamic = Math.Clamp(c.Dynamic + Math.Clamp((_accel - want) * DynamicGain * h, -DynamicRate * h, DynamicRate * h), 0.0, 1.0);
                _usedDynamic |= c.Dynamic > 0.05;
            }
            else
                c.Dynamic = 0.0;
            // (Kept on for a stop, the air's set deeper as it's needed, never let off a little.)
            var asked = air ? Handle(Math.Clamp(AirBrake.MinimumReduction + over * 4.0, AirBrake.MinimumReduction, AirBrake.FullService)) : 0.0;
            // (Behind its plan for the stop, or for the cars it's to couple to: as deep as what's left of it needs.)
            var need = Math.Max(air && forStop ? v * v / (2.0 * Math.Max(stop, 1.0)) : 0.0, (v * v - CoupleSpeed * CoupleSpeed) / (2.0 * Math.Max(cars, 1.0)));
            if (need > braking)
                asked = Math.Max(asked, Handle(AirBrake.MinimumReduction + (AirBrake.FullService - AirBrake.MinimumReduction) * Math.Min(need / braking * PlanBraking / HardBraking, 1.0)));
            c.Automatic = c.Automatic > 0.0 && v > Crawl && forStop ? Math.Max(c.Automatic, asked) : asked;
            c.Independent = v <= 4.5 || v < -Stopped ? Math.Clamp(over * 0.6, 0.15, 1.0) : 0.0;

            // (Under the speed again, the dynamic eased off and the air let go: back to power, after a wait in idle if it was in dynamic.)
            if (!air && over < -0.3 && c.Dynamic <= 0.02)
            {
                (_braking, c.Dynamic, c.Automatic) = (false, 0.0, 0.0);
                (_switchWait, _usedDynamic) = (_usedDynamic ? Transition : 0.0, false);
            }

            return;
        }

        // (Under power: the brakes off; a notch on or off every so often, as it's gaining speed slower or faster than it'd like, so it
        // settles on the notch that holds its speed.)
        (c.Automatic, c.Dynamic, c.Independent) = (0.0, 0.0, over < -0.5 ? 0.0 : c.Independent * 0.98);
        if (_switchWait > 0.0 || _notchWait > 0.0)
            return;
        _notchWait = NotchEvery;
        var most = set < 5.0 ? 3 : TrainControls.Notches;
        if (c.Notch > most || _accel > want + Band && c.Notch > 0)
            c.Notch--;
        else if (_accel < want - Band && c.Notch < most && over < -0.1)
            c.Notch++;
    }

    /// Whether it's waiting for its cars' reservoirs to fill: from when one has less in it than a full service brake leaves (put on cold: nothing
    /// to stop with), till they're all nearly full. One cut off from the pipe, or bled, isn't waited for.
    private bool Charging(Train train)
    {
        var least = _charging ? AirBrake.Charged - NearlyFull : AirBrake.Charged - AirBrake.FullService - 2.0;
        return _charging = train.Cars.Exists(car => car.Systems is null && car.Auxiliary < least && car.BrakePipe > car.Auxiliary + 1.0);
    }

    /// The air laced up across each coupled joint that hasn't it: its hoses joined, both angle cocks opened.
    private static void LaceUp(Train train)
    {
        for (var k = 0; k < train.Hose.Length; k++)
            if (train.Coupled[k] && !train.Hose[k])
            {
                train.Hose[k] = true;
                train.Cars[k].SetCock(rear: true, AngleCock.Open);
                train.Cars[k + 1].SetCock(rear: false, AngleCock.Open);
            }
    }

    /// Stopped and held there: off the throttle, the independent on.
    private static void Hold(TrainControls c) => (c.Notch, c.Dynamic, c.Automatic, c.Independent) = (0, 0.0, 0.0, 1.0);

    /// Its order done: what it's to do then.
    private void Finish(Train train)
    {
        State = CrewState.Done;
        HeldBy = null;
        Hold(train.Controls);
        switch (Order?.Then)
        {
            case CrewThen.TieDown:
                foreach (var car in train.Cars)
                    car.Handbrake = true;
                train.Controls.Reverser = 0;
                State = CrewState.TiedDown;
                break;
            case CrewThen.Uncouple when Order.Leave > 0 && Order.Leave < train.Cars.Count:
                // (Left: so many cars from its leading end, its front car's end running towards its path's front.)
                Uncoupling = Way(train) > 0 ? Order.Leave - 1 : train.Cars.Count - 1 - Order.Leave;
                break;
        }
    }

    /// The automatic brake handle where it asks for a reduction (psi).
    private static double Handle(double reduction) =>
        AirBrake.Released + 1e-3 + (reduction - AirBrake.MinimumReduction) / (AirBrake.FullService - AirBrake.MinimumReduction) * (1.0 - AirBrake.Released - 1e-3);
}
