using Highball.Sim;
using Highball.World;

namespace Highball.Screens;

/// The PTC (I-ETMS) on the engine this player drives, where its cab has it (VehicleDef.Ptc), worked on their side as the alerter is:
/// from its lead unit's cab it reads the track ahead (Read: the speed limits set on it in the editor, a reduced one held till the
/// whole train's past it), and keeps the train to them:
///   late braking: where the train couldn't slow to a lower limit ahead in time from its speed (Reckon), it warns before it'd have to
///   brake;
///   over speed: over the limit it's under, it warns, and further over, brakes (Watch);
/// then it makes a penalty application (the driver's controls put to the automatic brake at full service, the throttle at idle and the
/// dynamic brake off, and held there) till the train's stopped. Track with no limit set has none: nothing's enforced there. It
/// starts cut out, enforcing nothing till its crew have taken it through its start-up with its eight keys (Press, PtcState, PtcPage).
public sealed partial class Ptc
{
    /// How far it reads behind the cab and ahead of it (metres: a mile and a quarter, five miles), as its screen shows (the cab a fifth
    /// of the way across it).
    public const double Behind = 2011.68, Ahead = 8046.72;

    /// How far ahead of the train's front it looks for its next target (metres: six miles).
    public const double Targets = 9656.064;

    /// How far past the strip's ends the track's read for the map (metres), for the tracks coming onto it to be laid out before they do.
    public const double Past = 400.0;

    /// How often it reads the track afresh (seconds).
    private const double Every = 0.25;

    /// Below this the train's taken as stopped (metres a second: about a mile an hour).
    private const double Moving = 0.45;

    private const double Mph = RailWerkz.Core.Settings.Units.MphPerMetrePerSecond;

    /// A stretch of a leg the track it reads runs over: the leg, how far along it the stretch starts and ends, and how far from the cab
    /// its start and end are.
    public readonly record struct Step(Leg Leg, double From, double To, double Start, double End);

    /// The limit the train's front's held to (mph) from one place to another (metres from the cab, behind it less than nought): the
    /// lowest of the track's under the whole train with its front there, and of the signals'; whether it's restricted speed.
    public readonly record struct Limit(double Start, double End, double Mph, bool Restricted = false);

    /// The next limit lower than the one it's under, or place to stop: what (mph), how far ahead of the train's front it starts
    /// (metres), and what it is.
    public readonly record struct Target(double Mph, double Distance, TargetKind Kind = TargetKind.Speed);

    /// A milepost sign by the way read: how far from the cab (behind it, less than nought), and its number.
    public readonly record struct Post(double Distance, double Number);

    /// A stretch of the way (metres from the cab) numbered on from one milepost to the next: its signs.
    public sealed record Miles(double From, double To, List<Post> Posts);

    /// A named place by the way read: how far from the cab, and its name.
    public readonly record struct Place(double Distance, string Name);

    /// The track read from a cab: the way on ahead and behind (over the track under the train, the way it came; on from it, as the
    /// turnouts are set), where the train is from the cab (its rear and
    /// front, along the way the cab faces), the limits along it, the one it's under now (none where none's set), and its next target;
    /// the stretches of it numbered by its milepost signs (furthest behind first), what the track under the train's front is (its type: Main, Siding), and whether
    /// the way on's known as far as targets are looked for (all its track read in).
    /// And the grade crossings along it (how far from the cab each is), and its named places.
    public sealed record Look(List<Step> Ahead, List<Step> Behind, double Rear, double Front, List<Limit> Limits, double? Current, Target? Next,
        List<Miles> Numbered, string? Track, bool Known, List<double> Crossings, List<Place> Places)
    {
        /// The places to stop at ahead (nearest first); the signals along it; the stretches at restricted speed; whether the train's in
        /// one; whether it's backing up, and how far back its block ends (and the signal there).
        public List<StopAt> Stops { get; init; } = [];
        public List<SignalMark> Signals { get; init; } = [];
        public List<(double Start, double End)> Slow { get; init; } = [];
        public bool Restricted { get; init; }
        public bool Reversing { get; init; }
        public (double Distance, int Id)? Fence { get; init; }

        /// The dispatcher's orders along it (metres from the cab); whether the train's front's on track that isn't PTC's, and how far
        /// on PTC's starts again.
        public List<(double Start, double End, TrackOrder Order)> Orders { get; init; } = [];
        public bool Off { get; init; }
        public double? Edge { get; init; }

        /// The milepost at a place (metres from the cab), as the stretch it's on is numbered: between two signs, so far between their
        /// numbers as it is between them; past the last on either side, a mile a mile on from it, counting the way they do. None with
        /// fewer than two signs to go by.
        public double? MilepostAt(double distance)
        {
            if (Numbered.Count == 0)
                return null;
            return At(Numbered.Find(m => distance < m.To) ?? Numbered[^1], distance);
        }

        private static double? At(Miles miles, double distance)
        {
            var posts = miles.Posts;
            if (posts.Count < 2)
                return null;
            var k = posts.FindIndex(p => p.Distance > distance);
            var (a, b) = k switch
            {
                < 0 => (posts[^2], posts[^1]),
                0 => (posts[0], posts[1]),
                _ => (posts[k - 1], posts[k]),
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

        /// The whole miles from one place to another (metres from the cab), where there's track: where each is, and its number.
        public IEnumerable<(double Distance, int Number)> WholeMiles(double from, double to)
        {
            from = Math.Max(from, Behind.Count > 0 ? -Behind[^1].End : 0.0);
            to = Math.Min(to, Ahead.Count > 0 ? Ahead[^1].End : 0.0);
            foreach (var miles in Numbered)
            {
                var (start, end) = (Math.Max(from, miles.From), Math.Min(to, miles.To));
                if (start >= end)
                    continue;
                // (Only one sign to go by: its own.)
                if (miles.Posts is [var only])
                {
                    if (only.Distance >= start && only.Distance <= end && Math.Abs(only.Number - Math.Round(only.Number)) < 1e-9)
                        yield return (only.Distance, (int)Math.Round(only.Number));
                    continue;
                }

                // (Between each pair of places the numbers are straight, the signs and the ends.)
                var knots = miles.Posts.Select(p => p.Distance).Where(d => d > start && d < end).Prepend(start).Append(end).ToList();
                for (var k = 0; k + 1 < knots.Count; k++)
                {
                    if (At(miles, knots[k]) is not { } a || At(miles, knots[k + 1]) is not { } b || Math.Abs(b - a) < 1e-9)
                        continue;
                    var (low, high) = (Math.Min(a, b), Math.Max(a, b));
                    for (var n = (int)Math.Ceiling(low); n <= high; n++)
                        if (Math.Abs(n - b) > 1e-9 || k + 2 == knots.Count)
                            yield return (knots[k] + (n - a) / (b - a) * (knots[k + 1] - knots[k]), n);
                }
            }
        }
    }

    /// A mile (metres).
    private const double MileLength = 1609.344;

    /// How far behind the cab it looks for milepost signs (metres): far enough to find the last one or two.
    private const double PostsBehind = 2.5 * MileLength;

    /// The most legs a walk takes (track that loops back on itself short enough).
    private const int MostLegs = 2000;

    /// The track read from a train's car's cab, looking the way it faces; its signals, as they're worked (none: not looked at), and as
    /// the PTC that's on it has come by them.
    public static Look Read(Railway railway, Train train, int car, Interlocking? signals = null, Ptc? on = null)
    {
        var unit = train.Cars[car];
        var cabFromFront = train.CentreOf(car) - unit.Facing * unit.Def.Length * 0.5;
        var (front, rear) = (Train.Margin, Train.Margin + Train.LengthOf(train.Cars));
        var (x0, x1) = unit.Facing > 0 ? (cabFromFront - rear, cabFromFront - front) : (front - cabFromFront, rear - cabFromFront);
        // (The legs under the train from the cab on to its front, and back to its rear, each run the way it's gone from the cab: the
        // way it took over them, however its turnouts have been thrown since; the way the cab faces, ahead.)
        var legs = train.Path.Legs;
        var (under, cab) = (legs.Count - 1, train.Path.Front - cabFromFront);
        while (cab < 0.0 && under > 0)
            cab += legs[--under].Length;
        cab = Math.Clamp(cab, 0.0, legs[under].Length);
        // (Back past the train's rear, the legs it came over, as the PTC on it has kept them.)
        List<Leg> toFront = [.. legs.Skip(under)], toRear = [.. legs.Take(under + 1).Reverse().Select(l => l.Reversed), .. (on?.TrainId == train.Id ? on._trail : []).Select(l => l.Reversed)];
        var (onward, along, backward, backAlong) = unit.Facing > 0 ? (toFront, cab, toRear, legs[under].Length - cab) : (toRear, legs[under].Length - cab, toFront, cab);
        var ahead = Walk(railway, onward, along, Targets + Math.Max(x1, 0.0));
        var behind = Walk(railway, backward, backAlong, Math.Max(Behind, Behind - x0) + Past);

        // (The track's own limits, then each held on past its end for the train's length: with its front at a place, the lowest of
        // those it's over.)
        var path = behind.AsEnumerable().Reverse().Select(s => (Leg: s.Leg.Reversed, Start: -s.End, End: -s.Start)).Concat(ahead.Select(s => (s.Leg, s.Start, s.End))).ToList();
        var seen = signals is null ? null : See(railway, signals, path, x0, x1, train.Id, on);
        var orders = signals is null ? [] : OrdersAlong(signals, path);
        var offTrack = on?.OffTrack(path) ?? [];
        bool Off(double at) => offTrack.Exists(o => o.Start <= at && at < o.End);
        var length = x1 - x0;
        var own = seen?.Holds ?? [];
        own.RemoveAll(k => Off(k.Start + 0.01));
        foreach (var s in behind)
            if (s.Leg.Segment.SpeedLimit is { } mph && !Off(-(s.Start + s.End) * 0.5))
                own.Add(new Keep(-s.End, -s.Start, mph, false, length));
        foreach (var s in ahead)
            if (s.Leg.Segment.SpeedLimit is { } mph && !Off((s.Start + s.End) * 0.5))
                own.Add(new Keep(s.Start, s.End, mph, false, length));
        // (The line's permanent speed ranges for the train's class and the way it's going.)
        // (Each piece of the path with how far along its segment, the way it's gone, the piece starts: behind, its step run backwards.)
        var pieces = behind.AsEnumerable().Reverse().Select(s => (s.Leg.Segment, !s.Leg.Forward, s.Leg.Length - s.To, -s.End, -s.Start))
            .Concat(ahead.Select(s => (s.Leg.Segment, s.Leg.Forward, s.From, s.Start, s.End))).ToList();
        var passenger = on?.Consist?.Type == "PASSENGER";
        foreach (var (start, end, mph) in railway.Lines.RangesAlong(pieces, passenger))
            if (!Off((start + end) * 0.5))
                own.Add(new Keep(start, end, mph, false, length));
        foreach (var (start, end, order) in orders)
            if (order.Kind == OrderKind.Slow && !Off(start + 0.01))
                own.Add(new Keep(start, end, order.Mph, false, length));
        var stops = seen?.Stops ?? [];
        // (Dark territory it holds no track warrant over, ahead: where it starts.)
        if (signals is not null && signals.Unwarranted(pieces, train.Id).Find(u => u.Start > x1) is { End: > 0.0 } dark)
            stops.Add(new StopAt(dark.Start - StopShort, TargetKind.Authority, -1));
        if (on is not null)
            stops.AddRange(on.OrderStops(orders, x1));
        stops.RemoveAll(s => Off(s.Distance + StopShort + 0.1));
        stops.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        var (first, last) = (behind.Count > 0 ? -behind[^1].End : 0.0, ahead.Count > 0 ? ahead[^1].End : 0.0);
        var breaks = own.SelectMany(o => (double[])[o.Start, o.End + o.Tail]).Append(first).Append(last)
            .Where(b => b >= first && b <= last).Distinct().Order().ToList();
        var limits = new List<Limit>();
        for (var k = 0; k + 1 < breaks.Count; k++)
        {
            var middle = (breaks[k] + breaks[k + 1]) * 0.5;
            (double Mph, bool Restricted)? lowest = null;
            foreach (var o in own)
                if (o.Start <= middle && middle < o.End + o.Tail && (lowest is not { } so || o.Mph < so.Mph || o.Mph == so.Mph && o.Restricted))
                    lowest = (o.Mph, o.Restricted);
            if (lowest is not { } held)
                continue;
            if (limits.Count > 0 && (limits[^1].Mph, limits[^1].Restricted) == held && Math.Abs(limits[^1].End - breaks[k]) < 1e-6)
                limits[^1] = limits[^1] with { End = breaks[k + 1] };
            else
                limits.Add(new Limit(breaks[k], breaks[k + 1], held.Mph, held.Restricted));
        }

        double? current = null;
        var restricted = false;
        foreach (var l in limits)
            if (l.Start <= x1 && x1 < l.End)
                (current, restricted) = (l.Mph, l.Restricted);
        var next = NextOf(limits, stops, current, x1);

        // (The milepost signs on the way read, and further behind for the last ones passed.)
        var posts = new List<(double Distance, double Number, string Line)>();
        void Gather(List<Step> steps, int way)
        {
            foreach (var s in steps)
                foreach (var post in railway.Mileposts.On(s.Leg.Segment))
                {
                    var along = (s.Leg.Forward ? post.T : 1.0 - post.T) * s.Leg.Length;
                    if (along >= s.From && along <= s.To)
                        posts.Add((way * (s.Start + along - s.From), post.Number, post.Line));
                }
        }

        var back = Walk(railway, backward, backAlong, Math.Max(PostsBehind, -x0));
        Gather(back, -1);
        Gather(ahead, 1);
        posts.AddRange(railway.Lines.AnchorsAlong(pieces));
        posts = [.. posts.DistinctBy(p => Math.Round(p.Distance, 2)).OrderBy(p => p.Distance)];
        var numbered = Number(posts, ahead, back);

        string? track = null;
        foreach (var s in ahead)
            if (s.Start <= x1 && x1 <= s.End)
            {
                track = s.Leg.Segment.Label;
                break;
            }

        // (The way on known: read as far as it's looked along, or to where the track ends, the ground past that read in.)
        var known = last >= Targets + x1 - 1.0;
        if (!known && ahead.Count > 0)
        {
            var (end, way) = railway.Place(ahead[^1].Leg, ahead[^1].To);
            known = railway.Network.IsLoaded(Tiles.Under((end.X, end.Z))) && railway.Network.IsLoaded(Tiles.Under((end.X + way.X * 50.0, end.Z + way.Z * 50.0)));
        }

        var (crossings, places) = Marks(railway, ahead, behind);
        return new Look(ahead, behind, x0, x1, limits, current, next, numbered, track, known, crossings, places)
        {
            Orders = orders, Off = Off(x1), Edge = offTrack.Find(o => o.Start <= x1 && x1 < o.End) is { End: > 0.0 } here && here.End < last - 0.01 ? here.End : null,
            Stops = stops, Signals = seen?.Marks ?? [], Slow = seen?.Slow ?? [], Restricted = restricted, Fence = seen?.Fence,
        };
    }

    /// The way as its milepost signs number it (in order, from the cab): one stretch where each sign's number goes on from the last's
    /// about as far as it is from it, along the same line (the same letters); where one doesn't, another starts, where the track
    /// turns from one subdivision's to another's between the two signs (or halfway).
    private static List<Miles> Number(List<(double Distance, double Number, string Line)> posts, List<Step> ahead, List<Step> behind)
    {
        var stretches = new List<Miles>();
        var from = double.NegativeInfinity;
        var run = new List<Post>();
        for (var k = 0; k < posts.Count; k++)
        {
            var (at, number, line) = posts[k];
            if (run.Count > 0)
            {
                var (miles, count) = ((at - run[^1].Distance) / MileLength, Math.Abs(number - run[^1].Number));
                if (line == posts[k - 1].Line && count < 1e-9 && miles < 0.5)
                    continue;
                var turned = run.Count > 1 && Math.Sign(number - run[^1].Number) != Math.Sign(run[^1].Number - run[^2].Number);
                if (line != posts[k - 1].Line || turned || count < miles * 0.5 || count > miles * 2.0)
                {
                    var (low, high) = (run[^1].Distance, at);
                    var middle = (low + high) * 0.5;
                    var name = NameAt(low);
                    var end = ahead.Select(s => (s.Start, s.Leg.Segment.Name)).Concat(behind.Select(s => (Start: -s.End, s.Leg.Segment.Name)))
                        .Where(s => s.Start > low && s.Start < high && s.Name != name).OrderBy(s => s.Start).Select(s => (double?)s.Start).FirstOrDefault() ?? middle;
                    stretches.Add(new Miles(from, end, run));
                    (from, run) = (end, []);
                }
            }

            run.Add(new Post(at, number));
        }

        if (run.Count > 0)
            stretches.Add(new Miles(from, double.PositiveInfinity, run));
        return stretches;

        string? NameAt(double distance)
        {
            var (steps, far) = distance < 0.0 ? (behind, -distance) : (ahead, distance);
            return steps.Find(s => s.Start <= far && far <= s.End).Leg.Segment?.Name;
        }
    }

    /// How near a crossing a segment is to be looked at for its road, and how near the way a station's sign stands to be on it (metres).
    private const double CrossingNear = 60.0, SignNear = 60.0;

    /// The grade crossings and the named places on the way read (from the cab): the stations with a sign by the track, and the
    /// control points that have been named.
    private static (List<double> Crossings, List<Place> Places) Marks(Railway railway, List<Step> ahead, List<Step> behind)
    {
        var steps = ahead.Select(s => (Step: s, Way: 1)).Concat(behind.Select(s => (Step: s, Way: -1))).ToList();
        var (crossings, places) = (new List<double>(), new List<Place>());

        // (Where something along a segment, so far along it as its part has it, is from the cab: none, off the stretch read.)
        static double? From((Step Step, int Way) s, double along)
        {
            var leg = s.Step.Leg;
            var on = leg.Forward ? along : leg.Length - along;
            return on >= s.Step.From - 0.01 && on <= s.Step.To + 0.01 ? s.Way * (s.Step.Start + on - s.Step.From) : null;
        }

        void Name(double at, string name)
        {
            name = string.Join(' ', name.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToUpperInvariant();
            if (name.Length > 0 && !places.Any(p => p.Name == name))
                places.Add(new Place(at, name));
        }

        var network = railway.Network;
        var tiles = new HashSet<Tile>();
        foreach (var (s, _) in steps)
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                    tiles.Add(new Tile(s.Leg.Segment.Tile.I + di, s.Leg.Segment.Tile.J + dj));
        foreach (var tile in tiles)
        {
            if (!network.TileObjects.TryGetValue(tile, out var objects))
                continue;
            foreach (var o in objects.Values)
                if (o.Kind == ObjectKind.Crossing)
                {
                    foreach (var s in steps)
                        if (s.Step.Leg.Segment.Part.DistanceTo((o.X, o.Z)) < CrossingNear)
                            foreach (var (lo, hi) in railway.CrossedSpans(s.Step.Leg.Segment))
                                if (From(s, (lo + hi) * 0.5) is { } at && !crossings.Any(c => Math.Abs(c - at) < 1.0))
                                    crossings.Add(at);
                }
                else if (o.Kind == ObjectKind.Sign && o.Model == SignMeshes.StationSign && steps.Count > 0)
                {
                    var s = steps.MinBy(x => x.Step.Leg.Segment.Part.DistanceTo((o.X, o.Z)));
                    var part = s.Step.Leg.Segment.Part;
                    if (part.DistanceTo((o.X, o.Z)) < SignNear && From(s, part.NearestShare((o.X, o.Z)) * part.Length) is { } at)
                        Name(at, o.Text);
                }
        }

        // (The line's named locations: each where it is, on the stretch read.)
        foreach (var location in railway.Lines.Locations.Where(l => l.Kind != LocationKind.Beyond))
            foreach (var s in steps)
            {
                var part = s.Step.Leg.Segment.Part;
                if (part.DistanceTo(location.At) < LineData.OnTrack && From(s, part.NearestShare(location.At) * part.Length) is { } at)
                {
                    Name(at, location.Name);
                    break;
                }
            }

        foreach (var (s, way) in steps)
            if (s.To >= s.Leg.Length - 0.01 && network.JunctionAt(s.Leg.End) is { } junction && !string.IsNullOrWhiteSpace(junction.Name))
                Name(way * s.End, junction.Name);
        return (crossings, places);
    }

    /// The track on from a place along a leg, so far (as its turnouts are set, throwing none), as far as it goes.
    public static List<Step> Walk(Railway railway, Leg leg, double along, double reach) => Walk(railway, [leg], along, reach);

    /// The track on from a place along the first of legs that run on from one another, so far: over them, then on as its turnouts are
    /// set (throwing none), as far as it goes.
    private static List<Step> Walk(Railway railway, List<Leg> legs, double along, double reach)
    {
        var steps = new List<Step>();
        var at = 0.0;
        var k = 0;
        Leg? next = legs[0];
        while (next is { } l && at < reach && steps.Count < MostLegs)
        {
            var span = Math.Min(l.Length - along, reach - at);
            if (span > 0.0)
                steps.Add(new Step(l, along, along + span, at, at + span));
            at += Math.Max(span, 0.0);
            along = 0.0;
            next = ++k < legs.Count ? legs[k] : railway.Onward(l, look: true);
        }

        return steps;
    }

    /// The train it's on (its id: -1, none), and the track as it last read it, and how far the train's gone since.
    public int TrainId { get; private set; } = -1;
    public Look? Last { get; private set; }
    private double _readIn, _moved;

    /// The legs the train it's on has come over back from its rear (nearest first, each run the way the train went over it), as far as
    /// its map reads behind and the train's length again; and the legs under it as they last were.
    private List<Leg> _trail = [], _under = [];

    /// Each track's lane on its map as last laid out (PtcScreen.Lay), for its tracks to stay where they were.
    public PtcLayout.Memory Map { get; } = new();

    /// The legs the train's rear has left since it was last looked at put at the trail's head (those it's backed onto again taken off),
    /// and the trail cut to as far as it's wanted; where the train's somewhere it doesn't join on from (moved, not run), begun afresh.
    private void Trail(Train train)
    {
        var legs = train.Path.Legs;
        while (_trail.Count > 0 && legs.Contains(_trail[0]))
            _trail.RemoveAt(0);
        var rear = _under.IndexOf(legs[0]);
        if (rear > 0)
            _trail.InsertRange(0, _under.Take(rear).Reverse());
        else if (rear < 0 && !(_under.Count > 0 && legs.Contains(_under[0])))
            _trail.Clear();
        if (_trail.Count > 0 && _trail[0].End != legs[0].Start)
            _trail.Clear();
        var (kept, want) = (0, Behind + Train.LengthOf(train.Cars) + 500.0);
        for (var gone = 0.0; kept < _trail.Count && gone < want; kept++)
            gone += _trail[kept].Length;
        _trail.RemoveRange(kept, _trail.Count - kept);
        _under = [.. legs];
    }

    /// How bright its screen is (a share of its full brightness: the dimmer key steps it down, then back to full).
    public float Brightness => Dims[_dim];
    private static readonly float[] Dims = [1f, 0.7f, 0.45f, 0.25f, 0.12f];
    private int _dim;

    /// Brought up to date for a frame (seconds since the last; none while the game's paused) for the train this player drives (none,
    /// not driving) and their controls for it; every train there is, for telling whether another's driving the engine it was on;
    /// its signals (none: not gone by); and whether its link with the office is up.
    public void Update(double dt, Railway railway, Train? train, TrainControls c, IReadOnlyList<Train> trains, Interlocking? signals = null, bool linked = true)
    {
        Follow(train, trains);
        ReadTerritory(railway);
        (_signals, _train, _railway) = (signals, train, railway);
        if (train is null || train.LeadUnit < 0 || !train.Cars[train.LeadUnit].Def.Ptc)
        {
            (TrainId, Last) = (-1, null);
            Quiet();
            return;
        }

        if (train.Id != TrainId)
        {
            (TrainId, Last, _readIn) = (train.Id, null, 0.0);
            (_trail, _under) = ([], []);
            Map.Clear();
            (_memory, _overrun) = (new Memory(), false);
            Quiet();
        }

        Trail(train);
        var v = Math.Abs(train.Velocity[train.LeadUnit]);
        _readIn -= dt;
        _moved += v * dt;
        _v = v;
        Way(train, c);
        if (_readIn <= 0.0 || Last is null)
        {
            (Last, _readIn, _moved) = (Read(railway, train, train.LeadUnit, signals, this), Every, 0.0);
            Reckon(railway, train);
            Territory();
            FindSharing(train, trains, signals);
        }

        var braking = Penalty;
        Office(dt, linked);
        Work(dt);
        Run(dt, train);
        Asks();
        _reverser = c.Reverser;
        Enforce(dt, train);
        if (Penalty && !braking)
            _penaltyAt = Milepost();

        // (Through a penalty, or a departure test, the driver's controls are put where it holds them, and held there: the throttle and the dynamic brake off,
        // the automatic brake at full service at least.)
        if (Holding)
            (c.Notch, c.Dynamic, c.Automatic) = (0, 0.0, Math.Max(c.Automatic, 1.0));
        if (Penalty && _emergency)
            c.Emergency = true;
    }

    /// The throttle and automatic brake to send for those given: through a penalty or a departure test, idle and full service (at least).
    public (int Notch, double Automatic) Sent(int notch, double automatic) => Holding ? (0, Math.Max(automatic, 1.0)) : (notch, automatic);
}
