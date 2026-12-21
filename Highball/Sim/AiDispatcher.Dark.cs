using Highball.World;
using PlaceEnds = ((double X, double Z) From, (double X, double Z) To);

namespace Highball.Sim;

/// The AI dispatcher's dark territory: an AI crew's train coming up to dark track it holds no warrant over, on a subdivision no player
/// has, is issued one (Proceed) from the place where that starts to the next place on its way it can meet another train at, or the
/// place it's going (Dark). One train's warrant keeps any other's off that track (Interlocking.GiveWarrant), the highest priority asked
/// first; its crew reports it clear once it's out of it (Interlocking.KeepWarrants), and it's given the next as it comes up to it.
///
/// Meets: two AI trains coming at each other meet at a siding between them (a Siding place whose track leaves the main by a turnout at
/// each end). The lower priority waits (the other, where it fits none of the sidings between them), in the first of them from its side
/// it fits: its warrant runs to that siding, the switch into it is thrown for it, and once it's clear of the main the switch is put back;
/// the other's given no warrant into that siding till it's in. Once the other's by, it's given its warrant on, the switch out thrown for
/// it, and put back once it's out.
public sealed partial class AiDispatcher
{
    /// How far ahead dark track it holds no warrant over is asked for (metres), how far along its way places and trains are looked for,
    /// and how near the switch into its siding a train's to be before it's thrown.
    private const double WarrantReach = 2000.0, PlaceReach = 30000.0, IntoReach = 2000.0;

    /// How far from any track but the siding's both its ends must be for a train to be clear of the main (metres).
    private const double ClearOfMain = 3.5;

    /// How far from its way a place may be and still be passed (metres: a siding's, beside the main), as a warrant's limits find it.
    private const double PlaceNear = 15.0;

    /// How far from its way another train's leading end may be and still be on it (metres: one standing in a siding beside the main).
    private const double TrainNear = 6.0;

    /// The places a warrant may end at: where trains can meet (and the place it's going, whatever it is).
    private static readonly LocationKind[] MeetPlaces = [LocationKind.Siding, LocationKind.Station, LocationKind.Yard, LocationKind.ControlPoint, LocationKind.Beyond];

    /// A siding's own track (each segment from switch to switch), its length along it (metres), and the turnout at each end: which way
    /// it's set for the siding, and where its points are.
    internal sealed record SidingTrack(HashSet<int> Track, double Length, (TrackJunction Junction, int Set, (double X, double Z) At)[] Ends);

    /// An AI train in dark territory as it's seen this time: which way it's going, its leading end, its priority and length, and how far
    /// along its way each siding end and other train's leading end is (by index: the sidings' ends, two each, then the trains').
    private sealed record DarkTrain(Train Train, AiEngineer Crew, bool Forward, (double X, double Z) Lead, int Priority, double Length)
    {
        public Dictionary<int, double> Along { get; set; } = [];
    }

    /// The siding each waiting train's to wait in (its place's id), and how far it's got with it: going in (0), in (1), coming out (2).
    private readonly Dictionary<int, (int Place, int Stage)> _darkSidings = [];

    /// Each Siding place's own track, as the track was (its version) when found.
    /// (Kept with where the place was: one moved in the line data is found again.)
    private TrackCache<int, ((double X, double Z) At, SidingTrack? Track)>? _sidingTracks;

    /// Warrants issued to the AI crews' trains that need one, the highest priority first, with the meets between them kept to; the
    /// switches into and out of the sidings thrown for those waiting.
    private void Dark(Simulation sim)
    {
        var railway = sim.Railway;
        var lines = railway.Lines;
        if (lines.Dark.Count == 0)
        {
            _darkSidings.Clear();
            return;
        }

        var trains = new List<DarkTrain>();
        foreach (var (id, crew) in sim.Crews)
            if (crew.Order is { How: CrewHow.ToPlace, Place: not null } && crew.State == CrewState.Running
                && sim.Trains.FirstOrDefault(t => t.Id == id) is { } train)
            {
                var forward = Forward(train);
                trains.Add(new DarkTrain(train, crew, forward, LeadOf(railway, train, forward), PriorityOf(sim, train), Train.LengthOf(train.Cars)));
            }

        // (The sidings, and how far along each train's way their switches and the other trains are.)
        var sidings = lines.Locations.Where(l => l.Kind == LocationKind.Siding).Select(l => (Place: l, Track: SidingOf(railway, l)))
            .Where(s => s.Track is not null).Select(s => (s.Place, Track: s.Track!)).ToList();
        var points = sidings.SelectMany(s => s.Track.Ends.Select(e => e.At)).Concat(trains.Select(t => t.Lead)).ToList();
        foreach (var t in trains)
            t.Along = Lookahead.Along(railway, t.Train, t.Forward, PlaceReach, points, TrainNear);

        // (Each two coming at each other: which waits, in which siding.)
        var waitIn = new HashSet<int>();
        var (notInto, notFrom) = (new Dictionary<int, HashSet<int>>(), new Dictionary<int, HashSet<int>>());
        static void Add(Dictionary<int, HashSet<int>> to, int train, int place)
        {
            if (!to.TryGetValue(train, out var places))
                to[train] = places = [];
            places.Add(place);
        }

        for (var i = 0; i < trains.Count; i++)
            for (var j = i + 1; j < trains.Count; j++)
            {
                var (a, b) = (trains[i], trains[j]);
                if (!a.Along.TryGetValue(2 * sidings.Count + j, out var gap) || !b.Along.ContainsKey(2 * sidings.Count + i))
                    continue;
                // (The sidings between them, nearest the first first: either switch short of the other's leading end.)
                var between = new List<(double At, LineLocation Place, SidingTrack Track)>();
                for (var k = 0; k < sidings.Count; k++)
                {
                    var near = new[] { 2 * k, 2 * k + 1 }.Where(a.Along.ContainsKey).Select(n => a.Along[n]).DefaultIfEmpty(double.NaN).Min();
                    if (!double.IsNaN(near) && near < gap)
                        between.Add((near, sidings[k].Place, sidings[k].Track));
                }

                between.Sort((x, y) => x.At.CompareTo(y.At));
                var (waiter, main) = a.Priority > b.Priority || a.Priority == b.Priority && a.Train.Id > b.Train.Id ? (a, b) : (b, a);
                if (!between.Exists(s => Fits(waiter, s.Track)))
                    (waiter, main) = (main, waiter);
                var fromWaiter = waiter == a ? between : Enumerable.Reverse(between).ToList();
                if (fromWaiter.FirstOrDefault(s => Fits(waiter, s.Track)) is not { Place: not null } meet)
                    continue;
                // (The one waiting: none on from it till the other's by. The other: none into it till the one waiting's in.)
                if (In(sim, waiter.Train, meet.Track))
                    waitIn.Add(waiter.Train.Id);
                else
                    Add(notInto, main.Train.Id, meet.Place.Id);
                Add(notFrom, waiter.Train.Id, meet.Place.Id);
                var at = meet.Place.Name.ToUpperInvariant();
                _why.TryAdd(waiter.Train.Id, $"MEETING {NameOf(sim, main.Train.Id)} AT {at}");
                _why.TryAdd(main.Train.Id, $"MEETING {NameOf(sim, waiter.Train.Id)} AT {at}");

                if (!_darkSidings.TryGetValue(waiter.Train.Id, out var had) || had.Place != meet.Place.Id)
                    _darkSidings[waiter.Train.Id] = (meet.Place.Id, 0);
            }

        foreach (var t in trains.OrderBy(t => t.Priority).ThenBy(t => t.Train.Id))
            if (!waitIn.Contains(t.Train.Id)
                && WarrantFor(sim, t, t.Crew.Order!.Place!.Value, notInto.GetValueOrDefault(t.Train.Id), notFrom.GetValueOrDefault(t.Train.Id)) is { } why)
                _why.TryAdd(t.Train.Id, why);
        LineSidings(sim, trains, sidings, waitIn);
    }

    /// Whether a train fits a siding: its length, and FitMargin to stand clear of both switches.
    private static bool Fits(DarkTrain train, SidingTrack siding) => siding.Length - FitMargin >= train.Length;

    /// Whether a train's wholly on a siding's own track, both its ends clear of the main.
    private static bool In(Simulation sim, Train train, SidingTrack siding)
    {
        if (!train.Path.Legs.All(l => siding.Track.Contains(l.Segment.Id)))
            return false;
        var railway = sim.Railway;
        foreach (var at in new[] { railway.Place(train.Path.FrontLeg, train.Path.Front).At, railway.Place(train.Path.RearLeg, train.Path.Rear).At })
            foreach (var segment in railway.Network.SegmentsNear(Tiles.Under((at.X, at.Z))))
                if (!siding.Track.Contains(segment.Id) && segment.Part.DistanceTo((at.X, at.Z)) < ClearOfMain)
                    return false;
        return true;
    }

    /// The switches into and out of the sidings thrown for the trains waiting in them: in, as it comes up to it (and back once it's
    /// clear of the main); out, once it's given its warrant on (and back once it's out).
    private void LineSidings(Simulation sim, List<DarkTrain> trains, List<(LineLocation Place, SidingTrack Track)> sidings, HashSet<int> waitIn)
    {
        foreach (var (id, (place, stage)) in _darkSidings.ToList())
        {
            var k = sidings.FindIndex(s => s.Place.Id == place);
            if (trains.Find(t => t.Train.Id == id) is not { } t || k < 0)
            {
                _darkSidings.Remove(id);
                continue;
            }

            var siding = sidings[k].Track;
            var ahead = Enumerable.Range(0, 2).Where(e => t.Along.ContainsKey(2 * k + e)).OrderBy(e => t.Along[2 * k + e]).ToList();
            var onIt = t.Train.Path.Legs.Any(l => siding.Track.Contains(l.Segment.Id));
            switch (stage)
            {
                case 0 when In(sim, t.Train, siding):
                    _darkSidings[id] = (place, 1);
                    break;
                case 0 when ahead is [var into, ..] && !onIt && t.Along[2 * k + into] < IntoReach:
                    Set(sim, siding.Ends[into].Junction, siding.Ends[into].Set, null);
                    break;
                case 1:
                {
                    // (Behind it, the switch put back; ahead of it, thrown once it's given its warrant on.)
                    if (ahead is not [var e, ..])
                        break;
                    Set(sim, siding.Ends[1 - e].Junction, 1 - siding.Ends[1 - e].Set, null);
                    if (!waitIn.Contains(id) && sim.Signals.Warrants.Values.Any(w => w.Train == id && w.To != place))
                        Set(sim, siding.Ends[e].Junction, siding.Ends[e].Set, t.Train);
                    if (onIt && !In(sim, t.Train, siding))
                        _darkSidings[id] = (place, 2);
                    break;
                }
                case 2 when !onIt:
                    foreach (var end in siding.Ends)
                        Set(sim, end.Junction, 1 - end.Set, null);
                    if (siding.Ends.All(end => sim.Railway.SetOf(end.Junction) != end.Set))
                        _darkSidings.Remove(id);
                    break;
            }
        }
    }

    /// A switch thrown, where it isn't set so already and is free to be: no car on it (but the train it's thrown for, standing short of
    /// its points on the route it's set for), and (a control point's) not locked. (A hand-thrown one in dark territory isn't asked the
    /// interlocking: the main there's one long circuit, so any train on it would hold it.)
    private static void Set(Simulation sim, TrackJunction junction, int set, Train? leaving)
    {
        if (sim.Railway.SetOf(junction) == set || junction.Controlled && sim.Signals.Locked(junction) is not null
            || sim.Trains.Any(t => t != leaving && t.Path.Legs.Any(l => junction.Legs.Contains(l.Segment.Id))))
            return;
        sim.Signals.Throw(junction, set);
    }

    /// A Siding place's own track: from the track beside the main nearest its middle, followed each way to the turnout where it leaves
    /// the main (one whose other way is main track); none where it isn't one (no such track, or not a turnout onto the main each end).
    internal SidingTrack? SidingOf(Railway railway, LineLocation place)
    {
        var network = railway.Network;
        _sidingTracks ??= new TrackCache<int, ((double X, double Z) At, SidingTrack? Track)>(network);
        if (_sidingTracks.TryGetValue(place.Id, out var known) && known.At == place.At)
            return known.Track;
        var stamp = _sidingTracks.Stamp;
        var middle = place.At;
        var walkedTiles = new List<Tile> { Tiles.Under(middle) };
        var start = network.SegmentsNear(Tiles.Under(middle)).Where(s => s.TrackType != "Main" && s.Part.DistanceTo(middle) < LineData.OnTrack)
            .MinBy(s => s.Part.DistanceTo(middle));
        SidingTrack? found = null;
        if (start is not null)
        {
            var track = new HashSet<int> { start.Id };
            var length = start.Part.Length;
            var ends = new List<(TrackJunction Junction, int Set, (double X, double Z) At)>();
            foreach (var way in new[] { true, false })
            {
                var leg = new Leg(start, way);
                for (var (walked, steps) = (0.0, 0); walked < PlaceReach && steps < 500; steps++)
                {
                    var node = leg.End;
                    if (node.Segments.Count >= 3 && network.JunctionAt(node) is { } junction && railway.Branches(leg) is [var toe])
                    {
                        var choices = railway.Branches(toe.Reversed);
                        var set = choices.FindIndex(c => c.Segment == leg.Segment);
                        if (set >= 0 && choices.Count == 2 && (toe.Segment.TrackType == "Main" || choices[1 - set].Segment.TrackType == "Main"))
                        {
                            ends.Add((junction, set, (node.X, node.Z)));
                            break;
                        }
                    }

                    if (railway.Onward(leg, look: true) is not { } next || !track.Add(next.Segment.Id))
                        break;
                    walkedTiles.Add(next.Segment.Tile);
                    (walked, length, leg) = (walked + next.Length, length + next.Length, next);
                }
            }

            if (ends.Count == 2 && ends[0].Junction != ends[1].Junction)
                found = new SidingTrack(track, length, [.. ends]);
        }

        if (start is not null)
            walkedTiles.Add(start.Tile);
        _sidingTracks.Set(place.Id, (middle, found), walkedTiles, stamp);
        return found;
    }

    /// A warrant for a train coming up to dark track it holds none over, if it needs one and can have it: none into a siding another's
    /// to wait in first (notInto), none on from a siding it's to wait in (notFrom). Why it wasn't given one, for the board (none: given,
    /// not needed, or nothing to tell).
    private static string? WarrantFor(Simulation sim, DarkTrain t, PlaceEnds going, HashSet<int>? notInto, HashSet<int>? notFrom)
    {
        var (railway, train, forward) = (sim.Railway, t.Train, t.Forward);
        if (Lookahead.DarkAhead(railway, sim.Signals, train, forward, WarrantReach) is not var (dark, segment))
            return null;
        if (sim.Dispatchers.PlayerOf(Dispatchers.SubdivisionOf(segment)) is not null)
            return $"HANDED TO THE {Dispatchers.SubdivisionOf(segment).ToUpperInvariant()} DISPATCHER";

        // (The places on its line, where it passes them: ahead of its leading end, or back from it (under it, or behind it).)
        var line = segment.Name ?? "";
        var places = railway.Lines.Locations.Where(l => string.Equals(l.Line, line, StringComparison.OrdinalIgnoreCase)).ToList();
        var ends = places.Select(l => l.At).ToList();
        // (A place on track beside the main, a siding's, as near as a warrant's limits take it.)
        var ahead = Lookahead.Along(railway, train, forward, PlaceReach, ends, PlaceNear);
        var behind = Lookahead.Along(railway, train, forward, PlaceReach, ends, PlaceNear, back: true);
        double? At(int k) => ahead.TryGetValue(k, out var a) ? a : behind.TryGetValue(k, out var b) ? -b : null;
        var spans = new List<(LineLocation Place, double Near, double Far)>();
        for (var k = 0; k < places.Count; k++)
            if (At(k) is { } one)
                spans.Add((places[k], one, one));

        // (From the last place it's at or past where the dark track starts; to the next it can meet at, or where it's going.)
        bool Going(LineLocation l) => l.At == going.From || l.At == going.To;
        if (spans.Where(s => s.Near <= dark + 1.0).OrderByDescending(s => s.Near).FirstOrDefault() is not { Place: not null } from
            || spans.Where(s => s.Far > dark + 1.0 && (MeetPlaces.Contains(s.Place.Kind) || Going(s.Place)) && s.Place != from.Place)
                .OrderBy(s => s.Far).FirstOrDefault() is not { Place: not null } to
            || notInto is not null && notInto.Contains(to.Place.Id) || notFrom is not null && notFrom.Contains(from.Place.Id))
            return null;
        var track = TrackSpans.Tracks(railway.Network, [from.Place.At], line) is [var only] ? only : "";
        return sim.Signals.GiveWarrant(train.Id, from.Place.Id, to.Place.Id, track, WarrantWork.Proceed, -1, sim.Trains)?.ToUpperInvariant();
    }

    /// Which way a train's running along its path (true: towards its path's front), as its reverser's thrown and its lead unit faces.
    private static bool Forward(Train train) => (train.Controls.Reverser >= 0 ? 1 : -1) * train.LeadFacing > 0;

    /// A train's leading end on the map, going that way.
    private static (double X, double Z) LeadOf(Railway railway, Train train, bool forward)
    {
        var at = forward ? railway.Place(train.Path.FrontLeg, train.Path.Front).At : railway.Place(train.Path.RearLeg, train.Path.Rear).At;
        return (at.X, at.Z);
    }

    /// A train's priority: its symbol's class, a step either way by its sheet's High/Low (Unread where it doesn't read).
    private static int PriorityOf(Simulation sim, Train train)
    {
        var sheet = sim.Signals.SheetOf(train.Id).Priority;
        return Symbols.PriorityOf(Symbols.Read(train.Symbol, sim.Railway.Lines), sheet)
               ?? Unread + sheet switch { TrainPriority.High => -1, TrainPriority.Low => 1, _ => 0 };
    }
}
