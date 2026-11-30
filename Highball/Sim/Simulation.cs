using Highball.World;

namespace Highball.Sim;

/// The trains on a route, run at a fixed step (Step: 120 a second, whatever the frame rate), on its track (Railway). Plain code: no
/// drawing, no input. The host runs it, applying every player's commands (Apply: a single player's game is its own host, its own
/// commands applied at once); a joined player's copy isn't run but follows the host's snapshots (Remote: Net.Snapshots), the trains
/// drawn between the last two. Either way they're drawn between their last two steps (or snapshots), as far as the clock's gone into
/// the next (Alpha), so they move smoothly at any frame rate.
public sealed class Simulation(TrackNetwork network, bool remote = false)
{
    /// A step's length, seconds; how many a frame may catch up at most (so a long hitch doesn't make the next frame longer still).
    public const double Step = 1.0 / 120.0;
    private const int MostSteps = 16;

    /// How often the host sends its snapshot, seconds.
    public const double SnapshotEvery = 1.0 / 20.0;

    public Railway Railway { get; } = new(network);
    public List<Train> Trains { get; } = [];

    /// Every grade crossing's warning, worked from where the trains are (or, following a host, as its snapshots have it).
    public CrossingCircuits Crossings => _crossings ??= new CrossingCircuits(Railway);
    private CrossingCircuits? _crossings;

    /// Whether it follows a host's snapshots rather than running.
    public bool Remote { get; } = remote;

    /// A train put on the track, or taken off it (the host tells its players).
    public event Action<Train>? Placed, Removed;

    private double _owed;
    private int _nextId = 1;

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
                (train.Controls.Automatic, train.Controls.Emergency, train.Controls.Independent) = (Math.Clamp(c.Automatic, 0.0, 1.0), c.Emergency,
                    Math.Clamp(c.Independent, 0.0, 1.0));
                (train.Controls.Front, train.Controls.Rear, train.Controls.Ditch) = (Lit(c.Front), Lit(c.Rear), c.Ditch);
                return null;
            case HandbrakesCommand h when Owned(h.Train, player) is { } train:
                foreach (var car in train.Cars)
                    car.Handbrake = h.On;
                return null;
            case PlaceCommand p:
                if (!Railway.Network.Segments.TryGetValue(p.Segment, out var segment))
                    return "That track isn't read in";
                var cars = p.Cars.Select(c => c.Make()).OfType<TrainCar>().ToList();
                if (cars.Count == 0)
                    return "No such vehicles";
                if (Place(cars, new Leg(segment, p.Forward), p.Along, player) is null)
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

    /// A train made up of cars put on the track for a player with its front at a place (its leg run the way it's to face), in place of
    /// the one they had; none if the track there isn't long enough for it.
    private Train? Place(List<TrainCar> cars, Leg leg, double along, int player)
    {
        var length = Train.LengthOf(cars) + 2.0 * Train.Margin;
        if (TrackPath.Lay(Railway, leg, along, length) is not { } path)
            return null;
        RemoveOf(player);
        var train = new Train(_nextId++, player, cars, path);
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
    public void Add(Train train) => Trains.Add(train);

    /// A turnout thrown over to its other route, whatever's on it or near it: the next train to come to its points facing takes the route
    /// it's set to; one already over them keeps to the way its front went (its cars follow it: TrackPath).
    private void Throw(int junction)
    {
        if (Railway.Network.Junctions.TryGetValue(junction, out var j))
            Railway.Throw(j, 1 - Railway.SetOf(j));
    }

    /// How far the clock's gone into the next step (or, following a host, towards the next snapshot), 0 to 1.
    public double Alpha => Math.Clamp(_owed / (Remote ? SnapshotEvery : Step), 0.0, 1.0);

    /// Runs on for as many whole steps as the time passed owes it; following a host, only the clock towards its next snapshot.
    public void Advance(double seconds)
    {
        if (Remote)
        {
            _owed += seconds;
            Crossings.Follow(seconds);
            return;
        }

        _owed = Math.Min(_owed + seconds, Step * MostSteps);
        while (_owed >= Step)
        {
            _owed -= Step;
            foreach (var train in Trains)
                train.Step(Step, Railway);
            Crossings.Step(Step, Trains);
        }
    }

    /// A host's snapshot taken in (Net.Snapshots): the clock towards the next starts again.
    public void Snapped() => _owed = 0.0;

    /// The tiles under the trains (and, following a host, under those not drawn yet: Wanted), for the track round them to be kept read in.
    public HashSet<Tile> Tiles() => [.. Trains.SelectMany(t => t.Path.Legs).Select(l => l.Segment.Tile).Concat(Wanted)];

    /// The tiles a host's snapshot says its trains are on, those a joined player's copy can't draw yet (their track not read in).
    public HashSet<Tile> Wanted { get; } = [];
}
