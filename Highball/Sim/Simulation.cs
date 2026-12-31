using Highball.World;
using Vector3 = System.Numerics.Vector3;

namespace Highball.Sim;

/// The trains on a route, run at a fixed step (Step: 120 a second, whatever the frame rate), on its track (Railway). Plain code: no
/// drawing, no input. The host runs it, applying every player's commands (Apply: a single player's game is its own host, its own
/// commands applied at once). A joined player's copy (Remote) runs its trains too, so they move at once and smoothly, each put right
/// as the host's snapshots come (Train.Take), its own train's controls going into it as they're set; its turnouts and grade crossings
/// are the host's. Either way they're drawn between their last two steps, as far as the clock's gone into the next (Alpha), so they move
/// smoothly at any frame rate.
public sealed class Simulation(TrackNetwork network, bool remote = false)
{
    /// A step's length, seconds; how many a frame may catch up at most (so a long hitch doesn't make the next frame longer still).
    public const double Step = 1.0 / 120.0;
    public const int MostSteps = 16;

    /// How often the host sends its snapshot, seconds.
    public const double SnapshotEvery = 1.0 / 20.0;

    public Railway Railway { get; } = new(network);
    public List<Train> Trains { get; } = [];

    /// Every grade crossing's warning, worked from where the trains are (or, following a host, as its snapshots have it).
    public CrossingCircuits Crossings => _crossings ??= new CrossingCircuits(Railway);
    private CrossingCircuits? _crossings;

    /// The signals, worked from the track circuits the trains occupy, how the switches lie and how the dispatcher has the control points
    /// (following a host, its control points and traffic as its snapshots have them).
    public Interlocking Signals => _signals ??= new Interlocking(Railway) { Fouling = () => Wrecks.Shown.Select(p => (p.At.X, p.At.Z)) };
    private Interlocking? _signals;

    /// The weather: run here (alone or hosting), or as the host's snapshots have it.
    public Weather Weather { get; } = new();

    /// Road vehicles over the crossings near trains (the host's; a joined player's only as its snapshot shows them).
    public RoadTraffic Traffic { get; } = new();

    /// The cars off the rails, wrecked (the host's; a joined player's only as its snapshot shows them).
    public Wrecks Wrecks { get; } = new();

    /// How fast two trains may close on each other and couple (metres a second, Realistic: 15 mph; Gentle half as fast again): faster,
    /// a knuckle breaks as they meet (they're together, pushing, but not coupled); past CrashSpeed (20 mph) they don't couple but
    /// crash, the cars that meet coming off, and twice that the ones behind them too. However hard they meet below it, the shock leaves
    /// every car on the rails for ShockFor.
    private const double GentleSpeeds = 1.5, ShockFor = 2.0;
    private static double BreakSpeed => Tuning.Now.BreakSpeed;
    private static double CrashSpeed => Tuning.Now.CrashSpeed;

    /// How much tree canopy there is at a place on the route (its metres; 0 to 1), for leaves on the rail; none: the line's clear of trees.
    public Func<double, double, double>? Canopy
    {
        get => Railway.Condition.Canopy;
        set => Railway.Condition.Canopy = value;
    }

    /// Whether it follows a host's snapshots rather than running.
    public bool Remote { get; } = remote;

    /// The host's dice for its engines' odd faults (Train.Wear).
    private readonly Random _wear = new();

    /// The ground's height at a place on the route (its metres, x east, z south), for DP radios' line of sight (the host's: a joined
    /// player's copy runs no radio); none, every path's taken as open.
    public Func<double, double, double>? Ground { get; set; }

    /// A train put on the track, taken off it, written on (its symbol, a car's road number or destination), or taken or let go of by a
    /// player (Train.Driver): the host tells its players.
    public event Action<Train>? Placed, Removed, Tagged, Driven;

    /// The players who let others work their trains (Simulation.May: a client's setting, told to the host), and those who've left (their
    /// trains open to everyone, and anyone may take them off). Changed: the host tells its players.
    public HashSet<int> Permits { get; } = [];
    public HashSet<int> Gone { get; } = [];
    public event Action? PermitsChanged;

    /// A train split in two at a coupling (it, the coupling, its front part and its rear: the part with its lead unit keeping its id), and
    /// two coupled into one (the one ahead and the one behind, each whether it was turned round to run the joined train's way, and the
    /// train made: the id of one of them): the host tells its players, who do the same to their copies.
    public event Action<Train, int, Train, Train>? Split;
    public event Action<Train, bool, Train, bool, Train>? Joined;

    /// Two trains coupled here (the host's, and a joined player's copy doing as the host did): the train made, and the coupling they met at.
    public event Action<Train, int>? Coupling;

    /// A car came off the rails (the host's): its train (as it was), the car, why, and how fast it was going (m/s).
    public event Action<Train, TrainCar, Derailment, double>? Derailed;

    /// How far past a train's end another's is looked for as it comes (metres).
    public const double ContactReach = 2.0;

    /// How far an uncoupled coupling's cars draw apart before they're two trains (metres): as soon as its knuckles are clear of each
    /// other (as far as they'd have to draw apart to couple again as they meet: Train.ArmedPast past the knuckles' play).
    private static double SplitGap => Train.FreeSlack + Train.ArmedPast;

    /// Whether a player may work a train's cars (its handbrakes, retainers, loads and tags) and take control of it: its owner, its driver,
    /// or anyone where its owner lets others (or has left).
    public bool May(Train train, int player) => train.Owner < 0 || train.Owner == player || train.Driver == player || Permits.Contains(train.Owner) || Gone.Contains(train.Owner);

    /// Who's dispatching each subdivision.
    public Dispatchers Dispatchers { get; } = new();

    private double _owed;
    private int _nextId = 1;

    /// How many steps it's run (the host's stamped on its snapshots: a joined player's copy runs each on to its own, HostClock).
    public int Tick { get; private set; }

    /// A route opened for a game: its world (drawn, or the dedicated server's: not), and its trains on it (a joined player's following
    /// the host's).
    public static (RouteWorld World, Simulation Simulation) Open(string route, bool remote, bool drawn = true)
    {
        TileFiles.Use(route);
        var world = new RouteWorld(TileFiles.RouteFolder, editing: false);
        var simulation = new Simulation(world.Track, remote);
        simulation.Railway.Gates.Fences = world.Fences;
        simulation.Ground = (x, z) =>
        {
            if (world.Terrain is not { } terrain)
                return double.NegativeInfinity;
            var (wx, wz) = terrain.Source.FromRoute((x, z));
            return terrain.Source.HeightAt(wx, wz);
        };
        simulation.Railway.Condition.Ground = simulation.Ground;
        simulation.Wrecks.Terrain = (x, z) =>
        {
            // (The drawn ground, trackbed and all: there in full, there only coarsely (a guess, made again once it's in), or not at all.)
            if (world.Terrain is not { } terrain)
                return (double.NaN, false);
            var (wx, wz) = terrain.Source.FromRoute((x, z));
            return terrain.Source.HasGround(wx, wz) ? (terrain.Source.HeightAt(wx, wz), terrain.Source.GroundLoaded(wx, wz)) : (double.NaN, false);
        };
        simulation.Wrecks.TerrainVersion = () => world.Terrain?.Source.FullVersion ?? 0;
        simulation.Traffic.Ground = simulation.Ground;
        simulation.Canopy = (x, z) =>
        {
            if (world.Terrain is not { } terrain)
                return 0.0;
            var (wx, wz) = terrain.Source.FromRoute((x, z));
            return terrain.Source.CanopyAt(wx, wz);
        };
        world.SetOf = simulation.Railway.SetOf;
        world.Open(drawn);
        return (world, simulation);
    }

    /// The train a player's driving (none: they're driving nothing).
    public Train? TrainOf(int player) => player < 0 ? null : Trains.FirstOrDefault(t => t.Driver == player);

    /// A player's command carried out (as the host): a train's controls, engines, DP and lead unit set (only its driver's); its cars'
    /// handbrakes, retainers, loads and tags (whoever May); control of it taken or let go of; their letting others work their trains; a
    /// train put on the track (driven by them if they drive nothing else) or taken off it (its owner's, or anyone's once they've left), a
    /// turnout thrown. Why not, if it can't be.
    public string? Apply(Command command, int player)
    {
        if (!Remote && Dispatchers.Had.Count > 0)
        {
            ReadNear(NearOf(command));
            if (Dispatchers.Refuses(command, player, Railway.Network, Signals, Trains) is { } had)
                return had;
        }

        switch (command)
        {
            case ControlCommand k when Trains.FirstOrDefault(t => t.Id == k.Train) is { } train:
                // (Let go of, an AI crew takes it; taken, from nobody or its AI crew: either only standing.)
                if (!k.Take)
                    return train.Driver == player ? Crew(train, null) : null;
                if (train.Driver == player)
                    return null;
                if (train.Driver is not (Train.NoDriver or Train.AiCrew))
                    return "Someone else is driving that train";
                if (!Stopped(train))
                    return "Stop the train first";
                if (!May(train, player))
                    return "Its owner doesn't let others work their trains";
                if (TrainOf(player) is { } driving)
                    Drive(driving, Train.NoDriver);
                Drive(train, player);
                return null;
            case OutboundCommand o when Trains.FirstOrDefault(t => t.Id == o.Train) is { } train:
                if (!train.Ai)
                    return "No AI crew's on that train";
                if (!May(train, player))
                    return "Its owner doesn't let others work their trains";
                return Remote ? "Only the host's crews take orders" : !Stopped(train) ? "Stop the train first" : Scheduler.Depart(this, train, o.Entry);
            case CrewOrderCommand o when Trains.FirstOrDefault(t => t.Id == o.Train) is { } train:
                if (!train.Ai)
                    return "No AI crew's on that train";
                if (!May(train, player))
                    return "Its owner doesn't let others work their trains";
                if (o.Order.How == CrewHow.Symbol)
                    return Remote ? "Only the host's crews take orders" : !Stopped(train) ? "Stop the train first" : BySymbol(train, o.Order);

                if (o.Order.How != CrewHow.Stop)
                    return Crew(train, o.Order);
                if (_crews.TryGetValue(train.Id, out var stopping))
                    stopping.Stop();
                return null;
            case PermitCommand m:
                if (m.Allow ? Permits.Add(player) : Permits.Remove(player))
                    PermitsChanged?.Invoke();
                return null;
            case RemoveCommand r when Trains.FirstOrDefault(t => t.Id == r.Train) is { } train:
                if (!Removable(train, player))
                    return "Only its owner can take that train off while it's moving or someone else drives it";
                Remove(train);
                return null;
            case CockCommand k when Worked(k.Train, player) is { } train && k.Car >= 0 && k.Car < train.Cars.Count && Enum.IsDefined(k.Cock):
                train.Cars[k.Car].SetCock(k.Rear, k.Cock);
                return null;
            case EndDeviceCommand e when Worked(e.Train, player) is { } train && Enum.IsDefined(e.Device):
                if (Moving(train))
                    return "Stop the train first";
                train.Cars[^1].SetDevice(rear: true, e.Device);
                Tagged?.Invoke(train);
                return null;
            case HoseCommand o when Worked(o.Train, player) is { } train && o.Coupling >= 0 && o.Coupling < train.Hose.Length:
                if (o.Joined && Math.Abs(train.Extension[o.Coupling]) > HoseJoins)
                    return "Too far apart to join the hose";
                train.Hose[o.Coupling] = o.Joined;
                return null;
            case UncoupleCommand u when Worked(u.Train, player) is { } train && u.Coupling >= 0 && u.Coupling < train.Coupled.Length:
                if (train.CouplerForce[u.Coupling] > Train.PinHeld)
                    return "The coupling's pulling: bunch the slack first";
                train.Uncouple(u.Coupling);
                return null;
            case WreckCommand w when !Remote:
                return Wreck(w, player);
            case KnuckleCommand n when Worked(n.Train, player) is { } train && n.Coupling >= -1 && n.Coupling < train.Cars.Count:
                if (Moving(train))
                    return "Stop the train to fit a new knuckle";
                // (-1: its front car's front; its last car: its rear (a knuckle broken where it parted); else the coupling's two.)
                if (n.Coupling < 0 || n.Coupling == train.Cars.Count - 1)
                    train.Cars[n.Coupling < 0 ? 0 : n.Coupling].SetKnuckleBroken(rear: n.Coupling >= 0, false);
                else
                {
                    train.Cars[n.Coupling].SetKnuckleBroken(rear: true, false);
                    train.Cars[n.Coupling + 1].SetKnuckleBroken(rear: false, false);
                }
                return null;
            case KnuckleOpenCommand n when Worked(n.Train, player) is { } train && n.Car >= 0 && n.Car < train.Cars.Count:
                if (Moving(train))
                    return "Stop the train first";
                if ((n.Rear ? n.Car : n.Car - 1) is var at && at >= 0 && at < train.Coupled.Length && train.Coupled[at])
                    return "It's coupled: uncouple it first";
                train.Cars[n.Car].SetKnuckleOpen(n.Rear, n.Open);
                return null;
            case ControlsCommand c when Driving(c.Train, player) is { } train:
                (train.Controls.Reverser, train.Controls.Notch, train.Controls.Dynamic) = (Math.Clamp(c.Reverser, -1, 1), Math.Clamp(c.Notch, 0, TrainControls.Notches),
                    Math.Clamp(c.Dynamic, 0.0, 1.0));
                (train.Controls.Automatic, train.Controls.Emergency, train.Controls.Independent, train.Controls.Sand) = (Math.Clamp(c.Automatic, 0.0, 1.0),
                    c.Emergency, Math.Clamp(c.Independent, 0.0, 1.0), c.Sand);
                (train.Controls.Bail, train.Controls.Horn, train.Controls.Bell, train.Controls.LeadSand) = (c.Bail, c.Horn, c.Bell, c.LeadSand);
                (train.Controls.Front, train.Controls.Rear, train.Controls.Ditch) = (Lit(c.Front), Lit(c.Rear), c.Ditch);
                (train.Controls.DitchFlash, train.Controls.Crossing) = (c.DitchFlash, c.Crossing);
                return null;
            case RetainersCommand t when Worked(t.Train, player) is { } train:
                for (var k = 0; k < train.Cars.Count; k++)
                    if ((t.Car == RetainersCommand.AllCars || t.Car == k) && train.Cars[k].Systems is null)
                        train.Cars[k].Retainer = t.Retainer;
                return null;
            case BleedCommand b when Worked(b.Train, player) is { } train && b.Car >= 0 && b.Car < train.Cars.Count && train.Cars[b.Car].Systems is null:
                train.Cars[b.Car].BleedLeft = b.On ? AirBrake.BleedSeconds : 0.0;
                return null;
            case HandbrakesCommand h when Worked(h.Train, player) is { } train:
                for (var k = 0; k < train.Cars.Count; k++)
                    if (h.Car == HandbrakesCommand.AllCars || h.Car == k)
                        train.Cars[k].Handbrake = h.On;
                return null;
            case LadingCommand d when Worked(d.Train, player) is { } train && d.Car >= 0 && d.Car < train.Cars.Count && train.Cars[d.Car].Def.Loads:
                train.Cars[d.Car].Lading = double.IsFinite(d.Lading) ? Math.Clamp(d.Lading, 0.0, 1.0) : 0.0;
                return null;
            case LeadCommand e when Driving(e.Train, player) is { } train:
                train.Lead(e.Car);
                return null;
            case TagCommand g when Worked(g.Train, player) is { } train && (g.Tag == Tag.Symbol || (g.Car >= 0 && g.Car < train.Cars.Count)):
                var text = Clean(g.Text);
                switch (g.Tag)
                {
                    case Tag.Symbol:
                        train.Symbol = text;
                        Tagged?.Invoke(train);
                        return Rerouted(train);
                    case Tag.RoadNumber when train.Cars[g.Car].Livery.Carried(text) is { } number:
                        train.Cars[g.Car].RoadNumber = number;
                        break;
                    case Tag.RoadNumber:
                        return "Not a road number this railroad gives that engine";
                    case Tag.Destination:
                        train.Cars[g.Car].Destination = text.Length > 0 ? text : TrainCar.NoDestination;
                        break;
                    case Tag.Horn:
                        train.Cars[g.Car].Horn = Sound(g.Text);
                        break;
                    case Tag.Bell:
                        train.Cars[g.Car].Bell = Sound(g.Text);
                        break;
                }

                Tagged?.Invoke(train);
                return null;
            case LocoCommand l when Driving(l.Train, player) is { } train && Enum.IsDefined(l.Action):
                if (l.Car == LocoCommand.AllEngines)
                {
                    var engines = train.Cars.Select(c => c.Systems).OfType<LocoSystems>().ToList();
                    if (l.Action == LocoAction.ChargeAir)
                        Charge(train);
                    else
                    {
                        for (var k = 0; k < engines.Count; k++)
                            if (l.Action == LocoAction.StartUp)
                                engines[k].StartUp(k * LocoSystems.StartApart);
                            else
                                engines[k].Do(l.Action);
                    }
                }
                else if (l.Car >= 0 && l.Car < train.Cars.Count && train.Cars[l.Car].Systems is { } systems)
                    systems.Do(l.Action);
                return null;
            case SwitchCommand s when Driving(s.Train, player) is { } train && Enum.IsDefined(s.Switch):
                if (s.Car >= 0 && s.Car < train.Cars.Count && train.Cars[s.Car].Systems is { } own)
                    own.Set(s.Switch, s.Position);
                return null;
            case DpCommand d when Driving(d.Train, player) is { } train && Enum.IsDefined(d.Action):
                train.Dp.Do(d.Action, d.Remote, d.Value, train.Dp.Lead is { } leadGroup && train.Cars[leadGroup.Head].Systems?.ComputerReady == true);
                return null;
            case PlaceCommand { At: { } stood } p:
                return Stand(p, stood, player);
            case PlaceCommand p:
                if (!Railway.Network.Segments.TryGetValue(p.Segment, out var segment))
                    return "That track isn't read in";
                if (p.Cars.Count > Train.MostCars)
                    return $"A train can have {Train.MostCars} cars at most";
                var cars = p.Cars.Select(c => c.Make()).OfType<TrainCar>().ToList();
                if (cars.Count == 0)
                    return "No such vehicles";
                if (Railway.Bridges.IsOpen(segment.Building))
                    return "The bridge is open";
                if (Place(cars, Clean(p.Symbol), new Leg(segment, p.Forward), p.Along, player, p.Hot) is null)
                    return "The track there isn't long enough for the train";
                return null;
            case ThrowCommand t:
                ReadNear(t.Near);
                return Throw(t.Junction, t.Crew);
            case SubdivisionCommand s when !Remote:
                return Dispatchers.Set(Clean(s.Subdivision, Dispatchers.LongestName), s.On, player, Clean(s.Name, Dispatchers.LongestName));
            case BridgeCommand b when Enum.IsDefined(b.Order):
                ReadNear(b.Near);
                return Railway.Bridges.Order(b, Trains, Signals, Wrecks.Shown);
            case DerailCommand d:
                ReadNear(d.Near);
                return Railway.Derails.Work(d.Derail, Trains);
            case GateCommand g:
                ReadNear(g.Near);
                if (g.Near is { } filed && Math.Abs(filed.I) < 1 << 20 && Math.Abs(filed.J) < 1 << 20)
                    Railway.Gates.Fences?.EnsureLoaded(filed);
                return Railway.Gates.Work(g.Fence, g.Gate, Trains);
            case WorkSignCommand w:
                ReadNear(w.Near);
                return Railway.WorkSigns.Work(w.Sign, Trains);
            case PutBackCommand b when Worked(b.Train, player) is { } train && b.Car >= 0 && b.Car < train.Cars.Count:
                if (Moving(train))
                    return "Stop the train first";
                train.Cars[b.Car].PutOnRails();
                return null;
            case LocalCommand l:
                ReadNear(l.Near);
                return Signals.Unlock(l.Junction, l.On, Trains);
            case TrackTimeCommand t:
                return t.Segments.Length == 0 ? Signals.EndTime(t.Id, Trains)
                    : Signals.GiveTime(t.Id, t.Train, Clean(t.Name, LongestLimits), Clean(t.Limits, LongestLimits), t.Segments, t.Seconds, Trains);
            case WarrantCommand w when Enum.IsDefined(w.Work):
                return Signals.GiveWarrant(w.Train, w.From, w.To, Clean(w.Track, 8), w.Work, w.Joint, Trains);
            case WarrantClearCommand c when Signals.Warrants.TryGetValue(c.Id, out var warrant):
                if (Trains.FirstOrDefault(t => t.Id == warrant.Train) is { } held && !May(held, player))
                    return "Its owner doesn't let others work their trains";
                return Signals.ClearWarrant(c.Id, Trains);
            case OrderCommand o:
                return o.Segments.Length == 0 ? Signals.EndOrder(o.Id)
                    : Signals.GiveOrder(o.Kind, o.Mph, Clean(o.Name), Clean(o.Limits, LongestLimits), o.Segments, Trains);
            case PtcCommand c when Driving(c.Train, player) is { } train && Enum.IsDefined(c.Ptc.State):
                Signals.Report(train.Id, c.Ptc with { At = Clean(c.Ptc.At) }, Trains);
                return null;
            case PtcPermitCommand c when Trains.FirstOrDefault(t => t.Id == c.Train) is { } train:
                return Signals.LetPtc(train, c.Permit);
            case SignalCommand s when Enum.IsDefined(s.Control):
                ReadNear(s.Near);
                return Signals.Set(s.Signal, s.Control, s.Trains);
            case RouteCommand o when o.Control is SignalControl.Fleet or SignalControl.Proceed:
                ReadNear(o.Near);
                return Signals.Route(o.Signal, o.ToSignal, o.ToSegment, o.Control);
            case BlockCommand b:
                ReadNear(b.Near);
                if (Signals.Block(b.Segment, b.Junction, b.On, b.Signal) is { } unblocked)
                    return unblocked;
                Signals.NoteBlock(b.Segment, b.Junction, b.Signal, b.On, player);
                return null;
            case BlockNotesCommand n:
                Signals.WriteNotes(n.Kind, n.Id, Clean(n.Notes, Interlocking.LongestNotes));
                return null;
            case TrainSheetCommand c when Trains.FirstOrDefault(t => t.Id == c.Train) is { } train:
                Signals.Write(train.Id, c.Sheet with
                {
                    Engine = Clean(c.Sheet.Engine, TrainSheet.LongestName), Direction = Clean(c.Sheet.Direction), Hotd = Clean(c.Sheet.Hotd, TrainSheet.LongestName),
                    Engineer = Clean(c.Sheet.Engineer, TrainSheet.LongestName), Conductor = Clean(c.Sheet.Conductor, TrainSheet.LongestName),
                    Comments = new string([.. c.Sheet.Comments.Where(ch => ch is '\n' or (>= ' ' and <= '~')).Take(TrainSheet.LongestComments)]),
                    MaxSpeed = Math.Clamp(c.Sheet.MaxSpeed, 0, 999), Tbop = Math.Clamp(c.Sheet.Tbop, 0, 9999), TotalHp = Math.Clamp(c.Sheet.TotalHp, 0, 999999),
                    Priority = Enum.IsDefined(c.Sheet.Priority) ? c.Sheet.Priority : TrainPriority.Normal, Held = Signals.SheetOf(train.Id).Held,
                });
                if (Clean(c.Symbol) is var symbol && symbol != train.Symbol)
                {
                    train.Symbol = symbol;
                    Tagged?.Invoke(train);
                    return Rerouted(train);
                }

                return null;
            case TrainOrderCommand c when Trains.FirstOrDefault(t => t.Id == c.Train) is { } train && Enum.IsDefined(c.Order):
                switch (c.Order)
                {
                    case TrainOrder.Stop:
                        _stopping.Add(train.Id);
                        break;
                    case TrainOrder.Hold or TrainOrder.Release:
                        Signals.Write(train.Id, Signals.SheetOf(train.Id) with { Held = c.Order == TrainOrder.Hold });
                        break;
                    case TrainOrder.Relinquish when !May(train, player):
                        return "Its owner doesn't let others work their trains";
                    case TrainOrder.Relinquish when train.Ai && !Stopped(train):
                        return "Stop the train first";
                    case TrainOrder.Relinquish:
                        Drive(train, Train.NoDriver);
                        break;
                }

                return null;
        }

        return null;
    }

    /// The tile to be read in first for a command (none, it has none).
    private static Tile? NearOf(Command command) => command switch
    {
        SignalCommand c => c.Near,
        RouteCommand c => c.Near,
        ThrowCommand c => c.Near,
        LocalCommand c => c.Near,
        BlockCommand c => c.Near,
        BridgeCommand c => c.Near,
        DerailCommand c => c.Near,
        GateCommand c => c.Near,
        WorkSignCommand c => c.Near,
        _ => null,
    };

    /// A command's tile and those round it read in now, where they aren't (one asked for from the board, out of sight: kept read while
    /// the interlocking holds them, Tiles).
    private void ReadNear(Tile? near)
    {
        if (near is { } tile && Math.Abs(tile.I) < 1 << 20 && Math.Abs(tile.J) < 1 << 20)
            Railway.Network.SegmentsNear(tile);
    }

    /// The train of an id if a player's driving it; if they may work its cars.
    private Train? Driving(int id, int player) => Trains.FirstOrDefault(t => t.Id == id && t.Driver == player);

    private Train? Worked(int id, int player) => Trains.FirstOrDefault(t => t.Id == id && May(t, player));

    /// A train's AI crew taken off it (its train left standing as it is, for anyone to take).
    internal void CrewOff(Train train) => Drive(train, Train.NoDriver);

    /// A train driven by a player (or none), told.
    private void Drive(Train train, int player)
    {
        train.Driver = player;
        Driven?.Invoke(train);
    }

    /// A player gone: the trains they drove let go of, and theirs open to everyone.
    public void Left(int player)
    {
        foreach (var train in Trains.Where(t => t.Driver == player).ToList())
            Drive(train, Train.NoDriver);
        Dispatchers.Left(player);
        Permits.Remove(player);
        Gone.Add(player);
        PermitsChanged?.Invoke();
    }

    /// How far apart a coupling's knuckles may be for its hose to be joined (metres).
    public const double HoseJoins = 0.3;

    private static Headlight Lit(Headlight asked) => Enum.IsDefined(asked) ? asked : Headlight.Off;

    /// Text as it may be written on a train: printable ASCII, TagCommand.Longest at most, trimmed.
    /// A horn's or a bell's name as asked for (its recording's: kept to what an event's name can be, no longer than SoundLongest).
    private static string Sound(string? text) => new string([.. (text ?? "").Where(ch => ch is >= ' ' and <= '~' and not '/').Take(SoundLongest)]).Trim();

    private const int SoundLongest = 64;

    /// The longest track and time's name and limits can be.
    private const int LongestLimits = 48;

    private static string Clean(string? text, int longest = TagCommand.Longest) => new string([.. (text ?? "").Where(ch => ch is >= ' ' and <= '~').Take(longest)]).Trim();

    /// A train made up of cars put on the track for a player with its front at a place (its leg run the way it's to face), driven by
    /// them if they drive nothing else: hot, its engines ready to go (LocoSystems.Ready) and its air charged (Secure), or cold and dark
    /// (its engines shut down, every switch off) with no air (Drained); its handbrakes on either way; its symbol and each car's writing as asked (an engine's road number
    /// its livery's own unless it's asked for one its railroad gives it); none if the track there isn't long enough for it.
    private Train? Place(List<TrainCar> cars, string symbol, Leg leg, double along, int player, bool hot) =>
        TrackPath.Lay(Railway, leg, along, Train.LengthOf(cars) + 2.0 * Train.Margin) is { } path ? Place(cars, symbol, path, player, hot) : null;

    /// A saved train put back where it stood, as Place puts one on: over the track it covered, whichever way its turnouts are thrown
    /// now; where that track's been made again since, over what's there. Why not, if it can't be.
    private string? Stand(PlaceCommand p, Standing at, int player)
    {
        if (p.Cars.Count > Train.MostCars)
            return $"A train can have {Train.MostCars} cars at most";
        var cars = p.Cars.Select(c => c.Make()).OfType<TrainCar>().ToList();
        if (cars.Count == 0)
            return "No such vehicles";
        if (!double.IsFinite(p.Along + at.Rear + at.X + at.Z + at.WayX + at.WayZ) || Math.Abs(at.X) > 1e8 || Math.Abs(at.Z) > 1e8)
            return "No track there";
        var length = Train.LengthOf(cars) + 2.0 * Train.Margin;
        var path = Covered(at, p.Along, length);
        if (path is null)
        {
            ReadNear(World.Tiles.Under(at.X, at.Z));
            if (Railway.Nearest((at.X, at.Z), (at.WayX, at.WayZ), StandReach) is not var (leg, along))
                return "The track it stood on is gone";
            if ((path = TrackPath.Lay(Railway, leg, along, length)) is null)
                return "The track there isn't long enough for the train";
        }

        if (path.Legs.Any(l => Railway.Bridges.IsOpen(l.Segment.Building)))
            return "The bridge is open";
        if (Trains.Any(t => Over(t.Path, path)))
            return "Another train is standing there";
        Place(cars, Clean(p.Symbol), path, player, p.Hot);
        return null;
    }

    /// How far the track a saved train's front stood on may have moved since for it to be the same (metres).
    private const double StandReach = 5.0;

    /// The path a saved train covered, if its track's all as it was: there, end to end, as long as the train, its front where it was.
    private TrackPath? Covered(Standing at, double front, double length)
    {
        var legs = new List<Leg>(at.Legs.Length);
        foreach (var leg in at.Legs)
        {
            ReadNear(new Tile(leg.TileI, leg.TileJ));
            if (!Railway.Network.Segments.TryGetValue(leg.Segment, out var segment))
                return null;
            var next = new Leg(segment, leg.Forward);
            if (legs.Count > 0 && legs[^1].End != next.Start && Railway.Onward(legs[^1], look: true) != next)
                return null;
            legs.Add(next);
        }

        if (legs.Count == 0 || at.Rear < 0.0 || at.Rear > legs[0].Length || front < 0.0 || front > legs[^1].Length)
            return null;
        var path = TrackPath.Of(Railway, legs, at.Rear, front);
        var (p, _) = Railway.Place(path.FrontLeg, path.Front);
        return Math.Abs(path.Length - length) < 0.5 && Math.Abs(p.X - at.X) + Math.Abs(p.Z - at.Z) < StandReach ? path : null;
    }

    /// Whether two paths have track in common.
    private static bool Over(TrackPath a, TrackPath b)
    {
        // (What a path covers of its leg k: from and to, along the segment the way it's laid.)
        static (double From, double To) Of(TrackPath path, int k)
        {
            var leg = path.Legs[k];
            var (from, to) = (k == 0 ? path.Rear : 0.0, k == path.Legs.Count - 1 ? path.Front : leg.Length);
            return leg.Forward ? (from, to) : (leg.Length - to, leg.Length - from);
        }

        for (var i = 0; i < a.Legs.Count; i++)
            for (var j = 0; j < b.Legs.Count; j++)
                if (a.Legs[i].Segment == b.Legs[j].Segment && Of(a, i) is var x && Of(b, j) is var y && x.From < y.To && y.From < x.To)
                    return true;
        return false;
    }

    private Train Place(List<TrainCar> cars, string symbol, TrackPath path, int player, bool hot)
    {
        var passenger = cars.Any(c => c.Def.Group == VehicleLibrary.Passenger);
        foreach (var car in cars)
        {
            if (hot)
                car.Systems?.Ready(hep: passenger);
            car.Settle();
            car.Mix = Random.Shared.Next(16);
            car.Destination = Clean(car.Destination) is { Length: > 0 } destination ? destination : TrainCar.NoDestination;
        }

        Number(cars);
        var train = new Train(_nextId++, player, cars, path) { Symbol = symbol, Driver = TrainOf(player) is null ? player : Train.NoDriver };
        if (hot)
            Secure(train);
        else
            Drained(train);
        train.ClearDevices();
        if (train.Cars[^1].Systems is null)
            train.Cars[^1].SetDevice(rear: true, EndDevice.Eot);
        train.SetUpMuLights();
        train.LinkDp();
        train.CloseEnds();
        Trains.Add(train);
        Placed?.Invoke(train);
        return train;
    }

    /// The schedule kept: trains due put on the route and taken off as they leave it (the host's).
    public Scheduler Scheduler { get; } = new();

    /// The route's industries at work (the host's).
    public Industries Industries { get; } = new();

    /// The AI dispatcher (the host's): lines routes for the AI crews' trains on the subdivisions no player has.
    public AiDispatcher AiDispatcher { get; } = new();

    /// A train's tags told again (its cars' commodities, as it's made: Scheduler).
    internal void Retell(Train train) => Tagged?.Invoke(train);

    /// A scheduled train put on the route (Scheduler): nobody's (anyone may work it), standing, cold and dark (its crew starts it up:
    /// AiEngineer), its air charged and left so it can't roll away (Secure); an EOT on its rear, where that's a car (not light power).
    internal Train PutScheduled(List<TrainCar> cars, string symbol, TrackPath path)
    {
        foreach (var car in cars)
        {
            car.Settle();
            car.Mix = Random.Shared.Next(16);
            car.Destination = Clean(car.Destination) is { Length: > 0 } destination ? destination : TrainCar.NoDestination;
        }

        Number(cars);
        var train = new Train(_nextId++, Train.NoDriver, cars, path) { Symbol = Clean(symbol), Driver = Train.NoDriver };
        Secure(train);

        train.ClearDevices();
        if (train.Cars[^1].Systems is null)
            train.Cars[^1].SetDevice(rear: true, EndDevice.Eot);
        train.SetUpMuLights();
        train.LinkDp();
        train.CloseEnds();
        Trains.Add(train);
        Placed?.Invoke(train);
        return train;
    }

    /// Helpers (engines) put on behind a standing train (Scheduler): laid on the track just behind its rear, coupled on, the air laced up
    /// across the joint, and run with it (its DP); the train as it is then (the same id), or none if there's no track behind it for them.
    internal Train? AddHelpers(Train train, List<TrainCar> helpers)
    {
        var (leg, along) = train.Path.At(train.Path.Length - 2.0 * Train.Margin);
        var length = Train.LengthOf(helpers) + 2.0 * Train.Margin;
        if (TrackPath.Lay(Railway, leg, along, length) is not { } path || path.FrontLeg != leg || Math.Abs(path.Front - along) > 1e-6)
            return null;
        var helper = PutScheduled(helpers, train.Symbol, path);
        var joint = train.Cars.Count - 1;
        if (JoinAt(train, false, helper, false, train.Id) is not { } made)
        {
            Remove(helper);
            return null;
        }

        Joined?.Invoke(train, false, helper, false, made);
        made.Hose[joint] = true;
        made.Cars[joint].SetCock(rear: true, AngleCock.Open);
        made.Cars[joint + 1].SetCock(rear: false, AngleCock.Open);
        made.SetUpMuLights();
        made.LinkDp();
        return made;
    }

    /// A train's helpers (the engines at its rear, behind its cars) cut off and taken away (Scheduler), both angle cocks at the joint
    /// closed and the hose parted first; whether it had any.
    internal bool CutHelpers(Train train)
    {
        var n = 0;
        while (n < train.Cars.Count && train.Cars[^(n + 1)].Def.Kind == VehicleKind.Locomotive)
            n++;
        var first = train.Cars.Count - n;
        if (n == 0 || first == 0 || train.LeadUnit >= first || train.Cars.Take(first).All(c => c.Def.Kind == VehicleKind.Locomotive))
            return false;
        train.Cars[first - 1].SetCock(rear: true, AngleCock.Closed);
        train.Cars[first].SetCock(rear: false, AngleCock.Closed);
        train.Hose[first - 1] = false;
        var (_, rear) = Cut(train, first - 1);
        Remove(rear);
        return true;
    }

    /// The road numbers of cars put on the route: each its own where its livery may carry it, else its livery's; and where another on the
    /// route (or before it in these) has that already, a free one its livery may carry, picked at random (Freight.NumberFor), where
    /// there is one.
    private void Number(List<TrainCar> cars)
    {
        var taken = Trains.SelectMany(t => t.Cars).Select(Freight.NameOf).ToHashSet();
        foreach (var car in cars)
        {
            car.RoadNumber = car.Livery.Carried(car.RoadNumber) ?? car.Livery.Number;
            if (taken.Contains(Freight.NameOf(car)) && Freight.NumberFor(car.Def, car.LiveryIndex, taken) is { Length: > 0 } free)
                car.RoadNumber = free;
            taken.Add(Freight.NameOf(car));
        }
    }

    /// A train just put on the track left so it can't roll away: its air charged (Charge) and every handbrake wound on.
    private static void Secure(Train train)
    {
        Charge(train);
        foreach (var car in train.Cars)
            (car.Handbrake, car.HandbrakeTaken) = (true, 1.0);
    }

    /// A train's air charged at once (Auto AB): its engines' main reservoirs pumped up, each car's emergency reservoir full, and a full
    /// service set (the automatic brake handle at full service, the pipe and the equalizing reservoir that far down, each car's auxiliary
    /// reservoir shared with its cylinder and its valve lapped), its independent brake full on. Its handbrakes as they are.
    public static void Charge(Train train)
    {
        (train.Controls.Automatic, train.Controls.Independent) = (1.0, 1.0);
        var pipe = AirBrake.Charged - AirBrake.FullService;
        foreach (var car in train.Cars)
        {
            (car.BrakePipe, car.Auxiliary, car.Cylinder, car.Valve) = (pipe, pipe, pipe, BrakeValve.Lap);
            (car.Equalizing, car.LastPipe, car.Sensed, car.EmergencyReservoir) = (pipe, pipe, 0.0, AirBrake.Charged);
            car.MainReservoir = car.Def.Kind == VehicleKind.Locomotive ? car.Def.Compressor.CutOut : AirBrake.MainCharged;
            if (car.Systems is not null)
                car.Pilot = pipe;
        }
    }

    /// A train with no air at all (a player's put on cold): its pipe, every reservoir and cylinder empty, its brake valves released, the
    /// automatic brake handle at full service and the independent full on (as they'd be left), every handbrake wound on.
    private static void Drained(Train train)
    {
        (train.Controls.Automatic, train.Controls.Independent) = (1.0, 1.0);
        foreach (var car in train.Cars)
        {
            (car.BrakePipe, car.Auxiliary, car.Cylinder, car.Valve) = (0.0, 0.0, 0.0, BrakeValve.Release);
            (car.Equalizing, car.LastPipe, car.Sensed, car.EmergencyReservoir, car.MainReservoir) = (0.0, 0.0, 0.0, 0.0, 0.0);
            if (car.Systems is not null)
                car.Pilot = 0.0;
            (car.Handbrake, car.HandbrakeTaken) = (true, 1.0);
        }
    }

    /// A train taken off the track.
    /// Whether a player may take a train off: theirs (or its owner's gone), or standing with nobody else driving it.
    public bool Removable(Train train, int player) => train.Owner == player || Gone.Contains(train.Owner)
        || train.Velocity.All(v => Math.Abs(v) <= CrewStopped) && (train.Driver == player || train.Driver is Train.NoDriver or Train.AiCrew);

    public void Remove(Train train)
    {
        if (Trains.Remove(train))
            Removed?.Invoke(train);
    }

    /// A saved train put back on the track (WorldSaves.Put: the host's), told as one put on.
    internal void PutBack(Train train)
    {
        Add(train);
        Placed?.Invoke(train);
    }

    /// The next train's id made past one (a save's trains put back with theirs).
    internal void NextIdPast(int id) => _nextId = Math.Max(_nextId, id + 1);

    /// The AI crews on the host's trains (by train id: Train.Ai), each with its order.
    public IReadOnlyDictionary<int, AiEngineer> Crews => _crews;

    /// An AI crew's train whose crew's doing something else now (Train.Crew), or every CrewRetell steps: the host tells its players.
    public event Action<Train>? CrewTold;
    private const int CrewRetell = 240;

    /// Below this it's stopped, for a crew to be put on it (metres a second: 0.1 mph).
    public const double CrewStopped = 0.05;

    /// How far apart a crew's cut leaves the knuckles (metres).
    private const double CutClear = 0.05;
    private readonly Dictionary<int, AiEngineer> _crews = [];

    /// An AI crew put on a train, the train stopped (one there already: kept), and given an order (none: it waits for one); it drives
    /// the train then (Train.AiCrew). Why not, if not.
    public string? Crew(Train train, CrewOrder? order)
    {
        if (Remote)
            return "Only the host's crews take orders";
        if (!Stopped(train))
            return "Stop the train first";
        PutCrew(train, order);
        return null;
    }

    /// The orders AI crews were given to run to where their trains' symbols go (CrewHow.Symbol), by train: given again, to where the new
    /// one goes, when a train's renamed on its way.
    private readonly Dictionary<int, CrewOrder> _bySymbol = [];

    /// A crew ordered to where its train's symbol goes (Symbols.Ends): to that place, whichever way it lies. Why not, if it can't be.
    private string? BySymbol(Train train, CrewOrder order)
    {
        var ends = Symbols.Ends(train.Symbol, Railway.Lines);
        if (ends.Out is not { } to)
            return train.Symbol.Length == 0 ? "It has no symbol" : $"Where {train.Symbol} goes isn't known: {ends.OutWhy}";
        var place = ((to.At, to.At));
        PutCrew(train, order with { How = CrewHow.ToPlace, Forward = Scheduler.Toward(this, train, place), Place = place });
        _bySymbol[train.Id] = order;
        return null;
    }

    /// A train renamed: its crew, on its way where its old symbol went, sent where the new one goes instead; one moving that'd have to
    /// turn back, stopped (to be given the order again). Why not, if it can't be.
    private string? Rerouted(Train train)
    {
        if (Remote || !_bySymbol.TryGetValue(train.Id, out var order) || !_crews.TryGetValue(train.Id, out var crew)
            || crew.State is not (CrewState.Running or CrewState.Coupling or CrewState.Stretching))
            return null;
        var ends = Symbols.Ends(train.Symbol, Railway.Lines);
        if (ends.Out is not { } to)
            return $"It runs on where it was going: where {train.Symbol} goes isn't known";
        var place = ((to.At, to.At));
        var forward = Scheduler.Toward(this, train, place);
        if (!Stopped(train) && crew.Order is { } now && now.Forward != forward)
        {
            crew.Stop();
            return $"{to.Name} is back the other way: it's stopping";
        }

        PutCrew(train, order with { How = CrewHow.ToPlace, Forward = forward, Place = place });
        _bySymbol[train.Id] = order;
        return null;
    }

    /// An AI crew put on a train as it is (a saved one put back: moving or not), given an order (none: it waits for one).
    internal void PutCrew(Train train, CrewOrder? order)
    {
        if (order is not null)
            _bySymbol.Remove(train.Id);
        if (!_crews.TryGetValue(train.Id, out var crew))
            _crews[train.Id] = crew = new AiEngineer();
        if (train.Driver != Train.AiCrew)
            Drive(train, Train.AiCrew);
        if (order is not null)
            crew.Give(order, train, Railway);
    }

    /// Standing (none of its cars moving faster than CrewStopped): control of it may change hands.
    private static bool Stopped(Train train) => train.Velocity.All(v => Math.Abs(v) <= CrewStopped);

    /// Each crewed train's controls set by its crew for the step; any uncoupling its crew's asked for, made once it's standing (its lead unit's part keeps
    /// its id and crew; the rest's nobody's). Crews whose trains are gone, let go.
    private void Crewing()
    {
        if (_crews.Count == 0)
            return;
        foreach (var train in Trains)
            if (train.Ai && _crews.TryGetValue(train.Id, out var crew))
            {
                crew.Drive(this, train, Step);
                // (What it's doing told as it changes, and every couple of seconds besides (for players just joined).)
                var status = new CrewStatus(crew.State, crew.HeldBy, AiDispatcher.WhyOf(train.Id));
                if (status != train.Crew || Tick % CrewRetell == 0)
                {
                    train.Crew = status;
                    CrewTold?.Invoke(train);
                }
            }

        for (var t = 0; t < Trains.Count; t++)
            // (Cut once it's standing dead still, else the two parts couple again as they touch.)
            if (_crews.TryGetValue(Trains[t].Id, out var crew) && crew.Uncoupling is var k and >= 0 && !Moving(Trains[t]))
            {
                crew.Uncoupling = -1;
                var train = Trains[t];
                if (k >= train.Coupled.Length)
                    continue;
                // (As a crew cuts cars off: both angle cocks closed, the hose parted, the knuckle opened; the cars it leaves tied down.)
                train.Cars[k].SetCock(rear: true, AngleCock.Closed);
                train.Cars[k + 1].SetCock(rear: false, AngleCock.Closed);
                train.Uncouple(k);
                train.Hose[k] = false;
                // (The knuckles drawn just clear of each other (a run as one train's couplings lie as they met), so they don't couple
                // again as it pulls away.)
                train.Extension[k] = Math.Max(train.Extension[k], CutClear);
                var leadBehind = train.LeadUnit > k;
                var (from, to) = leadBehind ? (0, k + 1) : (k + 1, train.Cars.Count);
                for (var i = from; i < to; i++)
                    train.Cars[i].Handbrake = true;
                var (front, rear) = SplitAt(train, k, leadBehind ? _nextId++ : train.Id, leadBehind ? train.Id : _nextId++);
                Split?.Invoke(train, k, front, rear);
            }

        // (Let go: crews whose trains are gone, or driven by someone else now.)
        foreach (var id in _crews.Keys.Where(id => Trains.Find(t => t.Id == id) is not { Ai: true }).ToList())
            (_, _) = (_crews.Remove(id), _bySymbol.Remove(id));
    }

    /// Whether a train's AI crew's done with its order (or has none).
    private bool CrewDone(Train train) => !_crews.TryGetValue(train.Id, out var crew) || crew.State is CrewState.Done or CrewState.TiedDown or CrewState.Waiting;

    /// A train put on the track as the host has it (a joined player's copy: its id and owner as the host's).
    public void Add(Train train)
    {
        foreach (var car in train.Cars)
            car.Settle();
        Trains.Add(train);
    }

    /// A turnout thrown over to its other route, unless the interlocking holds it (a train on it, a signal cleared over it with one
    /// coming: Interlocking.Locked): the next train to come to its points facing takes the route it's set to. Why not, if it can't be.
    private string? Throw(int junction, bool crew = false)
    {
        if (!Railway.Network.Junctions.TryGetValue(junction, out var j))
            return null;
        if ((crew ? Signals.CrewLocked(j, Trains) : Signals.Locked(j)) is { } why)
            return why;
        if (crew)
            Railway.Throw(j, 1 - Railway.SetOf(j));
        else
            Signals.Throw(j, 1 - Railway.SetOf(j));
        return null;
    }

    /// A train split at a coupling into two (its front part given one id, its rear the other), each car as it was, on its part of its
    /// path, in its place among the trains: the part with its lead unit (else its front) driven, written and controlled as it was, the
    /// other nobody's with its brakes on.
    public (Train Front, Train Rear) SplitAt(Train train, int coupling, int frontId, int rearId)
    {
        var (cars, extension) = (train.Cars, train.Extension);
        var (frontCount, rearCount) = (coupling + 1, cars.Count - coupling - 1);
        var (frontLength, rearFrom, rearLength) = (Train.LengthOf(cars.Take(frontCount).ToList()), 0.0, Train.LengthOf(cars.Skip(frontCount).ToList()));
        for (var k = 0; k < frontCount; k++)
            rearFrom += cars[k].Def.Length - Train.Overlap;
        for (var k = 0; k < extension.Length; k++)
            if (k < coupling)
                (frontLength, rearFrom) = (frontLength + extension[k], rearFrom + extension[k]);
            else if (k == coupling)
                rearFrom += extension[k];
            else
                rearLength += extension[k];
        var leadBehind = train.LeadUnit > coupling;
        var front = Train.Made(frontId, train.Owner, [new Train.Piece(train, 0, frontCount, false)], [], train.Path.Cut(0.0, frontLength + 2.0 * Train.Margin),
            train, kept: !leadBehind);
        var rear = Train.Made(rearId, train.Owner, [new Train.Piece(train, frontCount, rearCount, false)], [], train.Path.Cut(rearFrom, rearLength + 2.0 * Train.Margin),
            train, kept: leadBehind);
        var at = Trains.IndexOf(train);
        Trains[at] = front;
        Trains.Insert(at + 1, rear);
        return (front, rear);
    }

    /// Two trains coupled into one: the one ahead and the one behind (each turned round first, where it's to run the other way), joined
    /// where they've met (the coupling between them stretched as their paths have it: bunched, they've run into each other), in place of
    /// them; given the id of one of them, and driven, written and controlled as that one was. None if their paths don't join.
    public Train? JoinAt(Train ahead, bool aheadTurned, Train behind, bool behindTurned, int id)
    {
        var (aheadPath, behindPath) = (aheadTurned ? ahead.Path.Turned() : ahead.Path, behindTurned ? behind.Path.Turned() : behind.Path);
        if (TrackPath.Joined(behindPath, aheadPath) is not { } path)
            return null;
        var keeps = ahead.Id == id ? ahead : behind;
        var joint = path.Length - (Train.LengthOf([.. ahead.Cars, .. behind.Cars]) + 2.0 * Train.Margin + ahead.Extension.Sum() + behind.Extension.Sum());
        var made = Train.Made(id, keeps.Owner, [new Train.Piece(ahead, 0, ahead.Cars.Count, aheadTurned), new Train.Piece(behind, 0, behind.Cars.Count, behindTurned)],
            [joint], path, keeps, kept: true);
        var at = Math.Min(Trains.IndexOf(ahead), Trains.IndexOf(behind));
        Trains.Remove(ahead);
        Trains.Remove(behind);
        Trains.Insert(Math.Clamp(at, 0, Trains.Count), made);
        Coupling?.Invoke(made, ahead.Cars.Count - 1);
        return made;
    }

    /// The host's trains split where an uncoupled coupling's drawn SplitGap apart with its hose parted (a hose still joined holds them one
    /// train till it's pulled apart: Train.HoseReach), and coupled where one's run into another (its knuckles met: the first found, one a
    /// step).
    private void Couplings()
    {
        for (var t = 0; t < Trains.Count; t++)
        {
            var train = Trains[t];
            for (var k = 0; k < train.Coupled.Length; k++)
                if (!train.Coupled[k] && !train.Hose[k] && train.Extension[k] > SplitGap)
                {
                    var leadBehind = train.LeadUnit > k;
                    var (front, rear) = SplitAt(train, k, leadBehind ? _nextId++ : train.Id, leadBehind ? train.Id : _nextId++);
                    Split?.Invoke(train, k, front, rear);
                    break;
                }
        }

        for (var i = 0; i < Trains.Count; i++)
            for (var j = i + 1; j < Trains.Count; j++)
            {
                var (a, b) = (Trains[i], Trains[j]);
                if (!Moving(a) && !Moving(b))
                    continue;
                foreach (var aRear in (ReadOnlySpan<bool>)[false, true])
                    foreach (var bRear in (ReadOnlySpan<bool>)[false, true])
                    {
                        if (Gap(a, aRear, b, bRear) is not { } gap || gap + Train.Overlap > 0.0)
                            continue;
                        // (Run the first's way: its front into the other, that one's ahead (turned if its front met it); its rear, it's
                        // ahead and the other behind (turned if its rear met it). Kept: the one driven, else the older.)
                        // (Run into each other too fast to couple: the cars that meet come off (and the next ones too, hit very hard).)
                        var closing = (aRear ? -a.Velocity[^1] : a.Velocity[0]) + (bRear ? -b.Velocity[^1] : b.Velocity[0]);
                        var gentle = Tuning.Gentle ? GentleSpeeds : 1.0;
                        var crash = CrashSpeed * gentle;
                        if (closing > crash)
                        {
                            foreach (var (train, rear) in new[] { (a, aRear), (b, bRear) })
                                for (var n = 0; n < (closing > 2.0 * crash ? 2 : 1) && n < train.Cars.Count; n++)
                                    train.Cars[rear ? train.Cars.Count - 1 - n : n].Derailed = Derailment.Collision;
                            return;
                        }

                        var (ahead, aheadTurned, behind, behindTurned) = aRear ? (a, false, b, bRear) : (b, !bRear, a, false);
                        // (The one driven keeps its id; both driven, the one that ran into the other.)
                        var keeps = a.Driver != Train.NoDriver && b.Driver == Train.NoDriver ? a
                            : b.Driver != Train.NoDriver && a.Driver == Train.NoDriver ? b
                            : Math.Abs(a.Speed) > Math.Abs(b.Speed) + CrewStopped ? a : Math.Abs(b.Speed) > Math.Abs(a.Speed) + CrewStopped ? b
                            : a.Id < b.Id ? a : b;
                        if (JoinAt(ahead, aheadTurned, behind, behindTurned, keeps.Id) is { } made)
                        {
                            // (Met too hard to couple: the weaker knuckle breaks. A broken knuckle where they've met, or both shut (one must
                            // be open to couple): they're together, pushing, but not coupled. Either way the shock leaves them on the rails.
                            // Coupled, both knuckles are shut and locked.)
                            var joint = ahead.Cars.Count - 1;
                            if (closing > BreakSpeed * gentle)
                            {
                                var (front, back) = (made.Cars[joint], made.Cars[joint + 1]);
                                if (front.KnuckleStrength(rear: true) <= back.KnuckleStrength(rear: false))
                                    front.SetKnuckleBroken(rear: true, true);
                                else
                                    back.SetKnuckleBroken(rear: false, true);
                            }

                            foreach (var car in made.Cars)
                                car.Shocked = ShockFor;
                            if (made.Couples(joint))
                                made.Couple(joint);
                            else
                                (made.Coupled[joint], made.Apart[joint]) = (false, false);
                            Joined?.Invoke(ahead, aheadTurned, behind, behindTurned, made);
                            return;
                        }
                    }
            }
    }

    /// The trains the dispatcher's stopping (by id), till each has.
    private readonly HashSet<int> _stopping = [];

    /// A train the dispatcher's stopping, or holding, kept at idle in full service.
    private void Halt(Train train)
    {
        var stopping = _stopping.Contains(train.Id);
        if (!stopping && !Signals.SheetOf(train.Id).Held)
            return;
        (train.Controls.Notch, train.Controls.Dynamic, train.Controls.Automatic) = (0, 0.0, 1.0);
        if (stopping && !Moving(train))
            _stopping.Remove(train.Id);
    }

    private static bool Moving(Train train) => train.Velocity.Any(v => v != 0.0);

    /// The host's cars off the rails this step (Train.Step: the first found, one a step) taken out of their trains into a wreck (Wrecks),
    /// the track torn up where they came off for as far as they'll slide. One running onto torn track where the wreck's taken all it
    /// will, stopped short instead.
    private void Derailments()
    {
        foreach (var train in Trains)
        {
            var d = train.Cars.FindIndex(c => c.Derailed != Derailment.None);
            if (d < 0)
                continue;
            var car = train.Cars[d];
            var why = car.Derailed;
            (car.Derailed, car.Climbing) = (Derailment.None, 0.0);
            var path = train.Path;
            var centre = train.CentreOf(d);
            var (leg, along) = path.At(centre);
            var (at, way) = Railway.Place(leg, along);
            if (why == Derailment.DamagedTrack && Wrecks.Full(at.X, at.Z))
            {
                train.Halt();
                continue;
            }

            // (Which way its train's front is, from a metre ahead of it.)
            var (aheadLeg, aheadAlong) = path.At(Math.Max(centre - 1.0, 0.0));
            var ahead = Railway.Place(aheadLeg, aheadAlong).At;
            var toFront = new Vector3((float)(ahead.X - at.X), (float)(ahead.Y - at.Y), (float)(ahead.Z - at.Z));
            toFront = toFront.LengthSquared() > 1e-6f ? Vector3.Normalize(toFront) : new Vector3((float)way.X, (float)way.Y, (float)way.Z);
            var facing = car.Facing;
            var speed = train.Velocity[d];
            Derailed?.Invoke(train, car, why, speed);
            var coupled = new List<(TrainCar, bool, bool)>();
            if (d > 0 && train.Coupled[d - 1])
                coupled.Add((train.Cars[d - 1], facing < 0, train.Cars[d - 1].Facing > 0));
            if (d + 1 < train.Cars.Count && train.Coupled[d])
                coupled.Add((train.Cars[d + 1], facing > 0, train.Cars[d + 1].Facing < 0));

            // (Where a derail's put it, if one has: aside of the track and down on the ties.)
            var (front, rear) = (car.FrontOff, car.RearOff);
            var (aside, drop) = ((front.Out + rear.Out) * 0.5 * facing, (front.Drop + rear.Drop) * 0.5);
            at = (at.X + toFront.Z * aside, at.Y - drop, at.Z - toFront.X * aside);
            car.PutOnRails();
            var single = Isolate(train, d);
            Remove(single);
            var bend = leg.Segment.Part.CurvatureAt(leg.ShareAt(along)) * (leg.Forward ? 1.0 : -1.0) * facing;
            var site = Wrecks.Take(car, at, toFront * facing, (float)(Railway.Roll(leg, along) * facing), toFront * (float)speed, why, bend, coupled,
                front.Off ? front.Side : rear.Side);
            var slide = Math.Min(speed * speed / (2.0 * 0.5 * Gravity) + 5.0, 40.0);
            for (var s = 0.0; s <= slide; s += 2.0)
            {
                var (torn, tornAlong) = path.At(Math.Clamp(centre - Math.Sign(speed) * s, 0.0, path.Length));
                var segmentAlong = torn.Forward ? tornAlong : torn.Length - tornAlong;
                Railway.Damage.Tear(torn.Segment, segmentAlong - 2.0, segmentAlong + 2.0, site);
            }

            return;
        }
    }

    private const double Gravity = 9.81;

    /// A train's car on its own: the train split either side of it (as Couplings splits a train), the one-car train it's left in.
    private Train Isolate(Train train, int car)
    {
        var rest = train;
        if (car > 0)
            rest = Cut(train, car - 1).Rear;
        return rest.Cars.Count > 1 ? Cut(rest, 0).Front : rest;
    }

    private (Train Front, Train Rear) Cut(Train train, int coupling)
    {
        var leadBehind = train.LeadUnit > coupling;
        var (front, rear) = SplitAt(train, coupling, leadBehind ? _nextId++ : train.Id, leadBehind ? train.Id : _nextId++);
        Split?.Invoke(train, coupling, front, rear);
        return (front, rear);
    }

    /// A wrecked car put back on the track where it's asked (its middle within RerailReach of it, on track not torn up), on its own; a wreck cleared
    /// away; or the track a wreck tore up mended. Why not, if it can't be.
    private string? Wreck(WreckCommand w, int player)
    {
        switch (w.Action)
        {
            case WreckAction.Rerail:
                if (Wrecks.Shown.FirstOrDefault(p => p.Id == w.Wreck) is not { Car: not null } pose)
                    return null;
                if (!Railway.Network.Segments.TryGetValue(w.Segment, out var segment))
                    return "No track there";
                if (Railway.Bridges.IsOpen(segment.Building))
                    return "The bridge is open";
                var leg = new Leg(segment, w.Forward);
                if (TrackPath.Lay(Railway, leg, w.Along, Train.LengthOf([pose.Car]) + 2.0 * Train.Margin) is not { } laid)
                    return "The track there isn't long enough for it";
                if (RerailFault(Railway, laid, pose) is { } fault)
                    return fault;
                // (Laid just as it was found to fit: placing it can't fail now.)
                Wrecks.Take(w.Wreck);
                (pose.Car.Reversed, pose.Car.Derailed, pose.Car.Devices) = (false, Derailment.None, 0);
                Place([pose.Car], "", leg, w.Along, player, hot: true);
                return null;
            case WreckAction.Clear:
                // (The road vehicles thrown about it cleared with it: those lying near any of its cars.)
                Traffic.ClearNear(Wrecks.Shown.Where(p => p.Site == w.Site).Select(p => (p.At.X, p.At.Z)).ToList(), ClearsAround);
                Wrecks.Clear(w.Site, Railway, mend: false);
                return null;
            case WreckAction.Repair:
                Railway.Damage.Repair(w.Site);
                return null;
        }

        return null;
    }

    /// How near a wreck's cars thrown road vehicles are cleared away with it (metres).
    private const double ClearsAround = 40.0;

    /// How far from a wrecked car its middle may be put back on the track (metres: about a crane's reach).
    public const double RerailReach = 25.0;

    /// Why a wrecked car can't be put back on track laid for it from where its front would go (TrackPath.Lay): its middle too far from
    /// it, or the track there torn up; none if it can.
    public static string? RerailFault(Railway railway, TrackPath laid, WreckPose pose)
    {
        var (leg, along) = laid.At(Train.Margin + pose.Car.Def.Length * 0.5);
        var (at, _) = railway.Place(leg, along);
        var (dx, dz) = (at.X - pose.At.X, at.Z - pose.At.Z);
        if (dx * dx + dz * dz > RerailReach * RerailReach)
            return "That's too far from the wreck";
        return railway.Damage.At(leg.Segment, leg.Forward ? along : leg.Length - along) ? "The track there's torn up: repair it first" : null;
    }

    /// A train's end (its front's, or its rear's) knuckle: the leg running out from it, and how far along it it is.
    private static (Leg Out, double Along) End(Train train, bool rear)
    {
        if (!rear)
            return train.Path.At(Train.Margin);
        var (leg, along) = train.Path.At(train.Path.Length - Train.Margin);
        return (leg.Reversed, leg.Length - along);
    }

    /// How far one train's end knuckle is from another's coming the other way (metres; less than nought, run past each other), looking
    /// out from the first's as far as ContactReach (only looking: no turnout thrown); none if the other's isn't there.
    private double? Gap(Train a, bool aRear, Train b, bool bRear)
    {
        var (leg, along) = End(a, aRear);
        var (other, otherAlong) = End(b, bRear);
        var gone = -along;
        for (var legs = 0; legs < 4 && gone + along <= ContactReach + along; legs++)
        {
            if (other.Segment == leg.Segment && other.Forward != leg.Forward)
            {
                var gap = gone + leg.Length - otherAlong;
                if (gap >= -(Train.Overlap + 0.5) && gap <= ContactReach)
                    return gap;
                if (gap > ContactReach)
                    return null;
            }

            gone += leg.Length;
            if (gone > ContactReach || Railway.Onward(leg, look: true) is not { } next)
                return null;
            leg = next;
        }

        return null;
    }

    /// How far the clock's gone into the next step, 0 to 1.
    public double Alpha => Math.Clamp(_owed / Step, 0.0, 1.0);

    /// Runs on for as many whole steps as the time passed owes it, each train's DP radio before it (following a host, no radio, and its
    /// grade crossings as it has them). Past MostSteps in one go, a long frame's time is let go of, so a hitch doesn't make the next
    /// frame longer still; a joined player's copy still counts those steps (its step kept to the time that's passed, as HostClock reads
    /// it), its trains left where they were till the next snapshot puts them right.
    public void Advance(double seconds)
    {
        Railway.Condition.Weather ??= Weather;
        _owed += seconds;
        var steps = (int)(_owed / Step);
        _owed -= steps * Step;
        var run = Math.Min(steps, MostSteps);
        if (Remote)
            Tick += steps - run;
        else if (run > 0)
            Weather.Step(run * Step);
        // (The host's cars' boxes read for if they come off (WreckBoxes: away from the simulation, once a model), every couple of seconds.)
        if (!Remote && run > 0 && Tick % 240 < run)
            foreach (var train in Trains)
                foreach (var car in train.Cars)
                    WreckBoxes.Prepare(car.Livery.Model);
        Railway.Bridges.Back = 0.0;
        for (var s = 0; s < run; s++)
        {
            Tick++;
            Railway.Bridges.Step(Step, Trains);
            if (!Remote)
            {
                Crewing();
                Signals.KeepWarrants(Trains, CrewDone);
            }
            foreach (var train in Trains)
            {
                if (!Remote)
                {
                    Halt(train);
                    train.Radio(Step, Railway, Ground);
                    train.Wear(Step, _wear);
                }

                train.Step(Step, Railway);
                if (!Remote)
                {
                    Railway.Gates.Met(train);
                    Railway.WorkSigns.Met(train);
                }
            }

            if (!Remote)
            {
                Crossings.Step(Step, Trains);
                Traffic.Step(Step, Railway, Trains, Crossings);
                Signals.Step(Step, Trains);
                Derailments();
                Wrecks.Step(Step, Railway);
                Couplings();
            }
        }

        if (!Remote && run > 0)
        {
            Scheduler.Step(this, run * Step);
            AiDispatcher.Step(this, run * Step);
            Industries.Step(this, run * Step);
        }

        if (Remote)
        {
            Crossings.Follow(seconds);
            Signals.Follow(seconds, Trains);
        }

        Signals.Notice();
        // (Drawn between its last two steps, as the trains are.)
        Railway.Bridges.Back = (1.0 - Alpha) * Step;
    }

    /// The tiles under the trains (and, following a host, under those not drawn yet: Wanted), and those the interlocking holds (its
    /// cleared signals' routes: Interlocking.Tiles), for the track round them to be kept read in.
    public HashSet<Tile> Tiles() => [.. Trains.SelectMany(t => t.Path.Legs).Select(l => l.Segment.Tile).Concat(Wanted).Concat(Signals.Tiles()).Concat(Railway.Bridges.TilesKept)];

    /// The tiles a host's snapshot says its trains are on, those a joined player's copy can't draw yet (their track not read in).
    public HashSet<Tile> Wanted { get; } = [];
}
