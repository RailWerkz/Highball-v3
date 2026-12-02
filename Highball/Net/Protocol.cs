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
///   Tags         host -> players   a train's symbol and its cars' road numbers and destinations, when they change (and to a player let in)
public enum Message : byte { Hello, Welcome, Refused, Command, TrainPlaced, TrainRemoved, Snapshot, Ping, Tags }

/// The game's messages: commands, trains put on and taken off the track, and the host's snapshots written and read.
public static class Protocol
{
    /// Changed whenever a message changes, so a player and a host of different builds don't misread each other.
    public const int Version = 10;

    /// Every how many snapshots a train that's standing is sent (a moving one's in every one).
    public const int QuietEvery = 10;

    public const int DefaultPort = 27960;

    /// How many players a host takes, itself apart.
    public const int Players = 16;

    private enum CommandKind : byte { Controls, Handbrakes, Place, Throw, Loco, Dp, Lading, Lead, Tag }

    public static void Write(MessageWriter w, Command command)
    {
        w.Begin(Message.Command);
        switch (command)
        {
            case ControlsCommand c:
                w.U8((byte)CommandKind.Controls).I32(c.Train).I32(c.Reverser).I32(c.Notch).F32((float)c.Dynamic).F32((float)c.Automatic).Bool(c.Emergency)
                    .F32((float)c.Independent).Bool(c.Sand).U8((byte)c.Front).U8((byte)c.Rear).Bool(c.Ditch);
                break;
            case HandbrakesCommand h:
                w.U8((byte)CommandKind.Handbrakes).I32(h.Train).I32(h.Car).Bool(h.On);
                break;
            case LadingCommand d:
                w.U8((byte)CommandKind.Lading).I32(d.Train).I32(d.Car).F32((float)d.Lading);
                break;
            case LeadCommand e:
                w.U8((byte)CommandKind.Lead).I32(e.Train).I32(e.Car);
                break;
            case TagCommand g:
                w.U8((byte)CommandKind.Tag).I32(g.Train).I32(g.Car).U8((byte)g.Tag).Str(g.Text);
                break;
            case LocoCommand l:
                w.U8((byte)CommandKind.Loco).I32(l.Train).I32(l.Car).U8((byte)l.Action);
                break;
            case DpCommand d:
                w.U8((byte)CommandKind.Dp).I32(d.Train).U8((byte)d.Action).I32(d.Remote).I32(d.Value);
                break;
            case PlaceCommand p:
                w.U8((byte)CommandKind.Place).I32(p.Segment).Bool(p.Forward).F64(p.Along).Str(p.Symbol);
                WriteCars(w, p.Cars);
                break;
            case ThrowCommand t:
                w.U8((byte)CommandKind.Throw).I32(t.Junction);
                break;
        }
    }

    public static Command? ReadCommand(ref MessageReader r) => (CommandKind)r.U8() switch
    {
        CommandKind.Controls => new ControlsCommand(r.I32(), r.I32(), r.I32(), r.F32(), r.F32(), r.Bool(), r.F32(), r.Bool(), (Headlight)r.U8(), (Headlight)r.U8(),
            r.Bool()),
        CommandKind.Handbrakes => new HandbrakesCommand(r.I32(), r.I32(), r.Bool()),
        CommandKind.Lading => new LadingCommand(r.I32(), r.I32(), r.F32()),
        CommandKind.Lead => new LeadCommand(r.I32(), r.I32()),
        CommandKind.Tag => new TagCommand(r.I32(), r.I32(), (Tag)r.U8(), r.Str()),
        CommandKind.Loco => new LocoCommand(r.I32(), r.I32(), (LocoAction)r.U8()),
        CommandKind.Dp => new DpCommand(r.I32(), (DpAction)r.U8(), r.I32(), r.I32()),
        CommandKind.Place => ReadPlace(ref r),
        CommandKind.Throw => new ThrowCommand(r.I32()),
        _ => null,
    };

    private static PlaceCommand ReadPlace(ref MessageReader r)
    {
        var (segment, forward, along, symbol) = (r.I32(), r.Bool(), r.F64(), r.Str());
        return new PlaceCommand(ReadCars(ref r), segment, forward, along, symbol);
    }

    private static void WriteCars(MessageWriter w, IReadOnlyList<CarSpec> cars)
    {
        w.I32(cars.Count);
        foreach (var c in cars)
            w.Str(c.Vehicle).I32(c.Livery).Bool(c.Reversed).F64(c.Lading).Str(c.RoadNumber).Str(c.Destination);
    }

    private static List<CarSpec> ReadCars(ref MessageReader r)
    {
        var count = Math.Clamp(r.I32(), 0, 1000);
        var cars = new List<CarSpec>(count);
        for (var k = 0; k < count; k++)
            cars.Add(new CarSpec(r.Str(), r.I32(), r.Bool(), r.F64(), r.Str(), r.Str()));
        return cars;
    }

    /// A train put on the track, as its players are told: its id, owner and cars.
    public static void WritePlaced(MessageWriter w, Train train)
    {
        w.Begin(Message.TrainPlaced).I32(train.Id).I32(train.Owner);
        WriteCars(w, [.. train.Cars.Select(CarSpec.Of)]);
    }

    public static (int Id, int Owner, List<CarSpec> Cars) ReadPlaced(ref MessageReader r) => (r.I32(), r.I32(), ReadCars(ref r));

    /// A train's tags, as its players are told: its id, its symbol, and each car's road number and destination.
    public static void WriteTags(MessageWriter w, Train train)
    {
        var tags = train.Tags;
        w.Begin(Message.Tags).I32(train.Id).Str(tags.Symbol).I32(tags.Numbers.Length);
        for (var k = 0; k < tags.Numbers.Length; k++)
            w.Str(tags.Numbers[k]).Str(tags.Destinations[k]);
    }

    public static (int Id, TrainTags Tags) ReadTags(ref MessageReader r)
    {
        var (id, symbol, count) = (r.I32(), r.Str(), Math.Clamp(r.I32(), 0, 1000));
        var (numbers, destinations) = (new string[count], new string[count]);
        for (var k = 0; k < count; k++)
            (numbers[k], destinations[k]) = (r.Str(), r.Str());
        return (id, new TrainTags(symbol, numbers, destinations));
    }

    /// The host's snapshot: every turnout a train or a player has thrown (its junction, its route), then the trains moving (every, given
    /// every): each its id, the legs under it (each its segment, the tile it's filed in and the way it's run), how far along the first
    /// its rear is and the last its front, how far its front's gone (Train.Odometer), its controls, the engine it's driven from, how many
    /// cars it has, each coupling's stretch, and each car's speed, its engine's loads, its brake pipe and cylinder, how far its
    /// handbrake's taken up and whether it's set, how full it is, and an engine's systems (ReadLoco), and its distributed power (ReadDp) (all a joined player's copy needs to run it on:
    /// Train.Take); then every grade crossing
    /// working or with its gates not yet up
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
                .Bool(c.Sand).U8((byte)c.Front).U8((byte)c.Rear).Bool(c.Ditch);
            w.I32(train.LeadUnit).I32(train.Cars.Count);
            foreach (var x in train.Extension)
                w.F32((float)x);
            for (var i = 0; i < train.Cars.Count; i++)
            {
                var car = train.Cars[i];
                w.F32((float)train.Velocity[i]).U8((byte)Math.Round(Math.Clamp(car.Load, -1.0, 1.0) * 127.0 + 128.0)).U8(Share(car.DynamicLoad))
                    .U8(Psi(car.BrakePipe)).U8(Psi(car.Cylinder)).U8(Share(car.HandbrakeTaken)).Bool(car.Handbrake).U8(Share(car.Lading))
                    .Bool(car.Systems is not null);
                if (car.Systems?.Save() is { } s)
                    w.U8((byte)((s.Battery ? 1 : 0) | (s.Control ? 2 : 0) | (s.FuelPump ? 4 : 0) | (s.Lights ? 8 : 0) | (s.OnLine ? 16 : 0) | (s.Sanding ? 32 : 0)
                            | (s.Slipping ? 64 : 0)))
                        .U8((byte)s.State).U8(Quarters(s.StateLeft)).U8(Quarters(s.Booted)).U8(Share(s.Revs)).U8(Share(s.Charge)).F32((float)s.Sand)
                        .U8(Share(s.SlipControl)).U8(Share(s.WheelSlip)).U8((byte)s.Notice);
            }

            var dp = train.Dp.Save();
            w.U8((byte)dp.Mode).U8((byte)dp.RemoteNotch).U8((byte)dp.RemoteDynamic).U8((byte)dp.Remotes.Length);
            foreach (var r in dp.Remotes)
            {
                w.U8((byte)r.Link).Bool(r.Failed).F32((float)r.Distance).U8((byte)r.Sight).U8(Share(r.Signal)).F32((float)r.RoundTrip)
                    .U8(Quarters(r.Quiet)).U8(Quarters(r.Unheard)).Bool(r.CommLost);
                WritePower(w, r.Applied);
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

    /// Seconds in a byte, to a quarter (up to a minute or so), and back.
    private static byte Quarters(double seconds) => (byte)Math.Round(Math.Clamp(seconds, 0.0, 63.75) * 4.0);

    private static double Quarters(byte b) => b / 4.0;

    /// What a DP remote's doing, as a snapshot carries it, and back.
    private static void WritePower(MessageWriter w, PowerCommand p) =>
        w.U8((byte)(p.Reverser + 1)).U8((byte)p.Notch).U8(Share(p.Dynamic)).Bool(p.Sand).U8(Psi(p.BrakePipe)).Bool(p.Emergency);

    private static PowerCommand ReadPower(ref MessageReader r) =>
        new(Math.Clamp(r.U8() - 1, -1, 1), Math.Clamp((int)r.U8(), 0, TrainControls.Notches), Share(r.U8()), r.Bool(), Psi(r.U8()), r.Bool());

    /// A train's distributed power as a snapshot carries it.
    private static DpState ReadDp(ref MessageReader r)
    {
        var (mode, notch, dynamic, count) = ((DpMode)r.U8(), (int)r.U8(), (int)r.U8(), (int)r.U8());
        var remotes = new RemoteState[count];
        for (var k = 0; k < count; k++)
        {
            var (link, failed, distance, sight, signal, roundTrip, quiet, unheard, lost) =
                ((DpLink)r.U8(), r.Bool(), (double)r.F32(), (Sight)r.U8(), Share(r.U8()), (double)r.F32(), Quarters(r.U8()), Quarters(r.U8()), r.Bool());
            remotes[k] = new RemoteState(Enum.IsDefined(link) ? link : DpLink.NotSetUp, failed, double.IsFinite(distance) ? distance : 0.0,
                Enum.IsDefined(sight) ? sight : Sight.Blocked, signal, double.IsFinite(roundTrip) ? roundTrip : 0.0, ReadPower(ref r), quiet, unheard, lost);
        }

        return new DpState(Enum.IsDefined(mode) ? mode : DpMode.Synchronous, notch, dynamic, remotes);
    }

    /// A locomotive's systems as a snapshot carries them (after their switches, a byte of flags).
    private static LocoState ReadLoco(ref MessageReader r)
    {
        var flags = r.U8();
        var state = (EngineState)r.U8();
        var (left, booted, revs, charge, sand, cut, slip) = (Quarters(r.U8()), Quarters(r.U8()), Share(r.U8()), Share(r.U8()), (double)r.F32(), Share(r.U8()),
            Share(r.U8()));
        var notice = (LocoNotice)r.U8();
        return new LocoState((flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0, (flags & 8) != 0, (flags & 16) != 0, charge, booted,
            Enum.IsDefined(state) ? state : EngineState.Stopped, left, revs, double.IsFinite(sand) ? Math.Max(sand, 0.0) : 0.0, (flags & 32) != 0, (flags & 64) != 0,
            Math.Max(cut, 0.2), slip, Enum.IsDefined(notice) ? notice : LocoNotice.None);
    }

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
                Automatic = Share(r.U8()), Emergency = r.Bool(), Independent = Share(r.U8()), Sand = r.Bool(), Front = Lit(r.U8()), Rear = Lit(r.U8()),
                Ditch = r.Bool(),
            };

            // (Read whether or not there's a train to take it in, so the next train's read from its own place.)
            var (lead, carCount) = (r.I32(), Math.Clamp(r.I32(), 0, 1000));
            var extension = new double[Math.Max(carCount - 1, 0)];
            for (var c = 0; c < extension.Length; c++)
                extension[c] = r.F32();
            var (velocity, handbrakes, lading) = (new double[carCount], new bool[carCount], new double[carCount]);
            var cars = new (double, double, double, double, double)[carCount];
            var locos = new LocoState?[carCount];
            for (var c = 0; c < carCount; c++)
            {
                velocity[c] = r.F32();
                cars[c] = ((r.U8() - 128.0) / 127.0, Share(r.U8()), Psi(r.U8()), Psi(r.U8()), Share(r.U8()));
                (handbrakes[c], lading[c]) = (r.Bool(), Share(r.U8()));
                if (r.Bool())
                    locos[c] = ReadLoco(ref r);
            }

            var dp = ReadDp(ref r);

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
                train.Take(new TrainState(TrackPath.Of(railway, legs, rear, front), odometer, controls, lead, handbrakes, lading, velocity, extension, cars,
                    locos, dp), train.Owner == player, age, railway);
        }

        var told = new List<(int, bool, double)>();
        var crossings = Math.Clamp(r.I32(), 0, 100000);
        for (var k = 0; k < crossings; k++)
            told.Add((r.I32(), r.Bool(), r.F32()));
        simulation.Crossings.Take(told);
    }

    private static Headlight Lit(byte b) => Enum.IsDefined((Headlight)b) ? (Headlight)b : Headlight.Off;
}
