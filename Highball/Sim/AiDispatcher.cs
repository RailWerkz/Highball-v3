using Highball.App;
using Highball.World;
using PlaceEnds = ((double X, double Z) From, (double X, double Z) To);

namespace Highball.Sim;

/// The AI dispatcher (the host's, Settings.AiDispatcher): runs every subdivision no player has. Each train with an AI crew ordered to a
/// place gets its way there over the signals' routes (control point to control point, the shortest), cut into sections at the control
/// points, and the passing places on it (a control point with more than one track on to the next that comes back to the same way: a
/// siding beside the main). What it may run over is planned on a background job (AiDispatcher.Plan) from a copy of what it needs: from
/// where each train is to the next passing place, and a track there it fits, reserved for it, nothing reserved the other way over the same
/// track. A route's then lined (Interlocking.Route, cleared once) at each control point within its lookahead (Reach) into track reserved
/// for it, where the interlocking lets it. Nearest first; one refused, none past it. Its way's never through yard or industry track.
public sealed partial class AiDispatcher
{
    /// How often it looks (seconds), how many control points ahead it lines, and how far ahead in running time.
    private const double LookEvery = 1.0, LookBraking = 0.3, LookMargin = 1500.0, Favoured = 0.25, Shunned = 20.0;
    private const int LookControlPoints = 2;

    /// How far it looks for the first signal ahead of a train (metres), the most signals it goes through finding its way, and the most
    /// times a way's found again from a passing place's track that's not on the way.
    private const double FirstSignalReach = 8000.0, SwitchingReach = 2000.0;
    private const int MostSignals = 2000, MostTurns = 20;

    /// The priority of a train whose symbol doesn't read (its sheet's High or Low a step either side).
    private const int Unread = 5;

    private static readonly Lazy<JobStream> Jobs = new(() => new JobStream("Dispatcher", 0.05));

    private readonly Dictionary<int, Way> _ways = [];

    /// What each train's had reserved (segment: which way it runs over it, and whether it's where it'd stand clear), and the track each
    /// takes through each passing place (by the signal it enters at: the signal at the far end of that track), as last planned.
    private Dictionary<int, Dictionary<int, Hold>> _held = [];
    private Dictionary<int, Dictionary<int, int>> _choices = [];

    /// A plan just made on the job, not yet taken in.
    private volatile Planned? _planned;
    private double _wait;

    /// A stretch of a train's way from a signal (a control point's, but for the first) to the next control point's (through the
    /// automatics between), or to where the way ends: its routes, its track (each segment, and whether it's run from its From), how long.
    internal sealed record Section(TrackSignal Entry, List<SignalRoute> Routes, TrackSignal? Exit, (int Id, bool Forward)[] Track, double Length);

    /// A passing place: the tracks from its control point on to the next that come back to the way (the way's own first), and each's
    /// own track (what no other of them runs over).
    internal sealed record Passing(Section[] Tracks, HashSet<int>[] Own);

    /// Tiles: those it was found over (and round them, TrackCache.Margin), a tile among them read in or let go finding it again; Planned:
    /// when it was found (Environment.TickCount64), a tile read in or let go anywhere else finding it again a while after (Refound).
    private sealed record Way(List<Section> Sections, Passing?[] Places, int Version, PlaceEnds Place, List<(TrackJunction Junction, int Set)>? Tail,
        HashSet<Tile> Tiles, long Planned);

    /// How long after it was found a way's found again once track's been read in or let go anywhere other than round it (ms): track read
    /// in further on may give it a shorter way, but every train's isn't found again at every tile streamed.
    private const long Refound = 5000;

    /// The tiles track's been read in or let go in since the ways were last looked at (TrackNetwork.StreamedTiles), and when that last was.
    private HashSet<Tile>? _streamed;
    private long _streamedAt = long.MinValue;

    /// The routes on from the first signal ahead of a train to its place, as last found (none: no way found, or it's not dispatched).
    public IReadOnlyList<SignalRoute>? WayOf(int train) => _ways.TryGetValue(train, out var way) ? [.. way.Sections.SelectMany(s => s.Routes)] : null;

    /// Why each AI crew's train it's dispatching isn't let on further, as the board's told (empty: nothing's holding it but its crew's own
    /// reading of the track).
    private Dictionary<int, string> _why = [];

    /// What held each train from more in the last plan.
    private Dictionary<int, Blocker> _blocked = [];

    /// Why the dispatcher's holding a train, in words ("" if it isn't).
    public string WhyOf(int train) => _why.GetValueOrDefault(train, "");

    /// The most a train may be moving and be taken as standing (metres a second).
    private const double Standing = 0.05;

    public void Step(Simulation sim, double seconds)
    {
        _wait -= seconds;
        if (_wait > 0.0)
            return;
        _wait = LookEvery;
        if (!RailWerkz.Core.Settings.Settings.Current.AiDispatcher)
        {
            (_held, _choices, _blocked, _why) = ([], [], [], []);
            _ways.Clear();
            return;
        }

        if (_planned is { } planned)
        {
            _planned = null;
            (_held, _choices, _blocked) = (planned.Held, planned.Choices, planned.Blocked);
        }

        _why = [];
        Dark(sim);
        Switching(sim);

        var views = new List<TrainView>();
        var seen = new HashSet<int>();
        var found = new List<(Train Train, Way Way, (int Id, bool Forward)[] Under, double ToFirst, bool Short)>();
        foreach (var (id, crew) in sim.Crews.ToList())
        {
            if (crew.Order is not { How: CrewHow.ToPlace, Place: { } place } order || crew.State != CrewState.Running
                || sim.Trains.FirstOrDefault(t => t.Id == id) is not { } train)
                continue;
            // (To a yard: a track there, else held short of it.)
            var into = ToYard(sim, train, order, place);
            if (!into && YardAt(sim.Railway.Lines, place) is { } yard)
                _why.TryAdd(id, $"NO TRACK FREE AT {yard.Name.ToUpperInvariant()}");
            if (crew.Order?.Place is not { } to)
                continue;
            // (Its head in dark track (a yard's), or a switch against it: lined on through it to a signal, or to its place.)
            if (crew.HeldBy == StopKind.Switch || TrackCircuit.IsDark(Head(train).Segment))
                LineOut(sim, train, to);
            if (WayFor(sim, train, to) is not var (way, under, toFirst))
                continue;

            seen.Add(id);
            found.Add((train, way, under, toFirst, !into));
        }

        // (Which train's nearest each control point: only it has a route lined there, another behind it waiting its turn.)
        var nearest = new Dictionary<int, (int Train, double At)>();
        foreach (var (train, way, _, toFirst, _) in found)
        {
            var at = toFirst;
            foreach (var section in way.Sections)
            {
                if (!nearest.TryGetValue(section.Entry.Id, out var had) || at < had.At)
                    nearest[section.Entry.Id] = (train.Id, at);
                at += section.Length;
            }
        }

        foreach (var (train, way, under, toFirst, holdShort) in found)
        {
            // (Held short of a yard with no track for it: not lined into it.)
            var priority = PriorityOf(sim, train);
            var reach = holdShort ? Math.Min(Reach(way, toFirst, train, priority), way.Sections.Count - 2) : Reach(way, toFirst, train, priority);
            Line(sim, train, way, reach, nearest);
            views.Add(View(sim, train, way, under, toFirst, reach));
        }

        foreach (var id in _ways.Keys.Where(k => !seen.Contains(k)).ToList())
            _ways.Remove(id);
        foreach (var id in _yardTracks.Keys.Where(k => !seen.Contains(k)).ToList())
            _yardTracks.Remove(id);
        if (views.Count == 0 || Jobs.Value.Busy)
            return;
        // (Every other train: planned round as holding the track it's on, the way it's running (standing, the way its path runs).)
        var others = sim.Trains.Where(t => !seen.Contains(t.Id))
            .Select(t => (t.Id, t.Path.Legs.Select(l => (l.Segment.Id, l.Forward != t.Speed < -Standing)).ToArray())).ToList();
        var (held, choices) = (_held, _choices);
        Jobs.Value.TryRun([(new Job("Dispatcher", () => _planned = Plan(views, others, held, choices)), views.Count)]);
    }

    /// A train's way (found again where the track, the first signal ahead or what's chosen for it has changed), the track under it and
    /// on to the first signal (each segment, and whether it's run from its From), and how far that signal is; none, no way to its place.
    private (Way Way, (int Id, bool Forward)[] Under, double ToFirst)? WayFor(Simulation sim, Train train, PlaceEnds place)
    {
        var network = sim.Railway.Network;
        if (FirstAhead(sim.Railway, train, place) is not var (first, toFirst, under))
        {
            _ways.Remove(train.Id);
            return null;
        }

        LookAtStreamed(network);
        var choices = _choices.GetValueOrDefault(train.Id);
        var version = HashCode.Combine(network.EditVersion, first.Id, choices is null ? 0 : choices.Aggregate(0, (h, c) => h ^ HashCode.Combine(c.Key, c.Value)), train.Symbol);
        var now = Environment.TickCount64;
        if (!_ways.TryGetValue(train.Id, out var way) || way.Version != version || way.Place != place ||
            _streamedAt > way.Planned && now - way.Planned >= Refound)
        {
            var (sections, tail) = Build(sim.Signals, sim.Railway, first, place, choices, train.Symbol);
            Passing?[] places = [.. sections.Select((_, k) => PassingAt(sim.Signals, network, sections, k))];
            way = new Way(sections, places, version, place, tail, WayTiles(first, sections, places, tail), now);
            _ways[train.Id] = way;
        }

        return way.Sections.Count == 0 ? null : (way, under, toFirst);
    }

    /// Ways found over a tile track's been read in or let go in (or round it) dropped, to be found again; and when track was last.
    private void LookAtStreamed(TrackNetwork network)
    {
        _streamed ??= network.StreamedTiles.Listen();
        if (_streamed.Count == 0)
            return;
        _streamedAt = Environment.TickCount64;
        foreach (var (id, way) in _ways.ToList())
            if (way.Tiles.Overlaps(_streamed))
                _ways.Remove(id);
        _streamed.Clear();
    }

    /// The tiles a way's found over: its first signal's, and those of each section's (and passing place's tracks') signals, track and
    /// switches, and of the switches on into dark track; and those round them (TrackCache.Margin).
    private static HashSet<Tile> WayTiles(TrackSignal first, List<Section> sections, Passing?[] places, List<(TrackJunction Junction, int Set)>? tail)
    {
        var from = new List<Tile> { first.Tile };
        foreach (var section in sections.Concat(places.SelectMany(p => p?.Tracks ?? [])))
        {
            from.Add(section.Entry.Tile);
            if (section.Exit is { } exit)
                from.Add(exit.Tile);
            foreach (var route in section.Routes)
            {
                from.AddRange(route.Path.Select(s => s.Tile));
                from.AddRange(route.Switches.Select(s => s.Junction.Tile));
                if (route.Next is { } next)
                    from.Add(next.Tile);
            }
        }

        if (tail is not null)
            from.AddRange(tail.Select(t => t.Junction.Tile));
        return [.. TrackCache.Round(from)];
    }

    /// A way's sections from a signal to a place: the shortest, but through each passing place by the track chosen there; and the
    /// switches on from its end into dark track to the place, where it's past the last signal.
    private static (List<Section> Sections, List<(TrackJunction Junction, int Set)>? Tail) Build(Interlocking signals, Railway railway, TrackSignal first,
        PlaceEnds place, Dictionary<int, int>? choices, string symbol)
    {
        var network = railway.Network;
        var sections = new List<Section>();
        List<(TrackJunction, int)>? tail = null;
        var from = first;
        for (var turn = 0; turn < MostTurns && Find(signals, railway, from, place, symbol) is { } found; turn++)
        {
            tail = found.Tail;
            TrackSignal? next = null;
            foreach (var section in Split(network, found.Routes, found.Signals))
            {
                if (section.Entry.Kind == SignalKind.Controlled && choices is not null && choices.TryGetValue(section.Entry.Id, out var exit)
                    && section.Exit?.Id != exit && SectionsFrom(signals, network, section.Entry).FirstOrDefault(s => s.Exit?.Id == exit) is { Exit: { } other } chosen)
                {
                    sections.Add(chosen);
                    next = other;
                    break;
                }

                sections.Add(section);
            }

            if (next is null)
                break;
            from = next;
        }

        return (sections, tail);
    }

    /// Routes cut into sections at each control point's signal.
    private static List<Section> Split(TrackNetwork network, List<SignalRoute> routes, List<TrackSignal> from)
    {
        var sections = new List<Section>();
        var start = 0;
        for (var k = 1; k <= routes.Count; k++)
            if (k == routes.Count || from[k].Kind == SignalKind.Controlled)
            {
                var part = routes.GetRange(start, k - start);
                sections.Add(SectionOf(network, from[start], part, k < routes.Count ? from[k] : part[^1].Next));
                start = k;
            }

        return sections;
    }

    private static Section SectionOf(TrackNetwork network, TrackSignal entry, List<SignalRoute> routes, TrackSignal? exit)
    {
        var track = new List<(int, bool)>();
        var node = network.Nodes.GetValueOrDefault(entry.Joint);
        foreach (var segment in routes.SelectMany(r => r.Path))
        {
            var forward = node is null ? true : segment.From == node || segment.To != node;
            track.Add((segment.Id, forward));
            node = forward ? segment.To : segment.From;
        }

        return new Section(entry, routes, exit, [.. track], routes.Sum(r => r.Length));
    }

    /// Every section on from a control point's signal: each of its routes, on through the automatics after it (each as it's lined, else
    /// its first route) to the next control point or the end.
    private static List<Section> SectionsFrom(Interlocking signals, TrackNetwork network, TrackSignal entry)
    {
        var sections = new List<Section>();
        foreach (var route in signals.RoutesOf(entry))
        {
            var routes = new List<SignalRoute> { route };
            var next = route.Next;
            while (next is { Kind: SignalKind.Automatic } automatic && routes.Count < 50
                   && (signals.RouteOf(automatic) ?? signals.RoutesOf(automatic).FirstOrDefault()) is { } onward)
            {
                routes.Add(onward);
                next = onward.Next;
            }

            sections.Add(SectionOf(network, entry, routes, next));
        }

        return sections;
    }

    /// Whether a way's section's a passing place: from its control point, other tracks on to another control point that come back onto
    /// the section after it.
    private static Passing? PassingAt(Interlocking signals, TrackNetwork network, List<Section> sections, int k)
    {
        var here = sections[k];
        if (here.Entry.Kind != SignalKind.Controlled || k + 1 >= sections.Count || here.Exit is null)
            return null;
        var after = sections[k + 1].Track.Select(t => t.Id).ToHashSet();
        var others = SectionsFrom(signals, network, here.Entry)
            .Where(s => s.Exit is { } exit && exit.Id != here.Exit.Id && exit.Kind == SignalKind.Controlled
                        && SectionsFrom(signals, network, exit).Exists(onward => onward.Track.Any(t => after.Contains(t.Id))))
            .ToList();
        if (others.Count == 0)
            return null;
        Section[] tracks = [here, .. others];
        var own = tracks.Select((t, i) => t.Track.Select(x => x.Id)
            .Where(id => !tracks.Where((_, j) => j != i).Any(o => o.Track.Any(x => x.Id == id))).ToHashSet()).ToArray();
        return new Passing(tracks, own);
    }

    /// The last section a train's way may be lined to: every one to the LookControlPoints'th control point (one more for a priority-1
    /// train), and on as far as it needs to stop from its speed (LookBraking, metres a second squared), and LookMargin more.
    private int Reach(Way way, double toFirst, Train train, int priority)
    {
        var v = Math.Abs(train.Speed);
        var far = v * v / (2.0 * LookBraking) + LookMargin;
        var look = priority <= 1 ? LookControlPoints + 1 : LookControlPoints;
        var (along, points, last) = (toFirst, 0, -1);
        for (var k = 0; k < way.Sections.Count; k++)
        {
            if (way.Sections[k].Entry.Kind == SignalKind.Controlled)
            {
                if (points >= look && along > far)
                    break;
                points++;
            }

            last = k;
            along += way.Sections[k].Length;
        }

        return last;
    }

    /// Routes lined into what's reserved for a train, at each control point to its reach.
    private void Line(Simulation sim, Train train, Way way, int reach, Dictionary<int, (int Train, double At)> nearest)
    {
        var held = _held.GetValueOrDefault(train.Id);
        var network = sim.Railway.Network;
        for (var k = 0; k <= reach; k++)
        {
            var section = way.Sections[k];
            if (section.Entry.Kind != SignalKind.Controlled || Lined(sim, section))
                continue;
            var why = nearest[section.Entry.Id].Train is var first && first != train.Id ? $"BEHIND {NameOf(sim, first)}"
                : !Ours(sim, section.Entry, network) ? $"HANDED TO THE {SubdivisionAt(section.Entry, network)} DISPATCHER"
                : held is null || !Array.TrueForAll(section.Track, t => held.ContainsKey(t.Id)) ? Blocked(sim, train.Id)
                : Ask(sim.Signals, section.Entry, section.Routes[0])?.ToUpperInvariant();
            if (why is not null)
            {
                if (why.Length > 0)
                    _why.TryAdd(train.Id, why);
                return;
            }
        }

        if (reach == way.Sections.Count - 1 && way.Tail is { Count: > 0 } tail)
            ThrowTo(sim, tail);
    }

    /// What the planner needs of a train, copied.
    private TrainView View(Simulation sim, Train train, Way way, (int Id, bool Forward)[] under, double toFirst, int reach)
    {
        var priority = PriorityOf(sim, train);
        var sections = new SectionView[way.Sections.Count];
        var (at, lined) = (toFirst, 0);
        for (var k = 0; k < sections.Length; k++)
        {
            var s = way.Sections[k];
            var alts = way.Places[k] is { } place
                ? place.Tracks.Select((t, i) => new AltView(t.Exit?.Id ?? -1, t.Track, [.. place.Own[i]], t.Length)).ToArray()
                : null;
            sections[k] = new SectionView(s.Entry.Id, s.Track, s.Length, at, alts);
            if (lined == k && (s.Entry.Kind != SignalKind.Controlled || Lined(sim, s)))
                lined++;
            at += s.Length;
        }

        return new TrainView(train.Id, priority, Train.LengthOf(train.Cars), Math.Abs(train.Speed), under, sections, lined, reach);
    }

    /// Why a train wasn't given the track on, as the last plan found ("": not planned yet).
    private string Blocked(Simulation sim, int train) => _blocked.TryGetValue(train, out var b)
        ? b.Yield ? $"WAITING FOR {NameOf(sim, b.By)}"
        : sim.Crews.TryGetValue(b.By, out var crew) && crew.State == CrewState.Running ? $"TRACK HELD FOR {NameOf(sim, b.By)}"
        : $"{NameOf(sim, b.By)} IS IN THE WAY"
        : "";

    /// A train as the board names it: its symbol, else its number.
    private static string NameOf(Simulation sim, int train) =>
        sim.Trains.FirstOrDefault(t => t.Id == train) is { Symbol.Length: > 0 } t ? t.Symbol : $"TRAIN {train}";

    /// The subdivision a signal faces onto, in capitals.
    private static string SubdivisionAt(TrackSignal signal, TrackNetwork network) =>
        network.FacingSegment(signal) is { } faced ? Dispatchers.SubdivisionOf(faced).ToUpperInvariant() : "";

    /// Whether a control point's on a subdivision the AI runs (none a player has).
    private static bool Ours(Simulation sim, TrackSignal signal, TrackNetwork network) =>
        network.FacingSegment(signal) is not { } faced || sim.Dispatchers.PlayerOf(Dispatchers.SubdivisionOf(faced)) is null;

    /// Whether a section's control point's cleared for its first route already: its switches set its way, or a route cleared there that
    /// ends where it does (the same next signal, or the same track on into the dark).
    private static bool Lined(Simulation sim, Section section)
    {
        if (sim.Signals.ControlOf(section.Entry.Id) == SignalControl.Stop)
            return false;
        var route = section.Routes[0];
        return route.Switches.TrueForAll(s => sim.Railway.SetOf(s.Junction) == s.Set)
               || sim.Signals.RouteOf(section.Entry) is { } lined && lined.Next?.Id == route.Next?.Id && lined.Path[^1] == route.Path[^1];
    }

    /// A route asked for at a control point, cleared once (why not, if it can't be). Already cleared for another, it's left as it is.
    private static string? Ask(Interlocking signals, TrackSignal signal, SignalRoute route)
    {
        if (signals.ControlOf(signal.Id) != SignalControl.Stop)
            return "cleared for another route";
        return route.Next is { } next
            ? signals.Route(signal.Id, next.Id, -1, SignalControl.Proceed)
            : signals.Route(signal.Id, -1, route.Path[^1].Id, SignalControl.Proceed);
    }

    /// Switching moves (a crew's order to go so far, or to couple up) let through a control point's signal at stop ahead within it (to
    /// couple, within SwitchingReach), on a subdivision the AI runs: cleared for its route on as the switches are lined (or fewest thrown).
    private static void Switching(Simulation sim)
    {
        foreach (var (id, crew) in sim.Crews)
        {
            if (crew.Left is not { How: CrewHow.Distance or CrewHow.Couple } left || crew.State is not (CrewState.Running or CrewState.Coupling)
                || sim.Trains.FirstOrDefault(t => t.Id == id) is not { } train
                || FirstAhead(sim.Railway, train, null) is not var (signal, distance, _) || distance > (left.How == CrewHow.Couple ? SwitchingReach : left.Distance)
                || signal.Kind != SignalKind.Controlled || sim.Signals.ControlOf(signal.Id) != SignalControl.Stop
                || !Ours(sim, signal, sim.Railway.Network)
                || sim.Signals.RoutesOf(signal).MinBy(r => r.Switches.Count(w => sim.Railway.SetOf(w.Junction) != w.Set)) is not { } route)
                continue;
            Ask(sim.Signals, signal, route);
        }
    }

    /// The first signal ahead of a train's leading end, the way it's going, along the track as lined, how far (metres), and the track
    /// under it and on to there (each segment, and whether it's run from its From); none if there's none before its place or within reach.
    internal static (TrackSignal Signal, double Distance, (int Id, bool Forward)[] Under)? FirstAhead(Railway railway, Train train, PlaceEnds? place)
    {
        var network = railway.Network;
        var path = train.Path;
        var forward = (train.Controls.Reverser >= 0 ? 1 : -1) * train.LeadFacing > 0;
        var under = path.Legs.Select(l => (l.Segment.Id, l.Forward == forward)).ToList();
        var (leg, along) = forward ? (path.FrontLeg, path.Front) : (path.RearLeg.Reversed, path.RearLeg.Length - path.Rear);
        var walked = leg.Length - along;
        for (var k = 0; k < 400 && walked < FirstSignalReach; k++)
        {
            if (place is { } p && Near(leg.Segment, p))
                return null;
            if (railway.Onward(leg, look: true) is not { } next)
                return null;
            foreach (var signal in network.SignalsAt(leg.End))
                if (network.FacingSegment(signal) == next.Segment)
                    return (signal, walked, [.. under]);
            leg = next;
            under.Add((next.Segment.Id, next.Forward));
            walked += next.Length;
        }

        return null;
    }

    /// Whether a segment passes a place (either end of it).
    private static bool Near(TrackSegment segment, PlaceEnds place) =>
        segment.Part.DistanceTo(place.From) < Lookahead.Clearance || segment.Part.DistanceTo(place.To) < Lookahead.Clearance;

    /// The shortest way from a signal over the signals' routes to a place (each route with the signal it starts at), or none; a route
    /// that ends (into dark track, a yard's) gets there where the track on from it does, by the switches given (Tail). Each route as its
    /// signal's rule has it for the train's symbol (RouteRule): never, or another symbol's only, not taken; preferred, or its symbol's,
    /// reckoned shorter (Favoured); last resort, far longer (Shunned).
    internal static (List<SignalRoute> Routes, List<TrackSignal> Signals, List<(TrackJunction Junction, int Set)>? Tail)? Find(Interlocking signals,
        Railway railway, TrackSignal first, PlaceEnds place, string symbol)
    {
        var came = new Dictionary<int, (TrackSignal From, SignalRoute Route)>();
        var best = new Dictionary<int, double> { [first.Id] = 0.0 };
        var queue = new PriorityQueue<TrackSignal, double>([(first, 0.0)]);
        var done = new HashSet<int>();
        while (done.Count < MostSignals && queue.TryDequeue(out var at, out var cost))
        {
            if (!done.Add(at.Id))
                continue;
            var rules = railway.Network.Signals.TryGetValue(at.Id, out var now) ? now : at;
            foreach (var route in signals.RoutesOf(at))
            {
                var rule = rules.RuleOf(route);
                if (rule is not null && (rule.Use == RouteUse.Never || rule.Only && rule.Symbols.Length > 0 && !rule.For(symbol)))
                    continue;
                var tail = route.Path.Exists(s => Near(s, place)) ? [] : route.Next is null ? DarkTo(railway, at, route, place) : null;
                if (tail is not null)
                {
                    var (routes, from) = (new List<SignalRoute> { route }, new List<TrackSignal> { at });
                    for (var back = at; came.TryGetValue(back.Id, out var step); back = step.From)
                    {
                        routes.Insert(0, step.Route);
                        from.Insert(0, step.From);
                    }

                    return (routes, from, tail.Count > 0 ? tail : null);
                }

                // (Yard and industry track's no way through: only into the place on it.)
                if (route.Next is not { } next || done.Contains(next.Id) || route.Path.Exists(Lookahead.YardTrack))
                    continue;
                var to = cost + route.Length * (rule is null ? 1.0 : rule.Use == RouteUse.LastResort ? Shunned
                    : rule.Use == RouteUse.Preferred || rule.For(symbol) ? Favoured : 1.0);
                if (best.TryGetValue(next.Id, out var had) && had <= to)
                    continue;
                best[next.Id] = to;
                came[next.Id] = (at, route);
                queue.Enqueue(next, to);
            }
        }

        return null;
    }
}
