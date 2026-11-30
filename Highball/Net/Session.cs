using System.Text;
using Brutal.RakNetApi;
using RailWerkz.Core.Logging;

namespace Highball.Net;

/// A player's connection, by its RakNet GUID.
public readonly record struct PeerId(ulong Value);

/// How a message goes: the newest wins and a lost one's no matter (snapshots), or it must arrive, in order (everything else).
public enum Delivery { Latest, Reliable }

/// A RakNet peer (Brutal.RakNet): a host that players join, or a player joined to one. Each message is bytes whose first is its id past
/// RakNet's own (Protocol); Poll hands out what's arrived, and connections made and lost.
public sealed unsafe class Session : IDisposable
{
    public enum EventKind { Connected, Disconnected, Failed, Message }

    public readonly record struct Event(EventKind Kind, PeerId Peer, byte[]? Data, string? Reason = null);

    /// A message's first byte: its id, past RakNet's own.
    public const byte UserBase = (byte)DefaultMessageIDTypes.UserPacketEnum;

    private RakPeerInstance _peer;
    private SystemAddress _host;
    private bool _hosting, _joined;
    private readonly Dictionary<ulong, RakNetGUID> _peers = [];

    public bool Active => !_peer.IsNull();

    /// Listening on a UDP port for up to so many players; why not, if it can't.
    public string? Host(int port, int players)
    {
        Close();
        _peer = RakNetLibrary.CreateInstance();
        var socket = new SocketDescriptor((ushort)port);
        if (_peer.Startup((uint)players, new Span<SocketDescriptor>(ref socket)) is var result and not StartupResult.RaknetStarted)
        {
            Close();
            return $"Couldn't open UDP port {port} ({result})";
        }

        _peer.SetMaximumIncomingConnections((ushort)players);
        _peer.SetOccasionalPing(true);
        _hosting = true;
        Log.Info($"Hosting on UDP {port}");
        return null;
    }

    /// Setting out to join a host (a Connected or Failed event follows from Poll); why not, if it can't.
    public string? Join(string address, int port)
    {
        Close();
        _peer = RakNetLibrary.CreateInstance();
        var socket = new SocketDescriptor(0);
        if (_peer.Startup(1, new Span<SocketDescriptor>(ref socket)) is var result and not StartupResult.RaknetStarted)
        {
            Close();
            return $"The network isn't available ({result})";
        }

        _peer.SetOccasionalPing(true);
        var bytes = Encoding.ASCII.GetBytes(address + "\0");
        if (_peer.Connect(bytes, (ushort)port, default, null, 0, 8, 500, 0) is var attempt and not ConnectionAttemptResult.ConnectionAttemptStarted)
        {
            Close();
            return $"Couldn't reach {address}:{port} ({attempt})";
        }

        Log.Info($"Joining {address}:{port}");
        return null;
    }

    /// To one player (the host's).
    public void Send(PeerId to, ReadOnlySpan<byte> data, Delivery delivery)
    {
        if (Active && _peers.TryGetValue(to.Value, out var guid))
            _peer.Send(data, PacketPriority.HighPriority, Reliability(delivery), Channel(delivery), new AddressOrGUID(guid), false);
    }

    /// To the host (a joined player's).
    public void SendToHost(ReadOnlySpan<byte> data, Delivery delivery)
    {
        if (Active && _joined)
            _peer.Send(data, PacketPriority.HighPriority, Reliability(delivery), Channel(delivery), new AddressOrGUID(_host), false);
    }

    private static PacketReliability Reliability(Delivery delivery) =>
        delivery == Delivery.Reliable ? PacketReliability.ReliableOrdered : PacketReliability.UnreliableSequenced;

    private static byte Channel(Delivery delivery) => delivery == Delivery.Reliable ? (byte)0 : (byte)1;

    /// Everything that's arrived since the last call.
    public void Poll(List<Event> events)
    {
        if (!Active)
            return;
        for (var packet = _peer.Receive(); packet != null; packet = _peer.Receive())
        {
            var id = packet->Length > 0 ? packet->Data[0] : (byte)0;
            var from = new PeerId(packet->Guid.G);
            switch ((DefaultMessageIDTypes)id)
            {
                case DefaultMessageIDTypes.ConnectionRequestAccepted:
                    (_host, _joined) = (packet->SystemAddress, true);
                    _peers[packet->Guid.G] = packet->Guid;
                    events.Add(new Event(EventKind.Connected, from, null));
                    break;
                case DefaultMessageIDTypes.NewIncomingConnection when _hosting:
                    _peers[packet->Guid.G] = packet->Guid;
                    events.Add(new Event(EventKind.Connected, from, null));
                    break;
                case DefaultMessageIDTypes.DisconnectionNotification:
                case DefaultMessageIDTypes.ConnectionLost:
                    _peers.Remove(packet->Guid.G);
                    _joined &= _hosting;
                    events.Add(new Event(EventKind.Disconnected, from, null,
                        (DefaultMessageIDTypes)id == DefaultMessageIDTypes.ConnectionLost ? "The connection was lost" : "The connection was closed"));
                    break;
                case DefaultMessageIDTypes.ConnectionAttemptFailed:
                    events.Add(new Event(EventKind.Failed, from, null, "The host didn't answer"));
                    break;
                case DefaultMessageIDTypes.NoFreeIncomingConnections:
                    events.Add(new Event(EventKind.Failed, from, null, "The host's game is full"));
                    break;
                default:
                    if (id >= UserBase)
                        events.Add(new Event(EventKind.Message, from, new ReadOnlySpan<byte>(packet->Data, (int)packet->Length).ToArray()));
                    break;
            }

            _peer.DeallocatePacket(packet);
        }
    }

    public void Close()
    {
        if (!_peer.IsNull())
        {
            _peer.Shutdown(200);
            _peer.Dispose();
            _peer = default;
        }

        _peers.Clear();
        (_hosting, _joined) = (false, false);
    }

    public void Dispose() => Close();
}
