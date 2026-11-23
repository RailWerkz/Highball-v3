using System.Diagnostics;
using RailWerkz.Network;

namespace Highball.Session;

/// The network as it can be at its worst, for the tests: how late messages arrive and how many unreliable ones are lost.
/// Reliable messages are never lost and never overtake each other (as RakNet's ReliableOrdered), only delayed.
public sealed record LinkConditions(double Latency = 0.0, double Jitter = 0.0, double Loss = 0.0, int Seed = 1)
{
    public static readonly LinkConditions Perfect = new();
}

/// The server and its players inside one process: single player (the server on a thread of the game) and the tests
/// (any number of players, under any LinkConditions, on a clock the test turns). Thread safe.
public sealed class Loopback
{
    private readonly object _lock = new();
    private readonly Func<double> _clock;
    private readonly LinkConditions _conditions;
    private readonly Random _random;
    private readonly Dictionary<int, Client> _clients = [];
    private readonly Pipe _toServer = new();
    private int _nextLink = 1;

    public Loopback(LinkConditions? conditions = null, Func<double>? clock = null)
    {
        _conditions = conditions ?? LinkConditions.Perfect;
        _random = new Random(_conditions.Seed);
        if (clock is null)
        {
            var watch = Stopwatch.StartNew();
            clock = () => watch.Elapsed.TotalSeconds;
        }

        _clock = clock;
        Server = new ServerEnd(this);
    }

    public IServerLinks Server { get; }

    /// A new player's link; the server hears of it (and the player of being connected) after the latency.
    public IClientLink Connect()
    {
        lock (_lock)
        {
            var client = new Client(this, new LinkId(_nextLink++));
            _clients[client.Id.Value] = client;
            var now = _clock();
            _toServer.Add(client.Id, LinkEventKind.Connected, null, Delivery.Reliable, At(now, Delivery.Reliable, _toServer, client.Id));
            client.Inbox.Add(client.Id, LinkEventKind.Connected, null, Delivery.Reliable, At(now, Delivery.Reliable, client.Inbox, client.Id));
            return client;
        }
    }

    /// When a message sent now arrives, or NaN if it's lost.
    private double At(double now, Delivery delivery, Pipe pipe, LinkId link)
    {
        var at = now + _conditions.Latency + _random.NextDouble() * _conditions.Jitter;
        if (delivery == Delivery.Unreliable)
            return _random.NextDouble() < _conditions.Loss ? double.NaN : at;

        // Never before what was sent on this link reliably before it.
        at = Math.Max(at, pipe.LastReliable(link));
        pipe.SetLastReliable(link, at);
        return at;
    }

    /// Messages one way, each with when it arrives.
    private sealed class Pipe
    {
        private readonly List<(double At, long Order, LinkId Link, LinkEventKind Kind, byte[]? Data, Delivery Delivery, long Sequence)> _queue = [];
        private readonly Dictionary<int, double> _lastReliable = [];
        private readonly Dictionary<int, long> _sentSequence = [];
        private readonly Dictionary<int, long> _seenSequence = [];
        private long _order;

        public double LastReliable(LinkId link) => _lastReliable.GetValueOrDefault(link.Value, double.MinValue);

        public void SetLastReliable(LinkId link, double at) => _lastReliable[link.Value] = at;

        public void Add(LinkId link, LinkEventKind kind, byte[]? data, Delivery delivery, double at)
        {
            var sequence = _sentSequence[link.Value] = _sentSequence.GetValueOrDefault(link.Value) + 1;
            if (!double.IsNaN(at))
                _queue.Add((at, _order++, link, kind, data, delivery, sequence));
        }

        /// What has arrived by now, in arrival order. Unreliable messages older than one already delivered are dropped
        /// (as RakNet's UnreliableSequenced).
        public void Take(double now, List<LinkEvent> events, Func<LinkId, bool>? keep = null)
        {
            var due = _queue.Where(m => m.At <= now).OrderBy(m => m.At).ThenBy(m => m.Order).ToList();
            if (due.Count == 0)
                return;

            _queue.RemoveAll(m => m.At <= now);
            foreach (var m in due)
            {
                if (keep is not null && !keep(m.Link))
                    continue;

                if (m.Delivery == Delivery.Unreliable && m.Kind == LinkEventKind.Message)
                {
                    if (m.Sequence < _seenSequence.GetValueOrDefault(m.Link.Value))
                        continue;
                    _seenSequence[m.Link.Value] = m.Sequence;
                }

                events.Add(new LinkEvent(m.Kind, m.Link, m.Data));
            }
        }

        public void Forget(LinkId link) => _queue.RemoveAll(m => m.Link == link);
    }

    private sealed class Client(Loopback hub, LinkId id) : IClientLink
    {
        public readonly LinkId Id = id;
        public readonly Pipe Inbox = new();
        private bool _connected;
        private bool _closed;

        public bool Connected
        {
            get
            {
                lock (hub._lock)
                    return _connected && !_closed;
            }
        }

        public void Poll(List<LinkEvent> events)
        {
            lock (hub._lock)
            {
                var start = events.Count;
                Inbox.Take(hub._clock(), events);
                for (var i = start; i < events.Count; i++)
                {
                    if (events[i].Kind == LinkEventKind.Connected)
                        _connected = true;
                    else if (events[i].Kind == LinkEventKind.Disconnected)
                    {
                        _closed = true;
                        hub._clients.Remove(Id.Value);
                        events.RemoveRange(i + 1, events.Count - i - 1);
                        Inbox.Forget(Id);
                        break;
                    }
                }
            }
        }

        public void Send(ReadOnlySpan<byte> data, Delivery delivery)
        {
            lock (hub._lock)
            {
                if (_closed)
                    return;
                var now = hub._clock();
                hub._toServer.Add(Id, LinkEventKind.Message, data.ToArray(), delivery, hub.At(now, delivery, hub._toServer, Id));
            }
        }

        /// Hanging up: the server hears it after what was already sent.
        public void Dispose()
        {
            lock (hub._lock)
            {
                if (_closed)
                    return;
                _closed = true;
                hub._clients.Remove(Id.Value);
                var now = hub._clock();
                hub._toServer.Add(Id, LinkEventKind.Disconnected, null, Delivery.Reliable, hub.At(now, Delivery.Reliable, hub._toServer, Id));
            }
        }

        /// The server closed it: the player hears it after what the server already sent.
        public void CloseFromServer(double now) =>
            Inbox.Add(Id, LinkEventKind.Disconnected, null, Delivery.Reliable, hub.At(now, Delivery.Reliable, Inbox, Id));
    }

    private sealed class ServerEnd(Loopback hub) : IServerLinks
    {
        private readonly HashSet<int> _closed = [];

        public void Poll(List<LinkEvent> events)
        {
            lock (hub._lock)
                hub._toServer.Take(hub._clock(), events, link => !_closed.Contains(link.Value));
        }

        public void Send(LinkId to, ReadOnlySpan<byte> data, Delivery delivery)
        {
            lock (hub._lock)
            {
                if (_closed.Contains(to.Value) || !hub._clients.TryGetValue(to.Value, out var client))
                    return;
                var now = hub._clock();
                client.Inbox.Add(to, LinkEventKind.Message, data.ToArray(), delivery, hub.At(now, delivery, client.Inbox, to));
            }
        }

        public void Close(LinkId link)
        {
            lock (hub._lock)
            {
                if (!_closed.Add(link.Value))
                    return;
                if (hub._clients.TryGetValue(link.Value, out var client))
                    client.CloseFromServer(hub._clock());
                hub._toServer.Forget(link);
            }
        }

        public void Dispose()
        {
            lock (hub._lock)
            {
                var now = hub._clock();
                foreach (var client in hub._clients.Values)
                    if (_closed.Add(client.Id.Value))
                        client.CloseFromServer(now);
            }
        }
    }
}
