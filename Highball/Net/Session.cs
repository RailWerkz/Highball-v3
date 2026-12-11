using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Brutal.RakNetApi;
using RailWerkz.Core.Logging;

namespace Highball.Net;

/// A player's connection, by its RakNet GUID.
public readonly record struct PeerId(ulong Value);

/// How a message goes: the newest wins and a lost one's no matter (snapshots), or it must arrive, in order (everything else).
public enum Delivery { Latest, Reliable }

/// A RakNet peer (Brutal.RakNet): a host that players join, or a player joined to one. Each message is bytes whose first is its id past
/// RakNet's own (Protocol); Poll hands out what's arrived, and connections made and lost. What arrives is taken from RakNet as it
/// arrives, by a thread of its own (to the millisecond), and stamped with when (Stopwatch.GetTimestamp), so how old it is doesn't
/// hang on when the game next got round to it (its frame): a host's echoed message (pings) is sent straight back from there.
public sealed unsafe class Session : IDisposable
{
    public enum EventKind { Connected, Disconnected, Failed, Message }

    /// What arrived, and when (Stopwatch.GetTimestamp).
    public readonly record struct Event(EventKind Kind, PeerId Peer, byte[]? Data, string? Reason = null, long Arrived = 0);

    /// A packet as it was taken from RakNet: its id, who from, the bytes (a message's), and when.
    private readonly record struct Arrival(byte Id, RakNetGUID Guid, SystemAddress Address, byte[]? Data, long Arrived);

    private readonly ConcurrentQueue<Arrival> _arrived = new();
    private Thread? _receiving;
    private volatile bool _stopping;
    private byte? _echo;

    /// A message's first byte: its id, past RakNet's own.
    public const byte UserBase = (byte)DefaultMessageIDTypes.UserPacketEnum;

    private RakPeerInstance _peer;
    private SystemAddress _host;
    private bool _hosting, _joined;
    private readonly Dictionary<ulong, RakNetGUID> _peers = [];

    public bool Active => !_peer.IsNull();

    /// The messages sent and taken in since it started.
    public long Sent { get; private set; }
    public long Received { get; private set; }

    /// How a connection's doing: its ping (ms), the bytes that went out and came in over the last second (and of those out, sent again),
    /// and the share of its packets lost over it.
    public readonly record struct Link(int Ping, ulong Out, ulong In, ulong Resent, float Loss);

    /// RakNet's per-second counts (RNSPerSecondMetrics) read: bytes sent again, and bytes that went out and came in.
    private const int ResentBytes = 2, SentBytes = 5, ReceivedBytes = 6;

    /// How the connection to a player's doing (the host's), if they're connected.
    public Link? LinkTo(PeerId peer) =>
        Active && _peers.TryGetValue(peer.Value, out var guid) ? LinkAt(_peer.GetSystemAddressFromGuid(guid), new AddressOrGUID(guid)) : null;

    /// How the connection to the host's doing (a joined player's), while it's up.
    public Link? LinkToHost() => Active && _joined ? LinkAt(_host, new AddressOrGUID(_host)) : null;

    private Link? LinkAt(SystemAddress address, AddressOrGUID to)
    {
        RakNetStatistics stats;
        if (_peer.GetStatistics(address, &stats) == null)
            return null;
        return new Link(_peer.GetAveragePing(to), stats.ValueOverLastSecond[SentBytes], stats.ValueOverLastSecond[ReceivedBytes],
            stats.ValueOverLastSecond[ResentBytes], stats.PacketlossLastSecond);
    }

    /// This PC's own address.
    public const string Loopback = "127.0.0.1";

    /// Listening on a UDP port for up to so many players (a message whose id is echo sent straight back as it arrives); why not, if it
    /// can't. Heard only from this PC, if that's asked for.
    public string? Host(int port, int players, byte? echo = null, bool thisPc = false)
    {
        Close();
        _peer = RakNetLibrary.CreateInstance();
        var socket = thisPc ? new SocketDescriptor(Loopback, port) : new SocketDescriptor((ushort)port);
        if (_peer.Startup((uint)players, new Span<SocketDescriptor>(ref socket)) is var result and not StartupResult.RaknetStarted)
        {
            Close();
            return $"Couldn't open UDP port {port} ({result})";
        }

        _peer.SetMaximumIncomingConnections((ushort)players);
        _peer.SetOccasionalPing(true);
        (_hosting, _echo) = (true, echo);
        Receive();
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

        Receive();
        Log.Info($"Joining {address}:{port}");
        return null;
    }

    /// To one player (the host's).
    public void Send(PeerId to, ReadOnlySpan<byte> data, Delivery delivery)
    {
        if (!Active || !_peers.TryGetValue(to.Value, out var guid))
            return;
        _peer.Send(data, PacketPriority.HighPriority, Reliability(delivery), Channel(delivery), new AddressOrGUID(guid), false);
        Sent++;
    }

    /// To the host (a joined player's).
    public void SendToHost(ReadOnlySpan<byte> data, Delivery delivery)
    {
        if (!Active || !_joined)
            return;
        _peer.Send(data, PacketPriority.HighPriority, Reliability(delivery), Channel(delivery), new AddressOrGUID(_host), false);
        Sent++;
    }

    private static PacketReliability Reliability(Delivery delivery) =>
        delivery == Delivery.Reliable ? PacketReliability.ReliableOrdered : PacketReliability.UnreliableSequenced;

    private static byte Channel(Delivery delivery) => delivery == Delivery.Reliable ? (byte)0 : (byte)1;

    /// The thread taking what arrives from RakNet as it arrives, started with the peer.
    private void Receive()
    {
        (_stopping, _receiving) = (false, new Thread(Receiving) { Name = "Network", IsBackground = true, Priority = ThreadPriority.AboveNormal });
        _receiving.Start();
    }

    private void Receiving()
    {
        TimeBeginPeriod(1);
        try
        {
            while (!_stopping)
            {
                for (var packet = _peer.Receive(); packet != null; packet = _peer.Receive())
                {
                    var now = Stopwatch.GetTimestamp();
                    var id = packet->Length > 0 ? packet->Data[0] : (byte)0;
                    var data = id >= UserBase ? new ReadOnlySpan<byte>(packet->Data, (int)packet->Length).ToArray() : null;
                    if (data is not null && _echo == id)
                        _peer.Send(data, PacketPriority.HighPriority, Reliability(Delivery.Latest), Channel(Delivery.Latest), new AddressOrGUID(packet->Guid), false);
                    else
                        _arrived.Enqueue(new Arrival(id, packet->Guid, packet->SystemAddress, data, now));
                    _peer.DeallocatePacket(packet);
                }

                Thread.Sleep(1);
            }
        }
        finally
        {
            TimeEndPeriod(1);
        }
    }

    /// Everything that's arrived since the last call, each with when.
    public void Poll(List<Event> events)
    {
        if (!Active)
            return;
        while (_arrived.TryDequeue(out var packet))
        {
            var (id, arrived) = (packet.Id, packet.Arrived);
            var from = new PeerId(packet.Guid.G);
            switch ((DefaultMessageIDTypes)id)
            {
                case DefaultMessageIDTypes.ConnectionRequestAccepted:
                    (_host, _joined) = (packet.Address, true);
                    _peers[packet.Guid.G] = packet.Guid;
                    events.Add(new Event(EventKind.Connected, from, null));
                    break;
                case DefaultMessageIDTypes.NewIncomingConnection when _hosting:
                    _peers[packet.Guid.G] = packet.Guid;
                    events.Add(new Event(EventKind.Connected, from, null));
                    break;
                case DefaultMessageIDTypes.DisconnectionNotification:
                case DefaultMessageIDTypes.ConnectionLost:
                    _peers.Remove(packet.Guid.G);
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
                    if (packet.Data is { } data)
                    {
                        events.Add(new Event(EventKind.Message, from, data, null, arrived));
                        Received++;
                    }
                    break;
            }
        }
    }

    public void Close()
    {
        if (!_peer.IsNull())
        {
            _stopping = true;
            _receiving?.Join();
            _receiving = null;
            _arrived.Clear();
            _peer.Shutdown(200);
            _peer.Dispose();
            _peer = default;
        }

        _peers.Clear();
        (_hosting, _joined, _echo) = (false, false, null);
    }

    public void Dispose() => Close();

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint milliseconds);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint milliseconds);
}
