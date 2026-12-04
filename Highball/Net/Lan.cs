using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using RailWerkz.Core.Logging;

namespace Highball.Net;

/// A game being hosted, told to the local network (UDP broadcast on Protocol.DiscoveryPort, every Every seconds, out of each of this
/// machine's networks): its protocol version, the port it takes players on, how many it has and can take, its route's name and the
/// machine's. Joining players' Join lists hear it (LanServers).
public sealed class LanAnnouncer : IDisposable
{
    /// How often it's told (seconds).
    private const double Every = 2.0;

    private readonly UdpClient? _socket;
    private readonly int _port;
    private readonly string _route;
    private double _since = Every;

    public LanAnnouncer(int port, string route)
    {
        (_port, _route) = (port, route);
        try
        {
            _socket = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        }
        catch (SocketException e)
        {
            Log.Warn($"LAN announcing: {e.Message}");
        }
    }

    /// Told again if it's time, with how many players it has now.
    public void Update(double seconds, int players)
    {
        if (_socket is null || (_since += seconds) < Every)
            return;
        _since = 0.0;
        var message = Encoding.UTF8.GetBytes(string.Join('|', LanServers.Magic, Protocol.Version, _port, players, Protocol.Players, _route,
            Environment.MachineName));
        foreach (var to in Broadcasts())
        {
            try
            {
                _socket.Send(message, message.Length, new IPEndPoint(to, Protocol.DiscoveryPort));
            }
            catch (SocketException)
            {
                // (A network that can't be broadcast on: the others still are.)
            }
        }
    }

    /// Each up IPv4 network's broadcast address (its address with every host bit set), else everywhere's.
    private static IEnumerable<IPAddress> Broadcasts()
    {
        var found = new HashSet<IPAddress>();
        try
        {
            foreach (var face in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (face.OperationalStatus != OperationalStatus.Up || face.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach (var unicast in face.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || unicast.IPv4Mask is null)
                        continue;
                    var (address, mask) = (unicast.Address.GetAddressBytes(), unicast.IPv4Mask.GetAddressBytes());
                    var broadcast = new byte[4];
                    for (var k = 0; k < 4; k++)
                        broadcast[k] = (byte)(address[k] | ~mask[k]);
                    found.Add(new IPAddress(broadcast));
                }
            }
        }
        catch (NetworkInformationException)
        {
        }

        if (found.Count == 0)
            found.Add(IPAddress.Broadcast);
        return found;
    }

    public void Dispose() => _socket?.Dispose();
}

/// The games hosted on the local network, as they tell it (LanAnnouncer): each by its address and port, forgotten once it's gone quiet
/// for Forget seconds.
public sealed class LanServers : IDisposable
{
    /// What every announcement starts with.
    public const string Magic = "HIGHBALL";

    /// How long a game's kept after it was last heard (seconds: a few of its announcements missed).
    private const double Forget = 7.0;

    /// A game heard: where to join it, how many players it has and can take, its route's name and its machine's, whether it speaks this
    /// game's protocol, and when it was last heard (seconds, Environment.TickCount64 / 1000).
    public readonly record struct Server(string Address, int Port, int Players, int Most, string Route, string Name, bool Compatible, double Heard);

    private readonly UdpClient? _socket;
    private readonly Dictionary<(string, int), Server> _servers = [];

    public LanServers()
    {
        try
        {
            var socket = new UdpClient(AddressFamily.InterNetwork);
            socket.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.Client.Bind(new IPEndPoint(IPAddress.Any, Protocol.DiscoveryPort));
            _socket = socket;
        }
        catch (SocketException e)
        {
            Log.Warn($"LAN games: {e.Message}");
        }
    }

    /// The games heard, by name, those gone quiet dropped; what's arrived since taken in first.
    public IReadOnlyList<Server> Heard()
    {
        var now = Environment.TickCount64 / 1000.0;
        while (_socket is { Available: > 0 })
        {
            var from = new IPEndPoint(IPAddress.Any, 0);
            byte[] data;
            try
            {
                data = _socket.Receive(ref from);
            }
            catch (SocketException)
            {
                break;
            }

            var parts = Encoding.UTF8.GetString(data).Split('|', 7);
            if (parts.Length == 7 && parts[0] == Magic && int.TryParse(parts[1], out var version) && int.TryParse(parts[2], out var port)
                && int.TryParse(parts[3], out var players) && int.TryParse(parts[4], out var most))
            {
                var address = from.Address.ToString();
                _servers[(address, port)] = new Server(address, port, players, most, parts[5], parts[6], version == Protocol.Version, now);
            }
        }

        foreach (var key in _servers.Where(s => now - s.Value.Heard > Forget).Select(s => s.Key).ToList())
            _servers.Remove(key);
        return [.. _servers.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Port)];
    }

    public void Dispose() => _socket?.Dispose();
}
