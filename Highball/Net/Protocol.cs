using Highball.Sim;
using Highball.World;

namespace Highball.Net;

/// A train a joined player's been told of but not yet seen in a snapshot: its owner, its driver and its cars.
public sealed record Placed(int Owner, int Driver, List<CarSpec> Cars);

/// What a message is (its first byte, past RakNet's own).
///
///   Hello        player -> host    the protocol it speaks
///   Welcome      host -> player    its player number, the route's name and its fingerprint (RouteFingerprint)
///   Refused      host -> player    why a command of theirs couldn't be carried out (a train that wouldn't fit), or they can't join
///   Command      player -> host    a Command (Simulation.Apply): controls, handbrakes, putting a train on the track, throwing a turnout
///   TrainPlaced  host -> players   a train put on the track: its id, its owner, its driver and its cars
///   TrainRemoved host -> players   a train taken off it
///   Snapshot     host -> player    the host's step, the trains due to that player (HostLink) where they are and what they're doing,
///                                  every turnout thrown and every grade crossing working (WriteSnapshot), SnapshotEvery
///   Ping         player -> host -> player   the player's clock, sent back as it came: how long a message takes there and back
///   Tags         host -> players   a train's symbol and its cars' road numbers and destinations, when they change (and to a player let in)
///   Looking      player -> host    the tile under the player's camera, when it changes: the host reads the track in round it
///   Driver       host -> players   who's driving a train now (taken or let go of)
///   Permits      host -> players   the players who let others work their trains, and those who've left (and to a player let in)
///   Split        host -> players   a train split in two at a coupling: its id, the coupling, its parts' ids, and each part (as placed)
///   Joined       host -> players   two trains coupled: the one ahead's id and whether it was turned, the one behind's, the id kept,
///                                  and the train made (as placed)
public enum Message : byte { Hello, Welcome, Refused, Command, TrainPlaced, TrainRemoved, Snapshot, Ping, Tags, Looking, Driver, Permits, Split, Joined }

/// The game's messages: commands, trains put on and taken off the track, and the host's snapshots written and read.
public static class Protocol
{
    /// Changed whenever a message changes, so a player and a host of different builds don't misread each other.
    public const int Version = 24;

    /// Every how many snapshots a train that's standing is sent to a player, and one moving that's far from them (not theirs, and more
    /// than NearTiles from the tile under their camera); a moving train near them, or theirs, is in every one. Every how many snapshots
    /// a train's details come with it (each car's brakes, load and systems: between them a player's copy runs its own).
    public const int QuietEvery = 10, FarEvery = 10, DetailEvery = 5;

    /// How many tiles from the one under a player's camera a train's near them.
    public const int NearTiles = 1;

    public const int DefaultPort = 27960;

    /// Where hosted games tell the local network they're there (LanAnnouncer), and joining players listen (LanServers).
    public const int DiscoveryPort = 27961;

    /// How many players a host takes, itself apart.
    public const int Players = 16;

    private enum CommandKind : byte { Controls, Handbrakes, Place, Throw, Loco, Dp, Lading, Lead, Tag, Retainers, Control, Permit, Remove, Cock, Hose, Uncouple }

    public static void Write(MessageWriter w, Command command)
    {
        w.Begin(Message.Command);
        switch (command)
        {
            case ControlsCommand c:
                w.U8((byte)CommandKind.Controls).I32(c.Train).I32(c.Reverser).I32(c.Notch).F32((float)c.Dynamic).F32((float)c.Automatic).Bool(c.Emergency)
                    .F32((float)c.Independent).Bool(c.Sand).U8((byte)c.Front).U8((byte)c.Rear).Bool(c.Ditch).Bool(c.Bail).Bool(c.Horn).Bool(c.Bell);
                break;
            case RetainersCommand t:
                w.U8((byte)CommandKind.Retainers).I32(t.Train).I32(t.Car).U8((byte)t.Retainer);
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
            case ControlCommand k:
                w.U8((byte)CommandKind.Control).I32(k.Train).Bool(k.Take);
                break;
            case PermitCommand m:
                w.U8((byte)CommandKind.Permit).Bool(m.Allow);
                break;
            case RemoveCommand v:
                w.U8((byte)CommandKind.Remove).I32(v.Train);
                break;
            case CockCommand k:
                w.U8((byte)CommandKind.Cock).I32(k.Train).I32(k.Car).Bool(k.Rear).U8((byte)k.Cock);
                break;
            case HoseCommand o:
                w.U8((byte)CommandKind.Hose).I32(o.Train).I32(o.Coupling).Bool(o.Joined);
                break;
            case UncoupleCommand u:
                w.U8((byte)CommandKind.Uncouple).I32(u.Train).I32(u.Coupling);
                break;
        }
    }

    public static Command? ReadCommand(ref MessageReader r) => (CommandKind)r.U8() switch
    {
        CommandKind.Controls => new ControlsCommand(r.I32(), r.I32(), r.I32(), r.F32(), r.F32(), r.Bool(), r.F32(), r.Bool(), (Headlight)r.U8(), (Headlight)r.U8(),
            r.Bool(), r.Bool(), r.Bool(), r.Bool()),
        CommandKind.Retainers => new RetainersCommand(r.I32(), r.I32(), (Retainer)Math.Min(r.U8(), (byte)Retainer.HighPressure)),
        CommandKind.Handbrakes => new HandbrakesCommand(r.I32(), r.I32(), r.Bool()),
        CommandKind.Lading => new LadingCommand(r.I32(), r.I32(), r.F32()),
        CommandKind.Lead => new LeadCommand(r.I32(), r.I32()),
        CommandKind.Tag => new TagCommand(r.I32(), r.I32(), (Tag)r.U8(), r.Str()),
        CommandKind.Loco => new LocoCommand(r.I32(), r.I32(), (LocoAction)r.U8()),
        CommandKind.Dp => new DpCommand(r.I32(), (DpAction)r.U8(), r.I32(), r.I32()),
        CommandKind.Place => ReadPlace(ref r),
        CommandKind.Throw => new ThrowCommand(r.I32()),
        CommandKind.Control => new ControlCommand(r.I32(), r.Bool()),
        CommandKind.Permit => new PermitCommand(r.Bool()),
        CommandKind.Remove => new RemoveCommand(r.I32()),
        CommandKind.Cock => new CockCommand(r.I32(), r.I32(), r.Bool(), (AngleCock)r.U8()),
        CommandKind.Hose => new HoseCommand(r.I32(), r.I32(), r.Bool()),
        CommandKind.Uncouple => new UncoupleCommand(r.I32(), r.I32()),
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
        var count = Math.Clamp(r.I32(), 0, Train.MostCars);
        var cars = new List<CarSpec>(count);
        for (var k = 0; k < count; k++)
            cars.Add(new CarSpec(r.Str(), r.I32(), r.Bool(), r.F64(), r.Str(), r.Str()));
        return cars;
    }

    /// A train put on the track, as its players are told: its id, owner, driver and cars.
    public static void WritePlaced(MessageWriter w, Train train)
    {
        w.Begin(Message.TrainPlaced).I32(train.Id).I32(train.Owner).I32(train.Driver);
        WriteCars(w, [.. train.Cars.Select(CarSpec.Of)]);
    }

    public static (int Id, Placed Made) ReadPlaced(ref MessageReader r) => (r.I32(), new Placed(r.I32(), r.I32(), ReadCars(ref r)));

    private static void WriteMade(MessageWriter w, Train train)
    {
        w.I32(train.Owner).I32(train.Driver);
        WriteCars(w, [.. train.Cars.Select(CarSpec.Of)]);
    }

    private static Placed ReadMade(ref MessageReader r) => new(r.I32(), r.I32(), ReadCars(ref r));

    /// A train split in two, as its players are told.
    public static void WriteSplit(MessageWriter w, Train train, int coupling, Train front, Train rear)
    {
        w.Begin(Message.Split).I32(train.Id).I32(coupling).I32(front.Id).I32(rear.Id);
        WriteMade(w, front);
        WriteMade(w, rear);
    }

    public static (int Train, int Coupling, int FrontId, int RearId, Placed Front, Placed Rear) ReadSplit(ref MessageReader r)
    {
        var (train, coupling, frontId, rearId) = (r.I32(), r.I32(), r.I32(), r.I32());
        return (train, coupling, frontId, rearId, ReadMade(ref r), ReadMade(ref r));
    }

    /// Two trains coupled, as their players are told.
    public static void WriteJoined(MessageWriter w, Train ahead, bool aheadTurned, Train behind, bool behindTurned, Train made)
    {
        w.Begin(Message.Joined).I32(ahead.Id).Bool(aheadTurned).I32(behind.Id).Bool(behindTurned).I32(made.Id);
        WriteMade(w, made);
    }

    public static (int Ahead, bool AheadTurned, int Behind, bool BehindTurned, int Id, Placed Made) ReadJoined(ref MessageReader r)
    {
        var (ahead, aheadTurned, behind, behindTurned, id) = (r.I32(), r.Bool(), r.I32(), r.Bool(), r.I32());
        return (ahead, aheadTurned, behind, behindTurned, id, ReadMade(ref r));
    }

    /// Who's driving a train, as its players are told.
    public static void WriteDriver(MessageWriter w, Train train) => w.Begin(Message.Driver).I32(train.Id).I32(train.Driver);

    /// The players who let others work their trains, and those who've left.
    public static void WritePermits(MessageWriter w, Simulation simulation)
    {
        w.Begin(Message.Permits).I32(simulation.Permits.Count);
        foreach (var player in simulation.Permits)
            w.I32(player);
        w.I32(simulation.Gone.Count);
        foreach (var player in simulation.Gone)
            w.I32(player);
    }

    public static void ReadPermits(ref MessageReader r, Simulation simulation)
    {
        simulation.Permits.Clear();
        for (var k = Math.Clamp(r.I32(), 0, 100000); k > 0; k--)
            simulation.Permits.Add(r.I32());
        simulation.Gone.Clear();
        for (var k = Math.Clamp(r.I32(), 0, 100000); k > 0; k--)
            simulation.Gone.Add(r.I32());
    }

    /// A train's tags, as its players are told: its id, its symbol, and each car's road number, destination, horn and bell.
    public static void WriteTags(MessageWriter w, Train train)
    {
        var tags = train.Tags;
        w.Begin(Message.Tags).I32(train.Id).Str(tags.Symbol).I32(tags.Numbers.Length);
        for (var k = 0; k < tags.Numbers.Length; k++)
            w.Str(tags.Numbers[k]).Str(tags.Destinations[k]).Str(tags.Horns[k]).Str(tags.Bells[k]);
    }

    public static (int Id, TrainTags Tags) ReadTags(ref MessageReader r)
    {
        var (id, symbol, count) = (r.I32(), r.Str(), Math.Clamp(r.I32(), 0, 1000));
        var (numbers, destinations, horns, bells) = (new string[count], new string[count], new string[count], new string[count]);
        for (var k = 0; k < count; k++)
            (numbers[k], destinations[k], horns[k], bells[k]) = (r.Str(), r.Str(), r.Str(), r.Str());
        return (id, new TrainTags(symbol, numbers, destinations, horns, bells));
    }

    /// The host's snapshot for one player, as it was at its step (Simulation.Tick, and how far its clock's gone into the next: Alpha, in a
    /// byte): every turnout a train or a player has thrown (its
    /// junction, its route), then the trains given (sent: HostLink's choice for that player), each its id, whether its details come too
    /// (detailed), the legs under it (each its segment, the tile it's filed in and the way it's run), how far along the first its rear is
    /// and the last its front, how far its front's gone (Train.Odometer), its controls, the engine it's driven from, how many cars it has,
    /// its front car's speed and each other's against it (Relative), and each coupling's stretch (Stretch); with its details, each car's
    /// handbrake (set, and how far it's taken up), brake pipe and cylinder, how full it is, and an engine's loads and systems (ReadLoco),
    /// each car's angle cocks and each coupling's knuckles and hose,
    /// and its distributed power (ReadDp) (all a joined player's copy needs to run it on: Train.Take; between its details, it runs its
    /// own); then every grade crossing working or with its gates not yet up (its id, whether it's on, how far down its gates are).
    public static void WriteSnapshot(MessageWriter w, Simulation simulation, Func<Train, bool> sent, Func<Train, bool> detailed)
    {
        w.Begin(Message.Snapshot).I32(simulation.Tick).U8(Share(simulation.Alpha));
        var thrown = simulation.Railway.Thrown.ToList();
        w.I32(thrown.Count);
        foreach (var (junction, set) in thrown)
            w.I32(junction).U8((byte)set);
        var trains = simulation.Trains.Where(sent).ToList();
        w.U16((ushort)trains.Count);
        foreach (var train in trains)
        {
            var detail = detailed(train);
            w.I32(train.Id).Bool(detail).U16((ushort)train.Path.Legs.Count);
            foreach (var leg in train.Path.Legs)
                w.I32(leg.Segment.Id).I16((short)leg.Segment.Tile.I).I16((short)leg.Segment.Tile.J).Bool(leg.Forward);
            w.F64(train.Path.Rear).F64(train.Path.Front).F64(train.Odometer);
            var c = train.Controls;
            w.U8((byte)(c.Reverser + 1)).U8((byte)c.Notch).U8(Share(c.Dynamic)).U8(Share(c.Automatic)).U8(Share(c.Independent)).U8((byte)c.Front)
                .U8((byte)c.Rear).U8((byte)((c.Emergency ? 1 : 0) | (c.Sand ? 2 : 0) | (c.Ditch ? 4 : 0) | (c.Bail ? 8 : 0) | (c.Horn ? 16 : 0) | (c.Bell ? 32 : 0)));
            w.I16((short)train.LeadUnit).U16((ushort)train.Cars.Count).F32((float)train.Speed);
            for (var i = 1; i < train.Cars.Count; i++)
                w.I16(Relative(train.Velocity[i] - train.Speed));
            foreach (var x in train.Extension)
                w.I16(Stretch(x));
            if (!detail)
                continue;

            foreach (var car in train.Cars)
            {
                var a = car.SaveAir();
                w.U8((byte)((car.Handbrake ? 1 : 0) | (car.Systems is not null ? 2 : 0))).U8(Share(car.HandbrakeTaken)).U8(Share(car.Lading))
                    .U8(Psi(a.BrakePipe)).U8(Psi(a.Auxiliary)).U8(Psi(a.Emergency)).U8(Psi(a.Cylinder)).U8((byte)((byte)a.Valve | (byte)a.Retainer << 2))
                    .U8(Quarters(a.VentLeft)).U8(Heat(car.WheelTemperature));
                if (car.Systems?.Save() is { } s)
                    w.U8((byte)Math.Round(Math.Clamp(car.Load, -1.0, 1.0) * 127.0 + 128.0)).U8(Share(car.DynamicLoad))
                        .U8((byte)((s.Battery ? 1 : 0) | (s.Control ? 2 : 0) | (s.FuelPump ? 4 : 0) | (s.Lights ? 8 : 0) | (s.OnLine ? 16 : 0) | (s.Sanding ? 32 : 0)
                            | (s.Slipping ? 64 : 0) | (a.Compressing ? 128 : 0)))
                        .U8((byte)s.State).U8(Quarters(s.StateLeft)).U8(Quarters(s.Booted)).U8(Share(s.Revs)).U8(Share(s.Charge)).F32((float)s.Sand)
                        .U8(Share(s.SlipControl)).U8(Share(s.WheelSlip)).U8((byte)s.Notice)
                        .F32((float)s.Fuel).U8(Warm(s.Water)).U8(Warm(s.Oil)).U8((byte)(Math.Clamp(s.FansOn, 0, 127) | (s.Shutters ? 128 : 0))).U8((byte)((byte)s.Faults | (s.Hep ? 128 : 0))).F32((float)s.Rpm)
                        .U8(Psi(a.Pilot)).U8(Psi(a.Bailed)).U8(Pounds(a.MainReservoir)).U8(Psi(a.Equalizing))
                        .U8(Heat(car.MotorTemperature)).Bool(car.MotorCutOut).U8(Quarters(car.DynamicSetup))
                        .U8(Quarters(car.PowerSetup));
            }

            foreach (var car in train.Cars)
                w.U8((byte)((byte)car.FrontCock | (byte)car.RearCock << 2));
            for (var k = 0; k < train.Coupled.Length; k++)
                w.U8((byte)((train.Coupled[k] ? 1 : 0) | (train.Hose[k] ? 2 : 0) | (train.Apart[k] ? 4 : 0)));

            var dp = train.Dp.Save();
            w.U8((byte)dp.Mode).U8((byte)dp.RemoteNotch).U8((byte)dp.RemoteDynamic).U8((byte)dp.Remotes.Length);
            foreach (var r in dp.Remotes)
            {
                w.U8((byte)r.Link).Bool(r.Failed).F32((float)r.Distance).U8((byte)r.Sight).U8(Share(r.Signal)).F32((float)r.RoundTrip)
                    .U8(Quarters(r.Quiet)).U8(Quarters(r.Unheard)).Bool(r.CommLost);
                WritePower(w, r.Applied);
            }

            w.Bool(train.Air.PowerCutOff).U8(Quarters(train.Air.Eot));
        }

        var warnings = simulation.Crossings.Warnings;
        w.I32(warnings.Count);
        foreach (var (crossing, warning) in warnings)
            w.I32(crossing).Bool(warning.On).F32((float)warning.Gates);
    }

    /// A car's speed against its train's front car's in two bytes, to a millimetre a second (to 32 m/s apart), and back.
    private static short Relative(double v) => (short)Math.Round(Math.Clamp(v * 1000.0, short.MinValue, short.MaxValue));

    private static double Relative(short s) => s / 1000.0;

    /// A coupling's stretch in two bytes, to a twentieth of a millimetre (to 1.6 m either way: far past its gear's travel), and back.
    private static short Stretch(double x) => (short)Math.Round(Math.Clamp(x * 20000.0, short.MinValue, short.MaxValue));

    private static double Stretch(short s) => s / 20000.0;

    /// A share (0 to 1) in a byte, and back.
    private static byte Share(double share) => (byte)Math.Round(Math.Clamp(share, 0.0, 1.0) * 255.0);

    private static double Share(byte b) => b / 255.0;

    /// A pressure (psi) in a byte, to half a pound, and back.
    private static byte Psi(double psi) => (byte)Math.Round(Math.Clamp(psi, 0.0, 127.5) * 2.0);

    private static double Psi(byte b) => b / 2.0;

    /// A temperature (°C) in a byte, to four degrees (up to about 1000), and back.
    private static byte Heat(double celsius) => (byte)Math.Round(Math.Clamp(celsius, 0.0, 1020.0) / 4.0);

    private static double Heat(byte b) => b * 4.0;

    /// An engine's water or oil temperature, to half a degree (°C, 0 to 127.5).
    private static byte Warm(double celsius) => (byte)Math.Round(Math.Clamp(celsius, 0.0, 127.5) * 2.0);

    private static double Warm(byte b) => b / 2.0;

    /// A main reservoir's pressure (psi) in a byte, to a pound, and back.
    private static byte Pounds(double psi) => (byte)Math.Round(Math.Clamp(psi, 0.0, 255.0));

    private static double Pounds(byte b) => b;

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

    /// A locomotive's systems as a snapshot carries them (after their switches, a byte of flags), and whether its compressor's pumping
    /// (the flags' last).
    private static (LocoState Loco, bool Compressing) ReadLoco(ref MessageReader r)
    {
        var flags = r.U8();
        var state = (EngineState)r.U8();
        var (left, booted, revs, charge, sand, cut, slip) = (Quarters(r.U8()), Quarters(r.U8()), Share(r.U8()), Share(r.U8()), (double)r.F32(), Share(r.U8()),
            Share(r.U8()));
        var notice = (LocoNotice)r.U8();
        var (fuel, water, oil, fans, faults) = ((double)r.F32(), Warm(r.U8()), Warm(r.U8()), r.U8(), (LocoFault)r.U8());
        var rpm = (double)r.F32();
        return (new LocoState((flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0, (flags & 8) != 0, (flags & 16) != 0, charge, booted,
            Enum.IsDefined(state) ? state : EngineState.Stopped, left, revs, double.IsFinite(sand) ? Math.Max(sand, 0.0) : 0.0, (flags & 32) != 0, (flags & 64) != 0,
            Math.Max(cut, 0.2), slip, Enum.IsDefined(notice) ? notice : LocoNotice.None, double.IsFinite(fuel) ? Math.Max(fuel, 0.0) : 0.0, water, oil, fans & 127,
            (fans & 128) != 0, faults & (LocoFault.Turbo | LocoFault.Alternator | LocoFault.DynamicBrake | LocoFault.Fan), ((byte)faults & 128) != 0, double.IsFinite(rpm) ? Math.Clamp(rpm, 0.0, 3000.0) : 0.0), (flags & 128) != 0);
    }

    /// A host's snapshot taken into a joined player's copy (this player's, theirs to drive), each train run on by as many steps as the
    /// snapshot's behind it (clock: HostClock, from the host's step it's stamped with): its turnouts thrown, and each train it knows
    /// (TrainPlaced) put right as the host has it (Train.Take), if the track under it's read in (else its tiles wanted, and it's left
    /// running as it was, or not drawn yet). Trains it doesn't know yet are made from those placed but not yet seen (pending). How far
    /// out each train taken in was (its id, metres, whether it jumped: Train.Take, and its speed, metres a second). Several come in at
    /// once (a long frame, the network held up), they're read newest first: the newest's turnouts, crossings and clock are taken, and each
    /// train from the newest that carries it (taken: those already), not put back and run on again by every older one.
    public static List<(int Train, double Error, bool Jumped, double Speed, bool Watched)> ReadSnapshot(ref MessageReader r, Simulation simulation,
        Dictionary<int, Placed> pending, int player, HostClock clock, double arrived, HashSet<int> taken, bool newest)
    {
        // (How far into its next step the host was, read as less than a whole one: Alpha's always under one, and one sent as 255 read as a
        // whole step would put the snapshot a step on, its trains a step behind.)
        var tick = r.I32();
        var steps = clock.Behind(tick + r.U8() / 256.0, arrived, simulation.Tick, kept: newest);
        var railway = simulation.Railway;
        var thrown = Math.Clamp(r.I32(), 0, 100000);
        for (var k = 0; k < thrown; k++)
        {
            var (junction, set) = (r.I32(), r.U8());
            if (newest && railway.Network.Junctions.TryGetValue(junction, out var j))
                railway.Throw(j, set);
        }

        var corrections = new List<(int, double, bool, double, bool)>();
        if (newest)
            simulation.Wanted.Clear();
        var count = (int)r.U16();
        for (var k = 0; k < count; k++)
        {
            var (id, detailed) = (r.I32(), r.Bool());
            var legCount = (int)r.U16();
            var legs = new List<Leg>(legCount);
            var whole = true;
            for (var l = 0; l < legCount; l++)
            {
                var (segment, tile, forward) = (r.I32(), new Tile(r.I16(), r.I16()), r.Bool());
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
                Automatic = Share(r.U8()), Independent = Share(r.U8()), Front = Lit(r.U8()), Rear = Lit(r.U8()),
            };
            var switches = r.U8();
            (controls.Emergency, controls.Sand, controls.Ditch, controls.Bail) = ((switches & 1) != 0, (switches & 2) != 0, (switches & 4) != 0, (switches & 8) != 0);
            (controls.Horn, controls.Bell) = ((switches & 16) != 0, (switches & 32) != 0);

            // (Read whether or not there's a train to take it in, so the next train's read from its own place.)
            var (lead, carCount) = ((int)r.I16(), Math.Min((int)r.U16(), Train.MostCars));
            var velocity = new double[carCount];
            var speed = (double)r.F32();
            speed = double.IsFinite(speed) ? speed : 0.0;
            for (var c = 0; c < carCount; c++)
                velocity[c] = c == 0 ? speed : speed + Relative(r.I16());
            var extension = new double[Math.Max(carCount - 1, 0)];
            for (var c = 0; c < extension.Length; c++)
                extension[c] = Stretch(r.I16());
            var detail = detailed ? ReadDetail(ref r, carCount) : null;

            // (Where it was at the host's step heard, older snapshots' too: what another player's train's drawn between.)
            if (whole && legs.Count > 0 && simulation.Trains.FirstOrDefault(t => t.Id == id) is { } heard && heard.Cars.Count == carCount)
                heard.Hear(new Heard(tick, TrackPath.Of(railway, legs, rear, front), odometer, extension));

            if (!taken.Add(id) || !whole || legs.Count == 0)
                continue;
            var train = simulation.Trains.FirstOrDefault(t => t.Id == id);
            var made = train is null;
            if (train is null && pending.Remove(id, out var placed))
            {
                var madeCars = placed.Cars.Select(c => c.Make()).OfType<TrainCar>().ToList();
                if (madeCars.Count == placed.Cars.Count)
                    simulation.Add(train = new Train(id, placed.Owner, madeCars, TrackPath.Of(railway, legs, rear, front)) { Driver = placed.Driver });
            }

            if (train is null || train.Cars.Count != carCount)
                continue;

            // (A train just made here takes all the host has of it, its controls and handbrakes too, even if this player's to drive it:
            // nothing of theirs is set on it yet, and what they'd send back would be a blank copy's.)
            var (error, jumped) = train.Take(new TrainState(TrackPath.Of(railway, legs, rear, front), odometer, controls, lead, velocity, extension, detail),
                train.Driver == player && !made, steps, railway);
            corrections.Add((id, error, jumped, train.Speed, train.Driver != player));
        }

        var told = new List<(int, bool, double)>();
        var crossings = Math.Clamp(r.I32(), 0, 100000);
        for (var k = 0; k < crossings; k++)
            told.Add((r.I32(), r.Bool(), r.F32()));
        if (newest)
            simulation.Crossings.Take(told);
        return corrections;
    }

    /// A train's details as a snapshot carries them (WriteSnapshot).
    private static TrainDetail ReadDetail(ref MessageReader r, int carCount)
    {
        var (handbrakes, lading) = (new bool[carCount], new double[carCount]);
        var cars = new (double, double, AirState, double)[carCount];
        var wheels = new double[carCount];
        var motors = Enumerable.Repeat((Train.Ambient, false, 0.0, Train.DynamicSetupSeconds), carCount).ToArray();
        var locos = new LocoState?[carCount];
        for (var c = 0; c < carCount; c++)
        {
            var flags = r.U8();
            var taken = Share(r.U8());
            (handbrakes[c], lading[c]) = ((flags & 1) != 0, Share(r.U8()));
            var (pipe, auxiliary, emergency, cylinder, valves, vent) = (Psi(r.U8()), Psi(r.U8()), Psi(r.U8()), Psi(r.U8()), r.U8(), Quarters(r.U8()));
            wheels[c] = Heat(r.U8());
            var (valve, retainer) = ((BrakeValve)(valves & 3), (Retainer)Math.Min((valves >> 2) & 3, (int)Retainer.HighPressure));
            var air = new AirState(pipe, auxiliary, emergency, cylinder, valve, retainer, vent, 0.0, 0.0, AirBrake.MainCharged, AirBrake.Charged, false);
            var (load, dynamic) = (0.0, 0.0);
            if ((flags & 2) != 0)
            {
                (load, dynamic) = ((r.U8() - 128.0) / 127.0, Share(r.U8()));
                var (loco, compressing) = ReadLoco(ref r);
                locos[c] = loco;
                air = air with { Pilot = Psi(r.U8()), Bailed = Psi(r.U8()), MainReservoir = Pounds(r.U8()), Equalizing = Psi(r.U8()), Compressing = compressing };
                motors[c] = (Heat(r.U8()), r.Bool(), Quarters(r.U8()), Quarters(r.U8()));
            }

            cars[c] = (load, dynamic, air, taken);
        }

        var cocks = new (AngleCock, AngleCock)[carCount];
        for (var c = 0; c < carCount; c++)
        {
            var b = r.U8();
            cocks[c] = (Cock(b & 3), Cock((b >> 2) & 3));
        }

        var couplings = new byte[Math.Max(carCount - 1, 0)];
        for (var k = 0; k < couplings.Length; k++)
            couplings[k] = r.U8();
        var dp = ReadDp(ref r);
        var (cutOff, eot) = (r.Bool(), Quarters(r.U8()));
        return new TrainDetail(handbrakes, lading, cars, locos, dp, cutOff, eot, wheels, motors, cocks, couplings);
    }

    private static AngleCock Cock(int b) => Enum.IsDefined((AngleCock)b) ? (AngleCock)b : AngleCock.Closed;

    private static Headlight Lit(byte b) => Enum.IsDefined((Headlight)b) ? (Headlight)b : Headlight.Off;
}
