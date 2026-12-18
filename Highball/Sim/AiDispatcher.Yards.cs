using Highball.World;
using PlaceEnds = ((double X, double Z) From, (double X, double Z) To);

namespace Highball.Sim;

/// The AI dispatcher's yards: a train ordered to a yard is given a track there (YardTrackFor), its order changed to that track; with none
/// it fits, it's held short of the yard (its way not lined into it) till one does. Into a yard's dark track, past the last signal, the
/// switches to the track are thrown for it as its route's lined (DarkTo).
public sealed partial class AiDispatcher
{
    /// How much longer than a train a yard track's clear length must be (metres), and how far into dark track a place is looked for.
    private const double YardMargin = 20.0, DarkReach = 4000.0;

    /// The yard track each train's been given.
    private readonly Dictionary<int, int> _yardTracks = [];

    /// The yard a place is (a Yard location's point), if it is.
    private static LineLocation? YardAt(LineData lines, PlaceEnds place) =>
        lines.Locations.Find(l => l.Kind == LocationKind.Yard && l.At == place.From && l.At == place.To);

    /// The track for a train arriving at a yard: of the role it needs (Engine for light engines, else Receiving, then Run-through; any
    /// but a lead where the yard has none of those), empty (no car on it, none given another train), whose clear length fits it, the
    /// shortest that does; none, none fits.
    private YardTrack? YardTrackFor(Simulation sim, Train train, LineLocation yard)
    {
        var lines = sim.Railway.Lines;
        var network = sim.Railway.Network;
        var tracks = lines.YardTracks.Where(t => t.Yard == yard.Id).ToList();
        YardRole[] roles = train.Cars.TrueForAll(c => c.Def.Kind == VehicleKind.Locomotive) ? [YardRole.Engine] : [YardRole.Receiving, YardRole.RunThrough];
        var wanted = tracks.Where(t => roles.Contains(t.Role)).ToList();
        if (wanted.Count == 0)
            wanted = [.. tracks.Where(t => t.Role != YardRole.Lead)];
        var length = Train.LengthOf(train.Cars);
        var given = _yardTracks.Where(g => g.Key != train.Id).Select(g => g.Value).ToHashSet();
        YardTrack? best = null;
        var shortest = double.PositiveInfinity;
        foreach (var track in wanted)
        {
            if (given.Contains(track.Id) || TrackStretches.ClearLength(network, track) is not { } clear || clear < length + YardMargin || clear >= shortest)
                continue;
            if (TrackStretches.Between(network, track.From, track.To) is not var (_, segments, _)
                || sim.Trains.Any(t => t != train && t.Path.Legs.Any(l => segments.Contains(l.Segment))))
                continue;
            (best, shortest) = (track, clear);
        }

        return best;
    }

    /// Where a train's order's to a yard: a track there given it (its order changed to it), or none it fits (false: it's to be held
    /// short of the yard).
    private bool ToYard(Simulation sim, Train train, CrewOrder order, PlaceEnds place)
    {
        if (YardAt(sim.Railway.Lines, place) is not { } yard)
            return true;
        if (YardTrackFor(sim, train, yard) is not { } track)
            return false;
        _yardTracks[train.Id] = track.Id;
        sim.PutCrew(train, order with { Place = (track.From, track.To) });
        return true;
    }

    /// The switches to throw to get from the end of a route on into dark track to a place (each turnout and the way it's to be set), as
    /// the track runs from there; none, it doesn't get there.
    private static List<(TrackJunction Junction, int Set)>? DarkTo(Railway railway, TrackSignal from, SignalRoute route, PlaceEnds place)
    {
        var network = railway.Network;
        var node = network.Nodes.GetValueOrDefault(from.Joint);
        Leg? last = null;
        foreach (var segment in route.Path)
        {
            var forward = node is null || segment.From == node || segment.To != node;
            last = new Leg(segment, forward);
            node = forward ? segment.To : segment.From;
        }

        if (last is not { } start)
            return null;
        var queue = new Queue<(Leg Leg, double Walked, List<(TrackJunction, int)> Sets)>([(start, 0.0, [])]);
        var seen = new HashSet<(int, bool)>();
        while (queue.TryDequeue(out var at))
        {
            if (!seen.Add((at.Leg.Segment.Id, at.Leg.Forward)) || at.Walked > DarkReach || seen.Count > 2000)
                continue;
            var branches = railway.Branches(at.Leg);
            var junction = branches.Count == 2 ? network.JunctionAt(at.Leg.End) : null;
            for (var k = 0; k < branches.Count; k++)
            {
                var next = branches[k];
                List<(TrackJunction, int)> sets = junction is null ? at.Sets : [.. at.Sets, (junction, k)];
                // (A switch trailed through: set for the track it comes off.)
                if (junction is null && railway.Branches(next.Reversed) is [_, _] trailed && network.JunctionAt(at.Leg.End) is { Kind: not JunctionKind.Diamond } trailing
                    && trailed.FindIndex(b => b.Segment == at.Leg.Segment) is var set and >= 0)
                    sets = [.. sets, (trailing, set)];
                if (Near(next.Segment, place))
                    return sets;
                queue.Enqueue((next, at.Walked + next.Length, sets));
            }
        }

        return null;
    }

    /// A train in dark track (a yard's), or held by a switch against it: the dark track's switches thrown for the shortest
    /// way out to a signal with a way on to its place (or to the place, short of any), facing and trailing (those free to be: Throwable); not
    /// through another yard track, or track another train's on.
    private static void LineOut(Simulation sim, Train train, PlaceEnds place)
    {
        var (railway, network) = (sim.Railway, sim.Railway.Network);
        var start = Head(train);
        if (!TrackCircuit.IsDark(start.Segment))
            return;
        // (Not through another yard track than its own and its place's, nor track another train's on.)
        var lines = railway.Lines;
        YardTrack? TrackOf(TrackSegment s) => lines.YardTracks.Find(y =>
            Lineup.Distance(y.From, y.To, (s.From.X, s.From.Z)) < OnYardTrack && Lineup.Distance(y.From, y.To, (s.To.X, s.To.Z)) < OnYardTrack);
        var own = TrackOf(start.Segment);
        var occupied = sim.Trains.Where(t => t != train).SelectMany(t => t.Path.Legs.Select(l => l.Segment.Id)).ToHashSet();
        bool Barred(TrackSegment s) => occupied.Contains(s.Id) || TrackOf(s) is { } y && y != own && (y.From, y.To) != place;
        var queue = new PriorityQueue<(Leg Leg, List<(TrackJunction Junction, int Set)> Sets), double>([((start, []), 0.0)]);
        var seen = new HashSet<(int, bool)>();
        while (queue.TryDequeue(out var at, out var walked))
        {
            if (!seen.Add((at.Leg.Segment.Id, at.Leg.Forward)) || walked > DarkReach || seen.Count > 2000)
                continue;
            var branches = railway.Branches(at.Leg);
            var facing = branches.Count == 2 ? network.JunctionAt(at.Leg.End) : null;
            for (var k = 0; k < branches.Count; k++)
            {
                var next = branches[k];
                if (Barred(next.Segment))
                    continue;
                List<(TrackJunction Junction, int Set)> sets = facing is null ? at.Sets : [.. at.Sets, (facing, k)];
                if (facing is null && railway.Branches(next.Reversed) is [_, _] trailed && network.JunctionAt(at.Leg.End) is { Kind: not JunctionKind.Diamond } trailing
                    && trailed.FindIndex(b => b.Segment == at.Leg.Segment) is var set and >= 0)
                    sets = [.. sets, (trailing, set)];
                foreach (var signal in network.SignalsAt(at.Leg.End).Where(g => network.FacingSegment(g) == next.Segment).DefaultIfEmpty())
                    if (signal is null ? Near(next.Segment, place) : Find(sim.Signals, railway, signal, place, train.Symbol) is not null)
                    {
                        foreach (var (junction, to) in sets)
                            if (railway.SetOf(junction) != to && Throwable(sim, junction))
                                sim.Signals.Throw(junction, to);
                        return;
                    }

                queue.Enqueue((next, sets), walked + next.Length);
            }
        }
    }

    /// How near a yard track's line a segment's ends lie to be on it (metres).
    private const double OnYardTrack = 3.0;

    /// The leg a train's leading end's on, the way it's to run (its reverser as thrown).
    private static Leg Head(Train train) =>
        (train.Controls.Reverser >= 0 ? 1 : -1) * train.LeadFacing > 0 ? train.Path.FrontLeg : train.Path.RearLeg.Reversed;

    /// The switches on into dark track at the end of a train's way thrown for it, those not already set and free to be.
    private static void ThrowTo(Simulation sim, List<(TrackJunction Junction, int Set)> tail)
    {
        foreach (var (junction, set) in tail)
            if (sim.Railway.SetOf(junction) != set && Throwable(sim, junction))
                sim.Signals.Throw(junction, set);
    }

    /// Whether the dispatcher may throw a switch: on track with circuits, as the interlocking has it; one onto dark track (a yard's, one
    /// circuit: a train anywhere on it would hold its every switch), unless a car's on it (OnSwitch) or it's just been thrown.
    internal static bool Throwable(Simulation sim, TrackJunction junction)
    {
        var network = sim.Railway.Network;
        var track = new HashSet<TrackSegment>();
        var points = new List<TrackNode>();
        foreach (var id in junction.Legs)
            if (network.Segments.TryGetValue(id, out var leg))
                track.Add(leg);
        foreach (var id in junction.Points)
            if (network.Nodes.TryGetValue(id, out var node))
            {
                track.UnionWith(node.Segments);
                points.Add(node);
            }

        if (track.Count == 0 || !track.Any(TrackCircuit.IsDark))
            return sim.Signals.Locked(junction) is null;
        if (sim.Signals.JustThrown.GetValueOrDefault(junction.Id) > 0.0)
            return false;
        foreach (var train in sim.Trains)
            if (train.Path.Legs.Any(l => track.Contains(l.Segment)))
                for (var k = 0; k < train.Cars.Count; k++)
                {
                    var (x, z) = Freight.CarAt(sim.Railway, train, k);
                    if (points.Exists(p => (p.X - x) * (p.X - x) + (p.Z - z) * (p.Z - z) < OnSwitch * OnSwitch))
                        return false;
                }

        return true;
    }

    /// How near a switch's points a car's middle holds it (metres).
    private const double OnSwitch = 60.0;
}
