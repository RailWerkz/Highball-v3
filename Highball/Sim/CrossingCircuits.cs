using Highball.World;

namespace Highball.Sim;

/// Every grade crossing's warning, worked as its track circuits work it. Each track its road crosses has an island over the road (and
/// IslandMargin past each edge, along the track), and an approach circuit out along the track each way, down every branch of the
/// turnouts in it, to where the crossing's Circuits say it starts (one on that branch), or AutoApproach out where they don't.
///
/// A train on an island works the crossing. One in an approach coming towards the road starts it WarningTime before it'd reach the
/// island at the speed it's doing (a constant warning time, as a predictor gives: a fast train and a slow one alike). One standing in
/// an approach keeps it working while its reverser's set to drive it towards the road and its throttle's open (it's about to come on);
/// otherwise it's held Hold seconds and let go. One going away (the train that's crossed) doesn't: the warning ends as its last car
/// clears the island. Its flashers start at once; its gates start down GateDelay later, taking GateTime to come down, or less (as little
/// as FastestDown) so they're down ClosedBefore seconds before the nearest train coming would reach the road; when it ends they take
/// GateTime to go back up, the flashers on till they're up.
///
/// The host works it (a single player's game is its own host); a joined player's copy takes each crossing's warning from the host's
/// snapshots and moves its gates on between them (Follow). Only crossings in the tiles round a train are looked at, their circuits laid
/// out from the track the first time they're wanted and again only once the track's changed or the crossing has.
public sealed class CrossingCircuits(Railway railway)
{
    /// Seconds of warning before a train reaches the island; how far past the road's edges the island runs (along a track crossing it
    /// square: further on the skew); slower than this (metres a second) a train's standing; how long a train stood in an approach holds
    /// the warning.
    public const double WarningTime = 30.0, IslandMargin = 5.0, Creep = 0.3, Hold = 15.0;

    /// How far out an approach runs where no start's set on it (about WarningTime at 60 mph), and the furthest a start may be.
    public const double AutoApproach = 800.0, MostApproach = 2500.0;

    /// How long after the flashers start the gates start down, how long they take to come down or go up, the least they may take to come
    /// down (a train coming fast, or close), and how long before a train reaches the road they're to be down (seconds).
    public const double GateDelay = 3.0, GateTime = 8.0, FastestDown = 4.0, ClosedBefore = 15.0;

    /// How far from a start's place its track may be found (metres).
    private const double StartReach = 8.0;

    /// How often the trains are looked at (seconds).
    private const double LookEvery = 0.05;

    /// A crossing's warning as it stands: on (something's coming, or on the island), how far down its gates are (0 up, 1 down), how long
    /// it's been on, how long it's held for a train standing in an approach, and how soon the nearest train coming reaches the road
    /// (seconds; none coming, never).
    public sealed class Warning
    {
        public bool On;
        public double Gates;

        /// How far down its gates were before the last step (drawn between it and Gates, as far as the clock's gone into the next).
        public double Before;
        public double Since;
        internal double Holding;
        internal double Arrives = double.PositiveInfinity;

        /// Whether its flashers flash: while it's on, and till its gates are back up.
        public bool Lit => On || Gates > 0.0;
    }

    /// A stretch of one segment in a track's circuits: from Lo to Hi along it (from its From node), its distance from the road along the
    /// track D = Origin + Slope * s (negative one way, positive the other; Slope +1 or -1).
    private readonly record struct Span(int Track, double Lo, double Hi, double Origin, int Slope);

    /// A crossing's circuits as laid out: the crossing they're for and the track's version then, each track's island (half its length
    /// along the track), each segment's stretches, and where each approach ends (the route's metres): at a start set, or of itself.
    private sealed class Circuit(RouteObject crossing, int version)
    {
        public RouteObject Crossing { get; } = crossing;
        public int Version { get; } = version;
        public List<double> Islands { get; } = [];
        public Dictionary<TrackSegment, List<Span>> Spans { get; } = [];
        public List<(double X, double Z, bool Set)> Ends { get; } = [];
    }

    private readonly Dictionary<int, Warning> _warnings = [];
    private TrackCache<int, Circuit>? _circuits;
    private double _owed;

    /// Every crossing working or with its gates not yet up, by id.
    public IReadOnlyDictionary<int, Warning> Warnings => _warnings;

    /// Where a crossing's approaches end (the route's metres; whether each is a start set on it, or where one stands of itself), as its
    /// circuits lie on the track now.
    public List<(double X, double Z, bool Set)> EndsOf(RouteObject crossing) => CircuitOf(crossing).Ends;

    /// A crossing's circuits, laid out again if the track or it has changed since (or track round it's been read in or let go:
    /// TrackCache).
    private Circuit CircuitOf(RouteObject crossing)
    {
        _circuits ??= new TrackCache<int, Circuit>(railway.Network);
        if (_circuits.TryGetValue(crossing.Id, out var known) && ReferenceEquals(known.Crossing, crossing))
            return known;
        var stamp = _circuits.Stamp;
        var circuit = Lay(crossing);
        // (Laid from the track round its tile, out along its approaches.)
        _circuits.Set(crossing.Id, circuit, circuit.Spans.Keys.Select(s => s.Tile).Append(crossing.Tile), stamp);
        return circuit;
    }

    private Circuit Lay(RouteObject crossing)
    {
        var network = railway.Network;
        var circuit = new Circuit(crossing, network.Version);
        if (Crossings.Lay(crossing, network.SegmentsNear, railway.ProfileOf, (_, _) => 0.0) is not { } layout)
            return circuit;

        // (Its starts set, each on the segment nearest it, so far along it from its From node.)
        var starts = new List<(TrackSegment Segment, double S, double X, double Z)>();
        for (var k = 0; k + 1 < crossing.Circuits.Length; k += 2)
            if (railway.Nearest((crossing.Circuits[k], crossing.Circuits[k + 1]), (1.0, 0.0), StartReach) is var (leg, along))
                starts.Add((leg.Segment, leg.Forward ? along : leg.Length - along, crossing.Circuits[k], crossing.Circuits[k + 1]));

        foreach (var track in layout.Tracks)
        {
            if (railway.Nearest(track.At, track.Way, 2.0) is not var (leg, along))
                continue;
            var index = circuit.Islands.Count;
            circuit.Islands.Add((layout.HalfWidth + IslandMargin) / Crossings.Sine(layout.Way, track.Way));
            var s = leg.Forward ? along : leg.Length - along;
            var seen = new HashSet<(TrackSegment, int)>();
            Walk(circuit, starts, index, leg.Segment, s, +1, +1, 0.0, seen);
            Walk(circuit, starts, index, leg.Segment, s, -1, -1, 0.0, seen);
        }

        return circuit;
    }

    /// A track's circuit out along a segment from s, dir along it (+1 towards its To), on the side side of the road (+1 or -1), from
    /// metres out already: on to a start set, or the furthest out it may run (AutoApproach where the crossing has none set, ending there
    /// of itself; else MostApproach); through a turnout down every way on, each its own walk. With starts set, one that ends without one
    /// is cut back to AutoApproach (and ends there, of itself).
    private void Walk(Circuit circuit, List<(TrackSegment Segment, double S, double X, double Z)> starts, int track, TrackSegment segment, double s, int dir,
        int side, double from, HashSet<(TrackSegment, int)> seen)
    {
        var mine = new List<(TrackSegment Segment, Span Span)>();
        for (var depth = 0; depth < 256; depth++)
        {
            if (!seen.Add((segment, side)))
                break;
            var length = segment.Part.Length;
            var most = starts.Count == 0 ? AutoApproach : MostApproach;
            var left = most - from;
            (TrackSegment Segment, double S, double X, double Z)? stop = null;
            foreach (var start in starts)
            {
                var ahead = (start.S - s) * dir;
                if (start.Segment == segment && ahead >= 0.0 && ahead <= left && (stop is null || ahead < (stop.Value.S - s) * dir))
                    stop = start;
            }

            var reach = stop is { } at ? (at.S - s) * dir : Math.Min(dir > 0 ? length - s : s, left);
            var end = s + dir * reach;
            mine.Add((segment, new Span(track, Math.Min(s, end), Math.Max(s, end), side * (from - dir * s), side * dir)));
            from += reach;
            if (stop is { } set)
            {
                circuit.Ends.Add((set.X, set.Z, true));
                Keep(circuit, mine);
                return;
            }

            var farthest = from >= most - 1e-6;
            List<Leg> ways = farthest ? [] : railway.Branches(new Leg(segment, dir > 0));
            if (ways.Count != 1)
            {
                // (It's as far out as it may run, the track ends, or it's come to a turnout's points: each way on its own walk.)
                foreach (var way in ways)
                    Walk(circuit, starts, track, way.Segment, way.Forward ? 0.0 : way.Length, way.Forward ? +1 : -1, side, from, seen);
                if (farthest && starts.Count == 0)
                {
                    var (place, _) = railway.Place(new Leg(segment, true), end);
                    circuit.Ends.Add((place.X, place.Z, false));
                }
                else if (ways.Count == 0)
                    CutBack(circuit, mine, side);
                Keep(circuit, mine);
                return;
            }

            (segment, dir) = (ways[0].Segment, ways[0].Forward ? +1 : -1);
            s = dir > 0 ? 0.0 : segment.Part.Length;
        }

        CutBack(circuit, mine, side);
        Keep(circuit, mine);
    }

    /// A walk that ended without a start cut back to AutoApproach out, its end there (of itself) kept if it reached so far.
    private void CutBack(Circuit circuit, List<(TrackSegment Segment, Span Span)> mine, int side)
    {
        for (var k = mine.Count - 1; k >= 0; k--)
        {
            var (segment, span) = mine[k];
            double Out(double s) => side * (span.Origin + span.Slope * s);
            var (near, far) = Out(span.Lo) < Out(span.Hi) ? (span.Lo, span.Hi) : (span.Hi, span.Lo);
            if (Out(near) >= AutoApproach)
            {
                mine.RemoveAt(k);
                continue;
            }

            if (Out(far) > AutoApproach)
            {
                var cut = (side * AutoApproach - span.Origin) / span.Slope;
                mine[k] = (segment, span with { Lo = Math.Min(near, cut), Hi = Math.Max(near, cut) });
                var (place, _) = railway.Place(new Leg(segment, true), cut);
                circuit.Ends.Add((place.X, place.Z, false));
            }
        }
    }

    private static void Keep(Circuit circuit, List<(TrackSegment Segment, Span Span)> mine)
    {
        foreach (var (segment, span) in mine)
        {
            if (!circuit.Spans.TryGetValue(segment, out var list))
                circuit.Spans[segment] = list = [];
            list.Add(span);
        }

        mine.Clear();
    }

    /// The host's step: the crossings round the trains looked at every LookEvery seconds, each one's warning on or off as they find it;
    /// every crossing's gates moved on.
    public void Step(double seconds, IReadOnlyList<Train> trains)
    {
        _owed += seconds;
        if (_owed >= LookEvery)
        {
            var dt = _owed;
            _owed = 0.0;
            var crossings = new Dictionary<int, RouteObject>();
            foreach (var tile in trains.SelectMany(t => t.Path.Legs).Select(l => l.Segment.Tile).Distinct())
                foreach (var o in railway.Network.ObjectsAround(tile))
                    if (o.Kind == ObjectKind.Crossing)
                        crossings[o.Id] = o;
            foreach (var id in _warnings.Keys)
                if (!crossings.ContainsKey(id) && railway.Network.Objects.TryGetValue(id, out var gone) && gone.Kind == ObjectKind.Crossing)
                    crossings[id] = gone;
            foreach (var crossing in crossings.Values)
                Look(crossing, trains, dt);
        }

        Move(seconds);
    }

    /// A joined player's: the gates moved on between the host's snapshots (each warning as the last snapshot had it).
    public void Follow(double seconds) => Move(seconds);

    /// Each crossing's gates moved on: on, down once it's been on GateDelay (in GateTime, or as much faster as they need to be down
    /// ClosedBefore the train coming reaches the road); off, up; one off with its gates up let go.
    private void Move(double seconds)
    {
        foreach (var (id, warning) in _warnings.ToList())
        {
            warning.Before = warning.Gates;
            if (warning.On)
            {
                warning.Since += seconds;
                warning.Arrives -= seconds;
                if (warning.Since >= GateDelay && warning.Gates < 1.0)
                {
                    // (The time they've got: to ClosedBefore the train's due, but never less than FastestDown takes them the way left.)
                    var left = 1.0 - warning.Gates;
                    var rate = Math.Max(1.0 / GateTime, left / Math.Max(warning.Arrives - ClosedBefore, FastestDown * left));
                    warning.Gates = Math.Min(1.0, warning.Gates + seconds * rate);
                }
            }
            else
            {
                warning.Since = 0.0;
                warning.Gates = Math.Max(0.0, warning.Gates - seconds / GateTime);
                if (warning.Gates <= 0.0)
                    _warnings.Remove(id);
            }
        }
    }

    /// One crossing's warning on or off as the trains on its circuits find it.
    private void Look(RouteObject crossing, IReadOnlyList<Train> trains, double dt)
    {
        var circuit = CircuitOf(crossing);
        var (want, present, arrives) = (false, false, double.PositiveInfinity);
        foreach (var train in trains)
        {
            // (Where on each track's circuits it lies: its nearest and furthest distance out, and at its nearest, which way along the
            // track it moves for each metre it moves towards its front.)
            var reach = new (double Lo, double Hi, double Nearest, int Grows)[circuit.Islands.Count];
            for (var k = 0; k < reach.Length; k++)
                reach[k] = (double.MaxValue, double.MinValue, double.MaxValue, 0);
            var legs = train.Path.Legs;
            for (var i = 0; i < legs.Count; i++)
            {
                var leg = legs[i];
                if (!circuit.Spans.TryGetValue(leg.Segment, out var spans))
                    continue;
                var (a, b) = (i == 0 ? train.Path.Rear : 0.0, i == legs.Count - 1 ? train.Path.Front : leg.Length);
                var (sa, sb) = leg.Forward ? (a, b) : (leg.Length - a, leg.Length - b);
                var (lo, hi) = (Math.Min(sa, sb), Math.Max(sa, sb));
                var legWay = leg.Forward ? 1 : -1;
                foreach (var span in spans)
                {
                    var (from, to) = (Math.Max(lo, span.Lo), Math.Min(hi, span.Hi));
                    if (from > to)
                        continue;
                    ref var r = ref reach[span.Track];
                    foreach (var d in (ReadOnlySpan<double>)[span.Origin + span.Slope * from, span.Origin + span.Slope * to])
                    {
                        (r.Lo, r.Hi) = (Math.Min(r.Lo, d), Math.Max(r.Hi, d));
                        if (Math.Abs(d) < Math.Abs(r.Nearest))
                            (r.Nearest, r.Grows) = (d, span.Slope * legWay);
                    }
                }
            }

            for (var k = 0; k < reach.Length; k++)
            {
                var (lo, hi, nearest, grows) = reach[k];
                if (lo > hi)
                    continue;
                var island = circuit.Islands[k];
                if (lo <= island && hi >= -island)
                {
                    (want, arrives) = (true, 0.0);
                    continue;
                }

                // (Towards the road: metres a second it's closing on it; and whether its reverser and throttle would drive it so.)
                var toward = -Math.Sign(nearest) * grows * train.Speed;
                var drive = -Math.Sign(nearest) * grows * train.Controls.Reverser * train.LeadFacing;
                if (toward > -Creep)
                    present = true;
                var eta = toward > Creep ? (Math.Abs(nearest) - island) / toward : double.PositiveInfinity;
                arrives = Math.Min(arrives, eta);
                if (eta <= WarningTime)
                    want = true;
                else if (Math.Abs(train.Speed) <= Creep && drive > 0 && train.Controls.Notch > 0)
                    want = true;
            }
        }

        _warnings.TryGetValue(crossing.Id, out var warning);
        if (want)
        {
            warning ??= _warnings[crossing.Id] = new Warning();
            (warning.On, warning.Holding, warning.Arrives) = (true, Hold, arrives);
        }
        else if (warning is { On: true })
        {
            // (Nothing coming: off at once, the train that's crossed leaving. One stood in an approach: held a while.)
            warning.Holding -= dt;
            if (!present || warning.Holding <= 0.0)
                warning.On = false;
        }
    }

    /// A host's snapshot taken in: each crossing it says is working or has its gates not yet up, as it has it; the rest off.
    public void Take(IReadOnlyList<(int Crossing, bool On, double Gates)> told)
    {
        foreach (var id in _warnings.Keys.Where(id => !told.Any(t => t.Crossing == id)).ToList())
            _warnings.Remove(id);
        foreach (var (id, on, gates) in told)
        {
            if (!_warnings.TryGetValue(id, out var warning))
                _warnings[id] = warning = new Warning();
            if (on && !warning.On)
                warning.Since = 0.0;
            (warning.On, warning.Gates) = (on, double.IsFinite(gates) ? Math.Clamp(gates, 0.0, 1.0) : 0.0);
        }
    }
}
