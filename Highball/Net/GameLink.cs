using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Logging;

namespace Highball.Net;

/// Where a player's commands go, and how the trains they see are kept: playing alone or hosting (HostLink), they're applied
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

    /// Once a frame (so many seconds on from the last), the simulation run on to now (its clock as it was at now: Stopwatch.GetTimestamp):
    /// what's come in taken in, what's due sent.
    public virtual void Update(double seconds, long now)
    {
    }

    public virtual void Dispose()
    {
    }
}

/// Hosting: the host's own commands carried out at once, as a lone player's are; players joining (on Protocol.DefaultPort or another)
/// welcomed once they say they speak this protocol, told the route (its name and fingerprint, once it's worked out) and the trains on
/// it; their commands carried out as theirs (Simulation.Apply), and their trains taken off when they leave; trains put on and taken off
/// told to them all, and what's written on them (Protocol.WriteTags) when it changes; a snapshot sent to each every
/// Simulation.SnapshotEvery, of the trains due to them (Due); their pings sent straight back as they arrive (Session); and where each is looking kept
/// (LookedAt), for the track to be read in round them and for which trains are near them.
///
/// Playing alone's the same, but only this PC is listened to (alone: on Protocol.AlonePort, the network never seeing it), for TMDS.exe:
/// whoever joins is this player too, their commands carried out as this player's. With that port taken, nothing can join.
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
    private readonly Dictionary<PeerId, Tile> _looking = [];
    private int _nextPlayer = 1, _snapshots;

    /// Trains put on, split or coupled since the last snapshots: in the next, with their details, for every player.
    private readonly HashSet<int> _fresh = [];
    private double _sinceSnapshot;

    /// The dispatcher's orders as they were last told to the players (Interlocking.OrdersVersion).
    private int _ordersTold;

    /// The trains' PTC as it was last told to them (Interlocking.PtcVersion).
    private int _ptcTold;

    /// What's blocked, as it was last told to them (Interlocking.BlocksVersion).
    private int _blocksTold;

    /// Who's dispatching, as it was last told to them (Dispatchers.Version).
    private int _dispatchersTold;

    /// The track warrants as they were last told to them (Interlocking.WarrantsVersion).
    private int _warrantsTold;

    /// The schedule's runs as they were last told to them (Scheduler.Version).
    private int _scheduleTold;
    private string? _status;

    /// The game told to the local network, while it's hosted.
    private readonly LanAnnouncer? _lan;

    /// Playing alone: only this PC's listened to.
    public bool Alone { get; }

    public HostLink(Simulation simulation, string route, int port, bool alone = false)
    {
        Alone = alone;
        (_simulation, _route) = (simulation, route);
        _fingerprint = RouteFingerprint.Of(route);
        _status = _session.Host(port, Protocol.Players, echo: (byte)(Session.UserBase + (byte)Message.Ping), alone);
        if (alone && _status is { } why)
        {
            Log.Warn($"TMDS can't join: {why}");
            _status = null;
        }
        else if (_status is null && !alone)
            _lan = new LanAnnouncer(port, TileFiles.RouteName(route));
        simulation.Placed += train => Broadcast(w => Protocol.WritePlaced(w, train));
        simulation.Removed += train => Broadcast(w => w.Begin(Message.TrainRemoved).I32(train.Id));
        simulation.Tagged += train => Broadcast(w => Protocol.WriteTags(w, train));
        simulation.Driven += train => Broadcast(w => Protocol.WriteDriver(w, train));
        simulation.CrewTold += train => Broadcast(w => Protocol.WriteCrew(w, train));
        simulation.PermitsChanged += () => Broadcast(w => Protocol.WritePermits(w, simulation));
        simulation.Traffic.Struck += (train, _, mass) => Broadcast(w => Protocol.WriteStruck(w, train, mass));
        simulation.Placed += train => _fresh.Add(train.Id);
        simulation.Split += (train, coupling, front, rear) =>
        {
            Broadcast(w => Protocol.WriteSplit(w, train, coupling, front, rear));
            Broadcast(w => Protocol.WriteTags(w, front));
            Broadcast(w => Protocol.WriteTags(w, rear));
            _fresh.Add(front.Id);
            _fresh.Add(rear.Id);
        };
        simulation.Joined += (ahead, aheadTurned, behind, behindTurned, made) =>
        {
            Broadcast(w => Protocol.WriteJoined(w, ahead, aheadTurned, behind, behindTurned, made));
            Broadcast(w => Protocol.WriteTags(w, made));
            _fresh.Add(made.Id);
        };
    }

    public override int Player => 0;

    public override string? Status => _status;

    public override string? Send(Command command) => _simulation.Apply(command, Player);

    /// The tiles under the players' cameras.
    public IEnumerable<Tile> LookedAt => _looking.Values;

    /// The players let in, by their numbers, and how their connections are doing.
    public IEnumerable<(int Player, Session.Link? Link)> Players =>
        _players.Where(p => !_waiting.Contains(p.Key)).Select(p => (p.Value, _session.LinkTo(p.Key)));

    /// The messages sent and taken in since it started, and how big the biggest of the last snapshots was (bytes: each player's own).
    public long Sent => _session.Sent;
    public long Received => _session.Received;
    public int SnapshotBytes { get; private set; }

    /// A message to every player let in (not those still waiting for the route's fingerprint: they're told the trains when they are).
    private void Broadcast(Action<MessageWriter> write)
    {
        write(_writer);
        foreach (var peer in _players.Keys.Where(p => !_waiting.Contains(p)))
            _session.Send(peer, _writer.Bytes, Delivery.Reliable);
    }

    public override void Update(double seconds, long now)
    {
        _lan?.Update(seconds, _players.Count - _waiting.Count);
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
                    _looking.Remove(e.Peer);
                    if (_players.Remove(e.Peer, out var gone))
                    {
                        if (!Alone)
                            _simulation.Left(gone);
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

        if (_ordersTold != _simulation.Signals.OrdersVersion)
        {
            _ordersTold = _simulation.Signals.OrdersVersion;
            Broadcast(w => Protocol.WriteOrders(w, _simulation.Signals));
        }

        if (_ptcTold != _simulation.Signals.PtcVersion)
        {
            _ptcTold = _simulation.Signals.PtcVersion;
            Broadcast(w => Protocol.WritePtc(w, _simulation.Signals));
        }

        if (_blocksTold != _simulation.Signals.BlocksVersion)
        {
            _blocksTold = _simulation.Signals.BlocksVersion;
            Broadcast(w => Protocol.WriteBlocks(w, _simulation.Signals));
        }

        if (_dispatchersTold != _simulation.Dispatchers.Version)
        {
            _dispatchersTold = _simulation.Dispatchers.Version;
            Broadcast(w => Protocol.WriteDispatchers(w, _simulation.Dispatchers));
        }

        if (_warrantsTold != _simulation.Signals.WarrantsVersion)
        {
            _warrantsTold = _simulation.Signals.WarrantsVersion;
            Broadcast(w => Protocol.WriteWarrants(w, _simulation.Signals));
        }

        if (_scheduleTold != _simulation.Scheduler.Version)
        {
            _scheduleTold = _simulation.Scheduler.Version;
            Broadcast(w => Protocol.WriteSchedule(w, _simulation));
        }

        foreach (var train in _simulation.Signals.SheetsToTell)
            Broadcast(w => Protocol.WriteSheet(w, _simulation.Signals, train));
        _simulation.Signals.SheetsToTell.Clear();

        _sinceSnapshot += seconds;
        if (_sinceSnapshot < Simulation.SnapshotEvery)
            return;
        _sinceSnapshot %= Simulation.SnapshotEvery;
        var (n, largest) = (_snapshots++, 0);
        foreach (var (peer, player) in _players)
        {
            if (_waiting.Contains(peer))
                continue;
            Tile? looking = _looking.TryGetValue(peer, out var tile) ? tile : null;
            Protocol.WriteSnapshot(_writer, _simulation, train => _fresh.Contains(train.Id) || Due(train, n, player, looking),
                train => _fresh.Contains(train.Id) || Turn(train, n, Protocol.DetailEvery));
            _session.Send(peer, _writer.Bytes, Delivery.Latest);
            largest = Math.Max(largest, _writer.Length);
        }

        _fresh.Clear();

        SnapshotBytes = largest;
    }

    /// Whether a train's in a player's nth snapshot: moving, every one where it's theirs or near them (within Protocol.NearTiles of the
    /// tile under their camera, or wherever they are till it's told), every Protocol.FarEvery'th where it's not; standing, every
    /// Protocol.QuietEvery'th. Each train has its own turn (Turn), so they don't all come in the same one.
    private static bool Due(Train train, int n, int player, Tile? looking)
    {
        if (!train.Velocity.Any(v => v != 0.0))
            return Turn(train, n, Protocol.QuietEvery);
        if (train.Driver == player || train.Owner == player || looking is not { } at)
            return true;
        return train.Path.Legs.Any(l => Math.Abs(l.Segment.Tile.I - at.I) <= Protocol.NearTiles && Math.Abs(l.Segment.Tile.J - at.J) <= Protocol.NearTiles)
            || Turn(train, n, Protocol.FarEvery);
    }

    /// Whether the nth snapshot's a train's turn of every so many.
    private static bool Turn(Train train, int n, int every) => (n + train.Id) % every == 0;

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
                if (Protocol.ReadCommand(ref r) is { } command && _simulation.Apply(command, Alone ? Player : player) is { } why)
                    _session.Send(peer, _writer.Begin(Message.Refused).Str(why).Bytes, Delivery.Reliable);
                break;
            case Message.Looking when _players.ContainsKey(peer):
                _looking[peer] = new Tile(r.I32(), r.I32());
                break;
        }
    }

    private void Welcome(PeerId peer)
    {
        _waiting.Remove(peer);
        _session.Send(peer, _writer.Begin(Message.Welcome).I32(_players[peer]).Str(_route).Str(_fingerprint.Result).Bytes, Delivery.Reliable);
        Protocol.WritePermits(_writer, _simulation);
        _session.Send(peer, _writer.Bytes, Delivery.Reliable);
        Protocol.WriteOrders(_writer, _simulation.Signals);
        _session.Send(peer, _writer.Bytes, Delivery.Reliable);
        Protocol.WritePtc(_writer, _simulation.Signals);
        _session.Send(peer, _writer.Bytes, Delivery.Reliable);
        Protocol.WriteBlocks(_writer, _simulation.Signals);
        _session.Send(peer, _writer.Bytes, Delivery.Reliable);
        Protocol.WriteDispatchers(_writer, _simulation.Dispatchers);
        _session.Send(peer, _writer.Bytes, Delivery.Reliable);
        Protocol.WriteWarrants(_writer, _simulation.Signals);
        _session.Send(peer, _writer.Bytes, Delivery.Reliable);
        Protocol.WriteSchedule(_writer, _simulation);
        _session.Send(peer, _writer.Bytes, Delivery.Reliable);
        foreach (var train in _simulation.Signals.Sheeted)
        {
            Protocol.WriteSheet(_writer, _simulation.Signals, train);
            _session.Send(peer, _writer.Bytes, Delivery.Reliable);
        }

        foreach (var train in _simulation.Trains)
        {
            Protocol.WritePlaced(_writer, train);
            _session.Send(peer, _writer.Bytes, Delivery.Reliable);
            Protocol.WriteTags(_writer, train);
            _session.Send(peer, _writer.Bytes, Delivery.Reliable);
        }

        Log.Info($"Player {_players[peer]} joined");
    }

    public override void Dispose()
    {
        _lan?.Dispose();
        _session.Close();
    }
}

/// Joined to a host: it's asked in (Hello), and once it's welcomed, the route it names is checked (this player has it, and its
/// fingerprint's the host's) before the game's opened on it (Ready: Route); then commands are sent to the host (a train's controls,
/// handbrakes and engines' switches put into this player's own copy at once too, so driving answers without waiting for the host), and the trains it puts on
/// and takes off and its snapshots are taken into the simulation it's given (Attach: a remote one), each run on by as far as it's behind
/// (Clock: from the host's step it's stamped with and when it arrived, and its pings, every PingEvery: each timed by when it was sent
/// and when it arrived, not by this player's frames). Where it's looking is told to the host as it changes
/// (Look). How it's going, over the last second: the snapshots that came and how big, and how far they put its trains right.
public sealed class ClientLink : GameLink
{
    /// How often the host's pinged, seconds.
    private const double PingEvery = 1.0;

    private double _sincePing = PingEvery, _sinceSecond, _most;
    private int _snapshots, _jumps;

    /// A snapshot as it was taken in: how big it was (bytes), how many steps it was run on and how far the host's step had lately been
    /// ahead of this copy's at most (HostClock), and how far out it found each train (its id, metres, whether it jumped, its speed,
    /// metres a second).
    public sealed record Taken(int Bytes, int Steps, double Lead, int Offset, List<(int Train, double Error, bool Jumped, double Speed, bool Watched)> Trains);

    /// The snapshots taken in this frame (by Update).
    public List<Taken> TakenNow { get; } = [];
    private readonly Session _session = new();
    private readonly List<Session.Event> _events = [];
    private readonly MessageWriter _writer = new();
    private readonly Dictionary<int, Placed> _pending = [];

    /// Tags told of trains, by id, till the next snapshot takes them into the trains (made from a snapshot, a train can be told of first).
    private readonly Dictionary<int, TrainTags> _tags = [];

    /// The snapshots that have come and aren't taken in yet, in the order they came, each with when (TakeSnapshots).
    private readonly List<(byte[] Data, long Arrived)> _snapshotsIn = [];
    private readonly string _address;
    private Simulation? _simulation;
    private Task<string>? _checking;
    private string? _fingerprint;
    private string? _status;
    private int _player = -1;
    private Tile? _looked;

    public ClientLink(string address, int port)
    {
        _address = address;
        var failed = _session.Join(address, port);
        (_status, Failed) = (failed ?? $"Joining {address}", failed is not null);
    }

    public override int Player => _player;

    public override string? Status => _status;

    /// The host's address, and where its simulation is (and how long a message takes there and back).
    public string Address => _address;
    public HostClock Clock { get; } = new();

    /// How the connection's doing, while it's up.
    public Session.Link? Link => _session.LinkToHost();

    /// Over the last second: how many snapshots came, how big the last was (bytes), the most one found a train out by (metres), and how
    /// many trains jumped (put right by more than's eased in: Train.EasedMost).
    public int SnapshotRate { get; private set; }
    public int SnapshotBytes { get; private set; }
    public double Corrected { get; private set; }
    public int Jumps { get; private set; }

    /// The route the host's playing, once it's checked and the game can open on it.
    public string? Route { get; private set; }

    public bool Ready => Route is not null && _status is null;

    /// Whether the host's answered, and whether the connection's gone (or never came: Status says why).
    public bool Answered { get; private set; }
    public bool Failed { get; private set; }

    /// A train hit a road vehicle on the host (the train, and the vehicle's mass, kg): Message.Struck.
    public event Action<Train, double>? Struck;

    /// Why the last command of this player's the host couldn't carry out, if one wasn't (taken once).
    private string? _refused;

    public string? TakeRefused()
    {
        var why = _refused;
        _refused = null;
        return why;
    }

    /// The tile under this player's camera, told to the host when it's another, so the host has the track read in there (to put trains
    /// on it).
    public void Look(Tile tile)
    {
        if (_player < 0 || _looked == tile)
            return;
        _looked = tile;
        _session.SendToHost(_writer.Begin(Message.Looking).I32(tile.I).I32(tile.J).Bytes, Delivery.Reliable);
    }

    /// The simulation the host's snapshots are kept in (a remote one, made once the route's opened).
    public void Attach(Simulation simulation)
    {
        _simulation = simulation;
        TakePermits();
        TakeOrders();
        TakePtc();
        TakeBlocks();
        TakeDispatchers();
        TakeWarrants();
        TakeSchedule();
        TakeSheets();
    }

    /// The last word of who lets others work their trains (Message.Permits), kept till there's a simulation to take it into.
    private byte[]? _permits;

    private void TakePermits()
    {
        if (_permits is null || _simulation is null)
            return;
        var r = new MessageReader(_permits);
        Protocol.ReadPermits(ref r, _simulation);
        _permits = null;
    }

    /// The last word of the dispatcher's orders (Message.Orders), kept the same.
    private byte[]? _orders;

    private void TakeOrders()
    {
        if (_orders is null || _simulation is null)
            return;
        var r = new MessageReader(_orders);
        Protocol.ReadOrders(ref r, _simulation.Signals);
        _orders = null;
    }

    /// The last word of the trains' PTC (Message.Ptc), kept the same.
    private byte[]? _ptc;

    private void TakePtc()
    {
        if (_ptc is null || _simulation is null)
            return;
        var r = new MessageReader(_ptc);
        Protocol.ReadPtc(ref r, _simulation.Signals);
        _ptc = null;
    }

    /// The last word of what's blocked (Message.Blocks), kept the same; and the train sheets (Message.Sheet).
    private byte[]? _blocks;
    private readonly List<byte[]> _sheets = [];

    private void TakeBlocks()
    {
        if (_blocks is null || _simulation is null)
            return;
        var r = new MessageReader(_blocks);
        Protocol.ReadBlocks(ref r, _simulation.Signals);
        _blocks = null;
    }

    /// The last word of the schedule's runs (Message.Schedule), kept the same.
    private byte[]? _schedule;

    private void TakeSchedule()
    {
        if (_schedule is null || _simulation is null)
            return;
        var r = new MessageReader(_schedule);
        Protocol.ReadSchedule(ref r, _simulation.Scheduler);
        _schedule = null;
    }

    /// The last word of the track warrants (Message.Warrants), kept the same.
    private byte[]? _warrants;

    private void TakeWarrants()
    {
        if (_warrants is null || _simulation is null)
            return;
        var r = new MessageReader(_warrants);
        Protocol.ReadWarrants(ref r, _simulation.Signals);
        _warrants = null;
    }

    /// The last word of who's dispatching (Message.Dispatchers), kept the same.
    private byte[]? _dispatchers;

    private void TakeDispatchers()
    {
        if (_dispatchers is null || _simulation is null)
            return;
        var r = new MessageReader(_dispatchers);
        Protocol.ReadDispatchers(ref r, _simulation.Dispatchers);
        _dispatchers = null;
    }

    private void TakeSheets()
    {
        if (_simulation is null)
            return;
        foreach (var sheet in _sheets)
        {
            var r = new MessageReader(sheet);
            Protocol.ReadSheet(ref r, _simulation.Signals);
        }

        _sheets.Clear();
    }

    /// How long since anything came from the host (seconds).
    public double Silent { get; private set; }

    public override string? Send(Command command)
    {
        if (command is ControlsCommand or HandbrakesCommand or RetainersCommand or BleedCommand or LadingCommand or LeadCommand or TagCommand or LocoCommand or SwitchCommand or DpCommand or CockCommand
            or HoseCommand or UncoupleCommand or KnuckleCommand or KnuckleOpenCommand or EndDeviceCommand)
            _simulation?.Apply(command, _player);
        Protocol.Write(_writer, command);
        _session.SendToHost(_writer.Bytes, Delivery.Reliable);
        return null;
    }

    public override void Update(double seconds, long now)
    {
        TakenNow.Clear();
        Silent += seconds;
        _events.Clear();
        _session.Poll(_events);
        foreach (var e in _events)
            switch (e.Kind)
            {
                case Session.EventKind.Connected:
                    Answered = true;
                    _session.SendToHost(_writer.Begin(Message.Hello).I32(Protocol.Version).Bytes, Delivery.Reliable);
                    _status = $"Waiting for {_address} to let us in";
                    break;
                case Session.EventKind.Failed:
                case Session.EventKind.Disconnected:
                    Fail(e.Reason ?? "The connection was lost");
                    break;
                case Session.EventKind.Message when e.Data is { } data:
                    Silent = 0.0;
                    Take(data, e.Arrived);
                    break;
            }

        TakeSnapshots(now);
        if (_simulation is { } shown)
            Clock.Show(shown.Tick + shown.Alpha, seconds);
        _sinceSecond += seconds;
        if (_sinceSecond >= 1.0)
        {
            (SnapshotRate, Corrected, Jumps) = (_snapshots, _most, _jumps);
            (_sinceSecond, _snapshots, _most, _jumps) = (_sinceSecond % 1.0, 0, 0.0, 0);
        }

        _sincePing += seconds;
        if (_player >= 0 && _sincePing >= PingEvery)
        {
            _sincePing = 0.0;
            _session.SendToHost(_writer.Begin(Message.Ping).F64(Seconds(System.Diagnostics.Stopwatch.GetTimestamp())).Bytes, Delivery.Latest);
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

    private static double Seconds(long stamp) => stamp / (double)System.Diagnostics.Stopwatch.Frequency;

    private void Take(byte[] data, long arrived)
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
                var (id, made) = Protocol.ReadPlaced(ref r);
                _pending[id] = made;
                break;
            case Message.Driver:
                var (drivenId, driver) = (r.I32(), r.I32());
                if (_pending.TryGetValue(drivenId, out var waiting))
                    _pending[drivenId] = waiting with { Driver = driver };
                if (_simulation?.Trains.FirstOrDefault(t => t.Id == drivenId) is { } driven)
                    driven.Driver = driver;
                break;
            case Message.Crew:
                var (crewedId, status) = Protocol.ReadCrew(ref r);
                if (_simulation?.Trains.FirstOrDefault(t => t.Id == crewedId) is { } crewed)
                    crewed.Crew = status;
                break;
            case Message.Split:
                var split = Protocol.ReadSplit(ref r);
                if (_simulation?.Trains.FirstOrDefault(t => t.Id == split.Train) is { } whole && split.Coupling >= 0 && split.Coupling < whole.Cars.Count - 1
                    && whole.Cars.Count == split.Front.Cars.Count + split.Rear.Cars.Count)
                    _simulation.SplitAt(whole, split.Coupling, split.FrontId, split.RearId);
                else
                {
                    Forget(split.Train);
                    (_pending[split.FrontId], _pending[split.RearId]) = (split.Front, split.Rear);
                }

                break;
            case Message.Joined:
                var joined = Protocol.ReadJoined(ref r);
                if (_simulation is not { } sim || sim.Trains.FirstOrDefault(t => t.Id == joined.Ahead) is not { } ahead
                    || sim.Trains.FirstOrDefault(t => t.Id == joined.Behind) is not { } behind || ahead.Cars.Count + behind.Cars.Count != joined.Made.Cars.Count
                    || sim.JoinAt(ahead, joined.AheadTurned, behind, joined.BehindTurned, joined.Id) is null)
                {
                    Forget(joined.Ahead);
                    Forget(joined.Behind);
                    _pending[joined.Id] = joined.Made;
                }

                break;
            case Message.Permits:
                _permits = data;
                TakePermits();
                break;
            case Message.Orders:
                _orders = data;
                TakeOrders();
                break;
            case Message.Warrants:
                _warrants = data;
                TakeWarrants();
                break;
            case Message.Schedule:
                _schedule = data;
                TakeSchedule();
                break;
            case Message.Ptc:
                _ptc = data;
                TakePtc();
                break;
            case Message.Blocks:
                _blocks = data;
                TakeBlocks();
                break;
            case Message.Dispatchers:
                _dispatchers = data;
                TakeDispatchers();
                break;
            case Message.Sheet:
                _sheets.Add(data);
                TakeSheets();
                break;
            case Message.TrainRemoved:
                var removed = r.I32();
                _pending.Remove(removed);
                if (_simulation?.Trains.FirstOrDefault(t => t.Id == removed) is { } train)
                    _simulation.Remove(train);
                break;
            case Message.Snapshot when _simulation is not null:
                _snapshotsIn.Add((data, arrived));
                break;
            case Message.Tags:
                var (trainId, written) = Protocol.ReadTags(ref r);
                _tags[trainId] = written;
                break;
            case Message.Ping:
                Clock.Pinged(Seconds(arrived) - r.F64());
                break;
            case Message.Struck:
                var (struckId, mass) = (r.I32(), r.F64());
                if (_simulation?.Trains.FirstOrDefault(t => t.Id == struckId) is { } struck)
                    Struck?.Invoke(struck, mass);
                break;
        }
    }

    /// The snapshots that have come taken in (Protocol.ReadSnapshot), newest first, each with where this copy's clock was when it arrived
    /// (its clock's as it was at now, the frame's, less how long before that it came: steps), and the tags waiting for trains they made.
    /// One stamped with a step of the host's this copy hasn't reached yet (it came in the frame, or the host's step was done before this
    /// copy's: they can't be run back to it) is kept till it has, so it isn't taken a step on and put back by the next.
    private void TakeSnapshots(long now)
    {
        if (_simulation is not { } simulation)
        {
            _snapshotsIn.Clear();
            return;
        }

        var ready = _snapshotsIn.Where(s => !Clock.Known || simulation.Tick + Clock.Offset - new MessageReader(s.Data).I32() >= 0).ToList();
        if (ready.Count > 0)
        {
            var taken = new HashSet<int>();
            for (var k = ready.Count - 1; k >= 0; k--)
            {
                var (data, arrived) = ready[k];
                var r = new MessageReader(data);
                var then = simulation.Tick + simulation.Alpha - (Seconds(now) - Seconds(arrived)) / Simulation.Step;
                var corrections = Protocol.ReadSnapshot(ref r, simulation, _pending, _player, Clock, then, taken, newest: k == ready.Count - 1);
                TakenNow.Insert(0, new Taken(data.Length, Clock.Steps, Clock.Lead, Clock.Offset, corrections));
                foreach (var (_, error, jumped, _, watched) in corrections)
                    if (!watched)
                        (_most, _jumps) = (Math.Max(_most, Math.Abs(error)), _jumps + (jumped ? 1 : 0));
            }

            (_snapshots, SnapshotBytes) = (_snapshots + ready.Count, ready[^1].Data.Length);
            _snapshotsIn.RemoveAll(ready.Contains);
        }

        foreach (var (taggedId, tags) in _tags.ToList())
            if (simulation.Trains.FirstOrDefault(t => t.Id == taggedId) is { } tagged)
            {
                tagged.Take(tags);
                _tags.Remove(taggedId);
            }
    }

    /// A train this copy had (or was told of) let go of: the host's made others of its cars (Split, Joined), and its next snapshot puts
    /// them on.
    private void Forget(int id)
    {
        _pending.Remove(id);
        if (_simulation?.Trains.FirstOrDefault(t => t.Id == id) is { } train)
            _simulation.Remove(train);
    }

    private void Fail(string why)
    {
        (_status, Failed) = (why, true);
        _session.Close();
    }

    public override void Dispose() => _session.Close();
}
