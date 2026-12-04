namespace Highball.Sim;

/// A car as it's asked for: its vehicle's id, its livery, whether it's turned round, how full it is (0 to 1), and what's written on
/// it (an engine's road number, empty for its livery's own; its destination).
public readonly record struct CarSpec(string Vehicle, int Livery, bool Reversed, double Lading, string RoadNumber, string Destination)
{
    public static CarSpec Of(TrainCar car) => new(car.Def.Id, car.LiveryIndex, car.Reversed, car.Lading, car.RoadNumber, car.Destination);

    /// The car it asks for, if there's such a vehicle.
    public TrainCar? Make() => VehicleLibrary.Find(Vehicle) is { } def
        ? new TrainCar(def)
        {
            LiveryIndex = Math.Clamp(Livery, 0, def.Liveries.Count - 1), Reversed = Reversed,
            Lading = def.Loads && double.IsFinite(Lading) ? Math.Clamp(Lading, 0.0, 1.0) : 0.0, RoadNumber = RoadNumber, Destination = Destination,
        }
        : null;
}

/// What a player asks of the trains (Simulation.Apply), the same whether it's the host's own or a joined player's, sent to the host:
/// a train's controls set (its driver's), its handbrakes set or let off, a car's load changed, the engine it's driven from chosen, its
/// symbol or a car's road number or destination written, one of
/// its engines' switches thrown or its engine started or shut down (Car AllEngines: every engine's, a start-up starting them a little
/// apart), its distributed power worked (each its driver's), a train put on the track (the player's own: its front on a segment, run the way given, so far along it), a
/// turnout thrown (anyone's); control taken or let go of, others let work the player's trains, a train taken off.
public abstract record Command;

public sealed record ControlsCommand(int Train, int Reverser, int Notch, double Dynamic, double Automatic, bool Emergency, double Independent,
    bool Sand, Headlight Front, Headlight Rear, bool Ditch, bool Bail, bool Horn, bool Bell) : Command;

/// A car's handbrake set or let off (Car AllCars: every car's).
public sealed record HandbrakesCommand(int Train, int Car, bool On) : Command
{
    public const int AllCars = -1;
}

/// A car's retainer set (Car AllCars: every car's; an engine has none).
public sealed record RetainersCommand(int Train, int Car, Retainer Retainer) : Command
{
    public const int AllCars = -1;
}

/// How full a car is (0 empty to 1 loaded; a car that carries a load).
public sealed record LadingCommand(int Train, int Car, double Lading) : Command;

/// The engine the train's driven from (one with power).
public sealed record LeadCommand(int Train, int Car) : Command;

/// What's written on a train (its symbol: Car not read) or a car (its road number, its destination).
public sealed record TagCommand(int Train, int Car, Tag Tag, string Text) : Command
{
    /// The longest a tag may be.
    public const int Longest = 16;
}

public enum Tag : byte { Symbol, RoadNumber, Destination, Horn, Bell }

public sealed record LocoCommand(int Train, int Car, LocoAction Action) : Command
{
    public const int AllEngines = -1;
}

/// A train's distributed power worked (its driver's): a remote (by its place among them) set up or not, every remote linked or unlinked,
/// the mode, the remotes' own notch (DistributedPower.Do).
public sealed record DpCommand(int Train, DpAction Action, int Remote, int Value) : Command;

public sealed record PlaceCommand(IReadOnlyList<CarSpec> Cars, int Segment, bool Forward, double Along, string Symbol = "") : Command;

public sealed record ThrowCommand(int Junction) : Command;

/// Control of a train taken (Take: one nobody's driving, that the player may work, letting go of any they drive) or let go of.
public sealed record ControlCommand(int Train, bool Take) : Command;

/// Whether the player lets others work their trains (their setting).
public sealed record PermitCommand(bool Allow) : Command;

/// A train taken off the track (its owner's).
public sealed record RemoveCommand(int Train) : Command;

/// A car's angle cock set: the one at its end towards its train's rear (Rear) or front.
public sealed record CockCommand(int Train, int Car, bool Rear, AngleCock Cock) : Command;

/// A coupling's air hose (between car Coupling and the next) joined (its cars close enough) or parted.
public sealed record HoseCommand(int Train, int Coupling, bool Joined) : Command;

/// A coupling's pin lifted (not while it's pulling): its knuckles let go, for its cars to be drawn apart (the train split once they
/// are: Simulation.Split).
public sealed record UncoupleCommand(int Train, int Coupling) : Command;
