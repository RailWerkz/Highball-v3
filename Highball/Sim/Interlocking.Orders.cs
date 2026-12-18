namespace Highball.Sim;

/// What an order's for: a slow order (track trains may go no faster than so much over), or a work zone (track a foreman has people on).
public enum OrderKind : byte { Slow, Work }

/// The dispatcher's order over a stretch of track (its segments): what it's for, its speed (mph: a slow order's) or its foreman's name
/// (a work zone's), and what the stretch is called.
public sealed record TrackOrder(int Id, OrderKind Kind, int Mph, string Name, string Limits, int[] Segments);

/// The dispatcher's orders, and the clearance number each train has: the host's, told to a joined player's copy when they change (Protocol.WriteOrders).
/// The signals don't go by the orders: a train's PTC does (Screens.Ptc). Kept for the session, as track and time is.
public sealed partial class Interlocking
{
    /// The least and most a slow order's speed may be (mph).
    public const int LeastSlow = 5, MostSlow = 70;

    /// How fast a train's going, to be taken as moving (metres a second).
    private const double OrderMoving = 0.45;

    private readonly Dictionary<int, TrackOrder> _orders = [];

    /// The orders over each segment with any (a slow order and a work zone at most).
    private readonly Dictionary<int, List<TrackOrder>> _ordersOn = [];
    private int _nextOrder = 1;

    /// What the clearance numbers are worked out from.
    private int _office = Random.Shared.Next();

    public IReadOnlyDictionary<int, TrackOrder> Orders => _orders;

    /// Changes whenever the orders do.
    public int OrdersVersion { get; private set; }

    public int Office => _office;

    /// The orders over a segment.
    public IReadOnlyList<TrackOrder> OrdersOn(int segment) => _ordersOn.TryGetValue(segment, out var on) ? on : [];

    /// The clearance number a train has (four figures), its PTC's start-up asks for.
    public int ClearanceOf(int train)
    {
        var x = (uint)_office ^ (uint)train * 0x9E3779B9u;
        x = (x ^ x >> 16) * 0x45D9F3Bu;
        x = (x ^ x >> 16) * 0x45D9F3Bu;
        return (int)(1000 + (x ^ x >> 16) % 9000);
    }

    /// An order made, the host's: OrderCommand. Why not, if it can't be: one of its kind over some of the track already, or a train
    /// moving in it.
    public string? GiveOrder(OrderKind kind, int mph, string name, string limits, int[] segments, IReadOnlyList<Train> trains)
    {
        if (segments.Length is 0 or > MostTimeSegments)
            return "No track's picked";
        if (!Enum.IsDefined(kind) || kind == OrderKind.Slow && mph is < LeastSlow or > MostSlow)
            return $"A slow order's from {LeastSlow} to {MostSlow} mph";
        if (kind == OrderKind.Work && name.Length == 0)
            return "A work zone needs its foreman's name";
        var all = segments.ToHashSet();
        if (_orders.Values.Any(o => o.Kind == kind && o.Segments.Any(all.Contains)))
            return kind == OrderKind.Slow ? "That track's under a slow order" : "That track's in a work zone";
        if (trains.Any(t => t.Velocity.Any(v => Math.Abs(v) > OrderMoving) && t.Path.Legs.Any(l => all.Contains(l.Segment.Id))))
            return "A train's moving in that track";
        var id = _nextOrder++;
        _orders[id] = new TrackOrder(id, kind, kind == OrderKind.Slow ? mph : 0, kind == OrderKind.Work ? name : "", limits, [.. all]);
        OrdersChanged();
        return null;
    }

    /// An order taken off (the host's).
    public string? EndOrder(int id)
    {
        if (_orders.Remove(id))
            OrdersChanged();
        return null;
    }

    /// The host's orders, and what its clearance numbers are worked out from, taken in.
    public void Take(int office, IEnumerable<TrackOrder> orders)
    {
        _office = office;
        _orders.Clear();
        foreach (var order in orders)
            _orders[order.Id] = order;
        _nextOrder = Math.Max(_nextOrder, _orders.Keys.DefaultIfEmpty(0).Max() + 1);
        OrdersChanged();
    }

    private void OrdersChanged()
    {
        _ordersOn.Clear();
        foreach (var order in _orders.Values)
            foreach (var segment in order.Segments)
                if (_ordersOn.TryGetValue(segment, out var on))
                    on.Add(order);
                else
                    _ordersOn[segment] = [order];
        OrdersVersion++;
        _changes++;
    }

    private readonly HashSet<int> _seenOrders = [];

    /// The orders made and taken off since they were last looked at, told.
    private void NoticeOrders(Action<SignalEvent> happened)
    {
        foreach (var id in _orders.Keys)
            if (!_seenOrders.Contains(id))
                happened(new SignalEvent(SignalEventKind.OrderGiven, id, 0));
        foreach (var id in _seenOrders)
            if (!_orders.ContainsKey(id))
                happened(new SignalEvent(SignalEventKind.OrderEnded, id, 0));
    }

    private void RememberOrders()
    {
        _seenOrders.Clear();
        _seenOrders.UnionWith(_orders.Keys);
    }
}
