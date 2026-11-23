namespace Highball.Session;

/// Hosting from inside the game: the real server on a thread, listening on the network, with this player joined to it
/// over the network like everyone else (through 127.0.0.1), so the host gets no shortcut the others don't.
public sealed class HostedSession : IDisposable
{
    private readonly Thread _thread;

    public SessionServer Server { get; }
    public SessionClient Client { get; }
    public int Port { get; }

    private HostedSession(RakNetServerLinks links, SessionState state, string playerName, int port, IClientLink link)
    {
        Port = port;
        Server = new SessionServer(links, state);
        Client = new SessionClient(link, playerName);
        _thread = new Thread(Server.Run) { Name = "Session server (hosting)", IsBackground = true };
        _thread.Start();
    }

    /// Hosts on the port and joins it, or null and why not (the port taken, no network).
    public static HostedSession? Start(string playerName, int port, SessionState state, out string error)
    {
        var links = RakNetServerLinks.Listen(port, Protocol.MaxPlayers, out error);
        if (links is null)
            return null;

        var link = RakNetClientLink.Join("127.0.0.1", port, out error);
        if (link is null)
        {
            links.Dispose();
            return null;
        }

        return new HostedSession(links, state, playerName, port, link);
    }

    public void Dispose()
    {
        Client.Dispose();
        Server.Stop();
        _thread.Join(TimeSpan.FromSeconds(2));
        Server.Dispose();
    }
}

/// Joining a server over the network: just the link, owned so the game can drop it.
public sealed class JoinedSession : IDisposable
{
    public SessionClient Client { get; }

    private JoinedSession(SessionClient client) => Client = client;

    public static JoinedSession? Start(string playerName, string host, int port, out string error)
    {
        var link = RakNetClientLink.Join(host, port, out error);
        return link is null ? null : new JoinedSession(new SessionClient(link, playerName));
    }

    public void Dispose() => Client.Dispose();
}
