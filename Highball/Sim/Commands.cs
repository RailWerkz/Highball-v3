using Highball.World;

namespace Highball.Sim;

/// A car as it's asked for: its vehicle's id, its livery, whether it's turned round, how full it is (0 to 1), and what's written on
/// it (an engine's road number, empty for its livery's own; its destination), what's hung on its couplers (TrainCar.Devices), and what
/// it carries (TrainCar.Commodity).
public readonly record struct CarSpec(string Vehicle, int Livery, bool Reversed, double Lading, string RoadNumber, string Destination, byte Devices = 0,
    string Commodity = "")
{
    public static CarSpec Of(TrainCar car) => new(car.Def.Id, car.LiveryIndex, car.Reversed, car.Lading, car.RoadNumber, car.Destination, car.Devices, car.Commodity);

    /// The car it asks for, if there's such a vehicle.
    public TrainCar? Make() => VehicleLibrary.Find(Vehicle) is { } def
        ? new TrainCar(def)
        {
            LiveryIndex = Math.Clamp(Livery, 0, def.Liveries.Count - 1), Reversed = Reversed,
            Lading = def.Loads && double.IsFinite(Lading) ? Math.Clamp(Lading, 0.0, 1.0) : 0.0, RoadNumber = RoadNumber, Destination = Destination, Devices = Devices,
            Commodity = Commodity ?? "",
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
    bool Sand, Headlight Front, Headlight Rear, bool Ditch, bool Bail, bool Horn, bool Bell, bool LeadSand,
    bool DitchFlash = false, bool Crossing = false) : Command;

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

/// A car's bleed rod pulled (On), its reservoirs and brake cylinder let out till they're empty, or let go (an engine has none).
public sealed record BleedCommand(int Train, int Car, bool On) : Command;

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

/// One of an engine's own switches set to a position by hand in its cab (LocoSwitch).
public sealed record SwitchCommand(int Train, int Car, LocoSwitch Switch, int Position) : Command;

/// A train's distributed power worked (its driver's): a remote (by its place among them) set up or not, every remote linked or unlinked,
/// the mode, the remotes' own notch (DistributedPower.Do).
public sealed record DpCommand(int Train, DpAction Action, int Remote, int Value) : Command;

/// A train made up put on the track (its cars, where its front goes and the way it faces, its symbol): hot (its engines running, its air
/// charged) or cold (cold and dark, no air).
public sealed record PlaceCommand(IReadOnlyList<CarSpec> Cars, int Segment, bool Forward, double Along, string Symbol = "", bool Hot = false, Standing? At = null) : Command;

/// Where a saved train stands (SavedTrain), for PlaceCommand: the track it covers, rear first (its front so far along the last, as the
/// command has it), how far along the first its rear is, and where its front is and the way it faces (the route's metres, x east, z
/// south), for when that track's been made again since. Not put on over another train.
public sealed record Standing(WorldLeg[] Legs, double Rear, double X, double Z, double WayX, double WayZ);

/// A turnout thrown: by the dispatcher, or on the spot by a crew (Crew: Interlocking.CrewLocked). Near: as RouteCommand's.
public sealed record ThrowCommand(int Junction, Tile? Near = null, bool Crew = false) : Command;

/// A control point's turnout given to the crew to throw on the spot, or taken back (Interlocking.Unlock). Near: as RouteCommand's.
public sealed record LocalCommand(int Junction, bool On, Tile? Near = null) : Command;

/// Track and time (Interlocking.GiveTime, EndTime): given to a train (Id -1), changed (its Id), or, no Segments, reported clear.
public sealed record TrackTimeCommand(int Id, int Train, string Name, string Limits, int[] Segments, double Seconds) : Command;

/// A track warrant issued (Interlocking.GiveWarrant): to a train, from a location to a location (the line data's), on a track (its
/// number; empty, the main's own), to proceed or work between, joint with a train (-1: none).
public sealed record WarrantCommand(int Train, int From, int To, string Track, WarrantWork Work, int Joint) : Command;

/// A train sent out as an outbound schedule entry (its id: Scheduler.Depart): its symbol written, its AI crew ordered on its way.
public sealed record OutboundCommand(int Train, int Entry) : Command;

/// A track warrant reported clear by its train's crew (Interlocking.ClearWarrant).
public sealed record WarrantClearCommand(int Id) : Command;

/// The dispatcher's order over a stretch of track (Interlocking.GiveOrder, EndOrder): made, or, no Segments, the one with its Id taken off.
public sealed record OrderCommand(int Id, OrderKind Kind, int Mph, string Name, string Limits, int[] Segments) : Command;

/// A train's PTC as it is now, told by its driver (Interlocking.Report).
public sealed record PtcCommand(int Train, TrainPtc Ptc) : Command;

/// A train's crew let do something with its PTC by the dispatcher (Interlocking.LetPtc).
public sealed record PtcPermitCommand(int Train, PtcPermit Permit) : Command;

/// Control of a train taken (Take: one nobody's driving, that the player may work, letting go of any they drive) or let go of.
public sealed record ControlCommand(int Train, bool Take) : Command;

/// An order to a train's AI crew (CrewOrder), the train standing.
public sealed record CrewOrderCommand(int Train, CrewOrder Order) : Command;

/// Whether the player lets others work their trains (their setting).
public sealed record PermitCommand(bool Allow) : Command;

/// A train taken off the track (its owner's).
public sealed record RemoveCommand(int Train) : Command;

/// A car's angle cock set: the one at its end towards its train's rear (Rear) or front.
public sealed record CockCommand(int Train, int Car, bool Rear, AngleCock Cock) : Command;

/// What's hung on a train's last coupler (its rear's): an EOT, a flag, or nothing.
public sealed record EndDeviceCommand(int Train, EndDevice Device) : Command;

/// A coupling's air hose (between car Coupling and the next) joined (its cars close enough) or parted.
public sealed record HoseCommand(int Train, int Coupling, bool Joined) : Command;

/// A coupling's pin lifted (not while it's pulling): its knuckles let go, for its cars to be drawn apart (the train split once they
/// are: Simulation.Split).
public sealed record UncoupleCommand(int Train, int Coupling) : Command;

/// A coupling's broken knuckle replaced (a new one fitted, as a crew carries): the train stood still.
public sealed record KnuckleCommand(int Train, int Coupling) : Command;

/// A car's knuckle at its end towards its train's rear (or front) swung open or shut by hand (not coupled there): the train stood still.
public sealed record KnuckleOpenCommand(int Train, int Car, bool Rear, bool Open) : Command;

/// A control point's signal set by the dispatcher (anyone): to fleet (for so many Trains, 0 every one), to clear once, held at stop, or called on (Interlocking.Set). Near:
/// as RouteCommand's.
public sealed record SignalCommand(int Signal, SignalControl Control, Tile? Near = null, int Trains = 0) : Command;

/// A route asked for, as a dispatcher's entrance–exit (Interlocking.Route): from a control point's signal to a place, the signal at its
/// far end (ToSignal) or a track (ToSegment: a siding's, a dead end's), its switches lined and the signal cleared (to fleet, or once).
/// Near: the tile the signal's in, read in first where it isn't (the board's, asking for a control point out of sight).
public sealed record RouteCommand(int Signal, int ToSignal, int ToSegment, SignalControl Control, Tile? Near = null) : Command;

/// A circuit (any of its segments: Segment), a switch (Junction) or a control point's signal (Signal) blocked so nothing's routed over it (work, a broken rail), or let be
/// again (Interlocking.Block). Near: as RouteCommand's.
public sealed record BlockCommand(int Segment, int Junction, bool On, Tile? Near = null, int Signal = -1) : Command;

/// A train's sheet (and its symbol) written by the dispatcher (Interlocking.Write).
public sealed record TrainSheetCommand(int Train, string Symbol, TrainSheet Sheet) : Command;

/// What the dispatcher orders of a train: stopped where it is, kept stopped, let go on again, or let go of by its driver.
public enum TrainOrder : byte { Stop, Hold, Release, Relinquish }

public sealed record TrainOrderCommand(int Train, TrainOrder Order) : Command;

/// A block's notes written (Interlocking.WriteNotes).
public sealed record BlockNotesCommand(BlockedKind Kind, int Id, string Notes) : Command;

/// What's done with a wreck: one of its cars put back on the track, the whole of it cleared away, or the track it tore up mended.
public enum WreckAction : byte
{
    Rerail,
    Clear,
    Repair,
}

/// A wreck seen to (its car, its site: WreckAction); a car put back, where on the track its front goes (as PlaceCommand's: its segment,
/// which way, and metres along it that way).
public sealed record WreckCommand(int Wreck, int Site, WreckAction Action, int Segment = -1, bool Forward = true, double Along = 0.0) : Command;
