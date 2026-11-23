namespace Highball.Session;

/// Single player: the real server, on a thread of the game, reached through a Loopback instead of the network. The
/// game only ever talks to Client, exactly as it would to a server across the internet, so single player can't drift
/// from multiplayer: they're the same code.
public sealed class LocalSession : IDisposable
{
    private readonly Thread _thread;

    public SessionServer Server { get; }
    public SessionClient Client { get; }

    private LocalSession(SessionState state, string playerName)
    {
        var loopback = new Loopback();
        Server = new SessionServer(loopback.Server, state);
        Client = new SessionClient(loopback.Connect(), playerName);
        _thread = new Thread(Server.Run) { Name = "Session server", IsBackground = true };
        _thread.Start();
    }

    public static LocalSession Start(string playerName, SessionState? state = null) => new(state ?? new SessionState(), playerName);

    public void Dispose()
    {
        Client.Dispose();
        Server.Stop();
        _thread.Join(TimeSpan.FromSeconds(2));
        Server.Dispose();
    }
}
