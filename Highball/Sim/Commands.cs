namespace Highball.Sim;

/// A car as it's asked for: its vehicle's id, its livery, whether it's turned round, and whether it's loaded.
public readonly record struct CarSpec(string Vehicle, int Livery, bool Flipped, bool Loaded)
{
    public static CarSpec Of(TrainCar car) => new(car.Def.Id, car.LiveryIndex, car.Flipped, car.Loaded);

    /// The car it asks for, if there's such a vehicle.
    public TrainCar? Make() => VehicleLibrary.Find(Vehicle) is { } def
        ? new TrainCar(def) { LiveryIndex = Math.Clamp(Livery, 0, def.Liveries.Count - 1), Flipped = Flipped, Loaded = Loaded }
        : null;
}

/// What a player asks of the trains (Simulation.Apply), the same whether it's the host's own or a joined player's, sent to the host:
/// a train's controls set (its owner's), its handbrakes set or let off (its owner's), one of its engines' switches thrown or its
/// engine started or shut down (its owner's; Car AllEngines: every engine's, Start all starting them a little apart and putting each on
/// line once it runs), its distributed power worked (its owner's), a train put on the track (the player's own, in place of the one they had: its front on a segment, run the way
/// given, so far along it), a turnout thrown (anyone's).
public abstract record Command;

public sealed record ControlsCommand(int Train, int Reverser, int Notch, double Dynamic, double Automatic, bool Emergency, double Independent,
    bool Sand, Headlight Front, Headlight Rear, bool Ditch) : Command;

public sealed record HandbrakesCommand(int Train, bool On) : Command;

public sealed record LocoCommand(int Train, int Car, LocoAction Action) : Command
{
    public const int AllEngines = -1;
}

/// A train's distributed power worked (its owner's): a remote (by its place among them) set up or not, every remote linked or unlinked,
/// the mode, the remotes' own notch (DistributedPower.Do).
public sealed record DpCommand(int Train, DpAction Action, int Remote, int Value) : Command;

public sealed record PlaceCommand(IReadOnlyList<CarSpec> Cars, int Segment, bool Forward, double Along) : Command;

public sealed record ThrowCommand(int Junction) : Command;
