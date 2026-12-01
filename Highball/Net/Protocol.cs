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
///   Snapshot     host -> players   the trains moving (every QuietEvery snapshots, every train) where they are and what they're doing,
///                                  every turnout thrown and every grade crossing working (Snapshots), SnapshotEvery
///   Ping         player -> host -> player   the player's clock, sent back as it came: how long a message takes there and back
public enum Message : byte { Hello, Welcome, Refused, Command, TrainPlaced, TrainRemoved, Snapshot, Ping }

/// The game's messages: commands, trains put on and taken off the track, and the host's snapshots written and read.
public static class Protocol
{
    /// Changed whenever a message changes, so a player and a host of different builds don't misread each other.
    public const int Version = 5;

    /// Every how many snapshots a train that's standing is sent (a moving one's in every one).
    public const int QuietEvery = 10;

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

    /// The host's snapshot: every turnout a train or a player has thrown (its junction, its route), then the trains moving (every, given
    /// every): each its id, the legs under it (each its segment, the tile it's filed in and the way it's run), how far along the first
    /// its rear is and the last its front, how far its front's gone (Train.Odometer), its controls, how many cars it has, each coupling's
    /// stretch, and each car's speed, its engine's loads, its brake pipe and cylinder, how far its handbrake's taken up and whether it's
    /// set (all a joined player's copy needs to run it on: Train.Take); then every grade crossing working or with its gates not yet up
    /// (its id, whether it's on, how far down its gates are).
    public static void WriteSnapshot(MessageWriter w, Simulation simulation, bool every)
    {
        w.Begin(Message.Snapshot);
        var thrown = simulation.Railway.Thrown.ToList();
        w.I32(thrown.Count);
        foreach (var (junction, set) in thrown)
            w.I32(junction).U8((byte)set);
        var sent = simulation.Trains.Where(t => every || t.Velocity.Any(v => v != 0.0)).ToList();
        w.I32(sent.Count);
        foreach (var train in sent)
        {
            w.I32(train.Id).I32(train.Path.Legs.Count);
            foreach (var leg in train.Path.Legs)
                w.I32(leg.Segment.Id).I32(leg.Segment.Tile.I).I32(leg.Segment.Tile.J).Bool(leg.Forward);
            w.F64(train.Path.Rear).F64(train.Path.Front).F64(train.Odometer);
            var c = train.Controls;
            w.U8((byte)(c.Reverser + 1)).U8((byte)c.Notch).U8(Share(c.Dynamic)).U8(Share(c.Automatic)).Bool(c.Emergency).U8(Share(c.Independent))
                .U8((byte)c.Front).U8((byte)c.Rear).Bool(c.Ditch);
            w.I32(train.Cars.Count);
            foreach (var x in train.Extension)
                w.F32((float)x);
            for (var i = 0; i < train.Cars.Count; i++)
            {
                var car = train.Cars[i];
                w.F32((float)train.Velocity[i]).U8((byte)Math.Round(Math.Clamp(car.Load, -1.0, 1.0) * 127.0 + 128.0)).U8(Share(car.DynamicLoad))
                    .U8(Psi(car.BrakePipe)).U8(Psi(car.Cylinder)).U8(Share(car.HandbrakeTaken)).Bool(car.Handbrake);
            }
        }

        var warnings = simulation.Crossings.Warnings;
        w.I32(warnings.Count);
        foreach (var (crossing, warning) in warnings)
            w.I32(crossing).Bool(warning.On).F32((float)warning.Gates);
    }

    /// A share (0 to 1) in a byte, and back.
    private static byte Share(double share) => (byte)Math.Round(Math.Clamp(share, 0.0, 1.0) * 255.0);

    private static double Share(byte b) => b / 255.0;

    /// A pressure (psi) in a byte, to half a pound, and back.
    private static byte Psi(double psi) => (byte)Math.Round(Math.Clamp(psi, 0.0, 127.5) * 2.0);

    private static double Psi(byte b) => b / 2.0;

    /// A host's snapshot taken into a joined player's copy (this player's, theirs to drive), as it was age seconds ago: its turnouts
    /// thrown, and each train it knows (TrainPlaced) put right as the host has it (Train.Take), if the track under it's read in (else
    /// its tiles wanted, and it's left running as it was, or not drawn yet). Trains it doesn't know yet are made from those placed but
    /// not yet seen (pending).
    public static void ReadSnapshot(ref MessageReader r, Simulation simulation, Dictionary<int, (int Owner, List<CarSpec> Cars)> pending, int player,
        double age)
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

            var (rear, front, odometer) = (r.F64(), r.F64(), r.F64());
            var controls = new TrainControls
            {
                Reverser = Math.Clamp(r.U8() - 1, -1, 1), Notch = Math.Clamp((int)r.U8(), 0, TrainControls.Notches), Dynamic = Share(r.U8()),
                Automatic = Share(r.U8()), Emergency = r.Bool(), Independent = Share(r.U8()), Front = Lit(r.U8()), Rear = Lit(r.U8()), Ditch = r.Bool(),
            };

            // (Read whether or not there's a train to take it in, so the next train's read from its own place.)
            var carCount = Math.Clamp(r.I32(), 0, 1000);
            var extension = new double[Math.Max(carCount - 1, 0)];
            for (var c = 0; c < extension.Length; c++)
                extension[c] = r.F32();
            var (velocity, handbrakes) = (new double[carCount], new bool[carCount]);
            var cars = new (double, double, double, double, double)[carCount];
            for (var c = 0; c < carCount; c++)
            {
                velocity[c] = r.F32();
                cars[c] = ((r.U8() - 128.0) / 127.0, Share(r.U8()), Psi(r.U8()), Psi(r.U8()), Share(r.U8()));
                handbrakes[c] = r.Bool();
            }

            if (!whole || legs.Count == 0)
                continue;
            var train = simulation.Trains.FirstOrDefault(t => t.Id == id);
            if (train is null && pending.Remove(id, out var made))
            {
                var madeCars = made.Cars.Select(c => c.Make()).OfType<TrainCar>().ToList();
                if (madeCars.Count == made.Cars.Count)
                    simulation.Add(train = new Train(id, made.Owner, madeCars, TrackPath.Of(railway, legs, rear, front)));
            }

            if (train is not null && train.Cars.Count == carCount)
                train.Take(new TrainState(TrackPath.Of(railway, legs, rear, front), odometer, controls, handbrakes, velocity, extension, cars),
                    train.Owner == player, age, railway);
        }

        var told = new List<(int, bool, double)>();
        var crossings = Math.Clamp(r.I32(), 0, 100000);
        for (var k = 0; k < crossings; k++)
            told.Add((r.I32(), r.Bool(), r.F32()));
        simulation.Crossings.Take(told);
    }

    private static Headlight Lit(byte b) => Enum.IsDefined((Headlight)b) ? (Headlight)b : Headlight.Off;
}
