using Highball.World;

namespace Highball.Sim;

/// What a moving bridge is told: a drawbridge opened, closed or stopped where it is; a turntable turned left or right for as long as it
/// goes on being told, to a track, round end for end, or stopped.
public enum BridgeOrder : byte { Open, Close, Stop, Left, Right, To, Round }

/// A moving bridge worked (its building's id). Bearing: To's, the track's from the turntable's middle (degrees). Near: as RouteCommand's.
public sealed record BridgeCommand(int Bridge, BridgeOrder Order, double Bearing = 0.0, Tile? Near = null) : Command;

/// Where a moving bridge is: a drawbridge, how far it's open (At: 0 shut, 1 open); a turntable, how far it's turned clockwise from as it's
/// placed (degrees); how far its lock's in (Lock: 1 locked); how fast it's moving (a second); where it's going (none: nowhere, or
/// where it's held to), and which way it's held turning (-1 left, 1 right).
public sealed record BridgeState(int Id, bool Turntable, Tile Tile, double At, double Lock, double Speed, double? Target, int Held);

/// The bridges that move (World.MovingModels): each one that isn't as it was placed (a drawbridge not shut and locked; a turntable turned),
/// run at the simulation's step by the host, and by a joined player's copy between its snapshots. A drawbridge is track only while it's
/// shut and locked; a turntable's track is joined to the one it's lined up with only while it's locked there.
public sealed class MovingBridges(TrackNetwork network)
{
    /// How long a drawbridge takes to unlock (and lock), and to open, seconds; a turntable's lock, and how fast it turns (degrees a
    /// second). Each gets up to its speed, and slows to a stop, over this much of its travel.
    private const double DrawLock = 5.0, DrawFull = 1.0 / 72.0, DrawEase = DrawFull / 8.0;
    private const double TableLock = 2.0, TableFull = 3.0, TableEase = TableFull / 8.0;

    /// How long being told to turn holds (seconds: told again before that while it's held).
    public const double HeldSeconds = 0.6;

    /// How far off a track at the rim a turntable's bridge can be and be lined up with it (metres: an inch); and stopping within how far of
    /// one it's brought into line with it (degrees).
    private const double Lined = 0.0254, Draws = 1.5;

    /// How hard a train that's coming is taken to brake (metres a second, a second); how far clear of a bridge's moving parts one must stand.
    private const double Braking = 0.3, Clear = 1.0;

    private const double Radians = Math.PI / 180.0;

    private sealed class Moving
    {
        public required int Id;
        public required bool Turntable;
        public required Tile Tile;
        public double At, Lock = 1.0, Speed, HeldFor, Ease;
        public double? Target;
        public int Held;

        /// Its lock in, and going nowhere.
        public bool Still => Lock >= 1.0 && Speed == 0.0 && Target is null && Held == 0;
    }

    private readonly Dictionary<int, Moving> _moving = [];

    /// Changes whenever a drawbridge opens or shuts, or a turntable's let go of a track or locked in line with one.
    public int Version { get; private set; }

    /// How long before now they're drawn at (seconds: between the simulation's last two steps); 0 while it's run.
    internal double Back { get; set; }

    // --- As they are. ---

    /// Every one not as it was placed.
    public IEnumerable<BridgeState> States => _moving.Values.Select(StateOf);

    /// One's, if it isn't as it was placed.
    public BridgeState? StateOf(int id) => _moving.TryGetValue(id, out var m) ? StateOf(m) : null;

    private static BridgeState StateOf(Moving m) => new(m.Id, m.Turntable, m.Tile, m.At, m.Lock, m.Speed, m.Target, m.Held);

    /// How far one's moved as it's drawn: a drawbridge's share open, a turntable's degrees clockwise.
    public double Drawn(int id) => _moving.TryGetValue(id, out var m) ? Drawn(m) : 0.0;

    private double Drawn(Moving m) => m.At - m.Speed * Back + m.Ease;

    /// Whether a drawbridge isn't shut and locked.
    public bool IsOpen(int building) => building != 0 && _moving.Count > 0 && _moving.TryGetValue(building, out var m) && !m.Turntable;

    /// Whether any drawbridge isn't.
    public bool AnyOpen { get; private set; }

    /// Every drawbridge that isn't shut and locked: its building's id, and the tile it's in.
    public IEnumerable<(int Id, Tile Tile)> Open => AnyOpen ? _moving.Values.Where(m => !m.Turntable).Select(m => (m.Id, m.Tile)) : [];

    /// Whether going from one segment to another beside it is over the end of a bridge that's open.
    public bool Parted(TrackSegment from, TrackSegment to) => AnyOpen && from.Building != to.Building && (IsOpen(from.Building) || IsOpen(to.Building));

    /// The tiles of those moving, for the track round them to be kept read in.
    public IEnumerable<Tile> TilesKept => _moving.Values.Where(m => !m.Still && !(m.Speed == 0.0 && m.Target is null && m.Held == 0)).Select(m => m.Tile);

    // --- A turntable's track. ---

    private TrackCache<int, RouteObject?>? _tableAt;
    private TrackCache<int, List<TrackNetwork.RimEnd>>? _rims;

    /// The turntable a free end of track is at (its bridge's own, or one on its rim), if it's at one. Kept, those that aren't too.
    private RouteObject? TableOf(TrackNode node, TrackSegment segment)
    {
        _tableAt ??= new TrackCache<int, RouteObject?>(network);
        if (_tableAt.TryGetValue(node.Id, out var known, network.GradeVersion))
            return known;
        var stamp = _tableAt.Stamp;
        var table = segment.Building != 0 ? (network.MovingOf(segment) is { Model.Turntable: true } own ? own.Placed : null) : network.TableAt(node);
        _tableAt.Set(node.Id, table, [segment.Tile, Tiles.Under((node.X, node.Z))], stamp);
        return table;
    }

    /// The tracks on a turntable's rim, clockwise from north (those read in).
    public List<TrackNetwork.RimEnd> RimOf(RouteObject table)
    {
        _rims ??= new TrackCache<int, List<TrackNetwork.RimEnd>>(network);
        if (_rims.TryGetValue(table.Id, out var known, network.GradeVersion))
            return known;
        var stamp = _rims.Stamp;
        var ends = network.RimEnds(table);
        _rims.Set(table.Id, ends, [table.Tile], stamp);
        return ends;
    }

    /// An angle within half a turn either way of none (degrees).
    private static double Turned(double degrees) => degrees - 360.0 * Math.Round(degrees / 360.0);

    /// How far off (metres at the rim) an end of a bridge, at a bearing, is of being in line with a track there.
    private static double Off(double bearing, double track, double rim) => Math.Abs(Turned(bearing - track)) * Radians * rim;

    /// The bridge's two ends' bearings as it's placed.
    private static (double First, double Last) EndsOf(RouteObject table) => ((table.Heading + 180.0) % 360.0, table.Heading);

    /// The leg on over a turntable's edge from a free end of track: off its bridge onto the track it's locked in line with, or from that
    /// onto it. None where it isn't.
    public Leg? OverRim(Leg leg)
    {
        var node = leg.End;
        if (TableOf(node, leg.Segment) is not { } table || MovingModels.Of(table) is not { Rim: { } rim })
            return null;
        var moved = _moving.GetValueOrDefault(table.Id);
        if (moved is { Lock: < 1.0 })
            return null;
        var turned = moved?.At ?? 0.0;
        if (leg.Segment.Building == table.Id)
        {
            var bearing = TrackNetwork.BearingOf((node.X - table.X, node.Z - table.Z)) + turned;
            foreach (var end in RimOf(table))
                if (Off(bearing, end.Bearing, rim) <= Lined)
                    return new Leg(end.Segment, end.Segment.From == end.Node);
            return null;
        }

        if (RimOf(table).FindIndex(e => e.Node == node) is not (>= 0 and var at))
            return null;
        var track = RimOf(table)[at].Bearing;
        foreach (var segment in network.TrackOf(table))
            foreach (var end in (ReadOnlySpan<TrackNode>)[segment.From, segment.To])
                if (end.Segments.Count == 1 && Off(TrackNetwork.BearingOf((end.X - table.X, end.Z - table.Z)) + turned, track, rim) <= Lined)
                    return new Leg(segment, segment.From == end);
        return null;
    }

    /// How far round a segment of a turntable's has been turned (degrees clockwise) and its middle, as it's drawn; none for any other
    /// track, or one as it was placed.
    public (double X, double Z, double Degrees)? TurnOf(TrackSegment segment) =>
        segment.Building != 0 && _moving.Count > 0 && _moving.TryGetValue(segment.Building, out var m) && m.Turntable && network.Objects.TryGetValue(m.Id, out var table)
            ? (table.X, table.Z, Drawn(m)) : null;

    /// Every turntable turned, near a place: its building.
    public IEnumerable<RouteObject> TurnedNear((double X, double Z) at, double reach)
    {
        foreach (var m in _moving.Values)
            if (m.Turntable && network.Objects.TryGetValue(m.Id, out var table) && MovingModels.Of(table) is { Rim: { } rim }
                && (at.X - table.X) * (at.X - table.X) + (at.Z - table.Z) * (at.Z - table.Z) <= (rim + reach) * (rim + reach))
                yield return table;
    }

    /// A way across the ground turned clockwise.
    public static (double X, double Z) Turn((double X, double Z) way, double degrees)
    {
        var (sin, cos) = Math.SinCos(degrees * Radians);
        return (way.X * cos - way.Z * sin, way.X * sin + way.Z * cos);
    }

    /// The track on its rim each of a turntable's ends is in line with (none, it isn't): its first end's, and its last's.
    public (TrackNetwork.RimEnd? First, TrackNetwork.RimEnd? Last) LinedUp(RouteObject table)
    {
        if (MovingModels.Of(table) is not { Rim: { } rim })
            return (null, null);
        var turned = _moving.TryGetValue(table.Id, out var m) ? m.At : 0.0;
        var (first, last) = EndsOf(table);
        TrackNetwork.RimEnd? At(double bearing)
        {
            foreach (var end in RimOf(table))
                if (Off(bearing + turned, end.Bearing, rim) <= Lined)
                    return end;
            return null;
        }

        return (At(first), At(last));
    }

    // --- Worked. ---

    /// One worked (the host's). Why not, if it can't be.
    public string? Order(BridgeCommand command, IReadOnlyList<Train> trains, Interlocking signals, IReadOnlyList<WreckPose> wrecks)
    {
        if (!network.Objects.TryGetValue(command.Bridge, out var placed) || MovingModels.Of(placed) is not { } model)
            return "That bridge isn't read in";
        var turns = command.Order is BridgeOrder.Left or BridgeOrder.Right or BridgeOrder.To or BridgeOrder.Round;
        if (model.Turntable ? command.Order is BridgeOrder.Open or BridgeOrder.Close : turns)
            return null;
        _moving.TryGetValue(command.Bridge, out var moving);
        if (command.Order == BridgeOrder.Stop)
        {
            if (moving is not null)
                (moving.Target, moving.Held) = (null, 0);
            return null;
        }

        if (model.Turntable)
            return Turned(command, placed, model, moving, trains, wrecks);

        var open = command.Order == BridgeOrder.Open;
        if (moving is null && !open)
            return null;
        if (InTheWay(placed, model, trains, wrecks) is { } why)
            return why;
        if (moving is null)
        {
            var own = network.TrackOf(placed);
            if (signals.Holding(own, trains) is { } held)
                return held;
            if (Coming(placed, model, own, trains) is { } coming)
                return coming;
            _moving[placed.Id] = moving = new Moving { Id = placed.Id, Turntable = false, Tile = placed.Tile };
            Changed();
        }

        moving.Target = open ? 1.0 : 0.0;
        return null;
    }

    private string? Turned(BridgeCommand command, RouteObject placed, MovingModel model, Moving? moving, IReadOnlyList<Train> trains, IReadOnlyList<WreckPose> wrecks)
    {
        foreach (var train in trains)
            if (NotAboard(placed.Id, train) is { } why)
                return why;
        foreach (var wreck in wrecks)
            if (Math.Abs(wreck.At.Y - placed.Y) < 6.0 && Math.Sqrt((wreck.At.X - placed.X) * (wreck.At.X - placed.X) + (wreck.At.Z - placed.Z) * (wreck.At.Z - placed.Z)) < model.Rim)
                return "There's a wreck in the pit";
        var at = moving?.At ?? 0.0;
        double? target = null;
        switch (command.Order)
        {
            case BridgeOrder.To when double.IsFinite(command.Bearing):
                // (Whichever end of it's nearer the track.)
                var (first, last) = EndsOf(placed);
                var (a, b) = (Turned(command.Bearing - first - at), Turned(command.Bearing - last - at));
                target = at + (Math.Abs(a) < Math.Abs(b) ? a : b);
                break;
            case BridgeOrder.Round:
                target = (moving?.Target ?? at) + 180.0;
                break;
            case BridgeOrder.To:
                return null;
        }

        // (There already.)
        if (target is { } there && moving is null or { Still: true } && Math.Abs(there - at) * Radians * model.Rim!.Value <= Lined * 0.5)
            return null;
        if (moving is null)
            _moving[placed.Id] = moving = new Moving { Id = placed.Id, Turntable = true, Tile = placed.Tile };
        moving.Target = target;
        moving.Held = command.Order == BridgeOrder.Left ? -1 : command.Order == BridgeOrder.Right ? 1 : 0;
        moving.HeldFor = HeldSeconds;
        return null;
    }

    private static string NameOf(Train train) => train.Symbol.Length > 0 ? train.Symbol : $"Train {train.Id}";

    /// Why a turntable can't turn for a train (none, it can): it's on the bridge, and not wholly, or not standing with its brakes on.
    private static string? NotAboard(int table, Train train)
    {
        var legs = train.Path.Legs;
        var on = 0;
        foreach (var leg in legs)
            if (leg.Segment.Building == table)
                on++;
        if (on == 0)
            return null;
        if (on < legs.Count)
            return $"{NameOf(train)} isn't all the way on the bridge";
        if (train.Velocity.Any(v => Math.Abs(v) > Simulation.CrewStopped))
            return $"{NameOf(train)} is moving";
        if (train.Controls.Notch > 0)
            return $"{NameOf(train)}: put the throttle in idle first";
        return train.Cars.Any(c => c.Cylinder > 10.0 || c.HandbrakeTaken > 0.9) ? null : $"{NameOf(train)}: set its brakes first";
    }

    // --- A drawbridge's way. ---

    private TrackCache<int, List<(TrackSegment Segment, double Lo, double Hi)>>? _ways;

    /// The track nothing may stand on while a drawbridge moves: its own, and as far off its ends as its parts swing over (each a segment
    /// and from and to along it, metres from its From).
    public List<(TrackSegment Segment, double Lo, double Hi)> WayOf(RouteObject placed, MovingModel model)
    {
        _ways ??= new TrackCache<int, List<(TrackSegment, double, double)>>(network);
        if (_ways.TryGetValue(placed.Id, out var known))
            return known;
        var stamp = _ways.Stamp;
        var way = new List<(TrackSegment Segment, double Lo, double Hi)>();
        var own = network.TrackOf(placed);
        var (fx, fz) = TrackNetwork.WayOf(placed.Heading);
        var tracks = BuildingMeshes.ReadTracks(placed.Model);
        foreach (var segment in own)
        {
            way.Add((segment, 0.0, segment.Part.Length));
            foreach (var node in (ReadOnlySpan<TrackNode>)[segment.From, segment.To])
            {
                // (Which of its tracks' ends it is, in the building's own axes.)
                var (dx, dz) = (node.X - placed.X, node.Z - placed.Z);
                var (x, z) = (dx * fz - dz * fx, dx * fx + dz * fz);
                var track = Enumerable.Range(0, tracks.Count).MinBy(k => Math.Abs(tracks[k].X - x));
                var past = Clear + (z < (tracks[track].Z0 + tracks[track].Z1) * 0.5 ? model.Swings[track].Before : model.Swings[track].After);
                Walk(segment, node, past);
            }
        }

        void Walk(TrackSegment from, TrackNode node, double left)
        {
            foreach (var next in node.Segments)
            {
                if (next == from || next.Building == placed.Id)
                    continue;
                var length = next.Part.Length;
                var far = Math.Min(left, length);
                way.Add(next.From == node ? (next, 0.0, far) : (next, length - far, length));
                if (left > length)
                    Walk(next, next.From == node ? next.To : next.From, left - length);
            }
        }

        _ways.Set(placed.Id, way, way.Select(w => w.Segment.Tile).Append(placed.Tile), stamp);
        return way;
    }

    /// What's in a drawbridge's way: a train, or a car off the rails.
    private string? InTheWay(RouteObject placed, MovingModel model, IReadOnlyList<Train> trains, IReadOnlyList<WreckPose> wrecks)
    {
        var way = WayOf(placed, model);
        foreach (var train in trains)
        {
            var path = train.Path;
            for (var k = 0; k < path.Legs.Count; k++)
            {
                var leg = path.Legs[k];
                var (a, b) = (k == 0 ? path.Rear : 0.0, k == path.Legs.Count - 1 ? path.Front : leg.Length);
                var (lo, hi) = leg.Forward ? (a, b) : (leg.Length - b, leg.Length - a);
                if (way.Exists(w => w.Segment == leg.Segment && lo < w.Hi && hi > w.Lo))
                    return $"{NameOf(train)} is on the bridge, or too near it";
            }
        }

        foreach (var wreck in wrecks)
            if (Math.Abs(wreck.At.Y - placed.Y) < 6.0 && way.Exists(w => w.Segment.Part.DistanceTo((wreck.At.X, wreck.At.Z)) < 6.0
                && w.Segment.Part.NearestShare((wreck.At.X, wreck.At.Z)) * w.Segment.Part.Length is var s && s >= w.Lo - 12.0 && s <= w.Hi + 12.0))
                return "There's a wreck on the bridge";
        return null;
    }

    /// The train coming that couldn't stop short of a bridge's way.
    private string? Coming(RouteObject placed, MovingModel model, List<TrackSegment> own, IReadOnlyList<Train> trains)
    {
        var way = WayOf(placed, model);
        foreach (var train in trains)
        {
            var speed = train.Speed;
            if (Math.Abs(speed) < Simulation.CrewStopped)
                continue;
            var needs = speed * speed / (2.0 * Braking);
            Leg? leg = speed > 0.0 ? train.Path.FrontLeg : train.Path.RearLeg.Reversed;
            var along = speed > 0.0 ? train.Path.Front : train.Path.RearLeg.Length - train.Path.Rear;
            var walked = -along;
            for (var legs = 0; leg is { } l && walked < needs && legs < 500; legs++)
            {
                foreach (var w in way)
                    if (w.Segment == l.Segment && walked + (l.Forward ? w.Lo : l.Length - w.Hi) is var at && at < needs && walked + (l.Forward ? w.Hi : l.Length - w.Lo) > 0.0)
                        return $"{NameOf(train)} is coming, too near to stop";
                walked += l.Length;
                leg = train.Path.Railway.Onward(l, look: true);
            }
        }

        return null;
    }

    // --- Run. ---

    private void Changed()
    {
        Version++;
        AnyOpen = _moving.Values.Any(m => !m.Turntable);
    }

    /// Run on for a step: each let go of its lock, brought up to its speed and slowed to where it's going, and locked there. A turntable
    /// with an engine rolling on it's stopped, and its engines' throttles are kept in idle as it turns.
    public void Step(double h, IReadOnlyList<Train> trains)
    {
        if (_moving.Count == 0)
            return;
        List<int>? done = null;
        foreach (var m in _moving.Values)
        {
            m.Ease *= Math.Exp(-h / 0.15);
            if (m.Turntable ? Turn(m, h, trains) : Swing(m, h))
                (done ??= []).Add(m.Id);
        }

        if (done is null)
            return;
        foreach (var id in done)
            _moving.Remove(id);
        Changed();
    }

    /// A drawbridge run on; whether it's shut and locked.
    private static bool Swing(Moving m, double h)
    {
        if (m.Target is { } target && Math.Abs(target - m.At) > 1e-9 || m.Speed != 0.0)
        {
            if (m.Lock > 0.0)
            {
                m.Lock = Math.Max(0.0, m.Lock - h / DrawLock);
                return false;
            }

            Drive(m, h, DrawFull, DrawEase);
            m.At = Math.Clamp(m.At, 0.0, 1.0);
            return false;
        }

        if (m.Target != 0.0)
            return false;
        m.Lock = Math.Min(1.0, m.Lock + h / DrawLock);
        return m.Lock >= 1.0;
    }

    /// A turntable run on; whether it's as it was placed again.
    private bool Turn(Moving m, double h, IReadOnlyList<Train> trains)
    {
        if (m.Held != 0 && (m.HeldFor -= h) <= 0.0)
            m.Held = 0;
        if (m.Still)
            return Math.Abs(Turned(m.At)) < 1e-9;
        if (m.Lock < 1.0 || m.Target is not null || m.Held != 0)
            foreach (var train in trains)
                if (train.Path.RearLeg.Segment.Building == m.Id)
                {
                    train.Controls.Notch = 0;
                    if (Math.Abs(train.Speed) > 0.1)
                        (m.Target, m.Held) = (null, 0);
                }

        var going = m.Held != 0 || m.Target is { } target && Math.Abs(target - m.At) > 1e-9 || m.Speed != 0.0;
        if (going)
        {
            if (m.Lock > 0.0)
            {
                if (m.Lock >= 1.0)
                    Version++;
                m.Lock = Math.Max(0.0, m.Lock - h / TableLock);
                return false;
            }

            Drive(m, h, TableFull, TableEase);
            // (Stopped by hand near a track: brought into line with it.)
            if (m.Speed == 0.0 && m.Target is null && m.Held == 0)
                m.Target = NearestTo(m);
            return false;
        }

        m.Target = null;
        if (!InLine(m))
            return false;
        m.Lock = Math.Min(1.0, m.Lock + h / TableLock);
        if (m.Lock < 1.0)
            return false;
        m.At = Turned(m.At);
        Version++;
        return Math.Abs(m.At) < 1e-9;
    }

    /// Its speed brought towards what where it's going asks, and moved.
    private static void Drive(Moving m, double h, double full, double ease)
    {
        var wanted = 0.0;
        if (m.Held != 0)
            wanted = m.Held * full;
        else if (m.Target is { } target)
        {
            var left = target - m.At;
            // (There, slowed as far as it comes in: set down on it.)
            if (Math.Abs(left) <= full * 1e-3 && Math.Abs(m.Speed) <= ease * 0.2)
            {
                (m.At, m.Speed) = (target, 0.0);
                return;
            }

            // (As fast as it can still stop from, creeping the last of it.)
            wanted = Math.Sign(left) * Math.Min(full, Math.Max(Math.Sqrt(2.0 * ease * 0.9 * Math.Abs(left)), full * 0.02));
            if (Math.Abs(left) < Math.Abs(m.Speed) * h)
            {
                (m.At, m.Speed) = (target, 0.0);
                return;
            }
        }

        var change = ease * h;
        m.Speed += Math.Clamp(wanted - m.Speed, -change, change);
        if (wanted == 0.0 && Math.Abs(m.Speed) < change)
            m.Speed = 0.0;
        m.At += m.Speed * h;
    }

    /// Where a turntable has to be turned to for the nearest of its tracks to be in line, if one's as near as Draws.
    private double? NearestTo(Moving m)
    {
        if (!network.Objects.TryGetValue(m.Id, out var table))
            return null;
        var (first, last) = EndsOf(table);
        double? nearest = null;
        foreach (var end in RimOf(table))
            foreach (var bearing in (ReadOnlySpan<double>)[first, last])
                if (Turned(end.Bearing - bearing - m.At) is var by && Math.Abs(by) <= Math.Min(Draws, nearest is { } n ? Math.Abs(n - m.At) : Draws))
                    nearest = m.At + by;
        return nearest;
    }

    /// Whether either end of a turntable's bridge is in line with a track (or it's as it was placed).
    private bool InLine(Moving m) => Math.Abs(Turned(m.At)) < 1e-9 || network.Objects.TryGetValue(m.Id, out var table) && LinedUp(table) is not (null, null);

    // --- Saved and told. ---

    /// Them as a save, or a host's snapshot so many steps ago, has them, in place of these: any it hasn't, as placed. Eased to where they
    /// are from where they were drawn (a snapshot's).
    public void Take(IReadOnlyList<BridgeState> states, int steps, IReadOnlyList<Train> trains)
    {
        if (states.Count == 0 && _moving.Count == 0)
            return;
        var were = _moving.ToDictionary(m => m.Key, m => (Drawn: m.Value.At + m.Value.Ease, Locked: m.Value.Lock >= 1.0));
        var changed = false;
        foreach (var id in _moving.Keys.Where(id => !states.Any(s => s.Id == id)).ToList())
            changed |= _moving.Remove(id);
        foreach (var s in states)
        {
            var known = _moving.TryGetValue(s.Id, out var m);
            if (m is null)
                _moving[s.Id] = m = new Moving { Id = s.Id, Turntable = s.Turntable, Tile = s.Tile };
            (m.At, m.Lock, m.Speed, m.Target, m.Held, m.HeldFor, m.Ease) = (s.At, s.Lock, s.Speed, s.Target, s.Held, HeldSeconds, 0.0);
            changed |= !known || were[s.Id].Locked != s.Lock >= 1.0;
        }

        if (changed)
            Changed();
        for (var k = 0; k < Math.Clamp(steps, 0, 60); k++)
            Step(Simulation.Step, trains);
        foreach (var m in _moving.Values)
            if (were.TryGetValue(m.Id, out var was))
                m.Ease = m.Turntable ? Turned(was.Drawn - m.At) : was.Drawn - m.At;
    }
}
