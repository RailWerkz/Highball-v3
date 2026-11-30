using Highball.Sim;
using Highball.World;

namespace Highball.Net;

/// What a message is (its first byte, past RakNet's own).
///
///   Hello        player -> host    the protocol it speaks
///   Welcome      host -> player    its player number, the route's name and its fingerprint (RouteFingerprint)
///   Refused      host -> player    why a command of theirs couldn't be carried out (a train that wouldn't fit), or they can't join
///   Command      player -> host    a Command (Simulation.Apply): controls, handbrakes, putting a train on the track, throwing a turnout
///   TrainPlaced  host -> players   a train put on the track: its id, its owner and its cars
///   TrainRemoved host -> players   a train taken off it
///   Snapshot     host -> players   every train where it is and what it's doing, and every turnout thrown (Snapshots), SnapshotEvery
public enum Message : byte { Hello, Welcome, Refused, Command, TrainPlaced, TrainRemoved, Snapshot }

/// The game's messages: commands, trains put on and taken off the track, and the host's snapshots written and read.
public static class Protocol
{
    /// Changed whenever a message changes, so a player and a host of different builds don't misread each other.
    public const int Version = 4;

    public const int DefaultPort = 27960;

    /// How many players a host takes, itself apart.
    public const int Players = 16;

    private enum CommandKind : byte { Controls, Handbrakes, Place, Throw }

    public static void Write(MessageWriter w, Command command)
    {
        w.Begin(Message.Command);
        switch (command)
        {
            case ControlsCommand c:
                w.U8((byte)CommandKind.Controls).I32(c.Train).I32(c.Reverser).I32(c.Notch).F32((float)c.Dynamic).F32((float)c.Automatic).Bool(c.Emergency)
                    .F32((float)c.Independent).U8((byte)c.Front).U8((byte)c.Rear).Bool(c.Ditch);
                break;
            case HandbrakesCommand h:
                w.U8((byte)CommandKind.Handbrakes).I32(h.Train).Bool(h.On);
                break;
            case PlaceCommand p:
                w.U8((byte)CommandKind.Place).I32(p.Segment).Bool(p.Forward).F64(p.Along);
                WriteCars(w, p.Cars);
                break;
            case ThrowCommand t:
                w.U8((byte)CommandKind.Throw).I32(t.Junction);
                break;
        }
    }

    public static Command? ReadCommand(ref MessageReader r) => (CommandKind)r.U8() switch
    {
        CommandKind.Controls => new ControlsCommand(r.I32(), r.I32(), r.I32(), r.F32(), r.F32(), r.Bool(), r.F32(), (Headlight)r.U8(), (Headlight)r.U8(), r.Bool()),
        CommandKind.Handbrakes => new HandbrakesCommand(r.I32(), r.Bool()),
        CommandKind.Place => ReadPlace(ref r),
        CommandKind.Throw => new ThrowCommand(r.I32()),
        _ => null,
    };

    private static PlaceCommand ReadPlace(ref MessageReader r)
    {
        var (segment, forward, along) = (r.I32(), r.Bool(), r.F64());
        return new PlaceCommand(ReadCars(ref r), segment, forward, along);
    }

    private static void WriteCars(MessageWriter w, IReadOnlyList<CarSpec> cars)
    {
        w.I32(cars.Count);
        foreach (var c in cars)
            w.Str(c.Vehicle).I32(c.Livery).Bool(c.Flipped).Bool(c.Loaded);
    }

    private static List<CarSpec> ReadCars(ref MessageReader r)
    {
        var count = Math.Clamp(r.I32(), 0, 1000);
        var cars = new List<CarSpec>(count);
        for (var k = 0; k < count; k++)
            cars.Add(new CarSpec(r.Str(), r.I32(), r.Bool(), r.Bool()));
        return cars;
    }

    /// A train put on the track, as its players are told: its id, owner and cars.
    public static void WritePlaced(MessageWriter w, Train train)
    {
        w.Begin(Message.TrainPlaced).I32(train.Id).I32(train.Owner);
        WriteCars(w, [.. train.Cars.Select(CarSpec.Of)]);
    }

    public static (int Id, int Owner, List<CarSpec> Cars) ReadPlaced(ref MessageReader r) => (r.I32(), r.I32(), ReadCars(ref r));

    /// The host's snapshot: every turnout a train or a player has thrown (its junction, its route), then every train: its id, the legs
    /// under it (each its segment, the tile it's filed in and the way it's run), how far along the first its rear is and the last its
    /// front, its speed, its engines' pull and dynamic braking, its lights, its throttle's notch and dynamic brake (what its engines' exhaust
    /// shows), how many cars it has, each coupling's slack, and each car's roll, handbrake and load (an engine's), and the lead's brake pipe
    /// and cylinder (what the driving HUD shows); then every grade crossing working or with its gates not yet up (its id, whether it's on,
    /// how far down its gates are).
    public static void WriteSnapshot(MessageWriter w, Simulation simulation)
    {
        w.Begin(Message.Snapshot);
        var thrown = simulation.Railway.Thrown.ToList();
        w.I32(thrown.Count);
        foreach (var (junction, set) in thrown)
            w.I32(junction).U8((byte)set);
        w.I32(simulation.Trains.Count);
        foreach (var train in simulation.Trains)
        {
            w.I32(train.Id).I32(train.Path.Legs.Count);
            foreach (var leg in train.Path.Legs)
                w.I32(leg.Segment.Id).I32(leg.Segment.Tile.I).I32(leg.Segment.Tile.J).Bool(leg.Forward);
            w.F64(train.Path.Rear).F64(train.Path.Front).F32((float)train.Speed).F32((float)train.Traction).F32((float)train.Dynamic);
            w.U8((byte)train.Controls.Front).U8((byte)train.Controls.Rear).Bool(train.Controls.Ditch);
            w.U8((byte)train.Controls.Notch).F32((float)train.Controls.Dynamic);
            w.I32(train.Cars.Count);
            foreach (var x in train.Extension)
                w.F32((float)x);
            foreach (var car in train.Cars)
                w.F64(car.Rolled).Bool(car.Handbrake).U8((byte)Math.Round(Math.Clamp(car.Load, 0.0, 1.0) * 255.0));
            w.F32((float)train.Cars[0].BrakePipe).F32((float)train.Cars[0].Cylinder);
        }

        var warnings = simulation.Crossings.Warnings;
        w.I32(warnings.Count);
        foreach (var (crossing, warning) in warnings)
            w.I32(crossing).Bool(warning.On).F32((float)warning.Gates);
    }

    /// A host's snapshot taken into a joined player's copy: its turnouts thrown, and each train it knows (TrainPlaced) put where the host
    /// has it, if the track under it's read in (else its tiles wanted, and it's left as it was, or not drawn yet). Trains it doesn't
    /// know yet are made from those placed but not yet seen (pending).
    public static void ReadSnapshot(ref MessageReader r, Simulation simulation, Dictionary<int, (int Owner, List<CarSpec> Cars)> pending)
    {
        var railway = simulation.Railway;
        var thrown = Math.Clamp(r.I32(), 0, 100000);
        for (var k = 0; k < thrown; k++)
        {
            var (junction, set) = (r.I32(), r.U8());
            if (railway.Network.Junctions.TryGetValue(junction, out var j))
                railway.Throw(j, set);
        }

        simulation.Wanted.Clear();
        var count = Math.Clamp(r.I32(), 0, 10000);
        for (var k = 0; k < count; k++)
        {
            var id = r.I32();
            var legCount = Math.Clamp(r.I32(), 0, 10000);
            var legs = new List<Leg>(legCount);
            var whole = true;
            for (var l = 0; l < legCount; l++)
            {
                var (segment, tile, forward) = (r.I32(), new Tile(r.I32(), r.I32()), r.Bool());
                if (railway.Network.Segments.TryGetValue(segment, out var s))
                    legs.Add(new Leg(s, forward));
                else
                {
                    whole = false;
                    simulation.Wanted.Add(tile);
                }
            }

            var (rear, front, speed, traction, dynamic) = (r.F64(), r.F64(), r.F32(), r.F32(), r.F32());
            var (frontLight, rearLight, ditch) = ((Headlight)r.U8(), (Headlight)r.U8(), r.Bool());
            var (notch, dynamicSet) = (Math.Clamp((int)r.U8(), 0, TrainControls.Notches), Math.Clamp(r.F32(), 0f, 1f));
            var train = simulation.Trains.FirstOrDefault(t => t.Id == id);
            if (train is null && whole && legs.Count > 0 && pending.Remove(id, out var made))
            {
                var madeCars = made.Cars.Select(c => c.Make()).OfType<TrainCar>().ToList();
                if (madeCars.Count == made.Cars.Count)
                    simulation.Add(train = new Train(id, made.Owner, madeCars, TrackPath.Of(railway, legs, rear, front)));
            }

            // (Read whether or not there's a train to take it in, so the next train's read from its own place.)
            var cars = Math.Clamp(r.I32(), 0, 1000);
            var extensions = new double[Math.Max(cars - 1, 0)];
            for (var c = 0; c < extensions.Length; c++)
                extensions[c] = r.F32();
            var rolls = new (double Rolled, bool Handbrake, double Load)[cars];
            for (var c = 0; c < cars; c++)
                rolls[c] = (r.F64(), r.Bool(), r.U8() / 255.0);
            var (pipe, cylinder) = (r.F32(), r.F32());
            if (train is null || train.Cars.Count != cars)
                continue;
            if (whole && legs.Count > 0)
                train.Path = TrackPath.Of(railway, legs, rear, front);
            (train.Speed, train.Traction, train.Dynamic, train.LastMoved) = (speed, traction, dynamic, speed * Simulation.SnapshotEvery);
            (train.Controls.Front, train.Controls.Rear, train.Controls.Ditch) = (frontLight, rearLight, ditch);
            (train.Controls.Notch, train.Controls.Dynamic) = (notch, dynamicSet);
            extensions.CopyTo(train.Extension, 0);
            for (var c = 0; c < rolls.Length; c++)
                (train.Cars[c].Rolled, train.Cars[c].Handbrake, train.Cars[c].Load) = rolls[c];
            (train.Cars[0].BrakePipe, train.Cars[0].Cylinder) = (pipe, cylinder);
        }

        var told = new List<(int, bool, double)>();
        var crossings = Math.Clamp(r.I32(), 0, 100000);
        for (var k = 0; k < crossings; k++)
            told.Add((r.I32(), r.Bool(), r.F32()));
        simulation.Crossings.Take(told);
        simulation.Snapped();
    }
}
