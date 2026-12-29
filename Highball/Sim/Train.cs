namespace Highball.Sim;

/// One car or engine in a train: what it is, its livery, whether it's turned round (its front towards the train's rear), how full it
/// is, its handbrake and retainer; and its own state as the train runs: its air brake (AirBrake: its length of brake pipe, reservoirs,
/// cylinder and control valve; an engine's main and equalizing reservoirs and compressor besides), how far its handbrake's taken up, how much load its traction or dynamic brake has built up (a locomotive's), how far it's rolled, and how
/// far its body's down on its springs.
public sealed class TrainCar(VehicleDef def)
{
    public VehicleDef Def { get; } = def;

    public int LiveryIndex
    {
        get => _liveryIndex;
        set { _liveryIndex = value; _knuckles = null; }
    }

    int _liveryIndex;
    public bool Reversed { get; set; }
    public bool Handbrake { get; set; }

    /// How full it is (0 empty to 1 loaded: a car that carries a load; it can be changed as it runs).
    public double Lading { get; set; }

    /// Its road number (an engine's, painted on it; none, empty), and where it's bound (its destination tag: "None" till it's given one).
    public string RoadNumber
    {
        get => _roadNumber;
        set { _roadNumber = value; _knuckles = null; }
    }

    string _roadNumber = "";
    public string Destination { get; set; } = NoDestination;

    public const string NoDestination = "None";

    /// What it carries (a commodity: Commodities), as the block it came in with had it; none, empty.
    public string Commodity { get; set; } = "";

    /// How long it's stood at an industry's spot being loaded or emptied (hours on the route's clock: Industries).
    public double Worked { get; set; }

    /// Its horn and bell (their recordings' names, as the Horns and Bells banks have them) chosen in place of its kind's (Vehicle.xml
    /// Sounds Horn, Bell); none, empty: its kind's. Its horn and bell, either way.
    public string Horn { get; set; } = "";
    public string Bell { get; set; } = "";
    public string HornSound => Horn.Length > 0 ? Horn : Def.Sounds.Horn;
    public string BellSound => Bell.Length > 0 ? Bell : Def.Sounds.Bell;

    public Livery Livery => Def.Liveries[Math.Clamp(LiveryIndex, 0, Def.Liveries.Count - 1)];
    public double Mass => Def.Loads ? Def.MassEmpty + (Def.MassLoaded - Def.MassEmpty) * Math.Clamp(Lading, 0.0, 1.0) : Def.MassEmpty;

    /// How much further its load presses a shared truck's springs than as modelled (metres: its bolster and body ride down by it), and
    /// how fast that's changing (it bounces as its load changes: Train.Step).
    public double Sag { get; internal set; }
    public double SagRate { get; internal set; }

    /// How far its load presses its springs at rest (its trucks' springs: TruckDef; none on its own trucks, which are modelled as they
    /// ride).
    public double RestingSag => Def.Trucks is null ? 0.0 : (Mass - Def.MassEmpty) * 0.5 * 9.80665 / Def.Truck.Springs;

    /// Its body settled on its springs, as it's put on the track.
    public void Settle() => (Sag, SagRate) = (RestingSag, 0.0);
    public bool IsLocomotive => Def.Kind == VehicleKind.Locomotive;

    /// +1 facing the train's front, -1 turned round.
    public int Facing => Reversed ? -1 : 1;

    /// Its air brake (pounds per square inch, gauge): the brake pipe at it, its auxiliary and emergency reservoirs, its brake cylinder,
    /// its control valve, its retainer (set by hand, as its handbrake is).
    public double BrakePipe { get; internal set; } = AirBrake.Charged;
    public double Auxiliary { get; internal set; } = AirBrake.Charged;
    public double EmergencyReservoir { get; internal set; } = AirBrake.Charged;
    public double Cylinder { get; internal set; }
    public BrakeValve Valve { get; internal set; }
    public Retainer Retainer { get; set; }

    /// How much longer its bleed rod's held, letting its reservoirs and cylinder out to the air (seconds; nought, let go: AirBrake).
    public double BleedLeft { get; internal set; }

    /// Its angle cocks, at its own front and rear (open as it's made: a train's end ones closed as it's put on the track); the one at its
    /// end towards its train's front or rear, as it faces.
    public AngleCock FrontCock { get; set; } = AngleCock.Open;
    public AngleCock RearCock { get; set; } = AngleCock.Open;

    public AngleCock CockAt(bool rear) => rear == (Facing > 0) ? RearCock : FrontCock;

    /// Whether the knuckle at its own front or rear is broken (pulled past what it'll hold: KnuckleStrength); broken, it won't couple
    /// till it's replaced (the Coupling window). The one at its end towards its train's front or rear, as it faces.
    public bool FrontKnuckleBroken { get; set; }
    public bool RearKnuckleBroken { get; set; }

    public bool KnuckleBroken(bool rear) => rear == (Facing > 0) ? RearKnuckleBroken : FrontKnuckleBroken;

    /// Whether the knuckle at its own front or rear is open (swung out, ready to couple: two meeting couple only if one of theirs is;
    /// coupling shuts both, and uncoupling opens the car ahead's as the pin's lifted). Shut as it's made. The one at its end towards its
    /// train's front or rear, as it faces.
    public bool FrontKnuckleOpen { get; set; }
    public bool RearKnuckleOpen { get; set; }

    public bool KnuckleOpen(bool rear) => rear == (Facing > 0) ? RearKnuckleOpen : FrontKnuckleOpen;

    public void SetKnuckleOpen(bool rear, bool open)
    {
        if (rear == (Facing > 0))
            RearKnuckleOpen = open;
        else
            FrontKnuckleOpen = open;
    }

    /// What's hung on the coupler at its own front or rear (EndDevice); the one at its end towards its train's front or rear, as it faces.
    public EndDevice FrontDevice { get; set; }
    public EndDevice RearDevice { get; set; }

    public EndDevice DeviceAt(bool rear) => rear == (Facing > 0) ? RearDevice : FrontDevice;

    public void SetDevice(bool rear, EndDevice device)
    {
        if (rear == (Facing > 0))
            RearDevice = device;
        else
            FrontDevice = device;
    }

    /// Which of the things it may carry it's carrying (0 to 15: CarLoads), the host's pick as it's put on the track.
    public int Mix { get; set; }

    /// Both its ends' devices in a byte (its front's in the low two bits, its rear's two up four), as they're told and saved, with its
    /// Mix in the bits between.
    public byte Devices
    {
        get => (byte)((int)FrontDevice | (int)RearDevice << 4 | (Mix & 3) << 2 | (Mix >> 2 & 3) << 6);
        set
        {
            static EndDevice Of(int bits) => Enum.IsDefined((EndDevice)bits) ? (EndDevice)bits : EndDevice.None;
            (FrontDevice, RearDevice, Mix) = (Of(value & 3), Of(value >> 4 & 3), value >> 2 & 3 | (value >> 6 & 3) << 2);
        }
    }

    public void SetKnuckleBroken(bool rear, bool broken)
    {
        if (rear == (Facing > 0))
            RearKnuckleBroken = broken;
        else
            FrontKnuckleBroken = broken;
    }

    /// How hard the knuckle at its end towards its train's front or rear can be pulled before it breaks (newtons): an AAR grade E
    /// knuckle's, about 350,000 lbf; one in twenty-five, seeded by the car and end so it's always the same one, cracked or worn and good
    /// for only 55 to 80% of that.
    public double KnuckleStrength(bool rear)
    {
        _knuckles ??= (KnuckleAt(0u), KnuckleAt(1u));
        return rear == (Facing > 0) ? _knuckles.Value.Rear : _knuckles.Value.Front;
    }

    /// Its own front's (0) and rear's (1) knuckle strengths, worked out once (again when its road number or livery changes).
    (double Front, double Rear)? _knuckles;

    double KnuckleAt(uint end)
    {
        var hash = 2166136261u;
        foreach (var ch in Def.Id + "|" + RoadNumber + "|" + LiveryIndex)
            hash = (hash ^ ch) * 16777619u;
        hash = (hash ^ end) * 16777619u;
        hash ^= hash >> 13;
        hash *= 0x5bd1e995u;
        hash ^= hash >> 15;
        var share = (hash & 0xFFFF) / 65535.0;
        return Def.Gear.Strength * (share < 0.04 ? 0.55 + share / 0.04 * 0.25 : 1.0);
    }

    public void SetCock(bool rear, AngleCock cock)
    {
        if (rear == (Facing > 0))
            RearCock = cock;
        else
            FrontCock = cock;
    }

    /// An engine's: its control valve's own cylinder (what its brake cylinder follows, less what's been bailed off), its main reservoir,
    /// its equalizing reservoir (what its brake valve holds the pipe at, leading or a DP remote), whether its compressor's pumping.
    public double Pilot { get; internal set; }
    public double MainReservoir { get; internal set; } = def.Kind == VehicleKind.Locomotive ? def.Compressor.CutOut : AirBrake.MainCharged;
    public double Equalizing { get; internal set; } = AirBrake.Charged;
    public bool Compressing { get; internal set; }

    /// Its control valve's workings: how long its emergency vent stays open; its pipe a step ago and how fast it's falling, sensed; how
    /// long till it goes into emergency (less than nought, not going); where its pipe was when its quick service began (none, done); an
    /// engine's control valve's pressure bailed off.
    internal double VentLeft, LastPipe = AirBrake.Charged, Sensed, Tripping = -1.0, QuickFrom = double.NaN, Bailed;

    /// Its air brake as a host's snapshot carries it, and back (its valve's sensing started afresh, so the change isn't taken for a
    /// falling pipe).
    public AirState SaveAir() => new(BrakePipe, Auxiliary, EmergencyReservoir, Cylinder, Valve, Retainer, VentLeft, Pilot, Bailed, MainReservoir, Equalizing, Compressing, BleedLeft);

    internal void TakeAir(AirState a)
    {
        (BrakePipe, Auxiliary, EmergencyReservoir, Cylinder, Valve, Retainer, VentLeft, Pilot, Bailed, MainReservoir, Equalizing, Compressing, BleedLeft) =
            (a.BrakePipe, a.Auxiliary, a.Emergency, a.Cylinder, a.Valve, a.Retainer, a.VentLeft, a.Pilot, a.Bailed, a.MainReservoir, a.Equalizing, a.Compressing, a.BleedLeft);
        (LastPipe, Sensed, Tripping, QuickFrom) = (BrakePipe, 0.0, -1.0, double.NaN);
    }

    public double HandbrakeTaken { get; internal set; }

    /// Its wheels' temperature (°C): heated by its brake shoes, cooled by the air, more the faster it goes (Train.Step).
    public double WheelTemperature { get; internal set; } = Train.Ambient;

    /// The crosswind's push on its side (newtons; plus: to its right, as the train's path runs), for its rolling over (derailments).
    public double SideForce { get; internal set; }

    /// The snow its leading end's pushing through, when it leads (metres deep over the rails; 0 none), and how hard it's packed in front
    /// of it (0 loose to 1 a solid wall: building as it pushes into a deep drift, broken as it backs off to ram it again).
    public double SnowAhead { get; internal set; }
    public double SnowPacked { get; internal set; }

    /// Off the rails, and why (Derailment; None on them): the host takes it out of its train into a wreck (Wrecks) the step it happens.
    public Derailment Derailed { get; internal set; }

    /// Its trucks a derail's put off the rails (TruckOff; none, on them): it's still in its train, dragged along the ties; and the share of
    /// its wheels still on the rails.
    public TruckOff FrontOff { get; internal set; }
    public TruckOff RearOff { get; internal set; }
    public bool TrucksOff => FrontOff.Off || RearOff.Off;
    internal double OnRails => 1.0 - (FrontOff.Off ? 0.5 : 0.0) - (RearOff.Off ? 0.5 : 0.0);

    /// Put back on the rails where it stands.
    internal void PutOnRails() => (FrontOff, RearOff) = (default, default);

    /// How long its leading wheels have been climbing their flange (seconds): past Train.ClimbFor, they're over the rail.
    internal double Climbing { get; set; }

    /// How long its train's still taking the shock of a coupling it ran into (seconds left): two cuts of cars meeting below the speed
    /// that wrecks them (Simulation.CrashSpeed) slam their draft gears solid for a moment, and that shock, not a steady buff, mustn't
    /// throw a car off as an override or a jackknife would.
    internal double Shocked { get; set; }

    /// An engine's traction motors: the hottest one's temperature (°C), whether it's cut out (an engine without motor protection, too
    /// hot), and what they're working with now (newtons: pulling, or holding back in dynamic brake).
    public double MotorTemperature { get; internal set; } = Train.Ambient;
    public bool MotorCutOut { get; internal set; }
    public double Effort { get; internal set; }

    /// An engine's traction motors' current (amps, one motor's: its load meter's; ContinuousAmps at its continuous effort), as its last
    /// step left it (Train.Step: Electrics). A DC engine's goes as its effort, till its main alternator's at its most volts: past that its
    /// fields are weakened, and its current is what its power needs at those volts. An AC engine's induction motors draw their
    /// magnetising current as well whenever their inverters drive them (pulling or in dynamic), about Magnetising of their rated
    /// current, the current that makes their torque on top of it (the two at right angles).
    public double Amps { get; internal set; }

    /// An engine's main alternator: the volts it puts out (a DC engine's on its motors; an AC engine's DC link's) and its current (amps:
    /// a DC engine's every motor's together, or in dynamic brake its motors' fields'; an AC engine's into its DC link, none in dynamic
    /// brake); and the current in its dynamic brake grids (amps: a DC engine's one motor's grid's, an AC engine's all of them).
    public double MainVolts { get; internal set; }

    /// A DC engine's motors' field step now (an index into its FieldSteps: 0 full field), as its last step left it.
    public int Field { get; internal set; }
    public double MainAmps { get; internal set; }
    public double GridAmps { get; internal set; }

    /// How much of its power its traction's built up to (-1 to 1, + pulling towards the train's front: its load control takes it off
    /// through nought before it builds the other way), and its dynamic brake's (0 to 1).
    public double Load { get; internal set; }
    public double DynamicLoad { get; internal set; }

    /// An engine's dynamic brake: how long it's been setting up (seconds: its grids load once it's been its Motors' DynamicSetup), and
    /// how much of its control valve's application is held off its cylinders (0 to 1: its interlock's, all of it while its dynamic
    /// brake's on; a blended engine's, as far as its dynamic brake makes up for it).
    public double DynamicSetup { get; internal set; }
    internal double AutoHeld;

    /// An engine's power coming back after its dynamic brake: how long it's been switching over (seconds: its traction builds once it's
    /// been its Motors' DynamicSetup, as going into dynamic takes; done from the start, so it's only after its dynamic brake's been on).
    public double PowerSetup { get; internal set; } = def.Motors.DynamicSetup;

    /// How far it's rolled along the rails, metres (+ the train's front's way): what turns its wheels.
    public double Rolled { get; internal set; }

    /// A locomotive's own systems (its battery, engine, sand and wheel slip control: none for a car, or an engine with no power).
    public LocoSystems? Systems { get; } = def.Kind == VehicleKind.Locomotive && def.Power > 0.0 ? new LocoSystems(def) : null;

    /// A copy of it, as made up (its state fresh).
    public TrainCar Copy() => new(Def) { LiveryIndex = LiveryIndex, Reversed = Reversed, Lading = Lading, Handbrake = Handbrake, Destination = Destination, Commodity = Commodity, Worked = Worked };
}

/// What the lead engine's driver has set, sent down the train to every engine in it (multiple unit): the reverser (+1 forward, the
/// lead's front's way; -1 reverse; 0 neutral), the throttle notch (0 idle to 8), the dynamic brake (0 to 1: on, the throttle's
/// ignored), the automatic (train) brake (0 released, then the minimum reduction to full service; Emergency dumps the brake pipe), the
/// independent (the engines' own) brake (0 to 1), bail-off (held: the engines' share of the automatic let off), the sanders (every engine's); and the lead engine's lights: its headlight at its front and at its rear (each Off,
/// Dim or Bright) and its ditch lights, and its lead truck's sand (the lead engine's own sanders under its leading truck alone).
public sealed class TrainControls
{
    public int Reverser { get; set; }
    public int Notch { get; set; }
    public double Dynamic { get; set; }
    public double Automatic { get; set; }
    public bool Emergency { get; set; }
    public double Independent { get; set; }
    public bool Bail { get; set; }
    public bool Sand { get; set; }
    public Headlight Front { get; set; }
    public Headlight Rear { get; set; }
    public bool Ditch { get; set; }
    public bool LeadSand { get; set; }

    /// Its ditch lights switched to flashing (a three-way ditch switch up), and its crossing light pushed (held: they flash for
    /// CrossingFlash seconds after).
    public bool DitchFlash { get; set; }
    public bool Crossing { get; set; }

    /// Its lead unit's horn blown (held), and its bell ringing.
    public bool Horn { get; set; }
    public bool Bell { get; set; }

    public const int Notches = 8;

    /// The throttle put in a notch: taken out of idle, the dynamic brake's let off.
    public void SetNotch(int notch) => (Notch, Dynamic) = (notch, notch > 0 ? 0.0 : Dynamic);

    /// The dynamic brake set (0 off to 1): taken up at all, the throttle's let back to idle.
    public void SetDynamic(double dynamic) => (Dynamic, Notch) = (dynamic, dynamic > 0.0 ? 0 : Notch);

    /// Whether the reverser can be moved: only with the throttle in idle and the dynamic brake off (the control stand's interlock: either
    /// handle out holds it in the way it's set).
    public bool ReverserFree => Notch == 0 && Dynamic <= 0.0;

    /// The reverser put a way (-1 reverse, 0 neutral, 1 forward), as its interlock lets it (ReverserFree).
    public void SetReverser(int way)
    {
        if (ReverserFree)
            Reverser = way;
    }

    /// Every control set as another's are.
    public void Set(TrainControls c) =>
        (Reverser, Notch, Dynamic, Automatic, Emergency, Independent, Bail, Sand, Front, Rear, Ditch, Horn, Bell, LeadSand, DitchFlash, Crossing) =
        (c.Reverser, c.Notch, c.Dynamic, c.Automatic, c.Emergency, c.Independent, c.Bail, c.Sand, c.Front, c.Rear, c.Ditch, c.Horn, c.Bell, c.LeadSand, c.DitchFlash, c.Crossing);
}

/// What's hung on a train's last coupler to mark its end: an end-of-train device (it tells the engine the brake pipe's pressure there,
/// and vents it in an emergency: AirBrake), or a red flag.
public enum EndDevice : byte { None, Eot, Flag }

/// A train's symbol, and its cars' road numbers, destinations, horns, bells and end devices (Train.Tags).
public sealed record TrainTags(string Symbol, string[] Numbers, string[] Destinations, string[] Horns, string[] Bells, byte[] Devices, string[]? Commodities = null);

/// A train as a host's snapshot has it (Net.Protocol), for a joined player's copy to take in (Train.Take): the track it covers, how far
/// its front's gone, its controls, the engine it's driven from, each car's speed, each coupling's stretch, and, in some snapshots, its
/// details (TrainDetail); and each car's trucks off the rails (none: all on them).
public sealed record TrainState(TrackPath Path, double Odometer, TrainControls Controls, int Lead, double[] Velocity, double[] Extension, TrainDetail? Detail,
    (TruckOff Front, TruckOff Rear)[]? Off = null);

/// What a host's snapshot tells of a train's cars now and then (Protocol.DetailEvery): each car's handbrake, how full it is, its engine's
/// loads (traction, signed, and dynamic), its air brake and how far its handbrake's taken up, and its engine's systems (none for a car);
/// its distributed power; whether its power's cut off and how long the EOT's heard an emergency; each car's wheels' temperature, and
/// each engine's motors' (and whether its hottest's cut out); each car's angle cocks, and each coupling's knuckles locked, hose joined and
/// drawn apart (bits 1, 2 and 4); and each car's knuckles, front and rear, broken (bits 1 and 2) and open (4 and 8).
public sealed record TrainDetail(bool[] Handbrakes, double[] Lading,
    (double Load, double DynamicLoad, AirState Air, double HandbrakeTaken)[] Cars, LocoState?[] Locos, DpState Dp, bool PowerCutOff, double Eot,
    double[] Wheels, (double Temperature, bool CutOut, double Setup, double PowerSetup)[] Motors, (AngleCock Front, AngleCock Rear)[] Cocks,
    byte[] Couplings, byte[]? Knuckles = null);

/// How a headlight's switched.
/// (Medium last, so the numbers older saves and the wire carry still mean what they did.)
public enum Headlight { Off, Dim, Bright, Medium }

/// A train on the track: its cars, front to rear, each moving at its own speed along the rails (+ towards its front), joined by couplings
/// that stretch and bunch (Extension: each car that much further back than closed up), on the track it covers (TrackPath: from its
/// front car's knuckle to its rear car's, Margin more at each end, so it can be drawn up to a step behind or ahead of where it is; its
/// rear let out or drawn in as its couplings stretch or bunch). Each step the forces on each car are added up where that car is: its
/// engines' traction (each engine as its consist's asked: the lead's controls, or a DP remote's radio, DistributedPower; as much as
/// their power and their wheels' grip give, built up as their load control lets it) or dynamic brake; gravity on its grade; its
/// rolling, air and curve resistance (Davis's, AREMA's curve allowance); and its brakes (its air brake's cylinder, AirBrake: worked by
/// the brake pipe from the brake valves working, the lead's and the remotes'; an engine's independent; its handbrake).
/// Then, in steps short enough for the stiffest coupling (Substeps), each coupling's force from how far it's stretched and how fast
/// (Coupler), and each car moved by all of it: what holds it back can stop it but never drive it back (standing, it moves only once
/// what's pushing it beats all that holds it). So slack runs in and out car by car, as v2's did.
public sealed class Train(int id, int owner, List<TrainCar> cars, TrackPath path)
{
    public int Id { get; } = id;

    /// The player who put it on the track (whose it stays: Simulation.May), and the player driving it (none, NoDriver).
    public int Owner { get; } = owner;
    public int Driver { get; set; } = NoDriver;

    /// What its AI crew's doing (AiEngineer: the host's, told its players), and what it's stopped short of.
    public CrewStatus Crew { get; set; }

    public const int NoDriver = -1;

    /// Driven by an AI crew (Simulation.Crews: the host's), not a player.
    public const int AiCrew = -2;

    public List<TrainCar> Cars { get; } = cars;
    public TrackPath Path { get; internal set; } = path;

    /// What a joined player's copy has heard of it from the host: where it was at each of the host's steps the last few snapshots that
    /// carried it gave (oldest first, HeardKept of them), drawn between when it's another player's (TrainPoses.Between).
    public List<Heard> Heard { get; } = [];
    public const int HeardKept = 8;

    /// A snapshot's word of where it was taken in with the rest, in its place by the host's step (one already heard of left as it was).
    internal void Hear(Heard heard)
    {
        var at = Heard.FindLastIndex(h => h.At <= heard.At);
        if (at >= 0 && Heard[at].At == heard.At)
            return;
        Heard.Insert(at + 1, heard);
        if (Heard.Count > HeardKept)
            Heard.RemoveAt(0);
    }
    public TrainControls Controls { get; } = new();

    /// Its symbol (what the railroad calls it: "Q123", "H-BARATL2"); none, empty.
    public string Symbol { get; set; } = "";

    /// Its symbol, and each car's road number and destination, as a host tells its players (Net.Protocol), and taken back in.
    public TrainTags Tags => new(Symbol, [.. Cars.Select(c => c.RoadNumber)], [.. Cars.Select(c => c.Destination)], [.. Cars.Select(c => c.Horn)],
        [.. Cars.Select(c => c.Bell)], [.. Cars.Select(c => c.Devices)], [.. Cars.Select(c => c.Commodity)]);

    public void Take(TrainTags tags)
    {
        Symbol = tags.Symbol;
        for (var i = 0; i < Math.Min(Cars.Count, tags.Numbers.Length); i++)
            (Cars[i].RoadNumber, Cars[i].Destination, Cars[i].Horn, Cars[i].Bell, Cars[i].Devices) =
                (tags.Numbers[i], tags.Destinations[i], tags.Horns[i], tags.Bells[i], tags.Devices[i]);
        for (var i = 0; i < Math.Min(Cars.Count, tags.Commodities?.Length ?? 0); i++)
            Cars[i].Commodity = tags.Commodities![i];
    }

    /// Its front car's speed (metres a second along the rails, + towards its front); how far its front went in its last step (a joined
    /// player's: since the last snapshot).
    public double Speed => Velocity.Length > 0 ? Velocity[0] : 0.0;

    /// Run by an AI crew (Driver AiCrew): the train moves as one, every car at one speed, its couplings as they lie (no slack running in or out, no
    /// coupler forces), so it can't break a knuckle, come off the rails or stall in snow; all else (its engines, dynamic brake, air
    /// brake, grade, curves, the air's drag, its brakes' grip) as for any train, so it takes as long up a grade and to stop as it would.
    public bool Ai => Driver == AiCrew;
    public double LastMoved { get; internal set; }

    /// How far its front's gone along the rails since it was put on the track (metres, + towards its front): where a joined player's
    /// copy and the host's are told apart.
    public double Odometer { get; internal set; }

    /// How much further back than where it is it's drawn (metres along the rails): what a host's snapshot moved a joined player's copy
    /// by, let go of over CorrectionEase so the correction isn't seen as a jump.
    public double Correction { get; internal set; }

    /// How long a correction takes to be let go of, seconds.
    private const double CorrectionEase = 0.3;

    /// How far ahead of its plow (its leading end) a train reads the snow the plow meets (metres): past what it's cleared up to.
    private const double PlowReadsAhead = 1.5;

    /// Each car's speed (metres a second, + towards the train's front).
    public double[] Velocity { get; } = new double[cars.Count];

    /// The engine it's driven from (its place in the train: an engine with power, at first its first; none, -1), and which way it faces
    /// (+1 the train's front's way, -1 turned round): the way its reverser's Forward drives it.
    public int LeadUnit { get; private set; } = cars.FindIndex(car => car.Systems is not null);
    public int LeadFacing => LeadUnit >= 0 ? Cars[LeadUnit].Facing : 1;

    /// It driven from another engine (one with power): its consist the lead, every other consist a remote not yet set up.
    public void Lead(int car)
    {
        if (car < 0 || car >= Cars.Count || Cars[car].Systems is null || car == LeadUnit)
            return;
        LeadUnit = car;
        Dp.LeadFrom(car);
    }

    /// The most cars a train can have.
    public const int MostCars = 256;

    /// How much track its path covers past each of its ends (metres): more than a step's travel at any speed.
    public const double Margin = 1.0;

    /// How far apart two coupled cars' lengths overlap: their knuckles' noses past their pulling faces, each over the other's.
    public static double Overlap => 2.0 * VehicleLibrary.Coupler.KnuckleNose;

    /// Its length, knuckle to knuckle, its couplings closed up.
    public static double LengthOf(IReadOnlyList<TrainCar> cars) => cars.Sum(c => c.Def.Length) - Overlap * Math.Max(cars.Count - 1, 0);

    /// The grade under a car's middle (rise over run, + climbing towards the train's front), from the track it's on.
    public double GradeOf(int index, Railway railway)
    {
        var (leg, along) = Path.At(CentreOf(index));
        var way = railway.Place(leg, along).Way;
        var run = Math.Sqrt(way.X * way.X + way.Z * way.Z);
        return run > 1e-9 ? way.Y / run : 0.0;
    }

    /// The snow cleared off the track under the whole train, front to rear (RailCondition.Clear), a metre at a time along its path.
    private void ClearUnder(Railway railway)
    {
        var (front, rear) = (CentreOf(0) - Cars[0].Def.Length * 0.5, CentreOf(Cars.Count - 1) + Cars[^1].Def.Length * 0.5);
        (Highball.World.TrackSegment Segment, double Along)? last = null;
        for (var d = front; ; d = Math.Min(d + 1.0, rear))
        {
            var (leg, along) = Path.At(d);
            var at = leg.Forward ? along : leg.Length - along;
            if (last is var (segment, was) && segment.Id == leg.Segment.Id)
                railway.Condition.Clear(segment, was, at);
            last = (leg.Segment, at);
            if (d >= rear)
                break;
        }
    }

    /// How far back from its path's front a car's middle is, its couplings closed up.
    /// How sharply the track curves under a car (1 / radius, metres), as the car feels it: its heading's turn from its rear truck's
    /// pin to its front's over how far apart they are, so a kink or a scrap of tight curve shorter than the car (a joint left a little
    /// out of line) is felt as the turn it makes across the car, not as a curve as tight as the scrap's own. And which way's in towards
    /// the curve's middle (a level unit vector; none on the straight): the way its heading turns from its rear truck to its front (the
    /// track's way being towards the train's front), whichever way the curve goes.
    private (double Curve, double InX, double InZ) CurvatureUnder(Railway railway, double centre, VehicleDef def)
    {
        var apart = def.TruckCentres > 0.5 ? def.TruckCentres : def.Length * 0.7;
        var (frontLeg, frontAlong) = Path.At(Math.Max(centre - apart * 0.5, 0.0));
        var (rearLeg, rearAlong) = Path.At(centre + apart * 0.5);
        var (front, rear) = (railway.Place(frontLeg, frontAlong).Way, railway.Place(rearLeg, rearAlong).Way);
        var (fl, rl) = (Math.Sqrt(front.X * front.X + front.Z * front.Z), Math.Sqrt(rear.X * rear.X + rear.Z * rear.Z));
        if (fl < 1e-9 || rl < 1e-9)
            return (Railway.Curvature(Path.At(centre).Leg, Path.At(centre).Along), 0.0, 0.0);
        var dot = Math.Clamp((front.X * rear.X + front.Z * rear.Z) / (fl * rl), -1.0, 1.0);
        var (inX, inZ) = (front.X / fl - rear.X / rl, front.Z / fl - rear.Z / rl);
        var turn = Math.Sqrt(inX * inX + inZ * inZ);
        return turn < 1e-9 ? (Math.Acos(dot) / apart, 0.0, 0.0) : (Math.Acos(dot) / apart, inX / turn, inZ / turn);
    }

    public double CentreOf(int index)
    {
        var at = Margin;
        for (var k = 0; k < index; k++)
            at += Cars[k].Def.Length - Overlap;
        return at + Cars[index].Def.Length * 0.5;
    }

    /// How far each coupling's stretched from centred (metres, + apart, - together; car k to k + 1), and how far it was at the start of
    /// the last step (it's drawn between the two, as the train is).
    public double[] Extension { get; } = new double[Math.Max(cars.Count - 1, 0)];
    public double[] ExtensionBefore { get; } = new double[Math.Max(cars.Count - 1, 0)];

    /// How much further each coupling's drawn stretched than it is (metres): what a host's snapshot changed it by in a joined player's
    /// copy, let go of over CorrectionEase as Correction is, so the cars behind don't snap to it.
    public double[] SlackCorrection { get; } = new double[Math.Max(cars.Count - 1, 0)];

    /// What each coupling carried at the end of the last step (newtons, + draft, - buff).
    public double[] CouplerForce { get; } = new double[Math.Max(cars.Count - 1, 0)];

    /// Each coupling's knuckles locked (its pin down: uncoupled, it pushes but never pulls, and its cars draw apart), and its air hose
    /// joined (AirBrake). Uncoupled, once its knuckles have drawn ArmedPast apart (Apart), they couple again as they meet.
    public bool[] Coupled { get; } = Filled(cars.Count - 1);
    public bool[] Hose { get; } = Filled(cars.Count - 1);
    public bool[] Apart { get; } = new bool[Math.Max(cars.Count - 1, 0)];

    /// How far apart uncoupled knuckles must draw before they'll couple again as they meet; how far a hose reaches past the knuckles'
    /// play before it's pulled apart (metres); the most a coupling may be pulling with for its pin to be lifted (newtons).
    public const double ArmedPast = 0.1, HoseReach = 0.5, PinHeld = 20000.0;

    /// The most each coupling's knuckles will hold this step (newtons: the weaker of its two; Gentle wrecks half as strong again).
    private double[] _knuckleHolds = [];

    /// Whether either knuckle at a coupling's broken: it won't couple.
    public bool KnuckleBrokenAt(int k) => Cars[k].KnuckleBroken(rear: true) || Cars[k + 1].KnuckleBroken(rear: false);

    /// Whether a coupling's knuckles will couple as they meet: neither broken, one of them open, and in line (a car off the rails isn't).
    public bool Couples(int k) => !KnuckleBrokenAt(k) && (Cars[k].KnuckleOpen(rear: true) || Cars[k + 1].KnuckleOpen(rear: false)) && !TooBent(k);

    /// How far round a pair of couplers swing before they part (radians: 32°).
    private const double MostBend = 0.5585;

    /// Whether a coupling's cars, off the rails, are too far aside of each other for its couplers.
    private bool TooBent(int k)
    {
        if (!Cars[k].TrucksOff && !Cars[k + 1].TrucksOff)
            return false;
        var coupler = VehicleLibrary.Coupler;
        double Aside(TrainCar car, int end)
        {
            var (front, rear) = (car.Def.FrontTruck, car.Def.RearTruck);
            var at = (end * car.Facing * (car.Def.Length * 0.5 - coupler.Reach) - rear) / Math.Max(front - rear, 0.1);
            return (car.RearOff.Out + (car.FrontOff.Out - car.RearOff.Out) * at) * car.Facing;
        }

        var apart = 2.0 * (coupler.Reach - coupler.KnuckleNose) + Math.Max(Extension[k], 0.0);
        return Math.Abs(Aside(Cars[k], -1) - Aside(Cars[k + 1], 1)) > Math.Tan(MostBend) * apart;
    }

    /// A coupling's knuckles coupled: both shut and locked.
    public void Couple(int k)
    {
        (Coupled[k], Apart[k]) = (true, false);
        Cars[k].SetKnuckleOpen(rear: true, false);
        Cars[k + 1].SetKnuckleOpen(rear: false, false);
    }

    /// A coupling's pin lifted: uncoupled, the car ahead's knuckle to swing open as they draw apart.
    public void Uncouple(int k)
    {
        (Coupled[k], Apart[k]) = (false, false);
        Cars[k].SetKnuckleOpen(rear: true, true);
    }

    private static bool[] Filled(int count)
    {
        var all = new bool[Math.Max(count, 0)];
        Array.Fill(all, true);
        return all;
    }

    /// A run of a train's cars (from its car First, Count of them), turned round (Turned: its last first, each car facing the other way).
    public readonly record struct Piece(Train Train, int First, int Count, bool Turned);

    /// A train made of runs of others' cars, front to rear (a train split, or two coupled: Simulation), each car and coupling as it was
    /// (its speed, stretch, knuckles and hose; turned, the other way), the couplings between the runs stretched as joints says (coupled,
    /// their hoses parted), on a path; as one of those trains was (keeps: how far it's gone, and, kept, its symbol, controls, lead unit
    /// and driver: else nobody's, its own first engine leading, its brakes on full), its distributed power as it's made (each remote as
    /// it was, where it keeps a lead: KeepDp).
    public static Train Made(int id, int owner, IReadOnlyList<Piece> pieces, double[] joints, TrackPath path, Train keeps, bool kept)
    {
        var cars = new List<TrainCar>();
        var (velocity, extension, coupled, hose, apart) = (new List<double>(), new List<double>(), new List<bool>(), new List<bool>(), new List<bool>());
        var lead = -1;
        for (var p = 0; p < pieces.Count; p++)
        {
            var piece = pieces[p];
            if (p > 0)
            {
                extension.Add(joints[p - 1]);
                coupled.Add(true);
                hose.Add(false);
                apart.Add(false);
            }

            var from = piece.Train;
            for (var j = 0; j < piece.Count; j++)
            {
                var c = piece.Turned ? piece.First + piece.Count - 1 - j : piece.First + j;
                var car = from.Cars[c];
                if (piece.Turned)
                    car.Reversed = !car.Reversed;
                // (Coupled: what hung on either coupler comes off.)
                if (p > 0 && j == 0)
                {
                    cars[^1].SetDevice(rear: true, EndDevice.None);
                    car.SetDevice(rear: false, EndDevice.None);
                }

                if (kept && from == keeps && c == keeps.LeadUnit)
                    lead = cars.Count;
                cars.Add(car);
                velocity.Add(piece.Turned ? -from.Velocity[c] : from.Velocity[c]);
                if (j == piece.Count - 1)
                    continue;
                var k = piece.Turned ? c - 1 : c;
                extension.Add(from.Extension[k]);
                coupled.Add(from.Coupled[k]);
                hose.Add(from.Hose[k]);
                apart.Add(from.Apart[k]);
            }
        }

        var train = new Train(id, owner, cars, path) { Symbol = kept ? keeps.Symbol : "", Driver = kept ? keeps.Driver : NoDriver, Odometer = keeps.Odometer };
        velocity.CopyTo(train.Velocity);
        extension.CopyTo(train.Extension);
        extension.CopyTo(train.ExtensionBefore);
        coupled.CopyTo(train.Coupled);
        hose.CopyTo(train.Hose);
        apart.CopyTo(train.Apart);
        if (kept)
            train.Controls.Set(keeps.Controls);
        else
            (train.Controls.Automatic, train.Controls.Independent) = (1.0, 1.0);
        if (lead >= 0)
        {
            train.Lead(lead);
            train.KeepDp(keeps);
            (train.Air.PowerCutOff, train.Air.Eot) = (keeps.Air.PowerCutOff, keeps.Air.Eot);
        }

        return train;
    }

    /// Whether an EOT's at its rear.
    public bool HasEot => Cars.Count > 0 && Cars[^1].DeviceAt(rear: true) == EndDevice.Eot;

    /// What's hung on its couplers taken off but at its two ends.
    public void ClearDevices()
    {
        for (var i = 0; i < Cars.Count; i++)
        {
            if (i > 0)
                Cars[i].SetDevice(rear: false, EndDevice.None);
            if (i < Cars.Count - 1)
                Cars[i].SetDevice(rear: true, EndDevice.None);
        }
    }

    /// Its front car's front angle cock and its rear car's rear one closed (nothing coupled to them).
    public void CloseEnds()
    {
        if (Cars.Count == 0)
            return;
        Cars[0].SetCock(rear: false, AngleCock.Closed);
        Cars[^1].SetCock(rear: true, AngleCock.Closed);
    }

    /// Each car's own forces this step (newtons, + towards the front): what pushes it, what holds it (a magnitude), and its inertia (its
    /// mass, and its wheels' and motors' turning); and each coupling's pull this substep.
    private readonly double[] _pushing = new double[cars.Count], _holding = new double[cars.Count], _inertia = new double[cars.Count];
    private readonly double[] _pull = new double[Math.Max(cars.Count - 1, 0)];

    /// What each engine's asked to do this step (a car, nothing), and the brake valves working (the lead's and each working remote's).
    private readonly PowerCommand[] _commands = new PowerCommand[cars.Count];
    private readonly List<BrakeValveAt> _valves = [];

    /// Its air brake: the stored air in every car, its brake valves', compressors' and EOT's workings.
    public AirBrake Air { get; } = new(cars);

    /// Its locomotives' consists, the lead's and the remotes' (each message's luck seeded by its id).
    public DistributedPower Dp { get; } = new(cars, cars.FindIndex(car => car.Systems is not null), id * 7919 + 4401);

    // --- The couplings: AAR knuckles' play each way from centred, then the two cars' friction draft gears in series (each car's:
    // DraftGear), then solid (v2's). ---

    /// The knuckles' play (metres; an inch in all); how much of the draft gears' force friction lets them give back as they ease off
    /// (where a run-in's energy goes); and how fast a coupling has to be easing off for its friction to let go wholly (metres a second:
    /// eased over, so it doesn't chatter).
    public static double FreeSlack => Tuning.Now.FreeSlack;
    private const double Unloading = 0.45, LetGo = 0.02;

    /// Each coupling's draft gears, its two cars' ends together (worked out each step: DraftGear.Coupled).
    private DraftGear[] _gears = [];

    /// How far through a substep the stiffest coupling's swing may go at most (radians; well inside what the stepping keeps steady), and
    /// how many substeps a step has at least.
    private const double MostSwing = 0.12;
    private const int FewestSubsteps = 10;

    /// Below this a car's standing (metres a second).
    private const double Still = 1e-4;

    // --- The brakes: shoes on the wheels' treads. ---

    /// The cylinder pressure a car's braking ratio is given at (psi: AAR's, for composition shoes), and how long its handbrake takes to
    /// wind on (seconds; its handbrake's ratio its own: VehicleDef.HandbrakeRatio).
    private const double RatioPressure = 50.0, HandbrakeSeconds = 4.0;

    /// The air round the train (°C); steel's heat (J/kg·K), and how well the air cools a wheel standing and for each metre a second it
    /// goes (W/m²·K; how much of a wheel takes the heat and its surface in the air, its trucks': TruckDef).
    public const double Ambient = 15.0;
    private const double SteelHeat = 460.0, StillCooling = 15.0, MovingCooling = 6.0;

    /// The wheel temperature its shoes start to fade at, and where they've faded to their least, and that least (a share of their grip).
    public static double FadeFrom => Tuning.Now.FadeFrom;
    private const double FadedAt = 540.0, LeastFade = 0.35;

    /// Each car's brakes against its kind's (a few percent either way, the odd one weak), drawn from the train's id and its place in
    /// it, so every player's copy has the same.
    private readonly double[] _strength = Strengths(id, cars.Count);

    // --- Traction: the main alternator, and what comes off the engine before it. ---

    /// A blended engine's cylinder pressure at a full service, its dynamic brake's full share of it. (How fast its alternator's field
    /// builds and falls, its grids load and its dynamic brake sets up, and what its base auxiliaries and compressor take off its power:
    /// each engine's own, MotorsDef and CompressorDef; a passenger car's head end power draw its own, ElectricalDef.)
    private const double BlendFull = 64.0;

    // --- Traction motors: heated by their current, cooled by their blowers. ---

    /// (The hottest a motor's insulation's rated for and how long its temperature takes to settle: each engine's own, MotorsDef. Worked
    /// at its continuous effort with its blowers at full, it settles at its limit; harder, it climbs past it at a rate that gives its
    /// short-time ratings: half as hard again, about ten minutes from cold.)

    /// A protected engine (its computer watching its motors) cutting its power back from DerateFrom short of the limit, to LeastDerate
    /// over DerateOver; an unprotected one's hottest motor cut out CutOutPast the limit, and back in once it's CutInBelow it (°C).
    private const double DerateFrom = 10.0, DerateOver = 25.0, LeastDerate = 0.4, CutOutPast = 15.0, CutInBelow = 20.0;

    /// The most of a car's weight its braked wheels can hold back with on dry rail, and the share of that they hold with sliding.
    private const double SlidingShare = 0.7;
    private static double BrakeAdhesion => Tuning.Now.BrakeAdhesion;

    /// The friction of a wheel's flange pressed against the rail's side by a crosswind.
    private const double FlangeFriction = 0.25;

    /// Whether an engine ahead of each car (as the train's running) is sanding the rail.
    private bool[] _sandedAhead = [];

    /// What puts a car off the rails (Derailment), per step: a wheel's flange climbing the rail once its sideways push on it is past
    /// what Nadal's limit lets it hold (a 72° flange on dry steel: about as hard as it presses down), for long enough; the car rolling
    /// over once the push on its middle (as high as its centre of gravity, as loaded as it is: its Ride's) is past what its weight holds
    /// it down with; run in hard with mismatched couplers (loaded against empty: their heights apart), one overriding the other, once
    /// the run-in drives their draft gears solid (a steady buff, even a heavy dynamic brake's, never does); and running off the end of
    /// the track faster than a walk, or into a stop there faster than it holds (StopHolds). Gentle wrecks: far harder to do.
    private const double ClimbFor = 0.05, HalfGauge = 0.75;
    private static double NadalLimit => Tuning.Now.NadalLimit;

    /// How fast a car can run into a stop at the end of the track (a buffer stop, or a building's own) and be held by it, on the rails
    /// (metres a second: 15 mph, as hard as cars couple; Gentle wrecks half as fast again).
    private const double StopHolds = 6.71;

    /// How fast a car can come up against the end of the track, a leg's end, and stay on the rails.
    private static double EndHolds(Leg last) =>
        last.End is var node && (node.Closed || node.BufferStop && World.TrackNetwork.TakesBufferStop(node))
            ? Math.Max(StopHolds * (Tuning.Gentle ? GentleMargin : 1.0), Tuning.Now.OffEndSpeed)
            : Tuning.Now.OffEndSpeed;

    /// How far over the limits a car must go to derail with Gentle wrecks.
    private const double GentleMargin = 1.5;

    /// Where its head was last step (its segment's id and how far along it), for the snow it's cleared since.
    private (int Segment, double Along)? _lastHead;

    /// The snow ahead of a leading car (Snow; the front that pushes it as wide as its body: VehicleDef.Width): the shear it takes to cut
    /// a square metre of it free (newtons), and how much worse each plow does than shovelling it all clean (a share: a wedge's built for
    /// it, a car's ends for nothing).
    private const double SnowShear = 1800.0;
    private static double PlowShare(SnowPlow plow, double depth) => plow switch
    {
        SnowPlow.Wedge => 0.3,
        SnowPlow.Flanger => 0.6,
        // (A pilot rides 0.3 m over the rails: it throws shallow snow aside, deep snow it pushes like a wall.)
        SnowPlow.Pilot => depth < 0.3 ? 0.5 : 0.5 + (depth - 0.3) * 2.0,
        _ => 1.5,
    };

    private const double Gravity = 9.80665, KgPerTon = 907.18474, NewtonsPerPound = 4.4482216;

    /// What the lead's controls ask of its own consist (and the remotes, through DP): the throttle at idle while the dynamic brake's
    /// on, and its brake valve's equalizing reservoir (what the remotes' hold the pipe at), and whether it's in emergency.
    private PowerCommand LeadCommand()
    {
        var c = Controls;
        return new PowerCommand(c.Reverser, c.Dynamic > 0.0 ? 0 : Math.Clamp(c.Notch, 0, TrainControls.Notches), Math.Clamp(c.Dynamic, 0.0, 1.0), c.Sand,
            LeadUnit >= 0 ? Cars[LeadUnit].Equalizing : AirBrake.Charged, c.Emergency);
    }

    /// Every DP remote set up and linked at once, each holding what the lead's controls ask now.
    public void LinkDp() => Dp.LinkAllNow(LeadCommand());

    /// Each DP remote as it was in another train (by its cars): one with a unit that was in a remote linked there linked again at once,
    /// holding what the lead asks now; set up there, set up; any other (a consist just coupled on) not set up. Coupling never links one.
    private void KeepDp(Train from)
    {
        var was = new Dictionary<TrainCar, DpLink>(ReferenceEqualityComparer.Instance);
        foreach (var remote in from.Dp.Remotes)
            foreach (var unit in remote.Group.Units)
                was[from.Cars[unit]] = remote.Link;
        Dp.Keep(remote => remote.Group.Units.Select(u => was.GetValueOrDefault(Cars[u], DpLink.NotSetUp)).Max(), LeadCommand());
    }

    /// Its DP radio run on for a step of h seconds (the host's: Simulation.Advance), each antenna over its car's middle, the ground's
    /// height (the route's metres) for its line of sight.
    public void Radio(double h, Railway railway, Func<double, double, double>? ground) =>
        Dp.Radio(h, LeadCommand(), Cars, car =>
        {
            var (leg, along) = Path.At(CentreAt(car));
            return railway.Place(leg, along).At;
        }, ground);

    /// Its consists, each one's units (sharing their main reservoirs).
    private IEnumerable<IReadOnlyList<int>> Consists()
    {
        if (Dp.Lead is { } lead)
            yield return lead.Units;
        foreach (var remote in Dp.Remotes)
            yield return remote.Group.Units;
    }

    /// How far back from its path's front a car's middle is, its couplings stretched as they are.
    private double CentreAt(int index)
    {
        var at = CentreOf(index);
        for (var k = 0; k < index && k < Extension.Length; k++)
            at += Extension[k];
        return at;
    }

    /// Its engines' odd faults over a step of h seconds (the host's: Simulation.Advance; a joined player's copy takes them from its
    /// snapshots).
    public void Wear(double h, Random random)
    {
        foreach (var car in Cars)
            car.Systems?.Wear(h, random);
    }

    /// How long since its horn was last blown and its crossing light last pushed (seconds; held, none), and how long its ditch lights have
    /// been flashing since (their beat).
    private double _sinceHorn = double.PositiveInfinity, _sinceCrossing = double.PositiveInfinity, _flashing;

    /// How long a crossing light's push flashes the ditch lights (seconds: its plate's 30).
    public const double CrossingFlash = 30.0;

    /// Whether its ditch lights were switched to flashing at its last step.
    private bool _flashed;

    /// Which of a car's ditch lights is lit while they flash (DitchSide: -1 its left, its model's -x; 1 its right): while its horn's blown
    /// and for its kind's DitchFlash seconds after (VehicleDef.DitchFlash), while they're switched to flashing, and for CrossingFlash
    /// seconds after its crossing light's pushed, taking turns at its FlashRate; 0, both, steady, otherwise.
    public int DitchSide(int car)
    {
        if (car < 0 || car >= Cars.Count || Cars[car].Def is not { DitchFlash: > 0.0 } def
            || _sinceHorn > def.DitchFlash && !Controls.DitchFlash && _sinceCrossing > CrossingFlash)
            return 0;
        return (long)Math.Floor(_flashing * def.FlashRate / 30.0) % 2 == 0 ? -1 : 1;
    }

    /// Runs on for a step of h seconds.
    public void Step(double h, Railway railway)
    {
        var c = Controls;
        // (Its ditch lights' flashing timed from its horn: their beat starting over as it's blown again after they'd stopped.)
        // (Its beat starting over as it's flashed again after a while dark: its horn blown, its crossing light pushed or switched to flash.)
        if ((c.Horn || c.Crossing || c.DitchFlash) && Math.Min(_sinceHorn, _sinceCrossing) > 120.0 && !_flashed)
            _flashing = 0.0;
        _flashed = c.DitchFlash;
        _sinceHorn = c.Horn ? 0.0 : _sinceHorn + h;
        _sinceCrossing = c.Crossing ? 0.0 : _sinceCrossing + h;
        _flashing += h;
        var leadFacing = LeadFacing;
        var lead = LeadUnit;
        Array.Copy(Extension, ExtensionBefore, Extension.Length);

        // (What each engine's asked to do: the lead consist the lead's controls, a working remote what it last heard, one that isn't
        // nothing; and the brake valves working the brake pipe, the lead's (towards what its handle asks) and each working remote's (the
        // lead's equalizing reservoir, as it last heard); then the air brake run on.)
        var leadCommand = LeadCommand();
        Array.Fill(_commands, default);
        if (Dp.Lead is { } leadGroup)
            foreach (var unit in leadGroup.Units)
                _commands[unit] = leadCommand;
        _valves.Clear();
        if (lead >= 0)
            _valves.Add(new BrakeValveAt(lead, AirBrake.Asked(c.Automatic), c.Emergency, true));
        foreach (var remote in Dp.Remotes)
            if (DistributedPower.Working(remote, Cars))
            {
                foreach (var unit in remote.Group.Units)
                    _commands[unit] = remote.Applied;
                _valves.Add(new BrakeValveAt(remote.Group.Head, remote.Applied.BrakePipe, remote.Applied.Emergency, false));
            }

        Air.Step(h, _valves, Consists(), c, lead, Hose);

        // (Head end power: its passenger cars' draw shared between the engines giving it, each no more than its alternator gives.)
        var (hepCars, hepEngines) = (0.0, 0);
        foreach (var car in Cars)
            if (car.Def.Electrical.Hep > 0.0)
                hepCars += car.Def.Electrical.Hep;
            else if (car.Systems is { Hep: true, State: EngineState.Running })
                hepEngines++;
        var hepEach = hepEngines > 0 ? hepCars / hepEngines : 0.0;

        // (The rail's grip where its head is (RailCondition): the leading axles meet it as it is, those behind find it cleaner, and
        // sanded by an engine ahead of them; its head wearing the leaves' film off the rail as it runs.)
        var backwards = Speed < 0.0;
        var headCar = backwards ? Cars.Count - 1 : 0;
        var (headLeg, headAlong) = Path.At(CentreOf(headCar));
        var headPlace = railway.Place(headLeg, headAlong).At;
        var headGrip = railway.Condition.At(headLeg.Segment, headPlace.X, headPlace.Z);
        railway.Condition.RunOver(headLeg.Segment);
        // (Its plow, at its leading car's leading end, clears the track up to there; the snow it meets is read a little ahead of that,
        // so not where it's just cleared.)
        var halfHead = Cars[headCar].Def.Length * 0.5;
        var ahead = backwards ? 1.0 : -1.0;
        var (plowLeg, plowAlong) = Path.At(CentreOf(headCar) + ahead * halfHead);
        var (meetLeg, meetAlong) = Path.At(CentreOf(headCar) + ahead * (halfHead + PlowReadsAhead));
        var meetPlace = railway.Place(meetLeg, meetAlong).At;
        var (snowDepth, snowDensity) = railway.Condition.SnowAt(meetLeg.Segment, meetLeg.Forward ? meetAlong : meetLeg.Length - meetAlong,
            meetPlace.X, meetPlace.Y, meetPlace.Z);
        var plowSegmentAlong = plowLeg.Forward ? plowAlong : plowLeg.Length - plowAlong;
        // (Just put down (placed, or loaded): the snow under its whole length cleared, as if it had plowed its way there, not the
        // consist standing buried in it.)
        if (_lastHead is null)
            ClearUnder(railway);
        if (_lastHead is var (lastSegment, lastAlong) && lastSegment == plowLeg.Segment.Id && Math.Abs(lastAlong - plowSegmentAlong) < 20.0)
            railway.Condition.Clear(plowLeg.Segment, lastAlong, plowSegmentAlong);
        _lastHead = (plowLeg.Segment.Id, plowSegmentAlong);
        if (_sandedAhead.Length != Cars.Count)
            _sandedAhead = new bool[Cars.Count];
        var sanding = false;
        for (var k = 0; k < Cars.Count; k++)
        {
            var at = backwards ? Cars.Count - 1 - k : k;
            _sandedAhead[at] = sanding;
            sanding |= Cars[at].Systems is { Sanding: true };
        }

        var slack = 0.0;
        var (carStart, overlap) = (Margin, Overlap);
        var refresh = _aiStep++ % AiRefresh == 0;
        for (var i = 0; i < Cars.Count; i++)
        {
            var car = Cars[i];
            var def = car.Def;
            // (Only its wheels on the rails grip them.)
            var railGrip = RailCondition.Axle(headGrip, backwards ? Cars.Count - 1 - i : i, _sandedAhead[i]) * car.OnRails;
            // (Its middle as CentreOf has it, counted on from the car ahead's.)
            var centre = carStart + def.Length * 0.5 + slack;
            carStart += def.Length - overlap;
            if (i < Extension.Length)
                slack += Extension[i];
            var mass = car.Mass;
            _inertia[i] = mass * (car.IsLocomotive ? 1.15 : 1.05);
            var (pushing, holding) = (0.0, 0.0);
            var v = Velocity[i];
            var mph = Math.Abs(v) * RailWerkz.Core.Settings.Units.MphPerMetrePerSecond;

            // (Its body on its springs, settling where its load presses them, bouncing as it's loaded or emptied: its mass on its two
            // trucks' springs, lightly damped by their snubbers.)
            if (def.Trucks is not null)
            {
                var omega = Math.Sqrt(2.0 * def.Truck.Springs / mass);
                car.SagRate += (omega * omega * (car.RestingSag - car.Sag) - 2.0 * def.Truck.Snubbing * omega * car.SagRate) * h;
                car.Sag += car.SagRate * h;
            }

            // (Its brakes: its shoes pressed on its wheels by its cylinder (AirBrake; its braking ratio of its loaded weight at
            // RatioPressure) and its handbrake as it's wound on; what that holds it back with, their grip on the wheels, falls with speed
            // (cast iron much more than composition) and as its wheels get hot (fade). What it holds back with as it rolls heats its
            // wheels; the air cools them.)
            var wound = car.Handbrake ? 1.0 : 0.0;
            car.HandbrakeTaken += Math.Clamp(wound - car.HandbrakeTaken, -h / HandbrakeSeconds, h / HandbrakeSeconds);
            var rated = (def.Loads ? def.MassLoaded : def.MassEmpty) * Gravity;
            var shoes = (def.BrakeRatio * car.Cylinder / RatioPressure + def.HandbrakeRatio * car.HandbrakeTaken) * rated * _strength[i];
            var shoeBraking = shoes * ShoeGrip(def.Shoes, Math.Abs(v), car.WheelTemperature);
            // (No more than the rail's grip on its wheels lets it hold back (a quarter of its weight on dry rail, falling with speed as
            // traction's does): braked harder, its wheels lock and slide, holding back with less.)
            var brakeGrip = BrakeAdhesion * railGrip * mass * Gravity * (0.161 + 7.5 / (Math.Abs(v) * 3.6 + 44.0)) / (0.161 + 7.5 / 44.0);
            if (shoeBraking > brakeGrip && Math.Abs(v) > 0.3)
                shoeBraking = brakeGrip * SlidingShare;
            holding += shoeBraking + (1.0 - car.OnRails) * mass * Gravity * TiesDrag;
            var wheels = Math.Max(def.Axles, 1) * 2;
            var cooling = (StillCooling + MovingCooling * Math.Abs(v)) * def.Truck.WheelSurface * wheels * (car.WheelTemperature - Ambient);
            car.WheelTemperature += (shoeBraking * Math.Abs(v) - cooling) * h / (wheels * def.Truck.WheelMass * SteelHeat);

            var leading = i == headCar;
            // (Run as one (Ai): what's along the track worked out every AiRefresh steps, kept between.)
            Leg leg;
            double along, aheadX, aheadZ;
            if (!Ai || refresh || _aiRunning.Length != Cars.Count)
            {
                if (_aiRunning.Length != Cars.Count)
                    _aiRunning = new (double, double)[Cars.Count];
                double push, hold;
                (push, hold, leg, along, aheadX, aheadZ) = Running(railway, i, centre, leading, backwards, v, mph, mass);
                _aiRunning[i] = (push, hold);
                (pushing, holding) = (pushing + push, holding + hold);
            }
            else
            {
                (pushing, holding) = (pushing + _aiRunning[i].Push, holding + _aiRunning[i].Hold);
                (leg, along, aheadX, aheadZ) = (default, 0.0, 1.0, 0.0);
            }

            // (Off the rails? What pushes it sideways, each its own way across the curve (out: over speed for the cant, its couplers
            // pushed; in: under speed, its couplers pulled; the crosswind as it blows), so they cancel as much as they add; then the
            // track's roughness knocking it about at speed, the worse way. What holds the wheel it's pushed against down: its weight,
            // more or less as the body leans towards that wheel or away.)
            if (car.Derailed == Derailment.None && !Ai && !car.TrucksOff)
            {
                var margin = Tuning.Gentle ? GentleMargin : 1.0;
                var weight = mass * Gravity;
                var (curve, inX, inZ) = CurvatureUnder(railway, centre, def);
                var unbalanced = mass * (v * v * curve - Gravity * Math.Sin(Math.Abs(Railway.Roll(leg, along))));
                var (aheadForce, behindForce) = (i > 0 ? CouplerForce[i - 1] : 0.0, i < CouplerForce.Length ? CouplerForce[i] : 0.0);
                // (Taking a coupling's shock: its couplers' push and pull leave it on the rails.)
                if (car.Shocked > 0.0)
                {
                    car.Shocked = Math.Max(car.Shocked - h, 0.0);
                    (aheadForce, behindForce) = (0.0, 0.0);
                }
                // (Each end's coupler lies across the car by half the angle the whole car turns through: its end's half a length from
                // its middle. Pulled, it draws the car inwards; pushed, outwards, as hard at the same angle (the couplers kept in line,
                // as aligning couplers keep them: VAMPIRE puts an empty car's L/V at 0.6 under 200 kips of buff on a 10° curve).)
                var angle = def.Length * 0.5 * curve;
                var coupled = -(aheadForce + behindForce) * angle;
                var rough = weight * 0.04 * Math.Clamp(Math.Abs(v) / 30.0, 0.0, 1.5);
                // (The wind's push outwards: on the straight, whichever way it blows, there being no in or out.)
                var windOut = inX == 0.0 && inZ == 0.0 ? Math.Abs(car.SideForce) : -car.SideForce * (-aheadZ * inX + aheadX * inZ);
                // (What leans the body (on its middle, high up: the curve's pull and the wind) loads the wheels it leans towards; what its
                // couplers pull across it, low down, doesn't. Its leading axles take most of the push on the rail.)
                var onBody = unbalanced + windOut;
                var leaning = onBody * def.Ride.CgAt(car.Lading) / (weight * HalfGauge);
                var net = onBody + coupled;
                var lateral = Math.Abs(net) + rough;
                var towards = Math.Clamp(net >= 0.0 ? leaning : -leaning, -0.95, 1.0);
                var climbing = lateral * 0.5 * 0.75 / (weight / 8.0 * (1.0 + towards));
                car.Climbing = climbing > NadalLimit * margin ? car.Climbing + h : Math.Max(car.Climbing - h, 0.0);
                var buffed = -Math.Min(aheadForce, behindForce);
                var neighbourLading = i > 0 && aheadForce < behindForce ? Cars[i - 1].Lading : i + 1 < Cars.Count ? Cars[i + 1].Lading : car.Lading;
                if (Math.Abs(leaning) > margin)
                    car.Derailed = Derailment.Rolled;
                else if (car.Climbing > ClimbFor * margin)
                    car.Derailed = Math.Abs(coupled) > Math.Abs(onBody) ? (aheadForce + behindForce > 0.0 ? Derailment.StringLined : Derailment.Jackknifed) : Derailment.Climbed;
                else if (buffed > 0.0 && Math.Abs(car.Lading - neighbourLading) > 0.5 && RunInSolid(aheadForce < behindForce ? i - 1 : i, buffed, margin))
                    car.Derailed = Derailment.Overrode;
                else if (railway.Damage.At(leg.Segment, leg.Forward ? along : leg.Length - along))
                    car.Derailed = Derailment.DamagedTrack;
            }

            // (Snow on the track, at the leading car: cutting it free and throwing it aside, its share of what's ahead as its plow does,
            // worse with speed (the snow's flung faster) and as it packs harder in a deep drift in front of it, till it stalls. Backing off
            // breaks the packing: a run at it again goes further.)
            if (leading && !Ai)
            {
                car.SnowAhead = snowDepth;
                if (snowDepth > 0.02)
                {
                    var plow = PlowShare(def.Plow, snowDepth);
                    var area = def.Width * Math.Min(snowDepth, 4.0);
                    var packs = snowDepth > 0.6 && Math.Abs(v) < 4.0 && Math.Sign(v) == Math.Sign(Speed) && Math.Abs(v) > 0.05;
                    car.SnowPacked = Math.Clamp(car.SnowPacked + (packs ? h * (snowDepth - 0.5) * 0.4 : -h * 0.5), 0.0, 1.0);
                    var shear = SnowShear * (snowDensity / 250.0) * (1.0 + 4.0 * car.SnowPacked);
                    holding += area * plow * (shear + snowDensity * v * v);
                }
                else
                    car.SnowPacked = Math.Max(car.SnowPacked - h * 0.5, 0.0);
            }
            else
                (car.SnowAhead, car.SnowPacked) = (0.0, 0.0);

            if (car.Systems is { } systems)
            {
                // (Its systems run on as it's asked: its battery, its engine, its governor, its sanders; the lead's lamps drawing on its
                // supply.)
                var asks = _commands[i];
                systems.Step(h, asks.Notch, asks.Reverser, asks.Dynamic, asks.Sand, LampAmps(i), i == LeadUnit && Controls.LeadSand);

                // (Traction: its main alternator's output (Load: a share of its full traction power, + towards the train's front). Its
                // load regulator builds it towards the notch's power, no faster than the alternator's field can come up, and never past
                // what the engine's turning out at its present speed less what its auxiliaries take (its base load, its compressor while it
                // pumps, its fans, head end power) (so traction follows its engine's spool up); the reverser thrown over, taken off
                // through nought first. What it asks of its motors: the lesser of that power at its speed and the notch's share of its
                // starting effort, built up with the output. What it pulls with as its wheels' grip lets it (which falls with speed,
                // Curtius and Kniffler's; more with sand), its wheel slip control cutting it back while they spin.)
                // (Back from dynamic braking, its grids unloaded, it switches over for DynamicSetupSeconds, its traction off, before its
                // power builds: going into dynamic reversed.)
                if (asks.Notch > 0 && asks.Dynamic <= 0.0 && car.DynamicLoad < 0.01 && car.DynamicSetup <= 0.0)
                    car.PowerSetup = Math.Min(car.PowerSetup + h, def.Motors.DynamicSetup);
                var powering = asks.Reverser != 0 && asks.Dynamic <= 0.0 && car.DynamicLoad < 0.01 && !asks.Emergency && !Air.PowerCutOff && systems.MakesPower
                    && !systems.Faults.HasFlag(LocoFault.Alternator) && car.PowerSetup >= def.Motors.DynamicSetup;
                var engine = def.Engine;
                // (Its Power and each notch's its traction's; its engine turns out its base auxiliaries' on top of that at any speed, so a
                // notch's whole power goes to its motors. What its auxiliaries take past their base (its compressor, its fans, head end
                // power) comes off its traction only as far as its engine can't cover both.)
                var full = def.Power;
                var baseLoad = def.Power * def.Motors.Auxiliary;
                var auxiliary = baseLoad + (car.Compressing ? def.Compressor.Draw : 0.0) + systems.FansOn * def.Cooling.FanDraw
                    + (systems is { Hep: true, State: EngineState.Running } ? Math.Min(hepEach, engine.HepPower) : 0.0);
                var notch = def.Power * engine.NotchPower[asks.Notch];
                var turning = Math.Max((def.Power * engine.PowerAt(systems.Revs) + baseLoad) * systems.PowerShare - auxiliary, 0.0);
                var want = powering && full > 0.0 ? Math.Min(notch, turning) / full * asks.Reverser * leadFacing : 0.0;
                car.Load = Excited(car.Load, want, h, def.Motors);
                var grip = def.Adhesion * railGrip * (1.0 + (LocoSystems.SandGrip - 1.0) * systems.Sanded) * mass * Gravity
                    * (0.161 + 7.5 / (Math.Abs(v) * 3.6 + 44.0)) / (0.161 + 7.5 / 44.0);
                var load = Math.Abs(car.Load);
                var built = notch > 0.0 ? Math.Min(load * full / notch, 1.0) : 0.0;
                var asked = Math.Min(def.StartingEffort * engine.NotchPower[asks.Notch] * built, full * load / Math.Max(Math.Abs(v), 0.1));
                if (!def.Ac)
                    asked = Math.Min(asked, FieldEffort(car, def, Math.Abs(v)));
                var motors = Motors(car, def);
                var pull = Math.Sign(car.Load) * systems.Adhere(asked * motors, grip, h);
                pushing += pull;

                // (Dynamic brake, its engine running on line, neither in emergency nor its power cut off (its PCS: either drops it at
                // once): set up first, its traction off, for DynamicSetupSeconds, then its grids loading towards what's asked. A blended
                // engine's asked for the more of its handle and its own share of a train brake application, its throttle at idle. What
                // it holds back with: its most effort from its DynamicFull speed up (less below it, towards nought standing), and no
                // more than its grids' power over its speed.)
                var speed = Math.Abs(v);
                var applied = Math.Max(car.Pilot - car.Bailed, 0.0);
                var blend = def.Blended && asks.Notch == 0 ? Math.Min(applied / BlendFull, 1.0) : 0.0;
                var dynamicCut = asks.Emergency || Air.PowerCutOff;
                var dynamicWant = asks.Reverser != 0 && systems.MakesPower && !dynamicCut && def.DynamicEffort > 0.0
                    && !systems.Faults.HasFlag(LocoFault.DynamicBrake) && systems.In(LocoSwitch.DynamicBrake) ? Math.Max(asks.Dynamic, blend) : 0.0;
                if (dynamicCut)
                    car.DynamicLoad = 0.0;
                if (dynamicWant > 0.0 && Math.Abs(car.Load) < 0.01)
                    car.DynamicSetup = Math.Min(car.DynamicSetup + h, def.Motors.DynamicSetup);
                else if (dynamicWant <= 0.0 && car.DynamicLoad < 0.01)
                    car.DynamicSetup = 0.0;
                if (car.DynamicSetup > 0.0 || car.DynamicLoad >= 0.01)
                    car.PowerSetup = 0.0;
                var grids = car.DynamicSetup >= def.Motors.DynamicSetup ? dynamicWant : 0.0;
                car.DynamicLoad += Math.Clamp(grids - car.DynamicLoad, -h / def.Motors.DynamicUp, h / def.Motors.DynamicUp);
                var most = def.DynamicEffort * Math.Min(speed / Math.Max(def.DynamicFull, 0.1), 1.0);
                // (No more than its wheels' grip on the rail: past that they'd slide.)
                var braking = Math.Min(Math.Min(most, def.DynamicPower / Math.Max(speed, 0.1)) * car.DynamicLoad * motors, grip);
                // (Its grids heated by what it holds back with, cutting it back once they're too hot.)
                braking *= systems.Grids(h, braking * speed * MotorEfficiency);
                holding += braking;

                // (Its dynamic brake interlock: while its dynamic brake's on, its control valve's application is held off its own
                // cylinders (dynamic and air together would slide its wheels; its independent still applies them, and the cars' brakes
                // are untouched). A blended engine's is held off as far as its dynamic brake makes up for it, air making up the rest.)
                if (def.Blended)
                {
                    var air = def.BrakeRatio * applied / RatioPressure * rated * _strength[i] * ShoeGrip(def.Shoes, speed, car.WheelTemperature);
                    car.AutoHeld = air > 0.0 ? Math.Clamp(braking / air, 0.0, 1.0) : 0.0;
                }
                else
                    car.AutoHeld = car.DynamicLoad > 0.05 ? 1.0 : 0.0;

                // (Its motors heated by their current (as the square of what they're working with against their continuous effort; the
                // one cut out, none), cooled by their blowers: a protected engine's at full while its engine runs, an unprotected one's
                // with its engine's speed (so lugging a heavy train in a low notch overheats them).)
                car.Effort = Math.Abs(pull) + braking;
                Electrics(car, def, Math.Abs(pull) * speed, braking * speed);
                var share = car.MotorCutOut ? 0.0 : car.Effort / Math.Max(def.ContinuousEffort, 1.0);
                var m = def.Motors;
                var blowing = systems.State != EngineState.Running ? m.StillBlowing : def.MotorProtection ? 1.0 : m.IdleBlowing + (1.0 - m.IdleBlowing) * systems.Revs;
                car.MotorTemperature += (share * share * (m.MotorLimit - Ambient) - blowing * (car.MotorTemperature - Ambient)) * h / m.MotorSettles;
                if (!def.MotorProtection)
                    car.MotorCutOut = car.MotorCutOut ? car.MotorTemperature >= m.MotorLimit - CutInBelow : car.MotorTemperature >= m.MotorLimit + CutOutPast;

                // (Its engine's fuel, water and oil, for what it's turning out: its auxiliaries and its traction.)
                systems.Run(h, auxiliary + Math.Abs(car.Load) * full, Math.Abs(car.Load));
            }

            (_pushing[i], _holding[i]) = (pushing, holding);
        }


        var front = 0.0;
        if (Ai)
            front = StepAsOne(h);
        else
        {
            // (Each substep: every coupling's pull from how it's stretched now; every car's new speed from all that's on it; then every
            // coupling stretched by how its two cars moved (semi-implicit Euler).)
            if (_knuckleHolds.Length != _pull.Length)
                (_knuckleHolds, _gears) = (new double[_pull.Length], new DraftGear[_pull.Length]);
            var gentle = Tuning.Gentle ? 1.5 : 1.0;
            var stiffest = DraftGear.Coupled(DraftGear.Usual, DraftGear.Usual).SolidStiffness;
            for (var k = 0; k < _knuckleHolds.Length; k++)
            {
                _knuckleHolds[k] = gentle * Math.Min(Cars[k].KnuckleStrength(rear: true), Cars[k + 1].KnuckleStrength(rear: false));
                _gears[k] = DraftGear.Coupled(Cars[k].Def.Gear, Cars[k + 1].Def.Gear);
                stiffest = Math.Max(stiffest, _gears[k].SolidStiffness);
            }
            var substeps = Substeps(h, stiffest);
            var hs = h / substeps;
            for (var s = 0; s < substeps; s++)
            {
                for (var k = 0; k < _pull.Length; k++)
                {
                    var pull = Coupler(Extension[k], Velocity[k] - Velocity[k + 1], _gears[k]);
                    // (Pulled past what its knuckles hold, the weaker breaks: the coupling's let go, never to couple till it's replaced; its
                    // cars draw apart, the hose is pulled apart and the brakes go on in emergency, and the host splits the train there.)
                    if (Coupled[k] && pull > _knuckleHolds[k])
                    {
                        if (Cars[k].KnuckleStrength(rear: true) <= Cars[k + 1].KnuckleStrength(rear: false))
                            Cars[k].SetKnuckleBroken(rear: true, true);
                        else
                            Cars[k + 1].SetKnuckleBroken(rear: false, true);
                        (Coupled[k], Apart[k]) = (false, true);
                    }

                    _pull[k] = Coupled[k] ? pull : Math.Min(pull, 0.0);
                }
                for (var i = 0; i < Velocity.Length; i++)
                {
                    var active = _pushing[i] + (i > 0 ? _pull[i - 1] : 0.0) - (i < _pull.Length ? _pull[i] : 0.0);
                    var (v, passive) = (Velocity[i], _holding[i]);
                    double next;
                    if (Math.Abs(v) < Still)
                        next = Math.Abs(active) <= passive ? 0.0 : v + (active - Math.Sign(active) * passive) / _inertia[i] * hs;
                    else
                    {
                        next = v + (active - Math.Sign(v) * passive) / _inertia[i] * hs;
                        if (Math.Sign(next) != Math.Sign(v))
                            next = 0.0;
                    }

                    Velocity[i] = next;
                    Cars[i].Rolled += next * hs;
                }

                for (var k = 0; k < Extension.Length; k++)
                    Extension[k] += (Velocity[k] - Velocity[k + 1]) * hs;
                front += Velocity[0] * hs;
            }

            Array.Copy(_pull, CouplerForce, _pull.Length);
        }

        // (Each uncoupled coupling: drawn apart far enough, its knuckles couple again as they meet; its hose, still joined, pulled apart
        // once its cars have drawn past its reach.)
        for (var k = 0; k < Coupled.Length; k++)
        {
            if (Coupled[k])
                continue;
            if (Extension[k] > FreeSlack + ArmedPast)
                Apart[k] = true;
            else if (Apart[k] && Extension[k] <= 0.0 && Couples(k))
                Couple(k);
            if (Hose[k] && Extension[k] > FreeSlack + HoseReach)
                Hose[k] = false;
        }

        // (Its front moved as its front car went, and its rear let out or drawn in to its cars' length as its couplings now have it. At
        // the end of the track, what's going on into it stopped there.)
        var moved = Path.Move(front);
        if (Math.Abs(moved - front) > 1e-9)
        {
            var end = front > 0.0 ? 0 : Cars.Count - 1;
            if (!OnPastEnd(end))
            {
                if (Math.Abs(Velocity[end]) > EndHolds(front > 0.0 ? Path.FrontLeg : Path.RearLeg.Reversed) && Cars[end].Derailed == Derailment.None)
                    Cars[end].Derailed = Derailment.EndOfTrack;
                Stop(Math.Sign(front));
            }
        }
        var pushed = Path.Fit(LengthOf(Cars) + 2.0 * Margin + Extension.Sum());
        if (pushed > 0.0 && !OnPastEnd(Cars.Count - 1))
        {
            if (Math.Abs(Velocity[^1]) > EndHolds(Path.RearLeg.Reversed) && Cars[^1].Derailed == Derailment.None)
                Cars[^1].Derailed = Derailment.EndOfTrack;
            Stop(-1);
        }

        LastMoved = moved + pushed;
        OffTheRails(railway);
        Odometer += LastMoved;
        var easing = Math.Exp(-h / CorrectionEase);
        Correction *= easing;
        for (var k = 0; k < SlackCorrection.Length; k++)
            SlackCorrection[k] *= easing;
    }

    /// A host's state taken into a joined player's copy, as it was so many steps ago (Net.HostClock), and run on to now: its path, each
    /// car's speed and each coupling's stretch, its controls (but those of the player driving it, whose own go into it as they're set),
    /// and, where they come, its engines' loads and systems and its brakes. Where that moves it, it's drawn where it was and let go of
    /// over CorrectionEase; a correction of EasedMost or more (too big for its path's margins) is a jump. How far it was out (metres: where
    /// it's put against where this copy had it, the correction still being eased in apart), and whether it jumped.
    public (double Error, bool Jumped) Take(TrainState state, bool driving, int steps, Railway railway)
    {
        // (Where it is, and where it's drawn: Correction behind; and each coupling's stretch as it's drawn.)
        var (was, before) = (Odometer, Odometer - Correction);
        var drawn = new double[Extension.Length];
        for (var k = 0; k < drawn.Length; k++)
            drawn[k] = Extension[k] + SlackCorrection[k];
        Path = state.Path;
        Odometer = state.Odometer;
        state.Velocity.CopyTo(Velocity, 0);
        state.Extension.CopyTo(Extension, 0);
        for (var i = 0; i < Cars.Count; i++)
            (Cars[i].FrontOff, Cars[i].RearOff) = state.Off is { } off && i < off.Length ? off[i] : (default, default);
        Lead(state.Lead);
        if (!driving)
            Controls.Set(state.Controls);
        if (state.Detail is { } detail)
        {
            for (var i = 0; i < Cars.Count; i++)
            {
                var (load, dynamicLoad, air, taken) = detail.Cars[i];
                (Cars[i].Load, Cars[i].DynamicLoad, Cars[i].HandbrakeTaken) = (load, dynamicLoad, taken);
                Cars[i].TakeAir(air);
                Cars[i].Lading = detail.Lading[i];
                if (detail.Locos[i] is { } loco)
                    Cars[i].Systems?.Take(loco);
                if (!driving)
                    Cars[i].Handbrake = detail.Handbrakes[i];
            }

            Dp.Take(detail.Dp);
            (Air.PowerCutOff, Air.Eot) = (detail.PowerCutOff, detail.Eot);
            for (var i = 0; i < Cars.Count && i < detail.Wheels.Length; i++)
                Cars[i].WheelTemperature = detail.Wheels[i];
            for (var i = 0; i < Cars.Count && i < detail.Motors.Length; i++)
                (Cars[i].MotorTemperature, Cars[i].MotorCutOut, Cars[i].DynamicSetup, Cars[i].PowerSetup) = detail.Motors[i];
            for (var i = 0; i < Cars.Count && i < detail.Cocks.Length; i++)
                (Cars[i].FrontCock, Cars[i].RearCock) = detail.Cocks[i];
            for (var i = 0; i < Cars.Count && i < (detail.Knuckles?.Length ?? 0); i++)
                (Cars[i].FrontKnuckleBroken, Cars[i].RearKnuckleBroken, Cars[i].FrontKnuckleOpen, Cars[i].RearKnuckleOpen) = ((detail.Knuckles![i] & 1) != 0,
                    (detail.Knuckles[i] & 2) != 0, (detail.Knuckles[i] & 4) != 0, (detail.Knuckles[i] & 8) != 0);
            for (var k = 0; k < Coupled.Length && k < detail.Couplings.Length; k++)
                (Coupled[k], Hose[k], Apart[k]) = ((detail.Couplings[k] & 1) != 0, (detail.Couplings[k] & 2) != 0, (detail.Couplings[k] & 4) != 0);
        }

        for (var s = 0; s < Math.Clamp(steps, 0, MostAhead); s++)
            Step(Simulation.Step, railway);
        var correction = Odometer - before;
        var jumped = Math.Abs(correction) >= EasedMost;
        Correction = jumped ? 0.0 : correction;
        // (Each coupling drawn as it was, let go of; all put right at once if, with the train's own, they'd draw its rear past its path's
        // margin.)
        var slack = 0.0;
        for (var k = 0; k < drawn.Length; k++)
            slack += SlackCorrection[k] = drawn[k] - Extension[k];
        if (jumped || Math.Abs(Correction) + Math.Abs(slack) > Margin * 0.9)
            Array.Clear(SlackCorrection);
        return (Odometer - was, jumped);
    }

    /// The most steps a host's state is run on when it's taken in (half a second: past a frame as long as a hitch); the most a
    /// correction's eased in by (metres: half its path's margin, so where it's drawn stays on its path).
    public const int MostAhead = 60;
    public const double EasedMost = Margin * 0.5;

    /// Its cars all stopped where they are (run up against a wreck it can't go into).
    internal void Halt() => Array.Clear(Velocity);

    /// One of its cars hit something on the track, losing so much momentum (newton-seconds, the way it's going): slowed by it, the
    /// cars coupled to it jolted after it through their couplers.
    internal void Strike(int car, double impulse)
    {
        var v = Velocity[car];
        var next = v - impulse / (Cars[car].Mass * 1.05);
        Velocity[car] = Math.Sign(next) != Math.Sign(v) ? 0.0 : next;
    }

    /// Every car going one way (+1 towards the front, -1 the rear) stopped: the train's come up against the end of the track.
    /// What holds a car back and pushes it along as it runs, apart from its brakes and engines (newtons, its push + towards the train's
    /// front): gravity on its grade, Davis's rolling and journal resistance and the curve's, the air's drag on it (and the crosswind on
    /// its side, SideForce, its flanges pressed by it); and where it is (its leg, how far along it), and the way ahead there (flat).
    private (double Pushing, double Holding, Leg Leg, double Along, double AheadX, double AheadZ) Running(Railway railway, int i, double centre, bool leading,
        bool backwards, double v, double mph, double mass)
    {
        var (pushing, holding) = (0.0, 0.0);
        var car = Cars[i];
        var def = car.Def;
        // (Gravity on its grade, and how sharply the track curves under it.)
        var (leg, along) = Path.At(centre);
        var (place, way) = railway.Place(leg, along);
        pushing -= mass * Gravity * way.Y;

        // (Davis: rolling and journal resistance, pounds a ton; the curve's 0.8 lb a ton a degree.)
        var tons = mass / KgPerTon;
        var perAxle = tons / Math.Max(def.Axles, 1);
        var b = car.IsLocomotive ? 0.03 : 0.045;
        var poundsPerTon = 1.3 + 29.0 / perAxle + b * mph;
        var degrees = 1746.4 * Railway.Curvature(leg, along);
        holding += (poundsPerTon + 0.8 * degrees) * tons * NewtonsPerPound;

        // (The air: the train's speed less the wind's along the track (gusts and all, where the car is), on its face: clean air's drag
        // at the head, the slipstream's behind it, and clean air's again on as much of it as stands taller than the car ahead; open
        // cars running empty catch it in their bodies. The crosswind on its side pushes its flanges against the rail (more
        // resistance) and leans on it.)
        var (windX, windZ) = railway.Condition.Weather?.GustAt(place.X, place.Z) ?? (0.0, 0.0);
        var flat = Math.Sqrt(way.X * way.X + way.Z * way.Z);
        var (aheadX, aheadZ) = flat > 1e-6 ? (way.X / flat, way.Z / flat) : (1.0, 0.0);
        var airOf = def.Air;
        var face = airOf.FrontAt(car.Lading);
        var neighbour = backwards ? i + 1 : i - 1;
        var shielded = neighbour >= 0 && neighbour < Cars.Count ? Cars[neighbour].Def.Air.FrontAt(Cars[neighbour].Lading) : 0.0;
        var dragArea = leading ? airOf.Drag * face : airOf.Slipstream * face + airOf.Drag * Math.Max(face - shielded, 0.0);
        if (airOf.Scoops && car.Lading < 0.5)
            dragArea *= 1.0 + 1.5 * (1.0 - car.Lading * 2.0);
        var relative = v - (windX * aheadX + windZ * aheadZ);
        pushing -= 0.5 * VehicleAir.Density * dragArea * relative * Math.Abs(relative);
        var cross = windX * -aheadZ + windZ * aheadX;
        car.SideForce = 0.5 * VehicleAir.Density * airOf.SideDrag * airOf.SideAt(car.Lading) * cross * Math.Abs(cross);
        holding += FlangeFriction * Math.Abs(car.SideForce);
        return (pushing, holding, leg, along, aheadX, aheadZ);
    }

    /// Run as one (Ai), how often what's along the track under each car's worked out again (steps: a tenth of a second), and what it
    /// came to for each car (its push and hold, as Running has them); the steps counted.
    private const int AiRefresh = 12;
    private (double Push, double Hold)[] _aiRunning = [];
    private int _aiStep;

    /// A step of h seconds for a train run as one (Ai): every car's pushes and holds summed, the whole train's one new speed from them,
    /// every car at it; no coupler forces. How far its front's moved.
    private double StepAsOne(double h)
    {
        var (active, passive, inertia) = (0.0, 0.0, 0.0);
        for (var i = 0; i < Velocity.Length; i++)
            (active, passive, inertia) = (active + _pushing[i], passive + _holding[i], inertia + _inertia[i]);
        var v = Velocity.Length > 0 ? Velocity[0] : 0.0;
        double next;
        if (Math.Abs(v) < Still)
            next = Math.Abs(active) <= passive ? 0.0 : v + (active - Math.Sign(active) * passive) / inertia * h;
        else
        {
            next = v + (active - Math.Sign(v) * passive) / inertia * h;
            if (Math.Sign(next) != Math.Sign(v))
                next = 0.0;
        }

        Array.Fill(Velocity, next);
        foreach (var car in Cars)
            car.Rolled += next * h;
        Array.Clear(CouplerForce);
        return next * h;
    }

    /// How hard wheels on the ties hold it back (a share of the weight on them: a loose car at 10 mph stops in about 50 ft); how fast a car
    /// off the rails must be going to carry on past the end of the track (metres a second); how far ahead of its truck's middle its leading
    /// axle meets a derail.
    private const double TiesDrag = 0.12, CarriesOn = 0.3, AxleAhead = 0.9;

    /// The derails under it (Derails.Under), found again each step.
    private readonly List<(DerailAt Derail, double Back, bool FrontWay)> _derails = [];

    /// Whether its end car, off the rails, goes on past the end of the track (into a wreck: Simulation.Derailments): the end only stops
    /// wheels that are on the rails.
    private bool OnPastEnd(int end)
    {
        if (!Cars[end].TrucksOff || Math.Abs(Velocity[end]) < CarriesOn)
            return false;
        Cars[end].Derailed = Derailment.Derail;
        return true;
    }

    /// The step's end for wheels off the rails: each truck off moved on aside as far as it's been dragged; each on them that's met a derail
    /// on its rail coming the way it catches, put off; one going too fast for that, thrown into a wreck; and couplers bent too far, parted.
    private void OffTheRails(Railway railway)
    {
        var off = Cars.Exists(c => c.TrucksOff);
        _derails.Clear();
        if (railway.Derails.Any && Array.Exists(Velocity, v => v != 0.0))
        {
            railway.Derails.Under(Path, _derails);
            _derails.RemoveAll(d => !railway.Derails.IsOn(d.Derail.Id));
        }

        if (!off && _derails.Count == 0)
            return;
        var (start, slack, slackBefore) = (Margin, 0.0, 0.0);
        for (var i = 0; i < Cars.Count; i++)
        {
            var car = Cars[i];
            var centre = start + car.Def.Length * 0.5;
            start += car.Def.Length - Overlap;
            var (now, before) = (centre + slack, centre + slackBefore + LastMoved);
            if (i < Extension.Length)
                (slack, slackBefore) = (slack + Extension[i], slackBefore + ExtensionBefore[i]);
            car.FrontOff = After(car.FrontOff, car.Def.FrontTruck);
            car.RearOff = After(car.RearOff, car.Def.RearTruck);
            if (car.TrucksOff && Math.Abs(Velocity[i]) > Tuning.Now.WreckSpeed && car.Derailed == Derailment.None)
                car.Derailed = Derailment.Derail;

            TruckOff After(TruckOff truck, double place)
            {
                var gone = before - now;
                if (truck.Off)
                    return truck.Moved(gone * car.Facing);
                if (gone == 0.0)
                    return truck;
                var way = Math.Sign(gone);
                var (from, to) = (before - place * car.Facing - way * AxleAhead, now - place * car.Facing - way * AxleAhead);
                foreach (var (derail, back, frontWay) in _derails)
                    if (frontWay == way > 0 && (way > 0 ? back <= from && back > to : back >= from && back < to))
                        return new TruckOff((derail.Left ? 0.01 : -0.01) * way * car.Facing, way * car.Facing).Moved(way * car.Facing * Math.Abs(back - to));
                return truck;
            }
        }

        for (var k = 0; k < Coupled.Length; k++)
            if (Coupled[k] && TooBent(k))
            {
                Uncouple(k);
                Hose[k] = false;
            }
    }

    private void Stop(int way)
    {
        for (var i = 0; i < Velocity.Length; i++)
            if (Math.Sign(Velocity[i]) == way)
                Velocity[i] = 0.0;
    }

    /// How many substeps a step of h seconds takes, for its lightest car's couplings once they're solid to swing no more than MostSwing
    /// in one (it's coupled at both ends at worst).
    private int Substeps(double h, double stiffest)
    {
        var lightest = _inertia.Length > 0 ? _inertia.Min() : 1.0;
        return Math.Max(FewestSubsteps, (int)Math.Ceiling(h * Math.Sqrt(2.0 * stiffest / lightest) / MostSwing));
    }

    /// Whether a buffed coupling (pushed together this hard, newtons) has been run in past its draft gears' travel, solid, and as hard
    /// as they take to get there (by margin more with Gentle wrecks).
    private bool RunInSolid(int k, double buffed, double margin)
    {
        var gear = DraftGear.Coupled(Cars[k].Def.Gear, Cars[k + 1].Def.Gear);
        return -Extension[k] - FreeSlack > gear.Travel && buffed > gear.Stiffness * gear.Travel * margin;
    }

    /// A coupling's pull (newtons, + stretched, - bunched) at how far it's stretched from centred and how fast (metres a second, +
    /// coming apart): nothing within its knuckles' play; then its draft gears' rate, and solid's past their travel, each giving back
    /// only Unloading of it as it eases off (friction), with damping; never pushing while it's stretched, nor pulling while bunched.
    private static double Coupler(double extension, double rate, DraftGear gear)
    {
        var engaged = Math.Abs(extension) - FreeSlack;
        if (engaged <= 0.0)
            return 0.0;
        var way = Math.Sign(extension);
        var solid = engaged > gear.Travel;
        var spring = solid ? gear.Stiffness * gear.Travel + gear.SolidStiffness * (engaged - gear.Travel) : gear.Stiffness * engaged;
        var holding = Math.Clamp(1.0 + rate * way / LetGo, 0.0, 1.0);
        var force = way * spring * (Unloading + (1.0 - Unloading) * holding) + (solid ? gear.SolidDamping : gear.Damping) * rate;
        return way > 0 ? Math.Max(force, 0.0) : Math.Min(force, 0.0);
    }

    /// A traction motor's (and its gearing's) efficiency, and its armature's and fields' resistance (ohms: its volts at standstill); a DC
    /// engine's motors' field current in dynamic brake at full (amps) and those fields' resistance in series (ohms); an AC engine's DC
    /// link held at this share of its most volts, rising to all of it with its load; and the shares of its most volts a DC engine's
    /// motors' back EMF is shunted a step at, and goes back a step under (apart, so they don't hunt between steps).
    private const double MotorEfficiency = 0.92, MotorOhms = 0.04, FieldAmps = 700.0, FieldOhms = 0.15, LeastLink = 0.3, FieldUp = 0.97, FieldBack = 0.9;

    /// The speed (m/s) a DC engine's motors' back EMF reaches its main alternator's most volts at, at full field: as its power at its
    /// continuous effort and current would have it (each motor's E, its volts less its I·R, as its speed and its field).
    private static double FullFieldSpeed(VehicleDef def) =>
        def.MostVolts * MotorEfficiency * Math.Max(def.Axles, 1) * def.ContinuousAmps / Math.Max(def.ContinuousEffort, 1.0);

    /// A DC engine's motors' field step for its speed (metres a second): shunted a step as its back EMF nears its most volts (FieldUp),
    /// back a step once it'd be under FieldBack of it at the stronger field; and the most effort they can give (newtons): at its weakest
    /// field, only the current its most volts can drive through them over their back EMF (none at all once that's reached it).
    private static double FieldEffort(TrainCar car, VehicleDef def, double speed)
    {
        var steps = def.FieldSteps;
        var full = FullFieldSpeed(def);
        var k = Math.Clamp(car.Field, 0, steps.Length - 1);
        while (k < steps.Length - 1 && steps[k] * speed >= full * FieldUp)
            k++;
        while (k > 0 && steps[k - 1] * speed < full * FieldBack)
            k--;
        car.Field = k;
        var back = def.MostVolts * steps[k] * speed / full;
        if (k < steps.Length - 1)
            return double.MaxValue;
        var amps = Math.Max(def.MostVolts - back, 0.0) / MotorOhms;
        return def.ContinuousEffort * steps[k] * amps / Math.Max(def.ContinuousAmps, 1.0);
    }

    /// An engine's electrics for what it's pulling with and holding back with at the rail (watts): its motors' current, its main
    /// alternator's volts and current, and its grids' current (TrainCar.Amps, MainVolts, MainAmps, GridAmps).
    private static void Electrics(TrainCar car, VehicleDef def, double pulling, double holding)
    {
        var motors = Math.Max(def.Axles - (car.MotorCutOut ? 1 : 0), 1);
        var torque = car.Effort / Math.Max(def.ContinuousEffort, 1.0);
        var dynamic = car.DynamicLoad >= 0.01;
        if (!def.Ac)
        {
            var amps = torque * def.ContinuousAmps;
            if (dynamic)
            {
                (car.Amps, car.GridAmps) = (amps, amps);
                (car.MainAmps, car.MainVolts) = (FieldAmps * car.DynamicLoad, FieldAmps * car.DynamicLoad * FieldOhms);
                return;
            }

            // (Its motors' current for their effort at their field step (weaker, more amps for the same pull); its volts their back EMF
            // (as their speed and field) and their I·R, never past its most.)
            var field = def.FieldSteps[Math.Clamp(car.Field, 0, def.FieldSteps.Length - 1)];
            amps /= field;
            var speed = pulling > 0.0 && car.Effort > 0.0 ? pulling / car.Effort : 0.0;
            var back = def.MostVolts * field * speed / FullFieldSpeed(def);
            (car.Amps, car.GridAmps) = (amps, 0.0);
            (car.MainVolts, car.MainAmps) = (amps > 1.0 ? Math.Min(back + amps * MotorOhms, def.MostVolts) : 0.0, amps * motors);
            return;
        }

        var driven = Math.Abs(car.Load) >= 0.01 || dynamic;
        car.Amps = driven ? def.ContinuousAmps * Math.Sqrt(Magnetising * Magnetising + (1.0 - Magnetising * Magnetising) * torque * torque) : 0.0;
        var link = driven ? def.MostVolts * (LeastLink + (1.0 - LeastLink) * (dynamic ? car.DynamicLoad : Math.Abs(car.Load))) : 0.0;
        car.MainVolts = link;
        car.MainAmps = !dynamic && link > 0.0 ? pulling / MotorEfficiency / link : 0.0;
        car.GridAmps = dynamic && link > 0.0 ? holding * MotorEfficiency / link : 0.0;
    }

    /// An AC traction motor's magnetising current, a share of its rated current.
    private const double Magnetising = 0.25;

    /// What an engine's motors let it work with (a share of what it asks): a protected engine's cut back as they near their limit; an
    /// unprotected one's less its hottest motor while that's cut out.
    private static double Motors(TrainCar car, VehicleDef def)
    {
        if (!def.MotorProtection)
            return car.MotorCutOut ? (def.Axles - 1.0) / Math.Max(def.Axles, 1) : 1.0;
        var over = car.MotorTemperature - (def.Motors.MotorLimit - DerateFrom);
        return over <= 0.0 ? 1.0 : Math.Max(LeastDerate, 1.0 - over / DerateOver * (1.0 - LeastDerate));
    }

    /// A brake shoe's grip on a wheel's tread at a speed (metres a second) and the wheel's temperature (°C): composition shoes' fairly
    /// even with speed, cast iron's high standing and falling away fast (Karwatzki's form); either faded as the wheel gets hot.
    private static double ShoeGrip(BrakeShoes shoes, double speed, double temperature)
    {
        var kmh = speed * 3.6;
        var grip = shoes == BrakeShoes.CastIron ? 0.45 * (kmh + 100.0) / (5.0 * kmh + 100.0) : 0.30 * (1.0 + 0.25 / (1.0 + kmh / 16.0));
        var fade = temperature <= FadeFrom ? 1.0 : Math.Max(LeastFade, 1.0 - (temperature - FadeFrom) / (FadedAt - FadeFrom) * (1.0 - LeastFade));
        return grip * fade;
    }

    /// Each car's brakes against its kind's: most within a few percent (0.95 to 1.01), about one in thirty weak (0.75 to 0.85).
    private static double[] Strengths(int id, int count)
    {
        var strengths = new double[count];
        for (var k = 0; k < count; k++)
        {
            var x = (ulong)(uint)id * 0x9E3779B97F4A7C15UL + (ulong)k * 0xBF58476D1CE4E5B9UL + 0x94D049BB133111EBUL;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            x ^= x >> 31;
            var r = (x >> 11) * (1.0 / (1UL << 53));
            strengths[k] = r < 1.0 / 30.0 ? 0.75 + r * 30.0 * 0.1 : 0.95 + (r - 1.0 / 30.0) / (1.0 - 1.0 / 30.0) * 0.06;
        }

        return strengths;
    }

    /// What a car's lamps draw as they're switched (amps): its headlights as LampsOf has them lit, and its ditch lights.
    private double LampAmps(int car)
    {
        static double Head(Headlight h) => h switch { Headlight.Bright => LocoSystems.BrightAmps, Headlight.Medium => LocoSystems.MediumAmps, Headlight.Dim => LocoSystems.DimAmps, _ => 0.0 };
        var (front, rear, ditch) = LampsOf(car);
        return Head(front) + Head(rear) + (ditch ? LocoSystems.DitchAmps : 0.0);
    }

    /// How a car's headlights are lit by the lead engine's headlight switches (Controls.Front and Rear) through each engine's MU headlight
    /// setup switch (LocoSystems.MuLights), on its model's own ends (its short hood's, its front; its long hood's, its rear), and whether
    /// its ditch lights are (at its front, lit with its short hood's headlight from the lead's Front). The lead engine: set leading, its
    /// Front switch lights that end; single or middle, its Front its short hood's and its Rear its long hood's. Any engine set trailing
    /// (the lead too): its Rear switch, through the MU trainline, lights that end. None of any other car, nor of an engine set otherwise.
    /// An end whose headlight breaker's out (LocoSwitch.ShortHoodHeadlights, LongHoodHeadlights) stays dark.
    public (Headlight Front, Headlight Rear, bool Ditch) LampsOf(int car)
    {
        if (car < 0 || car >= Cars.Count || Cars[car].Systems is not { } systems)
            return (Headlight.Off, Headlight.Off, false);
        var (front, rear, ditch) = Switched(systems, car == LeadUnit);
        return (systems.In(LocoSwitch.ShortHoodHeadlights) ? front : Headlight.Off, systems.In(LocoSwitch.LongHoodHeadlights) ? rear : Headlight.Off, ditch);
    }

    /// How an engine's headlights are switched through its MU headlight setup switch, before its breakers.
    private (Headlight Front, Headlight Rear, bool Ditch) Switched(LocoSystems systems, bool lead)
    {
        var c = Controls;
        return systems.MuLights switch
        {
            MuLights.SingleOrMiddle when lead => (c.Front, c.Rear, (c.Ditch || c.DitchFlash) && c.Front != Headlight.Off),
            MuLights.LeadShortHood when lead => (c.Front, Headlight.Off, (c.Ditch || c.DitchFlash) && c.Front != Headlight.Off),
            MuLights.LeadLongHood when lead => (Headlight.Off, c.Front, false),
            MuLights.TrailShortHood => (c.Rear, Headlight.Off, false),
            MuLights.TrailLongHood => (Headlight.Off, c.Rear, false),
            _ => (Headlight.Off, Headlight.Off, false),
        };
    }

    /// Every engine's MU headlight setup switch set as a train's made up: the lead engine leading with the end away from the train's other
    /// engines (its short hood with none), the engine furthest from it trailing with its end away from the lead, every other in the middle;
    /// an engine alone, single.
    public void SetUpMuLights()
    {
        var engines = Enumerable.Range(0, Cars.Count).Where(k => Cars[k].Systems is not null).ToList();
        if (LeadUnit < 0 || engines.Count == 0)
            return;
        foreach (var k in engines)
            Cars[k].Systems!.Set(LocoSwitch.MuLights, (int)MuLights.SingleOrMiddle);
        var far = engines.MaxBy(k => Math.Abs(k - LeadUnit));
        if (far == LeadUnit)
            return;
        // (Which way along the train the far engine lies from the lead: +1 towards its rear, its higher places.)
        var away = Math.Sign(far - LeadUnit);
        // (A car's short hood (its model's front) points towards the train's front (-1) as it faces it, else towards its rear.)
        int ShortHoodWay(int k) => Cars[k].Facing > 0 ? -1 : 1;
        Cars[LeadUnit].Systems!.Set(LocoSwitch.MuLights, (int)(ShortHoodWay(LeadUnit) == -away ? MuLights.LeadShortHood : MuLights.LeadLongHood));
        Cars[far].Systems!.Set(LocoSwitch.MuLights, (int)(ShortHoodWay(far) == away ? MuLights.TrailShortHood : MuLights.TrailLongHood));
    }

    /// An alternator's output built towards what's wanted (signed) over a step of h seconds, as fast as its field comes up (its ExciteUp)
    /// or falls away (ExciteDown); wanted the other way, taken off through nought first.
    private static double Excited(double load, double want, double h, MotorsDef motors)
    {
        if (load != 0.0 && Math.Sign(want) != Math.Sign(load))
            return Math.Sign(load) * Math.Max(Math.Abs(load) - h / motors.ExciteDown, 0.0);
        var rate = Math.Abs(want) > Math.Abs(load) ? h / motors.ExciteUp : h / motors.ExciteDown;
        return load + Math.Clamp(want - load, -rate, rate);
    }
}

/// Why a car came off the rails: its flange climbed the rail, it rolled over, it was string-lined in or jackknifed out by its couplers
/// on a curve, its coupler overrode the next car's, it ran off the end of the track, it ran onto track a wreck had torn up, it was
/// hit too hard by another train, or a derail put it off.
public enum Derailment : byte
{
    None,
    Climbed,
    Rolled,
    StringLined,
    Jackknifed,
    Overrode,
    EndOfTrack,
    DamagedTrack,
    Collision,
    Derail,
}
