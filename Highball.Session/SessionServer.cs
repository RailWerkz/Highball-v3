using System.Diagnostics;
using RailWerkz.Core.Logging;
using RailWerkz.Network;

namespace Highball.Session;

/// The one authority over the shared state. Players send it commands; it checks each against the state as it stands,
/// applies the ones that hold, numbers them (seq) and sends them to every player in that one order, so every game
/// ends up with exactly its state. Once a second, and after every tick that changed anything, it sends the state's
/// hash so every game can prove it agrees.
///
/// The same class runs headless (Highball.Server), on a thread inside a player's game for single player and for
/// hosting, and in the tests. It never touches a window or a GPU.
public sealed class SessionServer : IDisposable
{
    private sealed class Player
    {
        public required LinkId Link;
        public int Id;
        public string Name = string.Empty;
        public bool Joined => Id != 0;
    }

    private readonly IServerLinks _links;
    private readonly Dictionary<LinkId, Player> _players = [];
    private readonly List<LinkEvent> _events = [];
    private readonly NetWriter _writer = new();
    private readonly object _submitLock = new();
    private readonly List<ICommand> _submitted = [];
    private int _nextPlayer = 1;
    private long _ticks;
    private bool _changedThisTick;
    private volatile bool _stop;

    public SessionServer(IServerLinks links, SessionState? state = null)
    {
        _links = links;
        State = state ?? new SessionState();
    }

    /// The state as the server holds it: the truth. Only read it on the server's own thread (or after Stop).
    public SessionState State { get; }

    public long Ticks => _ticks;

    public int PlayerCount => _players.Values.Count(p => p.Joined);

    /// A command of the server's own (author ServerAuthor), applied on the next tick. Safe from any thread.
    public void Submit(ICommand command)
    {
        lock (_submitLock)
            _submitted.Add(command);
    }

    /// One fixed step: everything that arrived, in the order it arrived, then the checksum if it's due.
    public void Tick()
    {
        _events.Clear();
        _links.Poll(_events);
        foreach (var e in _events)
            Handle(e);

        lock (_submitLock)
        {
            foreach (var command in _submitted)
                Run(command, Protocol.ServerAuthor, null, 0);
            _submitted.Clear();
        }

        _ticks++;
        if (_changedThisTick || _ticks % Protocol.ChecksumEveryTicks == 0)
            SendChecksum();
        _changedThisTick = false;
    }

    /// Ticks at Protocol.TicksPerSecond on this thread until Stop.
    public void Run()
    {
        var clock = Stopwatch.StartNew();
        var next = 0.0;
        while (!_stop)
        {
            Tick();
            next += Protocol.TickSeconds;
            var wait = next - clock.Elapsed.TotalSeconds;
            if (wait > 0.0)
                Thread.Sleep(TimeSpan.FromSeconds(wait));
            else if (wait < -1.0)
                next = clock.Elapsed.TotalSeconds; // fell a second behind (a debugger, a stall): don't race to catch up
        }
    }

    public void Stop() => _stop = true;

    private void Handle(LinkEvent e)
    {
        switch (e.Kind)
        {
            case LinkEventKind.Connected:
                _players[e.Link] = new Player { Link = e.Link };
                break;

            case LinkEventKind.Disconnected:
                Drop(e.Link, e.Reason ?? "left");
                break;

            case LinkEventKind.Message when e.Data is not null && _players.TryGetValue(e.Link, out var player):
                Receive(player, e.Data);
                break;
        }
    }

    private void Receive(Player player, byte[] data)
    {
        var r = new NetReader(data);
        var id = r.MessageId;

        if (!player.Joined)
        {
            if (id == Protocol.Hello)
                Hello(player, ref r);
            return; // nothing else counts before Hello
        }

        switch (id)
        {
            case Protocol.Command:
            {
                var clientSeq = r.U32();
                var kind = r.U16();
                var body = r.Bytes();
                if (r.Overrun)
                {
                    Reject(player, clientSeq, "The command didn't arrive whole.");
                    break;
                }

                if (Commands.Decode(kind, body) is not { } command)
                {
                    Reject(player, clientSeq, $"Unknown command {kind}.");
                    break;
                }

                Run(command, player.Id, player, clientSeq);
                break;
            }

            case Protocol.Resync:
                Log.Warn($"Session: {player.Name} asked for the state again at seq {State.Seq}");
                Send(player, _writer.Begin(Protocol.Snapshot).U64(State.Seq).Bytes(State.ToBytes()));
                break;
        }
    }

    private void Hello(Player player, ref NetReader r)
    {
        var version = r.I32();
        var name = r.LongStr().Trim();
        if (version != Protocol.Version)
        {
            Refuse(player, $"Version mismatch: the server runs protocol {Protocol.Version}, this game {version}. Update the game.");
            return;
        }

        if (PlayerCount >= Protocol.MaxPlayers)
        {
            Refuse(player, "The server is full.");
            return;
        }

        player.Id = _nextPlayer++;
        player.Name = name.Length == 0 ? $"Player {player.Id}" : name[..Math.Min(name.Length, 32)];

        // The state as it stands; the PlayerJoined that follows reaches them too, after it, in order.
        Send(player, _writer.Begin(Protocol.Welcome).I32(player.Id).U64(State.Seq).Bytes(State.ToBytes()));
        Run(new PlayerJoined(player.Id, player.Name), Protocol.ServerAuthor, null, 0);
        Log.Info($"Session: {player.Name} joined as player {player.Id} ({PlayerCount} here)");
    }

    private void Refuse(Player player, string reason)
    {
        Send(player, _writer.Begin(Protocol.Refused).LongStr(reason));
        _links.Close(player.Link);
        _players.Remove(player.Link);
        Log.Info($"Session: refused {player.Link}: {reason}");
    }

    private void Drop(LinkId link, string reason)
    {
        if (!_players.Remove(link, out var player) || !player.Joined)
            return;
        Run(new PlayerLeft(player.Id), Protocol.ServerAuthor, null, 0);
        Log.Info($"Session: {player.Name} left ({reason}), {PlayerCount} here");
    }

    /// Checks, applies, numbers and sends one command (or tells its sender why not).
    private void Run(ICommand command, int author, Player? sender, uint clientSeq)
    {
        if (command.Check(State, author) is { } why)
        {
            if (sender is not null)
                Reject(sender, clientSeq, why);
            else
                Log.Warn($"Session: the server's own {command.GetType().Name} was refused: {why}");
            return;
        }

        command.Apply(State, author);
        State.Seq++;
        _changedThisTick = true;

        _writer.Begin(Protocol.Applied).U64(State.Seq).I32(author).U32(clientSeq).U16(command.Kind).Bytes(Commands.Encode(command));
        foreach (var player in _players.Values)
            if (player.Joined)
                _links.Send(player.Link, _writer.Span, Delivery.Reliable);
    }

    private void Reject(Player player, uint clientSeq, string reason) =>
        Send(player, _writer.Begin(Protocol.Rejected).U32(clientSeq).LongStr(reason));

    private void SendChecksum()
    {
        _writer.Begin(Protocol.Checksum).U64(State.Seq).U64(State.Hash());
        foreach (var player in _players.Values)
            if (player.Joined)
                _links.Send(player.Link, _writer.Span, Delivery.Reliable);
    }

    private void Send(Player player, NetWriter message) => _links.Send(player.Link, message.Span, Delivery.Reliable);

    public void Dispose()
    {
        Stop();
        _links.Dispose();
    }
}
