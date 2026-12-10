using Highball.Sim;

namespace Highball.Screens;

/// The PTC (I-ETMS) on the engine this player drives, where its cab has it (VehicleDef.Ptc), worked on their side as the alerter is:
/// from its lead unit's cab it reads the track ahead (Read: the speed limits set on it in the editor, a reduced one held till the
/// whole train's past it), and keeps the train to them:
///   late braking: where the train couldn't slow to a lower limit ahead in time from its speed (braking at BrakingRate after
///   BrakingDelay), it warns WarnSeconds before it'd have to brake;
///   over speed: more than OverMph over the limit it's under, it warns, and brakes OverSeconds later if it's still over;
/// then it makes a penalty application (the driver's controls put to the automatic brake at full service, the throttle at idle and the
/// dynamic brake off, and held there) till the train's stopped. Track with no limit set has none: nothing's enforced there.
public sealed class Ptc
{
    /// How far it reads behind the cab and ahead of it (metres: three quarters of a mile, three miles), as its screen shows (the cab
    /// a fifth of the way across it).
    public const double Behind = 1207.008, Ahead = 4828.032;

    /// How often it reads the track afresh (seconds).
    private const double Every = 0.25;

    /// The braking it counts on (metres a second each second: about half a mile an hour a second, a heavy freight's full service), and
    /// how long the brakes take to come on (seconds).
    private const double BrakingRate = 0.25, BrakingDelay = 8.0;

    /// How long before it'd have to brake it warns (seconds).
    private const double WarnSeconds = 30.0;

    /// How far over a limit is over speed (mph), and how long that's let go on before it brakes (seconds).
    private const double OverMph = 3.0, OverSeconds = 10.0;

    /// Below this the train's taken as stopped (metres a second: about a mile an hour).
    private const double Moving = 0.45;

    private const double Mph = RailWerkz.Core.Settings.Units.MphPerMetrePerSecond;

    /// A stretch of a leg the track it reads runs over: the leg, how far along it the stretch starts and ends, and how far from the cab
    /// its start and end are.
    public readonly record struct Step(Leg Leg, double From, double To, double Start, double End);

    /// The limit the train's front's held to (mph) from one place to another (metres from the cab, behind it less than nought): the
    /// lowest of the track's under the whole train with its front there.
    public readonly record struct Limit(double Start, double End, double Mph);

    /// The next limit lower than the one it's under: what (mph), and how far ahead of the train's front it starts (metres).
    public readonly record struct Target(double Mph, double Distance);

    /// A milepost sign by the way read: how far from the cab (behind it, less than nought), and its number.
    public readonly record struct Post(double Distance, double Number);

    /// The track read from a cab: the way on ahead and behind (as the turnouts are set), where the train is from the cab (its rear and
    /// front, along the way the cab faces), the limits along it, the one it's under now (none where none's set), and its next target;
    /// the milepost signs along it (nearest behind first), and the name of the track under the train's front (none where none's set).
    public sealed record Look(List<Step> Ahead, List<Step> Behind, double Rear, double Front, List<Limit> Limits, double? Current, Target? Next,
        List<Post> Posts, string? Track)
    {
        /// The milepost at a place (metres from the cab): between two signs, so far between their numbers as it is between them; past
        /// the last on either side, a mile a mile on from it, counting the way they do. None with fewer than two signs to go by.
        public double? MilepostAt(double distance)
        {
            if (Posts.Count < 2)
                return null;
            var k = Posts.FindIndex(p => p.Distance > distance);
            var (a, b) = k switch
            {
                < 0 => (Posts[^2], Posts[^1]),
                0 => (Posts[0], Posts[1]),
                _ => (Posts[k - 1], Posts[k]),
            };
            var span = b.Distance - a.Distance;
            if (span <= 1e-6)
                return null;
            if (k > 0)
                return a.Number + (b.Number - a.Number) * (distance - a.Distance) / span;
            // (Past the end: a mile a mile, the way the numbers run.)
            var (from, sign) = k < 0 ? (b, Math.Sign(b.Number - a.Number)) : (a, Math.Sign(b.Number - a.Number));
            return from.Number + sign * (distance - from.Distance) / MileLength;
        }

        /// The whole miles from one place to another (metres from the cab): where each is, and its number.
        public IEnumerable<(double Distance, int Number)> WholeMiles(double from, double to)
        {
            if (MilepostAt(from) is not { } m0 || MilepostAt(to) is not { } m1)
                yield break;
            // (Between each pair of places the numbers are straight, the signs and the ends.)
            var knots = Posts.Select(p => p.Distance).Where(d => d > from && d < to).Prepend(from).Append(to).ToList();
            for (var k = 0; k + 1 < knots.Count; k++)
            {
                if (MilepostAt(knots[k]) is not { } a || MilepostAt(knots[k + 1]) is not { } b || Math.Abs(b - a) < 1e-9)
                    continue;
                var (low, high) = (Math.Min(a, b), Math.Max(a, b));
                for (var n = (int)Math.Ceiling(low); n <= high; n++)
                    if (n != high || k + 2 == knots.Count)
                        yield return (knots[k] + (n - a) / (b - a) * (knots[k + 1] - knots[k]), n);
            }
        }
    }

    /// A mile (metres).
    private const double MileLength = 1609.344;

    /// How far behind the cab it looks for milepost signs (metres): far enough to find the last one or two.
    private const double PostsBehind = 2.5 * MileLength;

    /// The most legs a walk takes (track that loops back on itself short enough).
    private const int MostLegs = 2000;

    /// The track read from a train's car's cab, looking the way it faces.
    public static Look Read(Railway railway, Train train, int car)
    {
        var unit = train.Cars[car];
        var cabFromFront = train.CentreOf(car) - unit.Facing * unit.Def.Length * 0.5;
        var (front, rear) = (Train.Margin, Train.Margin + Train.LengthOf(train.Cars));
        var (x0, x1) = unit.Facing > 0 ? (cabFromFront - rear, cabFromFront - front) : (front - cabFromFront, rear - cabFromFront);
        var (leg, along) = train.Path.At(cabFromFront);
        if (unit.Facing < 0)
            (leg, along) = (leg.Reversed, leg.Length - along);
        var ahead = Walk(railway, leg, along, Ahead + Math.Max(x1, 0.0));
        var behind = Walk(railway, leg.Reversed, leg.Length - along, Math.Max(Behind, -x0));

        // (The track's own limits, then each held on past its end for the train's length: with its front at a place, the lowest of
        // those it's over.)
        var own = new List<(double Start, double End, double Mph)>();
        foreach (var s in behind)
            if (s.Leg.Segment.SpeedLimit is { } mph)
                own.Add((-s.End, -s.Start, mph));
        foreach (var s in ahead)
            if (s.Leg.Segment.SpeedLimit is { } mph)
                own.Add((s.Start, s.End, mph));
        var length = x1 - x0;
        var (first, last) = (behind.Count > 0 ? -behind[^1].End : 0.0, ahead.Count > 0 ? ahead[^1].End : 0.0);
        var breaks = own.SelectMany(o => (double[])[o.Start, o.End + length]).Append(first).Append(last)
            .Where(b => b >= first && b <= last).Distinct().Order().ToList();
        var limits = new List<Limit>();
        for (var k = 0; k + 1 < breaks.Count; k++)
        {
            var middle = (breaks[k] + breaks[k + 1]) * 0.5;
            double? lowest = null;
            foreach (var o in own)
                if (o.Start <= middle && middle < o.End + length)
                    lowest = Math.Min(lowest ?? double.MaxValue, o.Mph);
            if (lowest is not { } held)
                continue;
            if (limits.Count > 0 && limits[^1].Mph == held && Math.Abs(limits[^1].End - breaks[k]) < 1e-6)
                limits[^1] = limits[^1] with { End = breaks[k + 1] };
            else
                limits.Add(new Limit(breaks[k], breaks[k + 1], held));
        }

        double? current = null;
        foreach (var l in limits)
            if (l.Start <= x1 && x1 < l.End)
                current = l.Mph;
        Target? next = null;
        foreach (var l in limits)
            if (l.Start > x1 && l.Mph < (current ?? double.MaxValue))
            {
                next = new Target(l.Mph, l.Start - x1);
                break;
            }

        // (The milepost signs on the way read, and further behind for the last ones passed.)
        var posts = new List<Post>();
        void Gather(List<Step> steps, int way)
        {
            foreach (var s in steps)
                foreach (var post in railway.Mileposts.On(s.Leg.Segment))
                {
                    var along = (s.Leg.Forward ? post.T : 1.0 - post.T) * s.Leg.Length;
                    if (along >= s.From && along <= s.To)
                        posts.Add(new Post(way * (s.Start + along - s.From), post.Number));
                }
        }

        Gather(Walk(railway, leg.Reversed, leg.Length - along, Math.Max(PostsBehind, -x0)), -1);
        Gather(ahead, 1);
        posts = [.. posts.DistinctBy(p => Math.Round(p.Distance, 2)).OrderBy(p => p.Distance)];

        string? track = null;
        foreach (var s in ahead)
            if (s.Start <= x1 && x1 <= s.End)
            {
                track = s.Leg.Segment.Name;
                break;
            }

        return new Look(ahead, behind, x0, x1, limits, current, next, posts, track);
    }

    /// The track on from a place along a leg, so far (as its turnouts are set, throwing none), as far as it goes.
    public static List<Step> Walk(Railway railway, Leg leg, double along, double reach)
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

    /// The train it's on (its id: -1, none), and the track as it last read it, and how far the train's gone since.
    public int TrainId { get; private set; } = -1;
    public Look? Last { get; private set; }
    private double _readIn, _moved;

    /// How long it's been over speed (seconds).
    private double _over;

    /// Whether its penalty's on (the controls sent are Sent's, not the driver's).
    public bool Penalty { get; private set; }

    /// How long till it brakes (whole seconds), while it warns.
    public int? Warning { get; private set; }

    /// Brought up to date for a frame (seconds since the last; none while the game's paused) for the train this player drives (none,
    /// not driving) and their controls for it.
    public void Update(double dt, Railway railway, Train? train, TrainControls c)
    {
        if (train is null || train.LeadUnit < 0 || !train.Cars[train.LeadUnit].Def.Ptc)
        {
            (TrainId, Last, Penalty, Warning, _over) = (-1, null, false, null, 0.0);
            return;
        }

        if (train.Id != TrainId)
            (TrainId, Last, Penalty, Warning, _over, _readIn) = (train.Id, null, false, null, 0.0, 0.0);
        var v = Math.Abs(train.Velocity[train.LeadUnit]);
        _readIn -= dt;
        _moved += v * dt;
        if (_readIn <= 0.0 || Last is null)
            (Last, _readIn, _moved) = (Read(railway, train, train.LeadUnit), Every, 0.0);

        if (Penalty)
        {
            Warning = null;
            if (v < Moving)
                Penalty = false;
        }
        else
        {
            var mph = v * Mph;
            var left = double.MaxValue;
            // (Late braking: each lower limit ahead, while it's going ahead: how long till it couldn't slow to it in time.)
            if (c.Reverser >= 0 && v >= Moving)
                foreach (var limit in Last.Limits)
                {
                    var room = limit.Start - Last.Front - _moved;
                    var to = limit.Mph / Mph;
                    if (room < -1.0 || to >= v)
                        continue;
                    left = Math.Min(left, (room - Needs(v, to)) / v);
                }

            _over = Last.Current is { } current && mph > current + OverMph ? _over + dt : 0.0;
            if (_over > 0.0)
                left = Math.Min(left, OverSeconds - _over);
            Penalty = left <= 0.0;
            Warning = !Penalty && left <= WarnSeconds ? (int)Math.Ceiling(left) : null;
        }

        // (Through a penalty the driver's controls are put where it holds them, and held there: the throttle and the dynamic brake off,
        // the automatic brake at full service at least.)
        if (Penalty)
            (c.Notch, c.Dynamic, c.Automatic) = (0, 0.0, Math.Max(c.Automatic, 1.0));
    }

    /// How far braking takes to slow from one speed to another (metres a second; metres), as it counts on braking.
    private static double Needs(double v, double to) => v * BrakingDelay + (v * v - to * to) / (2.0 * BrakingRate);

    /// How far the train would go stopping if it braked now (its speed, metres a second; metres): SD on its screen.
    public static double StoppingDistance(double v) => Needs(v, 0.0);

    /// How far the train's front is from where it'd be warned of the nearest lower limit ahead it'd have to brake for, at its speed
    /// (metres a second; metres, none past it): WD on its screen. None where there's no lower limit ahead, or it's stopped.
    public static double? WarningDistance(Look look, double v)
    {
        if (v < Moving)
            return null;
        double? nearest = null;
        foreach (var limit in look.Limits)
        {
            var room = limit.Start - look.Front;
            var to = limit.Mph / Mph;
            if (room < -1.0 || to >= v)
                continue;
            nearest = Math.Min(nearest ?? double.MaxValue, Math.Max(room - Needs(v, to) - v * WarnSeconds, 0.0));
        }

        return nearest;
    }

    /// The throttle and automatic brake to send for those given: through a penalty, idle and full service (at least).
    public (int Notch, double Automatic) Sent(int notch, double automatic) => Penalty ? (0, Math.Max(automatic, 1.0)) : (notch, automatic);
}
