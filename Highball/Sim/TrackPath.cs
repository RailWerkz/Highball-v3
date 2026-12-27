namespace Highball.Sim;

/// The track a train covers, from its rear to its front: the legs under it, in order, and how far along the first its rear is and along
/// the last its front. It moves as the train does: the end leading takes the way on (Railway.Onward: at a facing turnout, the route
/// it's set to), the end trailing follows over the legs already under the train, so every car takes the way its front did, however a
/// turnout's thrown under it.
public sealed class TrackPath
{
    private readonly Railway _railway;
    private readonly List<Leg> _legs;
    private double _rear, _front;

    private TrackPath(Railway railway, Leg leg, double along)
    {
        _railway = railway;
        _legs = [leg];
        (_rear, _front) = (along, along);
    }

    /// A path so long with its rear at a place and its front on ahead along the leg as the track's lined; none if it ends first.
    public static TrackPath? LayAhead(Railway railway, Leg leg, double along, double length)
    {
        var path = new TrackPath(railway, leg, along);
        return path.ExtendFront(length) < length - 1e-6 ? null : path;
    }

    /// A path so long with its front at a place (its leg run the way the train faces), backing as far as the track behind goes and
    /// running on ahead for what's left; none if the track there isn't so long.
    public static TrackPath? Lay(Railway railway, Leg leg, double along, double length)
    {
        var path = new TrackPath(railway, leg, along);
        var behind = path.ExtendRear(length);
        if (behind < length && path.ExtendFront(length - behind) < length - behind - 1e-6)
            return null;
        return path;
    }

    /// A path over legs given (rear first), its rear and front so far along the first and last (a host's snapshot's, as a joined player
    /// takes it in).
    public static TrackPath Of(Railway railway, List<Leg> legs, double rear, double front)
    {
        var path = new TrackPath(railway, legs[0], rear);
        path._legs.AddRange(legs.Skip(1));
        path._front = front;
        return path;
    }

    /// A path from an older one's rear to a newer one's front (the same train's, later: the newer's legs carry on from somewhere along the
    /// older's), so a place between where the two had it is on it; the newer itself where they don't join so (it backed, or went
    /// further than its length between them).
    public static TrackPath Spanning(Railway railway, TrackPath older, TrackPath newer)
    {
        if (ReferenceEquals(older, newer))
            return newer;
        for (var j = 0; j < older._legs.Count; j++)
        {
            var joins = true;
            for (var k = 0; j + k < older._legs.Count && k < newer._legs.Count && joins; k++)
                joins = older._legs[j + k] == newer._legs[k];
            if (!joins)
                continue;
            if (j == 0 && older._rear > newer._rear)
                return newer;
            var legs = new List<Leg>(j + newer._legs.Count);
            legs.AddRange(older._legs.Take(j));
            legs.AddRange(newer._legs);
            return Of(railway, legs, older._rear, newer._front);
        }

        return newer;
    }

    /// A part of it: from so far back from its front, so long (a train split: Simulation.Split).
    public TrackPath Cut(double fromFront, double length)
    {
        var path = new TrackPath(_railway, _legs[0], _rear);
        path._legs.AddRange(_legs.Skip(1));
        path._front = _front;
        path.TrimFront(fromFront);
        path.Fit(length);
        return path;
    }

    /// It the other way round: its legs run back, its rear its front.
    public TrackPath Turned()
    {
        var path = new TrackPath(_railway, _legs[^1].Reversed, _legs[^1].Length - _front);
        for (var k = _legs.Count - 2; k >= 0; k--)
            path._legs.Add(_legs[k].Reversed);
        path._front = _legs[0].Length - _rear;
        return path;
    }

    /// Two paths run the same way joined, one behind and the other ahead (two trains coupled: Simulation.Join), from the one's rear to
    /// the other's front: where the one ahead's legs carry on from somewhere along the one behind's, or from the leg on from its last
    /// (only looking: no turnout thrown); none if they don't join so.
    public static TrackPath? Joined(TrackPath behind, TrackPath ahead)
    {
        var legs = new List<Leg>(behind._legs.Count + ahead._legs.Count);
        for (var j = 0; j < behind._legs.Count && legs.Count == 0; j++)
        {
            var joins = true;
            for (var k = 0; j + k < behind._legs.Count && k < ahead._legs.Count && joins; k++)
                joins = behind._legs[j + k] == ahead._legs[k];
            if (!joins || (j == 0 && behind._rear > ahead._rear && behind._legs.Count == 1))
                continue;
            legs.AddRange(behind._legs.Take(j));
            legs.AddRange(ahead._legs);
        }

        if (legs.Count == 0)
        {
            if (behind._railway.Onward(behind._legs[^1], look: true) != ahead._legs[0])
                return null;
            legs.AddRange(behind._legs);
            legs.AddRange(ahead._legs);
        }

        return Of(behind._railway, legs, behind._rear, ahead._front);
    }

    /// How far along the first leg its rear is, and along the last its front.
    public double Rear => _rear;
    public double Front => _front;

    /// The railway it's on.
    public Railway Railway => _railway;

    /// The leg under the front, and under the rear.
    public Leg FrontLeg => _legs[^1];
    public Leg RearLeg => _legs[0];

    public IReadOnlyList<Leg> Legs => _legs;

    /// Moves it along the track by a distance (+ its front leading, - its rear), as far as the track goes. Returns how far it went.
    public double Move(double distance)
    {
        if (distance > 0.0)
        {
            var moved = ExtendFront(distance);
            TrimRear(moved);
            return moved;
        }

        if (distance < 0.0)
        {
            var moved = ExtendRear(-distance);
            TrimFront(moved);
            return -moved;
        }

        return 0.0;
    }

    /// How long it is, rear to front (metres).
    public double Length
    {
        get
        {
            if (_legs.Count == 1)
                return _front - _rear;
            var length = _legs[0].Length - _rear + _front;
            for (var k = 1; k < _legs.Count - 1; k++)
                length += _legs[k].Length;
            return length;
        }
    }

    /// Its rear let out or drawn in to make it so long (its train's couplings stretched or bunched). Where the track behind ends first,
    /// its front's pushed on for the rest (the train's up against the end); how far that is.
    public double Fit(double length)
    {
        var now = Length;
        if (length <= now)
        {
            TrimRear(now - length);
            return 0.0;
        }

        var shortfall = length - now - ExtendRear(length - now);
        return shortfall > 1e-9 ? ExtendFront(shortfall) : 0.0;
    }

    /// The place so far back from its front: its leg, and how far along it.
    public (Leg Leg, double Along) At(double fromFront)
    {
        var (k, along) = (_legs.Count - 1, _front - fromFront);
        while (along < 0.0 && k > 0)
            along += _legs[--k].Length;
        return (_legs[k], Math.Clamp(along, 0.0, _legs[k].Length));
    }

    private double ExtendFront(double distance)
    {
        var left = distance;
        while (true)
        {
            var room = _legs[^1].Length - _front;
            if (left <= room)
            {
                _front += left;
                return distance;
            }

            if (_railway.Onward(_legs[^1]) is not { } next)
            {
                _front = _legs[^1].Length;
                return distance - left + room;
            }

            left -= room;
            _legs.Add(next);
            _front = 0.0;
        }
    }

    private double ExtendRear(double distance)
    {
        var left = distance;
        while (true)
        {
            if (left <= _rear)
            {
                _rear -= left;
                return distance;
            }

            if (_railway.Onward(_legs[0].Reversed) is not { } next)
            {
                var moved = distance - left + _rear;
                _rear = 0.0;
                return moved;
            }

            left -= _rear;
            _legs.Insert(0, next.Reversed);
            _rear = next.Length;
        }
    }

    private void TrimRear(double distance)
    {
        _rear += distance;
        while (_legs.Count > 1 && _rear > _legs[0].Length)
        {
            _rear -= _legs[0].Length;
            _legs.RemoveAt(0);
        }
    }

    private void TrimFront(double distance)
    {
        _front -= distance;
        while (_legs.Count > 1 && _front < 0.0)
        {
            _legs.RemoveAt(_legs.Count - 1);
            _front += _legs[^1].Length;
        }
    }
}
