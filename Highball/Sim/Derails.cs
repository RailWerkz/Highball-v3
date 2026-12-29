using Highball.World;

namespace Highball.Sim;

/// A derail put on the rail, or flopped over off it, by hand on the spot (anyone's). Near: as RouteCommand's.
public sealed record DerailCommand(int Derail, Tile? Near = null) : Command;

/// A car whose wheels a derail's put off the rails put back on them where it stands (its train standing).
public sealed record PutBackCommand(int Train, int Car) : Command;

/// A derail as trains meet it: how far along its segment it is (metres from its From), whether it catches wheels running from its From to
/// its To, and whether it puts them off to the left of the way they're going.
public readonly record struct DerailAt(int Id, double Along, bool Forward, bool Left);

/// A car's truck off the rails (Way none: on them): how far off to its car's left its middle is (metres; minus, its right), and which end
/// of its car was leading as a derail put it off (+1 its front, -1 its rear). It has no track of its own: it's where the track would have
/// it, moved off to the side and down onto the ties, so nothing on the track ahead (its end, a turnout) stops it.
public readonly record struct TruckOff(double Out, int Way)
{
    /// How sharply a derail leads wheels off (its 11°15', as a slope), and the furthest off they go (metres: their other wheels come up
    /// against the inside of the rail).
    private const double Slope = 0.199, Most = 1.3;

    /// How far down from the rails' tops to the ties' (metres), over how far off it's come down, and how far the outer wheels, off the
    /// ties' ends in the ballast, lean it over (radians).
    private const double Down = 0.2017, DownFrom = 0.08, DownBy = 0.25, Lean = 0.05;

    public bool Off => Way != 0;

    /// Which side of its car it's off to (+1 left, -1 right).
    public int Side => Math.Sign(Out);

    /// How much sideways it goes for each metre along, as far off as it is.
    private double Drift => Slope * Math.Max(1.0 - Math.Abs(Out) / Most, 0.0);

    /// Dragged on so far (metres, + its car's front's way): further off the way it was put off, no further back the other way.
    public TruckOff Moved(double by) => Way == 0 || by * Way <= 0.0 ? this : this with { Out = Out + Side * Drift * Math.Abs(by) };

    /// How far it's dropped (metres), how far it leans (radians, + its right side up), and how far it's turned to its car's left (radians).
    public double Drop => Down * Eased((Math.Abs(Out) - DownFrom) / (DownBy - DownFrom));
    public double Roll => Side * Lean * Eased((Math.Abs(Out) - 0.5) / (Most - 0.5));
    public double Yaw => Side * Way * Math.Atan(Drift);

    private static double Eased(double x)
    {
        x = Math.Clamp(x, 0.0, 1.0);
        return x * x * (3.0 - 2.0 * x);
    }
}

/// The derails on the track (TrackNetwork.Derails), and how each stands: on its rail or flopped over off it, as it was placed till it's
/// worked. Looked up by the segment under a train, so a train where there's none of them costs nothing.
public sealed class Derails(TrackNetwork network)
{
    /// Those worked since the route was opened, by id: whether each is on.
    private readonly Dictionary<int, bool> _set = [];
    private readonly Dictionary<int, List<DerailAt>> _on = [];
    private TrackCache<int, (RouteObject Derail, TrackSegment Segment, DerailAt At)>? _places;
    private (int, int, int) _foundAt = (-1, -1, -1);
    private int _changes;

    /// Whether there are any on the track read in.
    public bool Any => network.Derails.Count > 0;

    /// Those worked, and whether each is on: to be saved, and told to the players.
    public IEnumerable<(int Derail, bool On)> States => _set.Select(kv => (kv.Key, kv.Value));

    /// Changes whenever one's worked, or comes or goes.
    public int Version => HashCode.Combine(_changes, network.DerailsVersion);

    /// Whether one's on its rail.
    public bool IsOn(RouteObject derail) => _set.TryGetValue(derail.Id, out var on) ? on : !derail.StartsOff;
    public bool IsOn(int derail) => network.Derails.TryGetValue(derail, out var placed) && IsOn(placed);

    /// How they stand, as a save or the host has them, in place of how they did.
    public void Take(IEnumerable<(int Derail, bool On)> states)
    {
        var taken = states.ToList();
        if (taken.Count == _set.Count && taken.TrueForAll(s => _set.TryGetValue(s.Derail, out var on) && on == s.On))
            return;
        _set.Clear();
        foreach (var (derail, on) in taken)
            _set[derail] = on;
        _changes++;
    }

    /// Those on a segment.
    public IReadOnlyList<DerailAt> On(TrackSegment segment)
    {
        Find();
        return _on.TryGetValue(segment.Id, out var here) ? here : [];
    }

    /// The segments with one on its rail.
    public IEnumerable<TrackSegment> Guarded()
    {
        Find();
        foreach (var (id, here) in _on)
            if (here.Exists(d => IsOn(d.Id)) && network.Segments.TryGetValue(id, out var segment))
                yield return segment;
    }

    /// Each one read in put under its segment again when one's come or gone or the track's changed: where each is, kept (TrackCache).
    private void Find()
    {
        var now = (network.DerailsVersion, network.EditVersion, network.StreamVersion);
        if (now == _foundAt)
            return;
        _foundAt = now;
        _on.Clear();
        _places ??= new TrackCache<int, (RouteObject, TrackSegment, DerailAt)>(network);
        foreach (var o in network.Derails.Values)
        {
            if (!_places.TryGetValue(o.Id, out var known) || !ReferenceEquals(known.Derail, o))
            {
                var stamp = _places.Stamp;
                if (network.DerailTrack(o) is not var (segment, t, forward))
                    continue;
                known = (o, segment, new DerailAt(o.Id, t * segment.Part.Length, forward, o.Model == TrackNetwork.DerailLeft));
                _places.Set(o.Id, known, [o.Tile], stamp);
            }

            if (!_on.TryGetValue(known.Segment.Id, out var here))
                _on[known.Segment.Id] = here = [];
            here.Add(known.At);
        }
    }

    /// Those under a train's path: each, how far back from its path's front it is, and whether it catches wheels going its front's way.
    public void Under(TrackPath path, List<(DerailAt Derail, double Back, bool FrontWay)> into)
    {
        into.Clear();
        var end = path.Front - path.FrontLeg.Length;
        for (var k = path.Legs.Count - 1; k >= 0; k--)
        {
            var leg = path.Legs[k];
            foreach (var d in On(leg.Segment))
                into.Add((d, end + leg.Length - (leg.Forward ? d.Along : leg.Length - d.Along), d.Forward == leg.Forward));
            end += leg.Length;
        }
    }

    private readonly List<(DerailAt Derail, double Back, bool FrontWay)> _under = [];

    /// One flopped over, or back on its rail; why not, if a train's over it.
    public string? Work(int derail, IReadOnlyList<Train> trains)
    {
        if (!network.Derails.TryGetValue(derail, out var placed))
            return null;
        foreach (var train in trains)
        {
            Under(train.Path, _under);
            foreach (var (d, back, _) in _under)
                if (d.Id == derail && back > Train.Margin && back < train.Path.Length - Train.Margin)
                    return "There's a car over the derail";
        }

        _set[derail] = !IsOn(placed);
        _changes++;
        return null;
    }
}
