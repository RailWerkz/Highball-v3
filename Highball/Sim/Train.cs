namespace Highball.Sim;

/// One car or engine in a train: what it is, its livery, whether it's turned round (its front towards the train's rear), how full it
/// is, its handbrake and retainer; and its own state as the train runs: its air brake (AirBrake: its length of brake pipe, reservoirs,
/// cylinder and control valve; an engine's main and equalizing reservoirs and compressor besides), how far its handbrake's taken up, how much load its traction or dynamic brake has built up (a locomotive's), how far it's rolled, and how
/// far its body's down on its springs.
public sealed class TrainCar(VehicleDef def)
{
    public VehicleDef Def { get; } = def;
    public int LiveryIndex { get; set; }
    public bool Reversed { get; set; }
    public bool Handbrake { get; set; }

    /// How full it is (0 empty to 1 loaded: a car that carries a load; it can be changed as it runs).
    public double Lading { get; set; }

    /// Its road number (an engine's, painted on it; none, empty), and where it's bound (its destination tag: "None" till it's given one).
    public string RoadNumber { get; set; } = "";
    public string Destination { get; set; } = NoDestination;

    public const string NoDestination = "None";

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

    /// A shared truck's springs: how stiff each truck's two nests are together (newtons a metre: a 70-ton car's full load presses them
    /// about 1.75 in).
    public const double SpringRate = 9.0e6;

    /// How far its load presses its springs at rest (none on its own trucks, which are modelled as they ride).
    public double RestingSag => Def.Trucks is null ? 0.0 : (Mass - Def.MassEmpty) * 0.5 * 9.80665 / SpringRate;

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

    /// Its angle cocks, at its own front and rear (open as it's made: a train's end ones closed as it's put on the track); the one at its
    /// end towards its train's front or rear, as it faces.
    public AngleCock FrontCock { get; set; } = AngleCock.Open;
    public AngleCock RearCock { get; set; } = AngleCock.Open;

    public AngleCock CockAt(bool rear) => rear == (Facing > 0) ? RearCock : FrontCock;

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
    public double MainReservoir { get; internal set; } = AirBrake.MainCharged;
    public double Equalizing { get; internal set; } = AirBrake.Charged;
    public bool Compressing { get; internal set; }

    /// Its control valve's workings: how long its emergency vent stays open; its pipe a step ago and how fast it's falling, sensed; how
    /// long till it goes into emergency (less than nought, not going); where its pipe was when its quick service began (none, done); an
    /// engine's control valve's pressure bailed off.
    internal double VentLeft, LastPipe = AirBrake.Charged, Sensed, Tripping = -1.0, QuickFrom = double.NaN, Bailed;

    /// Its air brake as a host's snapshot carries it, and back (its valve's sensing started afresh, so the change isn't taken for a
    /// falling pipe).
    public AirState SaveAir() => new(BrakePipe, Auxiliary, EmergencyReservoir, Cylinder, Valve, Retainer, VentLeft, Pilot, Bailed, MainReservoir, Equalizing, Compressing);

    internal void TakeAir(AirState a)
    {
        (BrakePipe, Auxiliary, EmergencyReservoir, Cylinder, Valve, Retainer, VentLeft, Pilot, Bailed, MainReservoir, Equalizing, Compressing) =
            (a.BrakePipe, a.Auxiliary, a.Emergency, a.Cylinder, a.Valve, a.Retainer, a.VentLeft, a.Pilot, a.Bailed, a.MainReservoir, a.Equalizing, a.Compressing);
        (LastPipe, Sensed, Tripping, QuickFrom) = (BrakePipe, 0.0, -1.0, double.NaN);
    }

    public double HandbrakeTaken { get; internal set; }

    /// Its wheels' temperature (°C): heated by its brake shoes, cooled by the air, more the faster it goes (Train.Step).
    public double WheelTemperature { get; internal set; } = Train.Ambient;

    /// An engine's traction motors: the hottest one's temperature (°C), whether it's cut out (an engine without motor protection, too
    /// hot), and what they're working with now (newtons: pulling, or holding back in dynamic brake).
    public double MotorTemperature { get; internal set; } = Train.Ambient;
    public bool MotorCutOut { get; internal set; }
    public double Effort { get; internal set; }

    /// How much of its power its traction's built up to (-1 to 1, + pulling towards the train's front: its load control takes it off
    /// through nought before it builds the other way), and its dynamic brake's (0 to 1).
    public double Load { get; internal set; }
    public double DynamicLoad { get; internal set; }

    /// An engine's dynamic brake: how long it's been setting up (seconds: its grids load once it's been Train.DynamicSetupSeconds), and
    /// how much of its control valve's application is held off its cylinders (0 to 1: its interlock's, all of it while its dynamic
    /// brake's on; a blended engine's, as far as its dynamic brake makes up for it).
    public double DynamicSetup { get; internal set; }
    internal double AutoHeld;

    /// An engine's power coming back after its dynamic brake: how long it's been switching over (seconds: its traction builds once it's
    /// been Train.DynamicSetupSeconds, as going into dynamic takes; done from the start, so it's only after its dynamic brake's been on).
    public double PowerSetup { get; internal set; } = Train.DynamicSetupSeconds;

    /// How far it's rolled along the rails, metres (+ the train's front's way): what turns its wheels.
    public double Rolled { get; internal set; }

    /// A locomotive's own systems (its battery, engine, sand and wheel slip control: none for a car, or an engine with no power).
    public LocoSystems? Systems { get; } = def.Kind == VehicleKind.Locomotive && def.Power > 0.0 ? new LocoSystems(def) : null;

    /// A copy of it, as made up (its state fresh).
    public TrainCar Copy() => new(Def) { LiveryIndex = LiveryIndex, Reversed = Reversed, Lading = Lading, Handbrake = Handbrake, Destination = Destination };
}

/// What the lead engine's driver has set, sent down the train to every engine in it (multiple unit): the reverser (+1 forward, the
/// lead's front's way; -1 reverse; 0 neutral), the throttle notch (0 idle to 8), the dynamic brake (0 to 1: on, the throttle's
/// ignored), the automatic (train) brake (0 released, then the minimum reduction to full service; Emergency dumps the brake pipe), the
/// independent (the engines' own) brake (0 to 1), bail-off (held: the engines' share of the automatic let off), the sanders (every engine's); and the lead engine's lights: its headlight at its front and at its rear (each Off,
/// Dim or Bright) and its ditch lights.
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

    /// Its lead unit's horn blown (held), and its bell ringing.
    public bool Horn { get; set; }
    public bool Bell { get; set; }

    public const int Notches = 8;

    /// Every control set as another's are.
    public void Set(TrainControls c) =>
        (Reverser, Notch, Dynamic, Automatic, Emergency, Independent, Bail, Sand, Front, Rear, Ditch, Horn, Bell) =
        (c.Reverser, c.Notch, c.Dynamic, c.Automatic, c.Emergency, c.Independent, c.Bail, c.Sand, c.Front, c.Rear, c.Ditch, c.Horn, c.Bell);
}

/// A train's symbol, and its cars' road numbers and destinations (Train.Tags).
public sealed record TrainTags(string Symbol, string[] Numbers, string[] Destinations, string[] Horns, string[] Bells);

/// A train as a host's snapshot has it (Net.Protocol), for a joined player's copy to take in (Train.Take): the track it covers, how far
/// its front's gone, its controls, the engine it's driven from, each car's speed, each coupling's stretch, and, in some snapshots, its
/// details (TrainDetail).
public sealed record TrainState(TrackPath Path, double Odometer, TrainControls Controls, int Lead, double[] Velocity, double[] Extension, TrainDetail? Detail);

/// What a host's snapshot tells of a train's cars now and then (Protocol.DetailEvery): each car's handbrake, how full it is, its engine's
/// loads (traction, signed, and dynamic), its air brake and how far its handbrake's taken up, and its engine's systems (none for a car);
/// its distributed power; whether its power's cut off and how long the EOT's heard an emergency; each car's wheels' temperature, and
/// each engine's motors' (and whether its hottest's cut out); each car's angle cocks, and each coupling's knuckles locked, hose joined and
/// drawn apart (bits 1, 2 and 4).
public sealed record TrainDetail(bool[] Handbrakes, double[] Lading,
    (double Load, double DynamicLoad, AirState Air, double HandbrakeTaken)[] Cars, LocoState?[] Locos, DpState Dp, bool PowerCutOff, double Eot,
    double[] Wheels, (double Temperature, bool CutOut, double Setup, double PowerSetup)[] Motors, (AngleCock Front, AngleCock Rear)[] Cocks,
    byte[] Couplings);

/// How a headlight's switched.
public enum Headlight { Off, Dim, Bright }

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

    public const int NoDriver = -1;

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
        [.. Cars.Select(c => c.Bell)]);

    public void Take(TrainTags tags)
    {
        Symbol = tags.Symbol;
        for (var i = 0; i < Math.Min(Cars.Count, tags.Numbers.Length); i++)
            (Cars[i].RoadNumber, Cars[i].Destination, Cars[i].Horn, Cars[i].Bell) = (tags.Numbers[i], tags.Destinations[i], tags.Horns[i], tags.Bells[i]);
    }

    /// Its front car's speed (metres a second along the rails, + towards its front); how far its front went in its last step (a joined
    /// player's: since the last snapshot).
    public double Speed => Velocity.Length > 0 ? Velocity[0] : 0.0;
    public double LastMoved { get; internal set; }

    /// How far its front's gone along the rails since it was put on the track (metres, + towards its front): where a joined player's
    /// copy and the host's are told apart.
    public double Odometer { get; internal set; }

    /// How much further back than where it is it's drawn (metres along the rails): what a host's snapshot moved a joined player's copy
    /// by, let go of over CorrectionEase so the correction isn't seen as a jump.
    public double Correction { get; internal set; }

    /// How long a correction takes to be let go of, seconds.
    private const double CorrectionEase = 0.3;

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

    /// How far back from its path's front a car's middle is, its couplings closed up.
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
    /// and driver: else nobody's, its own first engine leading, its brakes on full), its distributed power as it's made (linked again,
    /// where it keeps a lead whose train had a remote linked).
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
            if (keeps.Dp.Remotes.Any(r => r.Link == DpLink.Linked))
                train.LinkDp();
            (train.Air.PowerCutOff, train.Air.Eot) = (keeps.Air.PowerCutOff, keeps.Air.Eot);
        }

        return train;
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

    // --- The couplings: AAR knuckles' play each way from centred, then two friction draft gears in series, then solid (v2's). ---

    /// The knuckles' play (metres; an inch in all); the draft gears' travel past it and their rate (about 600 klbf on each at full
    /// travel); the rate once they're solid; how much of their force friction lets them give back as they ease off (where a run-in's
    /// energy goes); their damping, and solid's; and how fast a coupling has to be easing off for its friction to let go wholly
    /// (metres a second: eased over, so it doesn't chatter).
    public const double FreeSlack = 0.0127;
    private const double GearTravel = 0.165, GearStiffness = 1.6e7, SolidStiffness = 1.5e8, Unloading = 0.45;
    private const double Damping = 6e5, SolidDamping = 2.5e6, LetGo = 0.02;

    /// How far through a substep the stiffest coupling's swing may go at most (radians; well inside what the stepping keeps steady), and
    /// how many substeps a step has at least.
    private const double MostSwing = 0.12;
    private const int FewestSubsteps = 10;

    /// Below this a car's standing (metres a second).
    private const double Still = 1e-4;

    /// How much a car's snubbers damp its bounce on its springs (a share of what would stop it dead).
    private const double SpringDamping = 0.12;

    // --- The brakes: shoes on the wheels' treads. ---

    /// The cylinder pressure a car's braking ratio is given at (psi: AAR's, for composition shoes), its handbrake's ratio (AAR's least,
    /// of its loaded weight), and how long its handbrake takes to wind on (seconds).
    private const double RatioPressure = 50.0, HandbrakeRatio = 0.11, HandbrakeSeconds = 4.0;

    /// The air round the train (°C); how much of a wheel takes the heat (kg: its rim and plate), steel's heat (J/kg·K), a wheel's
    /// surface in the air (m²), and how well the air cools it standing and for each metre a second it goes (W/m²·K).
    public const double Ambient = 15.0;
    private const double WheelMass = 250.0, SteelHeat = 460.0, WheelSurface = 0.6, StillCooling = 15.0, MovingCooling = 6.0;

    /// The wheel temperature its shoes start to fade at, and where they've faded to their least, and that least (a share of their grip).
    public const double FadeFrom = 315.0;
    private const double FadedAt = 540.0, LeastFade = 0.35;

    /// Each car's brakes against its kind's (a few percent either way, the odd one weak), drawn from the train's id and its place in
    /// it, so every player's copy has the same.
    private readonly double[] _strength = Strengths(id, cars.Count);

    // --- Traction: the main alternator, and what comes off the engine before it. ---

    /// How long the alternator's field takes to build from nought to full output, and to fall away (seconds); the dynamic brake's grids'.
    private const double ExciteUp = 6.0, ExciteDown = 3.0, DynamicUp = 5.0;

    /// How long an engine's dynamic brake takes to set up, its traction off, before its grids load (seconds: its motors' switchgear
    /// thrown over to braking, about); a blended engine's cylinder pressure at a full service, its dynamic brake's full share of it.
    public const double DynamicSetupSeconds = 4.0;
    private const double BlendFull = 64.0;

    /// What comes off an engine's power before traction: its base auxiliaries (its blowers, cooling, control; a share of its power),
    /// and its compressor while it pumps (watts).
    private const double BaseAuxiliary = 0.03, CompressorDraw = 45000.0;

    /// What a passenger car draws from head end power (watts: its lights, heat and air conditioning, about).
    public const double HepPerCar = 50000.0;

    // --- Traction motors: heated by their current, cooled by their blowers. ---

    /// The hottest a motor's insulation's rated for (°C: class H), and how long its temperature takes to settle (seconds). Worked at its
    /// continuous effort with its blowers at full, it settles at its limit; harder, it climbs past it at a rate that gives its short-time
    /// ratings (half as hard again, about ten minutes from cold).
    public const double MotorLimit = 180.0;
    private const double MotorSettles = 1200.0;

    /// A protected engine (its computer watching its motors) cutting its power back from DerateFrom short of the limit, to LeastDerate
    /// over DerateOver; an unprotected one's hottest motor cut out CutOutPast the limit, and back in once it's CutInBelow it (°C).
    private const double DerateFrom = 10.0, DerateOver = 25.0, LeastDerate = 0.4, CutOutPast = 15.0, CutInBelow = 20.0;

    /// An unprotected engine's blowers, driven from its engine: their least cooling, at idle (a share of what they give at notch 8);
    /// any engine's, stopped (only the air round them).
    private const double IdleBlowing = 0.35, StillBlowing = 0.15;

    private const double Gravity = 9.80665, KgPerTon = 907.18474, NewtonsPerPound = 4.4482216, MphPerMs = 2.2369363;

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

    /// Runs on for a step of h seconds.
    public void Step(double h, Railway railway)
    {
        var c = Controls;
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
        var (hepCars, hepEngines) = (0, 0);
        foreach (var car in Cars)
            if (car.Def.Group == VehicleLibrary.Passenger)
                hepCars++;
            else if (car.Systems is { Hep: true, State: EngineState.Running })
                hepEngines++;
        var hepEach = hepEngines > 0 ? hepCars * HepPerCar / hepEngines : 0.0;

        var slack = 0.0;
        for (var i = 0; i < Cars.Count; i++)
        {
            var car = Cars[i];
            var def = car.Def;
            var centre = CentreOf(i) + slack;
            if (i < Extension.Length)
                slack += Extension[i];
            var mass = car.Mass;
            _inertia[i] = mass * (car.IsLocomotive ? 1.15 : 1.05);
            var (pushing, holding) = (0.0, 0.0);
            var v = Velocity[i];
            var mph = Math.Abs(v) * MphPerMs;

            // (Its body on its springs, settling where its load presses them, bouncing as it's loaded or emptied: its mass on its two
            // trucks' springs, lightly damped by their snubbers.)
            if (def.Trucks is not null)
            {
                var omega = Math.Sqrt(2.0 * TrainCar.SpringRate / mass);
                car.SagRate += (omega * omega * (car.RestingSag - car.Sag) - 2.0 * SpringDamping * omega * car.SagRate) * h;
                car.Sag += car.SagRate * h;
            }

            // (Its brakes: its shoes pressed on its wheels by its cylinder (AirBrake; its braking ratio of its loaded weight at
            // RatioPressure) and its handbrake as it's wound on; what that holds it back with, their grip on the wheels, falls with speed
            // (cast iron much more than composition) and as its wheels get hot (fade). What it holds back with as it rolls heats its
            // wheels; the air cools them.)
            var wound = car.Handbrake ? 1.0 : 0.0;
            car.HandbrakeTaken += Math.Clamp(wound - car.HandbrakeTaken, -h / HandbrakeSeconds, h / HandbrakeSeconds);
            var rated = (def.Loads ? def.MassLoaded : def.MassEmpty) * Gravity;
            var shoes = (def.BrakeRatio * car.Cylinder / RatioPressure + HandbrakeRatio * car.HandbrakeTaken) * rated * _strength[i];
            var shoeBraking = shoes * ShoeGrip(def.Shoes, Math.Abs(v), car.WheelTemperature);
            holding += shoeBraking;
            var wheels = Math.Max(def.Axles, 1) * 2;
            var cooling = (StillCooling + MovingCooling * Math.Abs(v)) * WheelSurface * wheels * (car.WheelTemperature - Ambient);
            car.WheelTemperature += (shoeBraking * Math.Abs(v) - cooling) * h / (wheels * WheelMass * SteelHeat);

            // (Gravity on its grade, and how sharply the track curves under it.)
            var (leg, along) = Path.At(centre);
            var (_, way) = railway.Place(leg, along);
            pushing -= mass * Gravity * way.Y;

            // (Davis: rolling, journal and air resistance, pounds a ton; the curve's 0.8 lb a ton a degree.)
            var tons = mass / KgPerTon;
            var perAxle = tons / Math.Max(def.Axles, 1);
            var (b, area) = car.IsLocomotive ? (0.03, i == 0 ? 0.0024 * 120.0 : 0.0005 * 120.0) : (0.045, 0.0005 * 85.0);
            var poundsPerTon = 1.3 + 29.0 / perAxle + b * mph + area * mph * mph / (perAxle * Math.Max(def.Axles, 1));
            var degrees = 1746.4 * Railway.Curvature(leg);
            holding += (poundsPerTon + 0.8 * degrees) * tons * NewtonsPerPound;

            if (car.Systems is { } systems)
            {
                // (Its systems run on as it's asked: its battery, its engine, its governor, its sanders; the lead's lamps drawing on its
                // supply.)
                var asks = _commands[i];
                systems.Step(h, asks.Notch, asks.Reverser, asks.Dynamic, asks.Sand, LampAmps(i));

                // (Traction: its main alternator's output (Load: a share of its full traction power, + towards the train's front). Its
                // load regulator builds it towards what the notch asks of the engine, less what its auxiliaries take first (its base
                // load, its compressor while it pumps), no faster than the alternator's field can come up, and never past what the engine's
                // turning out at its present speed (so traction follows its engine's spool up); the reverser thrown over, taken off
                // through nought first. What it asks of its motors: the lesser of that power at its speed and the notch's share of its
                // starting effort, built up with the output. What it pulls with as its wheels' grip lets it (which falls with speed,
                // Curtius and Kniffler's; more with sand), its wheel slip control cutting it back while they spin.)
                // (Back from dynamic braking, its grids unloaded, it switches over for DynamicSetupSeconds, its traction off, before its
                // power builds: going into dynamic reversed.)
                if (asks.Notch > 0 && asks.Dynamic <= 0.0 && car.DynamicLoad < 0.01 && car.DynamicSetup <= 0.0)
                    car.PowerSetup = Math.Min(car.PowerSetup + h, DynamicSetupSeconds);
                var powering = asks.Reverser != 0 && asks.Dynamic <= 0.0 && car.DynamicLoad < 0.01 && !asks.Emergency && !Air.PowerCutOff && systems.MakesPower
                    && !systems.Faults.HasFlag(LocoFault.Alternator) && car.PowerSetup >= DynamicSetupSeconds;
                var engine = def.Engine;
                var full = def.Power * (1.0 - BaseAuxiliary);
                var auxiliary = def.Power * BaseAuxiliary + (car.Compressing ? CompressorDraw : 0.0) + systems.FansOn * LocoSystems.FanDraw
                    + (systems is { Hep: true, State: EngineState.Running } ? Math.Min(hepEach, engine.HepPower) : 0.0);
                var notch = Math.Max(def.Power * engine.NotchPower[asks.Notch] - def.Power * BaseAuxiliary, 0.0);
                var turning = Math.Max(def.Power * engine.PowerAt(systems.Revs) * systems.PowerShare - auxiliary, 0.0);
                var want = powering && full > 0.0 ? Math.Min(notch, turning) / full * asks.Reverser * leadFacing : 0.0;
                car.Load = Excited(car.Load, want, h);
                var grip = def.Adhesion * (systems.Sanding ? LocoSystems.SandGrip : 1.0) * mass * Gravity
                    * (0.161 + 7.5 / (Math.Abs(v) * 3.6 + 44.0)) / (0.161 + 7.5 / 44.0);
                var load = Math.Abs(car.Load);
                var built = notch > 0.0 ? Math.Min(load * full / notch, 1.0) : 0.0;
                var asked = Math.Min(def.StartingEffort * engine.NotchPower[asks.Notch] * built, full * load / Math.Max(Math.Abs(v), 0.1));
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
                    && !systems.Faults.HasFlag(LocoFault.DynamicBrake) ? Math.Max(asks.Dynamic, blend) : 0.0;
                if (dynamicCut)
                    car.DynamicLoad = 0.0;
                if (dynamicWant > 0.0 && Math.Abs(car.Load) < 0.01)
                    car.DynamicSetup = Math.Min(car.DynamicSetup + h, DynamicSetupSeconds);
                else if (dynamicWant <= 0.0 && car.DynamicLoad < 0.01)
                    car.DynamicSetup = 0.0;
                if (car.DynamicSetup > 0.0 || car.DynamicLoad >= 0.01)
                    car.PowerSetup = 0.0;
                var grids = car.DynamicSetup >= DynamicSetupSeconds ? dynamicWant : 0.0;
                car.DynamicLoad += Math.Clamp(grids - car.DynamicLoad, -h / DynamicUp, h / DynamicUp);
                var most = def.DynamicEffort * Math.Min(speed / Math.Max(def.DynamicFull, 0.1), 1.0);
                var braking = Math.Min(most, def.DynamicPower / Math.Max(speed, 0.1)) * car.DynamicLoad * motors;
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
                var share = car.MotorCutOut ? 0.0 : car.Effort / Math.Max(def.ContinuousEffort, 1.0);
                var blowing = systems.State != EngineState.Running ? StillBlowing : def.MotorProtection ? 1.0 : IdleBlowing + (1.0 - IdleBlowing) * systems.Revs;
                car.MotorTemperature += (share * share * (MotorLimit - Ambient) - blowing * (car.MotorTemperature - Ambient)) * h / MotorSettles;
                if (!def.MotorProtection)
                    car.MotorCutOut = car.MotorCutOut ? car.MotorTemperature >= MotorLimit - CutInBelow : car.MotorTemperature >= MotorLimit + CutOutPast;

                // (Its engine's fuel, water and oil, for what it's turning out: its auxiliaries and its traction.)
                systems.Run(h, auxiliary + Math.Abs(car.Load) * full);
            }

            (_pushing[i], _holding[i]) = (pushing, holding);
        }


        // (Each substep: every coupling's pull from how it's stretched now; every car's new speed from all that's on it; then every
        // coupling stretched by how its two cars moved (semi-implicit Euler).)
        var substeps = Substeps(h);
        var hs = h / substeps;
        var front = 0.0;
        for (var s = 0; s < substeps; s++)
        {
            for (var k = 0; k < _pull.Length; k++)
            {
                var pull = Coupler(Extension[k], Velocity[k] - Velocity[k + 1]);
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

        // (Each uncoupled coupling: drawn apart far enough, its knuckles couple again as they meet; its hose, still joined, pulled apart
        // once its cars have drawn past its reach.)
        for (var k = 0; k < Coupled.Length; k++)
        {
            if (Coupled[k])
                continue;
            if (Extension[k] > FreeSlack + ArmedPast)
                Apart[k] = true;
            else if (Apart[k] && Extension[k] <= 0.0)
                (Coupled[k], Apart[k]) = (true, false);
            if (Hose[k] && Extension[k] > FreeSlack + HoseReach)
                Hose[k] = false;
        }

        // (Its front moved as its front car went, and its rear let out or drawn in to its cars' length as its couplings now have it. At
        // the end of the track, what's going on into it stopped there.)
        var moved = Path.Move(front);
        if (Math.Abs(moved - front) > 1e-9)
            Stop(Math.Sign(front));
        var pushed = Path.Fit(LengthOf(Cars) + 2.0 * Margin + Extension.Sum());
        if (pushed > 0.0)
            Stop(-1);
        LastMoved = moved + pushed;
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

    /// Every car going one way (+1 towards the front, -1 the rear) stopped: the train's come up against the end of the track.
    private void Stop(int way)
    {
        for (var i = 0; i < Velocity.Length; i++)
            if (Math.Sign(Velocity[i]) == way)
                Velocity[i] = 0.0;
    }

    /// How many substeps a step of h seconds takes, for its lightest car's couplings once they're solid to swing no more than MostSwing
    /// in one (it's coupled at both ends at worst).
    private int Substeps(double h)
    {
        var lightest = _inertia.Length > 0 ? _inertia.Min() : 1.0;
        return Math.Max(FewestSubsteps, (int)Math.Ceiling(h * Math.Sqrt(2.0 * SolidStiffness / lightest) / MostSwing));
    }

    /// A coupling's pull (newtons, + stretched, - bunched) at how far it's stretched from centred and how fast (metres a second, +
    /// coming apart): nothing within its knuckles' play; then its draft gears' rate, and solid's past their travel, each giving back
    /// only Unloading of it as it eases off (friction), with damping; never pushing while it's stretched, nor pulling while bunched.
    private static double Coupler(double extension, double rate)
    {
        var engaged = Math.Abs(extension) - FreeSlack;
        if (engaged <= 0.0)
            return 0.0;
        var way = Math.Sign(extension);
        var solid = engaged > GearTravel;
        var spring = solid ? GearStiffness * GearTravel + SolidStiffness * (engaged - GearTravel) : GearStiffness * engaged;
        var holding = Math.Clamp(1.0 + rate * way / LetGo, 0.0, 1.0);
        var force = way * spring * (Unloading + (1.0 - Unloading) * holding) + (solid ? SolidDamping : Damping) * rate;
        return way > 0 ? Math.Max(force, 0.0) : Math.Min(force, 0.0);
    }

    /// What an engine's motors let it work with (a share of what it asks): a protected engine's cut back as they near their limit; an
    /// unprotected one's less its hottest motor while that's cut out.
    private static double Motors(TrainCar car, VehicleDef def)
    {
        if (!def.MotorProtection)
            return car.MotorCutOut ? (def.Axles - 1.0) / Math.Max(def.Axles, 1) : 1.0;
        var over = car.MotorTemperature - (MotorLimit - DerateFrom);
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

    /// What a car's lamps draw as they're switched (amps): the lead unit's its front headlight and ditch lights (and its rear headlight,
    /// with no remote behind to light the train's rear), the rear unit's its rear headlight.
    private double LampAmps(int car)
    {
        static double Head(Headlight h) => h switch { Headlight.Bright => LocoSystems.BrightAmps, Headlight.Dim => LocoSystems.DimAmps, _ => 0.0 };
        var (c, rear) = (Controls, RearUnit);
        return car == LeadUnit ? Head(c.Front) + (c.Ditch ? LocoSystems.DitchAmps : 0.0) + (rear < 0 ? Head(c.Rear) : 0.0)
            : car == rear ? Head(c.Rear) : 0.0;
    }

    /// The engine that lights the train's rear, its rear headlight on the lead's Rear switch: the rearmost unit of its DP remotes (none,
    /// -1, without remotes: the lead unit's own rear headlight's lit).
    public int RearUnit => Dp.Remotes.Count == 0 ? -1 : Dp.Remotes.Max(r => r.Group.Units[^1]);

    /// An alternator's output built towards what's wanted (signed) over a step of h seconds, as fast as its field comes up (ExciteUp) or
    /// falls away (ExciteDown); wanted the other way, taken off through nought first.
    private static double Excited(double load, double want, double h)
    {
        if (load != 0.0 && Math.Sign(want) != Math.Sign(load))
            return Math.Sign(load) * Math.Max(Math.Abs(load) - h / ExciteDown, 0.0);
        var rate = Math.Abs(want) > Math.Abs(load) ? h / ExciteUp : h / ExciteDown;
        return load + Math.Clamp(want - load, -rate, rate);
    }
}
