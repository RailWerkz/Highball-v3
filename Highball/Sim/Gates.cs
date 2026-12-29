using Highball.World;

namespace Highball.Sim;

/// A gate in a fence swung open or shut by hand on the spot (anyone's). Near: as RouteCommand's.
public sealed record GateCommand(int Fence, int Gate, Tile? Near = null) : Command;

/// A gate where it crosses a segment: how far along the segment (metres from its From), and whether running from its From to its To goes to
/// the fence's left.
public readonly record struct GateAt(int Fence, int Gate, double Along, bool ToLeft);

/// The gates in the chain link fences (World.FenceNetwork), and how each stands: as it's set to when the route starts till it's worked, or a train
/// runs into it. Looked up by the segment under a train, as the derails are.
public sealed class Gates(TrackNetwork network)
{
    /// The route's fences (none: no gates).
    public FenceNetwork? Fences { get; set; }

    /// How far round its middle a car reaches to each side, how far apart places are looked at along a train, and how far off the lowest track
    /// at a gate one can be to go through it, not over or under it (metres).
    private const double HalfCar = 1.6, Apart = 1.5, Level = 3.0;

    /// Those that have changed since the route was opened, by their fence's id and their number.
    private readonly Dictionary<(int Fence, int Gate), GateStands> _set = [];
    private readonly Dictionary<int, List<GateAt>> _on = [];
    private TrackCache<(int, int), (FenceLook Look, List<(int Segment, GateAt At)> Places)>? _places;
    private (int, int, int) _foundAt = (-1, -1, -1);

    /// Whether there may be any on the track read in.
    public bool Any => Fences is { Items.Count: > 0 };

    /// Those that have changed, and how each stands: to be saved, and told to the players.
    public IEnumerable<(int Fence, int Gate, GateStands Stands)> States => _set.Select(kv => (kv.Key.Fence, kv.Key.Gate, kv.Value));

    /// How one stands.
    public GateStands Stands(int fence, int gate) => _set.TryGetValue((fence, gate), out var stands) ? stands
        : Fences?.Items.GetValueOrDefault(fence)?.Look.GateOf(gate) is { Open: true } ? GateStands.Open : GateStands.Shut;

    /// How they stand, as a save or the host has them, in place of how they did.
    public void Take(IEnumerable<(int Fence, int Gate, GateStands Stands)> states)
    {
        _set.Clear();
        foreach (var (fence, gate, stands) in states)
            _set[(fence, gate)] = stands;
    }

    /// Those across a segment.
    public IReadOnlyList<GateAt> On(TrackSegment segment)
    {
        Find();
        return _on.TryGetValue(segment.Id, out var here) ? here : [];
    }

    /// Each one read in put under the segments it's across again when a fence has come or gone or the track's changed: where each is, kept
    /// (TrackCache).
    private void Find()
    {
        var now = (Fences?.Version ?? -1, network.EditVersion, network.StreamVersion);
        if (now == _foundAt)
            return;
        _foundAt = now;
        _on.Clear();
        if (Fences is null)
            return;
        _places ??= new TrackCache<(int, int), (FenceLook, List<(int, GateAt)>)>(network);
        foreach (var (id, fence) in Fences.Items)
            foreach (var gate in fence.Look.Gates)
            {
                if (!_places.TryGetValue((id, gate.Number), out var known) || !ReferenceEquals(known.Look, fence.Look))
                {
                    var stamp = _places.Stamp;
                    var (a, b) = (fence.Look.Points[gate.Stretch], fence.Look.Points[gate.Stretch + 1]);
                    known = (fence.Look, Across(id, gate.Number, a, b));
                    _places.Set((id, gate.Number), known, [Tiles.Under(a), Tiles.Under(b)], stamp);
                }

                foreach (var (segment, at) in known.Places)
                {
                    if (!_on.TryGetValue(segment, out var here))
                        _on[segment] = here = [];
                    here.Add(at);
                }
            }
    }

    private List<(int Segment, GateAt At)> Across(int fence, int gate, (double X, double Z) a, (double X, double Z) b)
    {
        var part = TrackPart.Straight(a, b);
        var found = new List<(int, GateAt, double Height)>();
        foreach (var segment in network.SegmentsNear(part.At(0.5), part.Length * 0.5 + 1.0))
            foreach (var (at, _) in FenceLine.Crossings(part, segment.Part))
            {
                var t = segment.Part.ShareOf(at);
                var way = segment.Part.DirectionAt(t);
                found.Add((segment.Id, new GateAt(fence, gate, t * segment.Part.Length, way.X * (b.Z - a.Z) - way.Z * (b.X - a.X) > 0.0), network.ProfileOf(segment).HeightAt(t)));
            }

        var lowest = found.Count == 0 ? 0.0 : found.Min(f => f.Height);
        return [.. found.Where(f => f.Height < lowest + Level).Select(f => (f.Item1, f.Item2))];
    }

    /// One swung open, or shut; why not, if a car's in its way or it's been knocked open.
    public string? Work(int fence, int gate, IReadOnlyList<Train> trains)
    {
        if (Fences?.Items.GetValueOrDefault(fence)?.Look is not { } look || look.GateOf(gate) is not { } placed)
            return null;
        var stands = Stands(fence, gate);
        if (stands is GateStands.KnockedLeft or GateStands.KnockedRight)
            return "The gate's been knocked open";
        if (trains.Any(t => InWay(look, placed, t)))
            return "There's a car in the gate's way";
        _set[(fence, gate)] = stands == GateStands.Shut ? GateStands.Open : GateStands.Shut;
        return null;
    }

    /// Whether any of a train's where a gate's leaves swing: between its posts, on the side it opens to, as near its hinges as a leaf's long.
    private static bool InWay(FenceLook look, FenceGate gate, Train train)
    {
        var (a, b) = (look.Points[gate.Stretch], look.Points[gate.Stretch + 1]);
        var apart = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));
        var way = (X: (b.X - a.X) / apart, Z: (b.Z - a.Z) / apart);
        var left = gate.Left ? (X: way.Z, Z: -way.X) : (X: -way.Z, Z: way.X);
        var leaf = apart / gate.Leaves + HalfCar;
        var (path, last) = (train.Path, train.Path.Length - Train.Margin);
        for (var back = Train.Margin; ; back = Math.Min(back + Apart, last))
        {
            var (leg, along) = path.At(back);
            var at = path.Railway.Place(leg, along).At;
            var (x, z) = (at.X - a.X, at.Z - a.Z);
            var (u, v) = (x * way.X + z * way.Z, x * left.X + z * left.Z);
            if (v > -HalfCar && u > -HalfCar && u < apart + HalfCar && (u * u + v * v < leaf * leaf || gate.Leaves == 2 && (apart - u) * (apart - u) + v * v < leaf * leaf))
                return true;
            // (Nothing of it near for as far as it's off.)
            var off = Math.Sqrt(x * x + z * z) - apart - leaf - Apart;
            if (back >= last)
                return false;
            back += Math.Max(off, 0.0);
        }
    }

    /// The shut gates a moving train's got to knocked open, the way it's going.
    public void Met(Train train)
    {
        if (!Any || Array.Find(train.Velocity, v => v != 0.0) is not (not 0.0 and var speed))
            return;
        Find();
        if (_on.Count == 0)
            return;
        var path = train.Path;
        var end = path.Front - path.FrontLeg.Length;
        for (var k = path.Legs.Count - 1; k >= 0; k--)
        {
            var leg = path.Legs[k];
            if (_on.TryGetValue(leg.Segment.Id, out var here))
                foreach (var gate in here)
                {
                    var back = end + leg.Length - (leg.Forward ? gate.Along : leg.Length - gate.Along);
                    if (back > Train.Margin && back < path.Length - Train.Margin && Stands(gate.Fence, gate.Gate) == GateStands.Shut)
                        _set[(gate.Fence, gate.Gate)] = gate.ToLeft == (leg.Forward == speed > 0.0) ? GateStands.KnockedLeft : GateStands.KnockedRight;
                }

            end += leg.Length;
        }
    }
}
