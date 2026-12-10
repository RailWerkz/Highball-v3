using Highball.Sim;
using Highball.World;

namespace Highball.Screens;

/// The dispatcher's side of it:
///   the orders along its way (Interlocking.Orders), its mandatory directives: each new one put to its crew, and the train stopped short
///   of it till they've acknowledged it; a slow order, its speed till the whole train's past; a work zone, a place to stop short of till
///   they say its foreman's let them in, and asked of again if they stop in it;
///   the end of its authority: its track and time's limits (See); another train sharing its track, told of;
///   its link with the dispatcher's office (a joined player's with their host): lost, it says so, and stops enforcing;
///   what the dispatcher's let its crew do with it (Interlocking.Permits), put to them;
///   the track that isn't PTC's (a subdivision's, SubdivisionInfo.Ptc): disengaged on it, and a place to stop where PTC's starts again,
///   till its crew have said which track they're on.
public sealed partial class Ptc
{
    /// How long its crew have to acknowledge its link's lost (seconds).
    private const double SyncFor = 30.0;

    private Interlocking? _signals;

    /// The orders its crew have acknowledged, and the work zones they've been let into (their ids).
    private readonly HashSet<int> _acknowledged = [], _permitted = [];

    /// Whether the train was moving, and how long it's been moving in a work zone it's not been let into (seconds).
    private bool _wasMoving;
    private double _zoneMoving;

    /// The other trains sharing its track (their ids and names), and those its crew have acknowledged.
    private readonly List<(int Id, string Name)> _sharing = [];
    private readonly HashSet<int> _sharingTold = [];

    /// Whether its link's up, how long's left to acknowledge it isn't (seconds: none, not being asked), and whether it's stopped
    /// enforcing for it.
    private bool _linked = true, _outOfStep;
    private double? _syncing;

    /// Whether its clearance number was refused.
    private bool _refused;

    /// The subdivisions that aren't PTC's; whether the train's on one's track, and whether its crew have said which track they're on,
    /// to go back onto PTC's.
    private HashSet<string> _notPtc = [];
    private Dictionary<string, SubdivisionInfo> _subdivisions = [];
    private bool _offTrack, _ready;

    /// Whether it's lost its link with the office (its flags), once it's past its start-up.
    public bool Unlinked => !_linked && State is PtcState.Disengaged or PtcState.Active or PtcState.Restricted;

    /// The orders along a way (its path, each leg the way it looks): from and to (metres from the cab).
    private static List<(double Start, double End, TrackOrder Order)> OrdersAlong(Interlocking signals, List<(Leg Leg, double Start, double End)> path)
    {
        var found = new List<(double Start, double End, TrackOrder Order)>();
        if (signals.Orders.Count == 0)
            return found;
        foreach (var (leg, start, end) in path)
            foreach (var order in signals.OrdersOn(leg.Segment.Id))
                if (found.FindLastIndex(o => o.Order.Id == order.Id && start - o.End < 0.5) is >= 0 and var k)
                    found[k] = found[k] with { End = end };
                else
                    found.Add((start, end, order));
        return found;
    }

    /// The places to stop for orders ahead: one not acknowledged, or a work zone not let into.
    private List<StopAt> OrderStops(List<(double Start, double End, TrackOrder Order)> orders, double front)
    {
        var stops = new List<StopAt>();
        foreach (var (start, _, order) in orders)
            if (start > front)
            {
                if (!_acknowledged.Contains(order.Id))
                    stops.Add(new StopAt(start - StopShort, TargetKind.Directive, order.Id));
                else if (order.Kind == OrderKind.Work && !_permitted.Contains(order.Id))
                    stops.Add(new StopAt(start - StopShort, TargetKind.WorkZone, order.Id));
            }

        return stops;
    }

    /// The stretches of a way that aren't PTC track (metres from the cab): each leg's subdivision its own name, or the nearest before it
    /// along the way that has one (or after).
    private List<(double Start, double End)> OffTrack(List<(Leg Leg, double Start, double End)> path)
    {
        var off = new List<(double Start, double End)>();
        if (_notPtc.Count == 0)
            return off;
        var name = path.Select(p => p.Leg.Segment.Name).FirstOrDefault(n => n is { Length: > 0 });
        foreach (var (leg, start, end) in path)
        {
            if (leg.Segment.Name is { Length: > 0 } own)
                name = own;
            if (name is null || !_notPtc.Contains(name))
                continue;
            if (off.Count > 0 && Math.Abs(off[^1].End - start) < 0.01)
                off[^1] = (off[^1].Start, end);
            else
                off.Add((start, end));
        }

        return off;
    }

    /// Its route's subdivisions read, as it's first on it.
    private void ReadTerritory(Railway railway)
    {
        if (!ReferenceEquals(railway, _railway))
        {
            _subdivisions = Subdivisions.Load(railway.Network.RouteFolder);
            _notPtc = _subdivisions.Values.Where(s => !s.Ptc).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// The number of the last thing its crew acknowledged the dispatcher letting them do, and the one they're yet to.
    private int _permitTold;

    private (int Id, PtcPermit Permit)? NewPermit => _signals is { } signals && signals.Permits.TryGetValue(TrainId, out var let) && let.Id != _permitTold ? let : null;

    /// Where its penalty began (the milepost).
    private string _penaltyAt = "";

    /// It as the dispatcher's to see it (none: not on an engine driven).
    public TrainPtc? Report => TrainId < 0 ? null : new TrainPtc(State, Penalty, Penalty ? _penaltyAt : "");

    /// The milepost the train's front's at, as its railroad has it (CC 82.5).
    private string Milepost() => Last is { } look && look.MilepostAt(look.Front) is { } post
        ? Subdivisions.Milepost(_subdivisions, look.Ahead.Find(s => s.Start <= look.Front && look.Front <= s.End).Leg.Segment?.Name ?? "", post.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)) : "";

    /// Its way read afresh: on track that isn't PTC's, disengaged, with only the place PTC's starts again to stop for; back on PTC's
    /// and told which track it's on, enforcing.
    private void Territory()
    {
        if (Last is not { } look)
            return;
        var was = _offTrack;
        _offTrack = look.Off;
        if (!look.Off)
        {
            if (was && _ready && State == PtcState.Disengaged && Located)
                State = PtcState.Active;
            _ready = false;
            return;
        }

        if (State == PtcState.Active && !Penalty)
        {
            // (Told which track it's on while off PTC's: ready for it.)
            (State, _ready, _overrun) = (PtcState.Disengaged, was, false);
            Quiet();
        }

        _ready &= look.Edge is not null && State == PtcState.Disengaged;
        if (State == PtcState.Disengaged)
            Last = look with
            {
                Limits = [], Current = null, Restricted = false, Slow = [], Fence = null, Orders = [], Next = null,
                Stops = !_ready && look.Edge is { } edge ? [new StopAt(edge - StopShort, TargetKind.Authority, -1)] : [],
            };
    }

    /// The other trains sharing its track: in the block it's in, or in its track and time with it.
    private void FindSharing(Train train, IReadOnlyList<Train> trains, Interlocking? signals)
    {
        _sharing.Clear();
        if (signals is not null && Last is { } look && trains.Count > 1)
        {
            var (from, to) = (look.Rear, look.Front + AskWithin);
            foreach (var mark in look.Signals)
                if (mark.Ours && mark.Distance <= look.Front)
                    from = Math.Min(mark.Distance, look.Rear);
            if (look.Signals.Find(m => m.Ours && m.Distance > look.Front) is { Ours: true } next)
                to = next.Distance;
            var block = look.Ahead.Where(s => s.Start < to).Concat(look.Behind.Where(s => -s.Start > from)).Select(s => s.Leg.Segment.Id).ToHashSet();
            foreach (var other in trains)
                if (other.Id != train.Id && other.LeadUnit >= 0
                    && other.Path.Legs.Any(l => block.Contains(l.Segment.Id) || signals.TrackTimeOn(l.Segment.Id)?.Train == train.Id && OnOwnTime(train, signals)))
                    _sharing.Add((other.Id, DispatchBoard.NameOf(other).ToUpperInvariant()));
        }

        _sharingTold.IntersectWith(_sharing.Select(s => s.Id).ToList());
    }

    private static bool OnOwnTime(Train train, Interlocking signals) => train.Path.Legs.Any(l => signals.TrackTimeOn(l.Segment.Id)?.Train == train.Id);

    /// The other train its crew are yet to acknowledge sharing its track with (its id).
    private int? NewSharing => _sharing.FindIndex(s => !_sharingTold.Contains(s.Id)) is >= 0 and var k ? _sharing[k].Id : null;

    private string SharingName => NewSharing is { } id ? _sharing.Find(s => s.Id == id).Name : "";

    /// The orders its train's yet to be past, nearest first.
    private IEnumerable<(double Start, double End, TrackOrder Order)> OrdersAhead => Last is { } look ? look.Orders.Where(o => o.End >= look.Rear) : [];

    /// The first of them its crew are yet to acknowledge.
    private TrackOrder? NewOrder
    {
        get
        {
            foreach (var (_, _, order) in OrdersAhead)
                if (!_acknowledged.Contains(order.Id))
                    return order;
            return null;
        }
    }

    /// Its mandatory directives (for their list): each what it is, its speed or its foreman, and its limits.
    public List<string> Directives => [.. OrdersAhead.Select(o => o.Order).DistinctBy(o => o.Id).Select(o => $"{KindOf(o)}\t{DetailOf(o)}\t{o.Limits.ToUpperInvariant()}")];

    private static string KindOf(TrackOrder order) => order.Kind == OrderKind.Slow ? "SPEED RESTRICTION" : "WORK ZONE";

    private static string DetailOf(TrackOrder order) => order.Kind == OrderKind.Slow ? $"{order.Mph} MPH" : $"FOREMAN {order.Name}";

    /// Whether the train's in a stretch of its way.
    private static bool Within(Look look, double start, double end) => start <= look.Front && end >= look.Rear;

    /// The work zone its crew are to be asked of: the train's in it, or close enough, and they haven't been let in.
    private TrackOrder? ZoneAsked
    {
        get
        {
            if (Last is not { } look)
                return null;
            foreach (var (start, end, order) in OrdersAhead)
                if (order.Kind == OrderKind.Work && _acknowledged.Contains(order.Id) && !_permitted.Contains(order.Id)
                    && (Within(look, start, end) || start - look.Front - _moved <= Math.Max(AskWithin, Needs(0.0) + _v * 60.0)))
                    return order;
            return null;
        }
    }

    /// A frame of its orders: let into a work zone till it's past it, or has stopped in it; and how long it's been moving in one it's
    /// not been let into.
    private void Work(double dt)
    {
        var inside = false;
        if (Last is { } look)
        {
            if (_permitted.Count > 0)
            {
                _permitted.IntersectWith(OrdersAhead.Select(o => o.Order.Id).ToList());
                if (Stopped && _wasMoving)
                    foreach (var (start, end, order) in OrdersAhead)
                        if (Within(look, start, end))
                            _permitted.Remove(order.Id);
            }

            foreach (var (start, end, order) in OrdersAhead)
                inside |= order.Kind == OrderKind.Work && !_permitted.Contains(order.Id) && Within(look, start, end);
        }

        _wasMoving = !Stopped;
        _zoneMoving = inside && !Stopped && State == PtcState.Active ? _zoneMoving + dt : 0.0;
    }

    /// A frame of its link with the office: lost, its crew asked to acknowledge it'll stop enforcing (SyncFor, then as having lost its
    /// place); back, enforcing again by itself.
    private void Office(double dt, bool linked)
    {
        _linked = linked;
        if (!linked && State == PtcState.Active)
        {
            if (_syncing is null)
                (_syncing, _alert) = (SyncFor, true);
            if (Page == PtcPage.Map)
                Page = PtcPage.Sync;
            if ((_syncing -= dt) <= 0.0)
            {
                (_syncing, _outOfStep) = (null, true);
                Degrade(PtcPage.Map);
            }

            return;
        }

        _syncing = null;
        if (Page == PtcPage.Sync)
            Page = PtcPage.Map;
        if (!linked || !_outOfStep)
            return;
        _outOfStep = false;
        if (_then == PtcPage.Map && _degrading is not null)
            _degrading = null;
        if (Page == PtcPage.Degraded && _then == PtcPage.Map)
            Page = PtcPage.Map;
        if (State == PtcState.Disengaged && Located)
            State = PtcState.Active;
    }

    /// What it was told gone (StartOver).
    private void ForgetOrders()
    {
        _acknowledged.Clear();
        _permitted.Clear();
        _sharingTold.Clear();
        (_zoneMoving, _syncing, _outOfStep, _refused, _ready) = (0.0, null, false, false, false);
    }
}
