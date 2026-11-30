using Highball.World;

namespace Highball.Sim;

/// The trains on a route, run at a fixed step (Step: 120 a second, whatever the frame rate), on its track (Railway). Plain code: no
/// drawing, no input; the host runs it (a single player's game is its own host). Drawn between their last two steps, as far as the
/// clock's gone into the next (Alpha), so they move smoothly at any frame rate.
public sealed class Simulation(TrackNetwork network)
{
    /// A step's length, seconds; how many a frame may catch up at most (so a long hitch doesn't make the next frame longer still).
    public const double Step = 1.0 / 120.0;
    private const int MostSteps = 16;

    public Railway Railway { get; } = new(network);
    public List<Train> Trains { get; } = [];
    private double _owed;
    private int _nextId = 1;

    /// A train made up of cars put on the track with its front at a place (its leg run the way it's to face); none if the track there
    /// isn't long enough for it.
    public Train? Place(List<TrainCar> cars, Leg leg, double along)
    {
        if (cars.Count == 0)
            return null;
        var length = Train.LengthOf(cars) + 2.0 * Train.Margin;
        if (TrackPath.Lay(Railway, leg, along, length) is not { } path)
            return null;
        var train = new Train(_nextId++, cars, path);
        Trains.Add(train);
        return train;
    }

    public void Remove(Train train) => Trains.Remove(train);

    /// A turnout thrown over to its other route, unless a train's on its points (they'd move under it); whether it was.
    public bool Throw(int junction)
    {
        if (!Railway.Network.Junctions.TryGetValue(junction, out var j))
            return false;
        var under = j.Points.Where(Railway.Network.Nodes.ContainsKey).SelectMany(id => Railway.Network.Nodes[id].Segments).ToHashSet();
        if (Trains.Any(t => t.Path.Legs.Any(l => under.Contains(l.Segment))))
            return false;
        Railway.Throw(j, 1 - Railway.SetOf(j));
        return true;
    }

    /// How far the clock's gone into the next step, 0 to 1.
    public double Alpha => Math.Clamp(_owed / Step, 0.0, 1.0);

    /// Runs on for as many whole steps as the time passed owes it.
    public void Advance(double seconds)
    {
        _owed = Math.Min(_owed + seconds, Step * MostSteps);
        while (_owed >= Step)
        {
            _owed -= Step;
            foreach (var train in Trains)
                train.Step(Step, Railway);
        }
    }

    /// The tiles under the trains, for the track round them to be kept read in.
    public HashSet<Tile> Tiles() => [.. Trains.SelectMany(t => t.Path.Legs).Select(l => l.Segment.Tile)];
}
