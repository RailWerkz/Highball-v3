using RailWerkz.Network;

namespace Highball.Session;

/// The server's links over the real network: a RakNet host (RailWerkz.Network.Session).
public sealed class RakNetServerLinks : IServerLinks
{
    private readonly RailWerkz.Network.Session _session = new();
    private readonly List<RailWerkz.Network.Session.Event> _events = [];
    private readonly Dictionary<PeerId, LinkId> _links = [];
    private readonly Dictionary<int, PeerId> _peers = [];
    private int _next = 1;

    private RakNetServerLinks() { }

    /// Listens on the port, or null and why not.
    public static RakNetServerLinks? Listen(int port, int maxPlayers, out string error)
    {
        var links = new RakNetServerLinks();
        if (links._session.Host(port, maxPlayers, out error))
            return links;
        links.Dispose();
        return null;
    }

    public void Poll(List<LinkEvent> events)
    {
        _events.Clear();
        _session.Poll(_events);
        foreach (var e in _events)
        {
            switch (e.Kind)
            {
                case RailWerkz.Network.Session.EventKind.Connected:
                    var link = new LinkId(_next++);
                    _links[e.Peer] = link;
                    _peers[link.Value] = e.Peer;
                    events.Add(new LinkEvent(LinkEventKind.Connected, link));
                    break;

                case RailWerkz.Network.Session.EventKind.Disconnected when _links.Remove(e.Peer, out var gone):
                    _peers.Remove(gone.Value);
                    events.Add(new LinkEvent(LinkEventKind.Disconnected, gone, Reason: e.Reason));
                    break;

                case RailWerkz.Network.Session.EventKind.Message when _links.TryGetValue(e.Peer, out var from):
                    events.Add(new LinkEvent(LinkEventKind.Message, from, e.Data));
                    break;
            }
        }
    }

    public void Send(LinkId to, ReadOnlySpan<byte> data, Delivery delivery)
    {
        if (_peers.TryGetValue(to.Value, out var peer))
            _session.Send(peer, data, delivery);
    }

    public void Close(LinkId link)
    {
        if (!_peers.Remove(link.Value, out var peer))
            return;
        _links.Remove(peer);
        _session.Kick(peer);
    }

    public void Dispose() => _session.Dispose();
}

/// A player's link to a server over the real network.
public sealed class RakNetClientLink : IClientLink
{
    private readonly RailWerkz.Network.Session _session = new();
    private readonly List<RailWerkz.Network.Session.Event> _events = [];

    private RakNetClientLink() { }

    /// Starts connecting (Poll then gives Connected or Failed), or null and why not.
    public static RakNetClientLink? Join(string host, int port, out string error)
    {
        var link = new RakNetClientLink();
        if (link._session.Join(host, port, out error))
            return link;
        link.Dispose();
        return null;
    }

    public bool Connected => _session.Connected;

    public void Poll(List<LinkEvent> events)
    {
        _events.Clear();
        _session.Poll(_events);
        var server = new LinkId(0);
        foreach (var e in _events)
        {
            events.Add(e.Kind switch
            {
                RailWerkz.Network.Session.EventKind.Connected => new LinkEvent(LinkEventKind.Connected, server),
                RailWerkz.Network.Session.EventKind.Disconnected => new LinkEvent(LinkEventKind.Disconnected, server, Reason: e.Reason),
                RailWerkz.Network.Session.EventKind.Failed => new LinkEvent(LinkEventKind.Failed, server, Reason: e.Reason),
                _ => new LinkEvent(LinkEventKind.Message, server, e.Data),
            });
        }
    }

    public void Send(ReadOnlySpan<byte> data, Delivery delivery) => _session.SendToHost(data, delivery);

    public void Dispose() => _session.Dispose();
}
