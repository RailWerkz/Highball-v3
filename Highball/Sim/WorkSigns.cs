using Highball.World;

namespace Highball.Sim;

/// A men at work sign taken down, or put up, by hand on the spot (anyone's). Near: as RouteCommand's.
public sealed record WorkSignCommand(int Sign, Tile? Near = null) : Command;

/// How a men at work sign stands: up, or lying on the ties behind it (as it's laid when it's taken down) or before it.
public enum SignStands { Up, Back, Front }

/// The men at work signs on the track (TrackNetwork.WorkSigns), and how each stands: as it was placed till it's worked, or a train runs into it. Looked
/// up by the segment under a train, as the derails are, so a train where there's none of them costs nothing.
public sealed class WorkSigns(TrackNetwork network)
{
    /// How far from its foot one lying reaches along the track (metres): no car may be over that much of it for it to be put up.
    private const double Lies = 1.2;

    /// Those worked or run into since the route was opened, by id.
    private readonly Dictionary<int, SignStands> _set = [];
    private readonly Dictionary<int, List<(int Id, double Along, bool Forward)>> _on = [];
    private TrackCache<int, (RouteObject Sign, int Segment, double Along, bool Forward)>? _places;
    private (int, int, int) _foundAt = (-1, -1, -1);

    /// Whether there are any on the track read in.
    public bool Any => network.WorkSigns.Count > 0;

    /// Those worked or run into, and how each stands: to be saved, and told to the players.
    public IEnumerable<(int Sign, SignStands Stands)> States => _set.Select(kv => (kv.Key, kv.Value));

    /// How one stands.
    public SignStands Stands(int sign) => _set.TryGetValue(sign, out var stands) ? stands
        : network.WorkSigns.TryGetValue(sign, out var placed) && placed.StartsOff ? SignStands.Back : SignStands.Up;

    /// How they stand, as a save or the host has them, in place of how they did.
    public void Take(IEnumerable<(int Sign, SignStands Stands)> states)
    {
        _set.Clear();
        foreach (var (sign, stands) in states)
            _set[sign] = stands;
    }

    /// Those on a segment: each, how far along it (metres from its From), and whether it faces its To.
    public IReadOnlyList<(int Id, double Along, bool Forward)> On(TrackSegment segment)
    {
        Find();
        return _on.TryGetValue(segment.Id, out var here) ? here : [];
    }

    /// Each one read in put under its segment again when one's come or gone or the track's changed: where each is, kept (TrackCache).
    private void Find()
    {
        var now = (network.WorkSignsVersion, network.EditVersion, network.StreamVersion);
        if (now == _foundAt)
            return;
        _foundAt = now;
        _on.Clear();
        _places ??= new TrackCache<int, (RouteObject, int, double, bool)>(network);
        foreach (var o in network.WorkSigns.Values)
        {
            if (!_places.TryGetValue(o.Id, out var known) || !ReferenceEquals(known.Sign, o))
            {
                var stamp = _places.Stamp;
                if (network.WorkSignTrack(o) is not var (segment, t, forward))
                    continue;
                known = (o, segment.Id, t * segment.Part.Length, forward);
                _places.Set(o.Id, known, [o.Tile], stamp);
            }

            if (!_on.TryGetValue(known.Segment, out var here))
                _on[known.Segment] = here = [];
            here.Add((o.Id, known.Along, known.Forward));
        }
    }

    /// Those under a train, or within so far of its ends (metres): each, and whether it faces the train's front's way.
    private IEnumerable<(int Id, bool FrontWay)> Under(TrackPath path, double near)
    {
        var end = path.Front - path.FrontLeg.Length;
        for (var k = path.Legs.Count - 1; k >= 0; k--)
        {
            var leg = path.Legs[k];
            foreach (var (id, along, forward) in On(leg.Segment))
            {
                var back = end + leg.Length - (leg.Forward ? along : leg.Length - along);
                if (back > Train.Margin - near && back < path.Length - Train.Margin + near)
                    yield return (id, forward == leg.Forward);
            }

            end += leg.Length;
        }
    }

    /// Whether one's under a train.
    public bool IsUnder(Train train, int sign) => Any && Under(train.Path, 0.0).Any(s => s.Id == sign);

    /// One taken down (laid on its back), or put up; why not, if a car's over it.
    public string? Work(int sign, IReadOnlyList<Train> trains)
    {
        if (!network.WorkSigns.ContainsKey(sign))
            return null;
        if (trains.Any(t => Under(t.Path, Lies).Any(s => s.Id == sign)))
            return "There's a car over the sign";
        _set[sign] = Stands(sign) == SignStands.Up ? SignStands.Back : SignStands.Up;
        return null;
    }

    /// Those standing that a moving train's got to knocked flat, the way it's going.
    public void Met(Train train)
    {
        if (!Any || Array.Find(train.Velocity, v => v != 0.0) is not (not 0.0 and var speed))
            return;
        foreach (var (id, frontWay) in Under(train.Path, 0.0))
            if (Stands(id) == SignStands.Up)
                _set[id] = frontWay == speed > 0.0 ? SignStands.Front : SignStands.Back;
    }
}
