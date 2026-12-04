using Highball.World;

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

    /// Whether it follows a host's snapshots rather than running.
    public bool Remote { get; } = remote;

    /// The host's dice for its engines' odd faults (Train.Wear).
    private readonly Random _wear = new();

    /// The ground's height at a place on the route (its metres, x east, z south), for DP radios' line of sight (the host's: a joined
    /// player's copy runs no radio); none, every path's taken as open.
    public Func<double, double, double>? Ground { get; set; }

    /// A train put on the track, taken off it, or written on (its symbol, a car's road number or destination: the host tells its players).
    public event Action<Train>? Placed, Removed, Tagged;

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
        simulation.Ground = (x, z) =>
        {
            if (world.Terrain is not { } terrain)
                return double.NegativeInfinity;
            var (wx, wz) = terrain.Source.FromRoute((x, z));
            return terrain.Source.HeightAt(wx, wz);
        };
        world.SetOf = simulation.Railway.SetOf;
        world.Open(drawn);
        return (world, simulation);
    }

    /// The train a player's driving: the one they put on last.
    public Train? TrainOf(int player) => Trains.LastOrDefault(t => t.Owner == player);

    /// A player's command carried out (as the host): a train's controls or handbrakes set (only its owner's), a train put on the track
    /// (theirs, in place of the one they had), a turnout thrown. Why not, if it can't be.
    public string? Apply(Command command, int player)
    {
        switch (command)
        {
            case ControlsCommand c when Owned(c.Train, player) is { } train:
                (train.Controls.Reverser, train.Controls.Notch, train.Controls.Dynamic) = (Math.Clamp(c.Reverser, -1, 1), Math.Clamp(c.Notch, 0, TrainControls.Notches),
                    Math.Clamp(c.Dynamic, 0.0, 1.0));
                (train.Controls.Automatic, train.Controls.Emergency, train.Controls.Independent, train.Controls.Sand) = (Math.Clamp(c.Automatic, 0.0, 1.0),
                    c.Emergency, Math.Clamp(c.Independent, 0.0, 1.0), c.Sand);
                (train.Controls.Bail, train.Controls.Horn, train.Controls.Bell) = (c.Bail, c.Horn, c.Bell);
                (train.Controls.Front, train.Controls.Rear, train.Controls.Ditch) = (Lit(c.Front), Lit(c.Rear), c.Ditch);
                return null;
            case RetainersCommand t when Owned(t.Train, player) is { } train:
                for (var k = 0; k < train.Cars.Count; k++)
                    if ((t.Car == RetainersCommand.AllCars || t.Car == k) && train.Cars[k].Systems is null)
                        train.Cars[k].Retainer = t.Retainer;
                return null;
            case HandbrakesCommand h when Owned(h.Train, player) is { } train:
                for (var k = 0; k < train.Cars.Count; k++)
                    if (h.Car == HandbrakesCommand.AllCars || h.Car == k)
                        train.Cars[k].Handbrake = h.On;
                return null;
            case LadingCommand d when Owned(d.Train, player) is { } train && d.Car >= 0 && d.Car < train.Cars.Count && train.Cars[d.Car].Def.Loads:
                train.Cars[d.Car].Lading = double.IsFinite(d.Lading) ? Math.Clamp(d.Lading, 0.0, 1.0) : 0.0;
                return null;
            case LeadCommand e when Owned(e.Train, player) is { } train:
                train.Lead(e.Car);
                return null;
            case TagCommand g when Owned(g.Train, player) is { } train && (g.Tag == Tag.Symbol || (g.Car >= 0 && g.Car < train.Cars.Count)):
                var text = Clean(g.Text);
                switch (g.Tag)
                {
                    case Tag.Symbol:
                        train.Symbol = text;
                        break;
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
            case LocoCommand l when Owned(l.Train, player) is { } train && Enum.IsDefined(l.Action):
                if (l.Car == LocoCommand.AllEngines)
                {
                    var engines = train.Cars.Select(c => c.Systems).OfType<LocoSystems>().ToList();
                    for (var k = 0; k < engines.Count; k++)
                        if (l.Action == LocoAction.StartUp)
                            engines[k].StartUp(k * LocoSystems.StartApart);
                        else
                            engines[k].Do(l.Action);
                }
                else if (l.Car >= 0 && l.Car < train.Cars.Count && train.Cars[l.Car].Systems is { } systems)
                    systems.Do(l.Action);
                return null;
            case DpCommand d when Owned(d.Train, player) is { } train && Enum.IsDefined(d.Action):
                train.Dp.Do(d.Action, d.Remote, d.Value, train.Dp.Lead is { } leadGroup && train.Cars[leadGroup.Head].Systems?.ComputerReady == true);
                return null;
            case PlaceCommand p:
                if (!Railway.Network.Segments.TryGetValue(p.Segment, out var segment))
                    return "That track isn't read in";
                if (p.Cars.Count > Train.MostCars)
                    return $"A train can have {Train.MostCars} cars at most";
                var cars = p.Cars.Select(c => c.Make()).OfType<TrainCar>().ToList();
                if (cars.Count == 0)
                    return "No such vehicles";
                if (Place(cars, Clean(p.Symbol), new Leg(segment, p.Forward), p.Along, player) is null)
                    return "The track there isn't long enough for the train";
                return null;
            case ThrowCommand t:
                Throw(t.Junction);
                return null;
        }

        return null;
    }

    private Train? Owned(int id, int player) => Trains.FirstOrDefault(t => t.Id == id && t.Owner == player);

    private static Headlight Lit(Headlight asked) => Enum.IsDefined(asked) ? asked : Headlight.Off;

    /// Text as it may be written on a train: printable ASCII, TagCommand.Longest at most, trimmed.
    /// A horn's or a bell's name as asked for (its recording's: kept to what an event's name can be, no longer than SoundLongest).
    private static string Sound(string? text) => new string([.. (text ?? "").Where(ch => ch is >= ' ' and <= '~' and not '/').Take(SoundLongest)]).Trim();

    private const int SoundLongest = 64;

    private static string Clean(string? text) => new string([.. (text ?? "").Where(ch => ch is >= ' ' and <= '~').Take(TagCommand.Longest)]).Trim();

    /// A train made up of cars put on the track for a player with its front at a place (its leg run the way it's to face), in place of
    /// the one they had, its engines ready to go (LocoSystems.Ready), its symbol and each car's writing as asked (an engine's road number
    /// its livery's own unless it's asked for one its railroad gives it); none if the track there isn't long enough for it.
    private Train? Place(List<TrainCar> cars, string symbol, Leg leg, double along, int player)
    {
        var length = Train.LengthOf(cars) + 2.0 * Train.Margin;
        if (TrackPath.Lay(Railway, leg, along, length) is not { } path)
            return null;
        RemoveOf(player);
        var passenger = cars.Any(c => c.Def.Group == VehicleLibrary.Passenger);
        foreach (var car in cars)
        {
            car.Systems?.Ready(hep: passenger);
            car.Settle();
            car.RoadNumber = car.Livery.Carried(car.RoadNumber) ?? car.Livery.Number;
            car.Destination = Clean(car.Destination) is { Length: > 0 } destination ? destination : TrainCar.NoDestination;
        }

        var train = new Train(_nextId++, player, cars, path) { Symbol = symbol };
        train.Dp.LinkAllNow();
        Trains.Add(train);
        Placed?.Invoke(train);
        return train;
    }

    /// A player's trains taken off the track (they've left, or put on another).
    public void RemoveOf(int player)
    {
        foreach (var train in Trains.Where(t => t.Owner == player).ToList())
            Remove(train);
    }

    /// A train taken off the track.
    public void Remove(Train train)
    {
        if (Trains.Remove(train))
            Removed?.Invoke(train);
    }

    /// A train put on the track as the host has it (a joined player's copy: its id and owner as the host's).
    public void Add(Train train)
    {
        foreach (var car in train.Cars)
            car.Settle();
        Trains.Add(train);
    }

    /// A turnout thrown over to its other route, whatever's on it or near it: the next train to come to its points facing takes the route
    /// it's set to; one already over them keeps to the way its front went (its cars follow it: TrackPath).
    private void Throw(int junction)
    {
        if (Railway.Network.Junctions.TryGetValue(junction, out var j))
            Railway.Throw(j, 1 - Railway.SetOf(j));
    }

    /// How far the clock's gone into the next step, 0 to 1.
    public double Alpha => Math.Clamp(_owed / Step, 0.0, 1.0);

    /// Runs on for as many whole steps as the time passed owes it, each train's DP radio before it (following a host, no radio, and its
    /// grade crossings as it has them). Past MostSteps in one go, a long frame's time is let go of, so a hitch doesn't make the next
    /// frame longer still; a joined player's copy still counts those steps (its step kept to the time that's passed, as HostClock reads
    /// it), its trains left where they were till the next snapshot puts them right.
    public void Advance(double seconds)
    {
        _owed += seconds;
        var steps = (int)(_owed / Step);
        _owed -= steps * Step;
        var run = Math.Min(steps, MostSteps);
        if (Remote)
            Tick += steps - run;
        for (var s = 0; s < run; s++)
        {
            Tick++;
            foreach (var train in Trains)
            {
                if (!Remote)
                {
                    train.Radio(Step, Railway, Ground);
                    train.Wear(Step, _wear);
                }

                train.Step(Step, Railway);
            }

            if (!Remote)
                Crossings.Step(Step, Trains);
        }

        if (Remote)
            Crossings.Follow(seconds);
    }

    /// The tiles under the trains (and, following a host, under those not drawn yet: Wanted), for the track round them to be kept read in.
    public HashSet<Tile> Tiles() => [.. Trains.SelectMany(t => t.Path.Legs).Select(l => l.Segment.Tile).Concat(Wanted)];

    /// The tiles a host's snapshot says its trains are on, those a joined player's copy can't draw yet (their track not read in).
    public HashSet<Tile> Wanted { get; } = [];
}
