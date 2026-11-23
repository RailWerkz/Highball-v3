using RailWerkz.Network;

namespace Highball.Session;

/// One connection at the server's end, numbered by whatever carries it.
public readonly record struct LinkId(int Value)
{
    public override string ToString() => $"link {Value}";
}

public enum LinkEventKind { Connected, Disconnected, Failed, Message }

public readonly record struct LinkEvent(LinkEventKind Kind, LinkId Link, byte[]? Data = null, string? Reason = null);

/// How the server reaches its players: over the network (RakNetLinks) or inside one process (Loopback). The session
/// code never knows which, so single player, the tests and a real server all run the same code.
public interface IServerLinks : IDisposable
{
    /// Everything that arrived since the last call, in the order it arrived.
    void Poll(List<LinkEvent> events);

    void Send(LinkId to, ReadOnlySpan<byte> data, Delivery delivery);

    /// Closes a connection (after anything already sent to it).
    void Close(LinkId link);
}

/// How a player's game reaches the server.
public interface IClientLink : IDisposable
{
    bool Connected { get; }

    /// Everything that arrived since the last call. A Connected event comes first, or Failed.
    void Poll(List<LinkEvent> events);

    void Send(ReadOnlySpan<byte> data, Delivery delivery);
}
