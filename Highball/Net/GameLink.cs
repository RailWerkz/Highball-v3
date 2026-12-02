using Highball.Sim;
using RailWerkz.Core.Logging;

namespace Highball.Net;

/// Where a player's commands go, and how the trains they see are kept: playing alone (LocalLink) or hosting (HostLink), they're applied
/// to the simulation that's run here, at once; joined (ClientLink), they're sent to the host, and the host's snapshots kept. The game
/// screen hands every command to one of these, the same way whichever it is.
public abstract class GameLink : IDisposable
{
    /// This player's number (the host's, and a lone player's, 0).
    public abstract int Player { get; }

    /// Something's wrong with the game, or it isn't ready yet (said where the world would be): joining, or why it couldn't.
    public virtual string? Status => null;

    /// A command of this player's, carried out (or sent to be); why not, if it couldn't be at once.
    public abstract string? Send(Command command);

    /// Once a frame (so many seconds on from the last): what's come in taken in, what's due sent.
    public virtual void Update(double seconds)
    {
    }

    public virtual void Dispose()
    {
    }
}

/// Playing alone: commands carried out at once.
public sealed class LocalLink(Simulation simulation) : GameLink
{
    public override int Player => 0;

    public override string? Send(Command command) => simulation.Apply(command, Player);
}

/// Hosting: the host's own commands carried out at once, as a lone player's are; players joining (on Protocol.DefaultPort or another)
/// welcomed once they say they speak this protocol, told the route (its name and fingerprint, once it's worked out) and the trains on
/// it; their commands carried out as theirs (Simulation.Apply), and their trains taken off when they leave; trains put on and taken off
/// told to them all, and what's written on them (Protocol.WriteTags) when it changes; a snapshot sent to them all every
/// Simulation.SnapshotEvery (its standing trains in every Protocol.QuietEvery'th);
/// and their pings sent straight back.
public sealed class HostLink : GameLink
{
    private readonly Simulation _simulation;
    private readonly Session _session = new();
    private readonly string _route;
    private readonly Task<string> _fingerprint;
    private readonly Dictionary<PeerId, int> _players = [];
    private readonly HashSet<PeerId> _waiting = [];
    private readonly List<Session.Event> _events = [];
    private readonly MessageWriter _writer = new();
    private int _nextPlayer = 1, _snapshots;
    private double _sinceSnapshot;
    private string? _status;

    public HostLink(Simulation simulation, string route, int port)
    {
        (_simulation, _route) = (simulation, route);
        _fingerprint = RouteFingerprint.Of(route);
        _status = _session.Host(port, Protocol.Players);
        simulation.Placed += train => Broadcast(w => Protocol.WritePlaced(w, train));
        simulation.Removed += train => Broadcast(w => w.Begin(Message.TrainRemoved).I32(train.Id));
        simulation.Tagged += train => Broadcast(w => Protocol.WriteTags(w, train));
    }

    public override int Player => 0;

    public override string? Status => _status;

    public override string? Send(Command command) => _simulation.Apply(command, Player);

    /// A message to every player let in (not those still waiting for the route's fingerprint: they're told the trains when they are).
    private void Broadcast(Action<MessageWriter> write, Delivery delivery = Delivery.Reliable)
    {
        write(_writer);
        foreach (var peer in _players.Keys.Where(p => !_waiting.Contains(p)))
            _session.Send(peer, _writer.Bytes, delivery);
    }

    public override void Update(double seconds)
    {
        _events.Clear();
        _session.Poll(_events);
        foreach (var e in _events)
            switch (e.Kind)
            {
                case Session.EventKind.Connected:
                    _waiting.Add(e.Peer);
                    break;
                case Session.EventKind.Disconnected:
                    _waiting.Remove(e.Peer);
                    if (_players.Remove(e.Peer, out var gone))
                    {
                        _simulation.RemoveOf(gone);
                        Log.Info($"Player {gone} left: {e.Reason}");
                    }

                    break;
                case Session.EventKind.Message when e.Data is { } data:
                    Take(e.Peer, data);
                    break;
            }

        // (Those who've said hello welcomed once the route's fingerprint's known.)
        if (_fingerprint.IsCompletedSuccessfully)
            foreach (var peer in _waiting.Where(p => _players.ContainsKey(p)).ToList())
                Welcome(peer);

        _sinceSnapshot += seconds;
        if (_sinceSnapshot >= Simulation.SnapshotEvery)
        {
            _sinceSnapshot %= Simulation.SnapshotEvery;
            var every = _snapshots++ % Protocol.QuietEvery == 0;
            if (_players.Count > 0)
                Broadcast(w => Protocol.WriteSnapshot(w, _simulation, every), Delivery.Latest);
        }
    }

    private void Take(PeerId peer, byte[] data)
    {
        var r = new MessageReader(data);
        switch (r.Id)
        {
            case Message.Hello when !_players.ContainsKey(peer):
                if (r.I32() != Protocol.Version)
                {
                    _session.Send(peer, _writer.Begin(Message.Refused).Str("Your game's build differs from the host's").Bytes, Delivery.Reliable);
                    _waiting.Remove(peer);
                    return;
                }

                _players[peer] = _nextPlayer++;
                break;
            case Message.Command when _players.TryGetValue(peer, out var player) && !_waiting.Contains(peer):
                if (Protocol.ReadCommand(ref r) is { } command && _simulation.Apply(command, player) is { } why)
                    _session.Send(peer, _writer.Begin(Message.Refused).Str(why).Bytes, Delivery.Reliable);
                break;
            case Message.Ping when _players.ContainsKey(peer):
                _session.Send(peer, data, Delivery.Latest);
                break;
        }
    }

    private void Welcome(PeerId peer)
    {
        _waiting.Remove(peer);
        _session.Send(peer, _writer.Begin(Message.Welcome).I32(_players[peer]).Str(_route).Str(_fingerprint.Result).Bytes, Delivery.Reliable);
        foreach (var train in _simulation.Trains)
        {
            Protocol.WritePlaced(_writer, train);
            _session.Send(peer, _writer.Bytes, Delivery.Reliable);
            Protocol.WriteTags(_writer, train);
            _session.Send(peer, _writer.Bytes, Delivery.Reliable);
        }

        Log.Info($"Player {_players[peer]} joined");
    }

    public override void Dispose() => _session.Close();
}

/// Joined to a host: it's asked in (Hello), and once it's welcomed, the route it names is checked (this player has it, and its
/// fingerprint's the host's) before the game's opened on it (Ready: Route); then commands are sent to the host (a train's controls,
/// handbrakes and engines' switches put into this player's own copy at once too, so driving answers without waiting for the host), and the trains it puts on
/// and takes off and its snapshots are taken into the simulation it's given (Attach: a remote one), each snapshot as old as half the time
/// a ping takes there and back (pinged every PingEvery).
public sealed class ClientLink : GameLink
{
    /// How often the host's pinged, seconds; how much of each new ping's time is taken into what's known of it.
    private const double PingEvery = 1.0, PingTaken = 0.2;

    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private double _sincePing = PingEvery, _roundTrip = -1.0;
    private readonly Session _session = new();
    private readonly List<Session.Event> _events = [];
    private readonly MessageWriter _writer = new();
    private readonly Dictionary<int, (int Owner, List<CarSpec> Cars)> _pending = [];

    /// Tags told of trains, by id, till the next snapshot takes them into the trains (made from a snapshot, a train can be told of first).
    private readonly Dictionary<int, TrainTags> _tags = [];
    private readonly string _address;
    private Simulation? _simulation;
    private Task<string>? _checking;
    private string? _fingerprint;
    private string? _status;
    private int _player = -1;

    public ClientLink(string address, int port)
    {
        _address = address;
        _status = _session.Join(address, port) ?? $"Joining {address}";
    }

    public override int Player => _player;

    public override string? Status => _status;

    /// The route the host's playing, once it's checked and the game can open on it.
    public string? Route { get; private set; }

    public bool Ready => Route is not null && _status is null;

    /// Why the last command of this player's the host couldn't carry out, if one wasn't (taken once).
    private string? _refused;

    public string? TakeRefused()
    {
        var why = _refused;
        _refused = null;
        return why;
    }

    /// The simulation the host's snapshots are kept in (a remote one, made once the route's opened).
    public void Attach(Simulation simulation) => _simulation = simulation;

    public override string? Send(Command command)
    {
        if (command is ControlsCommand or HandbrakesCommand or LadingCommand or LeadCommand or TagCommand or LocoCommand or DpCommand)
            _simulation?.Apply(command, _player);
        Protocol.Write(_writer, command);
        _session.SendToHost(_writer.Bytes, Delivery.Reliable);
        return null;
    }

    public override void Update(double seconds)
    {
        _events.Clear();
        _session.Poll(_events);
        foreach (var e in _events)
            switch (e.Kind)
            {
                case Session.EventKind.Connected:
                    _session.SendToHost(_writer.Begin(Message.Hello).I32(Protocol.Version).Bytes, Delivery.Reliable);
                    _status = $"Waiting for {_address} to let us in";
                    break;
                case Session.EventKind.Failed:
                case Session.EventKind.Disconnected:
                    Fail(e.Reason ?? "The connection was lost");
                    break;
                case Session.EventKind.Message when e.Data is { } data:
                    Take(data);
                    break;
            }

        _sincePing += seconds;
        if (_player >= 0 && _sincePing >= PingEvery)
        {
            _sincePing = 0.0;
            _session.SendToHost(_writer.Begin(Message.Ping).F64(_clock.Elapsed.TotalSeconds).Bytes, Delivery.Latest);
        }

        // (The route the host named checked against this player's own, once its fingerprint's worked out.)
        if (_checking is { IsCompleted: true } checking && _fingerprint is { } theirs)
        {
            _checking = null;
            if (!checking.IsCompletedSuccessfully || checking.Result != theirs)
                Fail($"Your copy of {Route} differs from the host's");
            else
                _status = null;
        }
    }

    private void Take(byte[] data)
    {
        var r = new MessageReader(data);
        switch (r.Id)
        {
            case Message.Welcome:
                _player = r.I32();
                var route = r.Str();
                _fingerprint = r.Str();
                if (!RouteFingerprint.Have(route))
                {
                    Fail($"You don't have the host's route, {route}");
                    return;
                }

                Route = route;
                _checking = RouteFingerprint.Of(route);
                _status = $"Checking your copy of {route}";
                break;
            case Message.Refused:
                var why = r.Str();
                if (_player < 0)
                    Fail(why);
                else
                    _refused = why;
                break;
            case Message.TrainPlaced:
                var (id, owner, cars) = Protocol.ReadPlaced(ref r);
                _pending[id] = (owner, cars);
                break;
            case Message.TrainRemoved:
                var removed = r.I32();
                _pending.Remove(removed);
                if (_simulation?.Trains.FirstOrDefault(t => t.Id == removed) is { } train)
                    _simulation.Remove(train);
                break;
            case Message.Snapshot when _simulation is { } simulation:
                Protocol.ReadSnapshot(ref r, simulation, _pending, _player, Math.Max(_roundTrip, 0.0) * 0.5);
                foreach (var (taggedId, tags) in _tags.ToList())
                    if (simulation.Trains.FirstOrDefault(t => t.Id == taggedId) is { } tagged)
                    {
                        tagged.Take(tags);
                        _tags.Remove(taggedId);
                    }

                break;
            case Message.Tags:
                var (trainId, written) = Protocol.ReadTags(ref r);
                _tags[trainId] = written;
                break;
            case Message.Ping:
                var took = _clock.Elapsed.TotalSeconds - r.F64();
                _roundTrip = _roundTrip < 0.0 ? took : _roundTrip + (took - _roundTrip) * PingTaken;
                break;
        }
    }

    private void Fail(string why)
    {
        _status = why;
        _session.Close();
    }

    public override void Dispose() => _session.Close();
}
