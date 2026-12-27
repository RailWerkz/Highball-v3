namespace Highball.Sim;

/// What a car's control valve (AAR ABD-type) is doing: released (its cylinder empty, its reservoirs charging from the brake pipe), in
/// service (its auxiliary reservoir feeding its cylinder), lapped (holding), or in emergency (its pipe vented, both reservoirs dumped
/// into its cylinder).
public enum BrakeValve : byte { Release, Service, Lap, Emergency }

/// A car's retaining valve: at exhaust its cylinder empties on release; at low or high pressure it holds 10 or 20 psi in it (for
/// grades, so the train's held while its reservoirs recharge).
public enum Retainer : byte { Exhaust, LowPressure, HighPressure }

/// An angle cock, at each end of a car's brake pipe: closed (shut off), partly open (air throttled through it), or open.
public enum AngleCock : byte { Closed, Partial, Open }

/// A car's air brake as a host's snapshot carries it: its brake pipe, reservoirs and cylinder (psi), its control valve, its retainer,
/// how long its emergency vent stays open; an engine's control valve's own cylinder (Pilot), what's been bailed off of it, its main
/// reservoir, its equalizing reservoir and whether its compressor's pumping; how much longer its bleed rod's held (seconds).
public readonly record struct AirState(double BrakePipe, double Auxiliary, double Emergency, double Cylinder, BrakeValve Valve, Retainer Retainer,
    double VentLeft, double Pilot, double Bailed, double MainReservoir, double Equalizing, bool Compressing, double BleedLeft = 0.0);

/// A brake valve working the brake pipe from where it is in the train: the lead's (its equalizing reservoir eased towards what the
/// automatic brake handle asks, ER) or a DP remote's (its equalizing reservoir the lead's, as its radio last heard), and whether it's
/// in emergency.
public readonly record struct BrakeValveAt(int Car, double Equalizing, bool Emergency, bool Lead);

/// A train's air brake as stored air (pounds per square inch, gauge; volumes in cubic feet), run each step. Every car has its length of
/// brake pipe, an auxiliary and an emergency reservoir and a brake cylinder, and its control valve moves air between them by its state
/// (BrakeValve); its retainer holds some cylinder pressure on release; an empty car with an empty/load valve brakes on a larger
/// cylinder volume (less pressure). The brake pipe is a chain of the cars' lengths joined through their hoses, air flowing between
/// neighbours by their difference, each leaking a little: solved implicitly, the whole chain at once (a single pass each way), so it's
/// stable at any length. Air goes from one car to the next only through their hose, joined, and the two angle cocks either side of
/// it (as far as the more closed lets it); an open cock with no hose on it (the train's ends, or a coupling's hose parted) vents the pipe
/// to the air (as far as it's open), which puts the brakes in emergency. The brake valves (BrakeValveAt) feed it from their consist's main reservoir through a relay valve to hold it at
/// their equalizing reservoir's pressure, or vent it; in emergency they vent it wide open, and the two-way EOT at the rear vents it there
/// too. A car's bleed rod pulled lets its reservoirs and its cylinder out to the air, whatever its pipe has: its brake's let off with no engine
/// (the pipe charged, its reservoirs fill from it again). Each locomotive's compressor fills its main reservoir (its governor cutting in and out; faster with its engine), the units of a
/// consist sharing theirs through the MU pipe. An engine's brake cylinder is fed from its main reservoir: the independent brake's
/// pressure or its control valve's (less what's been bailed off), whichever's more.
///
/// What comes of it, without being written in: a 26 psi reduction from 90 gives about 64 psi in a cylinder (its auxiliary reservoir
/// sharing its air with a cylinder about 2½ times smaller); an emergency about 77; the rear of a long train brakes and releases later
/// than its front; air used has to be put back from the main reservoir through the one pipe, so a long train takes minutes to recharge.
public sealed class AirBrake(List<TrainCar> cars)
{
    /// The brake pipe charged; a full service reduction and a first (minimum) one; a main reservoir charged (a car's, which has none to
    /// pump: an engine's is its compressor's cut-out, CompressorDef).
    public const double Charged = 90.0, FullService = 26.0, MinimumReduction = 6.0, MainCharged = 140.0;

    // (Volumes, cubic feet: each car's brake gear its own, VehicleDef's CylinderVolume, AuxiliaryVolume, EmergencyVolume; an engine's
    // main reservoirs and cylinders, and its compressor, its own, CompressorDef.)

    /// How far a partly open angle cock lets air through (a share of open); an open cock venting to the air (its conductance).
    public const double PartlyOpen = 0.2;
    private const double CockVent = 4.0;

    /// How far an angle cock lets air through.
    public static double Open(AngleCock cock) => cock switch { AngleCock.Open => 1.0, AngleCock.Partial => PartlyOpen, _ => 0.0 };

    /// A brake pipe's (1¼ in) area, square feet, and a car's hoses' volume.
    private const double PipeArea = 0.0104, HoseVolume = 0.02, FeetPerMetre = 3.28084;

    // --- Flows: each a conductance (cubic feet a second: so much psi·ft³ of air a second for each psi between). ---

    /// The brake pipe between two cars, for each foot between their middles; a relay valve feeding it and exhausting it; a brake valve's
    /// (or the EOT's) emergency vent; each car's leak.
    private const double PipeConductance = 6000.0, Feed = 10.0, Exhaust = 10.0, ValveVent = 6.0;
    private static double Leak => Tuning.Now.PipeLeak;

    /// A control valve's ports: charging the auxiliary and emergency reservoirs; service (auxiliary to cylinder); release (cylinder to
    /// atmosphere); emergency (both reservoirs to cylinder); its quick service and emergency vents (brake pipe to atmosphere).
    private const double Charging = 0.012, EmergencyCharging = 0.008, ServicePort = 0.06, ReleasePort = 0.05, Dump = 0.5, QuickService = 0.08,
        EmergencyVent = 1.5;

    /// A car's bleed rod: how fast it lets its reservoirs and its cylinder out, what they're down to when it's done, and how long it's
    /// held at most (seconds: its pipe charged, they'd never be empty).
    private const double BleedPort = 1.2, BledTo = 1.0;
    public const double BleedSeconds = 15.0;

    /// How much a control valve's quick service takes off its pipe; how far the pipe must fall below its auxiliary to apply (released,
    /// and lapped), and rise above it to release; how fast its pipe must fall to put it in emergency (psi a second, sensed over Sensing
    /// seconds) and how long it takes to go; how long its emergency vent stays open (no recharging till it shuts).
    private const double QuickServiceDrop = 1.5, ServiceSensitivity = 1.0, ApplySensitivity = 0.6, ReleaseSensitivity = 1.5, EmergencyRate = 20.0,
        EmergencyDelay = 0.1, Sensing = 0.1, VentSeconds = 30.0;

    /// A brake valve's equalizing reservoir: how fast it reduces (psi a second at most, eased over ErEase seconds), recharges, and dumps
    /// in emergency.
    private const double ServiceRate = 5.0, ErEase = 1.5, RechargeRate = 10.0, DumpRate = 40.0;

    /// The atmosphere (psi).
    private const double Atmosphere = 14.696;

    /// How fast an engine's cylinder fills and empties (psi a second; its independent brake at full its own, CompressorDef).
    private const double EngineFill = 20.0, EngineExhaust = 12.0;

    /// How long the EOT takes to hear an emergency (seconds); the lead's brake pipe below which its pneumatic control switch cuts the
    /// power off, and above which it may be reset (throttle at idle, out of emergency).
    private const double EotDelay = 1.0, CutOffBelow = 30.0, CutOffReset = 60.0;

    /// How full a car with an empty/load valve must be for it to brake as loaded.
    private const double LoadedFrom = 0.25;

    /// The air flowing into the brake pipe at the lead's brake valve (cubic feet of free air a minute, eased: the flow meter).
    public double Flow { get; private set; }

    /// What's heard of it (psi·ft³ a second of air let out to the atmosphere, its last step): the lead's brake valve exhausting the pipe
    /// (a reduction), and venting it wide open (an emergency); each car's angle cocks venting it (open, with no hose on them), and its
    /// bleed rod letting its reservoirs out.
    public double LeadExhaust { get; private set; }
    public double LeadDump { get; private set; }
    public double[] Bleeding { get; private set; } = [];

    /// The most of each that's heard as loudest (psi·ft³ a second).
    public const double ExhaustLoudest = 40.0, DumpLoudest = 300.0, BleedLoudest = 200.0;

    /// Whether the lead's pneumatic control switch has cut the power off (an emergency).
    public bool PowerCutOff { get; internal set; }

    /// How long the lead's been in emergency (seconds: the EOT vents the rear once it's heard).
    public double Eot { get; internal set; }

    private double[] _below = [], _diagonal = [], _above = [], _right = [], _volume = [];

    /// The equalizing reservoir the automatic brake handle asks for (0 released; past that, the minimum reduction to full service).
    public static double Asked(double handle) => handle <= Released ? Charged : Charged - Reduction(handle);

    /// The reduction the automatic brake handle asks for (psi).
    public static double Reduction(double handle) =>
        handle <= Released ? 0.0 : MinimumReduction + (FullService - MinimumReduction) * Math.Clamp((handle - Released) / (1.0 - Released), 0.0, 1.0);

    /// The automatic brake handle at or below this is released (0 to 1); any further and it asks for MinimumReduction, up to full
    /// service at 1.
    public const double Released = 0.005;

    /// Runs on for a step of h seconds: the brake valves working (BrakeValveAt), the consists (each one's units sharing their main
    /// reservoirs), the lead's controls (its independent brake, bail-off, emergency; none, -1), and each coupling's hose (joined).
    public void Step(double h, IReadOnlyList<BrakeValveAt> valves, IEnumerable<IReadOnlyList<int>> consists, TrainControls c, int lead, IReadOnlyList<bool> hoses)
    {
        var n = cars.Count;
        if (_diagonal.Length != n)
            (_below, _diagonal, _above, _right, _volume) = (new double[n], new double[n], new double[n], new double[n], new double[n]);

        // (Compressors: each running engine's pumps as its engine turns, its governor cutting in and out; then each consist's main
        // reservoirs shared.)
        foreach (var car in cars)
            if (car.Systems is { } systems)
            {
                var compressor = car.Def.Compressor;
                car.Compressing = systems.State == EngineState.Running && (car.Compressing ? car.MainReservoir < compressor.CutOut : car.MainReservoir < compressor.CutIn);
                if (car.Compressing)
                {
                    var speed = systems.Rpm / Math.Max(car.Def.Engine.NotchRpm[^1], 1.0);
                    car.MainReservoir += compressor.Cfm / 60.0 * Atmosphere * speed * h / compressor.MainVolume;
                }
            }

        foreach (var units in consists)
        {
            if (units.Count < 2)
                continue;
            var (air, volume) = (0.0, 0.0);
            foreach (var u in units)
                (air, volume) = (air + cars[u].MainReservoir * cars[u].Def.Compressor.MainVolume, volume + cars[u].Def.Compressor.MainVolume);
            var shared = air / Math.Max(volume, 1e-9);
            foreach (var u in units)
                cars[u].MainReservoir = shared;
        }

        for (var i = 0; i < n; i++)
        {
            _volume[i] = PipeArea * cars[i].Def.Length * FeetPerMetre + HoseVolume;
            (_diagonal[i], _right[i]) = (Leak, 0.0);
        }

        // (Each car's control valve.)
        for (var i = 0; i < n; i++)
            Valve(cars[i], i, h);

        // (The brake valves: the lead's equalizing reservoir eased towards its handle, a remote's the lead's; each relay valve holding
        // the pipe at its reservoir from its main reservoir, or venting it; in emergency, vented wide open.)
        Span<(int Car, double Held, bool Feeding)> relays = stackalloc (int, double, bool)[Math.Min(valves.Count, 16)];
        var relayCount = 0;
        foreach (var valve in valves)
        {
            var car = cars[valve.Car];
            if (valve.Lead)
            {
                var asked = valve.Emergency ? 0.0 : valve.Equalizing;
                if (valve.Emergency)
                    car.Equalizing = Math.Max(car.Equalizing - DumpRate * h, 0.0);
                else if (car.Equalizing > asked)
                    car.Equalizing = Math.Max(asked, car.Equalizing - Math.Min(ServiceRate * h, (car.Equalizing - asked) * (1.0 - Math.Exp(-h / ErEase)) + 0.5 * h));
                else
                    car.Equalizing = Math.Min(asked, car.Equalizing + RechargeRate * h);
            }
            else
                car.Equalizing = valve.Emergency ? 0.0 : valve.Equalizing;

            if (valve.Emergency)
            {
                _diagonal[valve.Car] += ValveVent;
                continue;
            }

            var held = Math.Min(car.Equalizing, car.MainReservoir);
            var feeding = held > car.BrakePipe;
            var g = feeding ? Feed : Exhaust;
            (_diagonal[valve.Car], _right[valve.Car]) = (_diagonal[valve.Car] + g, _right[valve.Car] + g * held);
            if (relayCount < relays.Length)
                relays[relayCount++] = (valve.Car, held, feeding);
        }

        // (The two-way EOT, where there's one on the rear: once it's heard the lead's emergency, it vents the rear.)
        Eot = c.Emergency && lead >= 0 && n > 1 && cars[n - 1].DeviceAt(rear: true) == EndDevice.Eot ? Eot + h : 0.0;
        if (Eot >= EotDelay)
            _diagonal[n - 1] += ValveVent;

        // (Each angle cock with no hose on it, open, venting its car's pipe: the train's ends, and either side of a hose parted.)
        if (Bleeding.Length != n)
            Bleeding = new double[n];
        for (var i = 0; i < n; i++)
        {
            var (front, rear) = (Open(cars[i].CockAt(rear: false)), Open(cars[i].CockAt(rear: true)));
            var venting = 0.0;
            if (i == 0 || !hoses[i - 1])
                venting += CockVent * front;
            if (i == n - 1 || !hoses[i])
                venting += CockVent * rear;
            _diagonal[i] += venting;
            Bleeding[i] = venting * cars[i].BrakePipe
                + (cars[i].BleedLeft > 0.0 ? BleedPort * (cars[i].Auxiliary + cars[i].EmergencyReservoir + cars[i].Cylinder) : 0.0);
        }

        // (The brake pipe, the whole chain at once: each car's length gaining what flows in from its neighbours (through their hose and
        // cocks), its valves' vents and its relay's feed, solved for where it ends the step (Thomas's tridiagonal solve).)
        for (var i = 0; i < n; i++)
        {
            var through = i < n - 1 && hoses[i] ? Math.Min(Open(cars[i].CockAt(rear: true)), Open(cars[i + 1].CockAt(rear: false))) : 0.0;
            var g = i < n - 1 ? through * PipeConductance / ((cars[i].Def.Length + cars[i + 1].Def.Length) * 0.5 * FeetPerMetre) : 0.0;
            _above[i] = -g;
            if (i < n - 1)
                _below[i + 1] = -g;
            _diagonal[i] += _volume[i] / h + g;
            if (i < n - 1)
                _diagonal[i + 1] += g;
            _right[i] += _volume[i] / h * cars[i].BrakePipe;
        }

        _below[0] = 0.0;
        for (var i = 1; i < n; i++)
        {
            var m = _below[i] / _diagonal[i - 1];
            _diagonal[i] -= m * _above[i - 1];
            _right[i] -= m * _right[i - 1];
        }

        var next = _right[n - 1] / _diagonal[n - 1];
        cars[n - 1].BrakePipe = Math.Max(next, 0.0);
        for (var i = n - 2; i >= 0; i--)
        {
            next = (_right[i] - _above[i] * next) / _diagonal[i];
            cars[i].BrakePipe = Math.Max(next, 0.0);
        }

        // (What each relay fed taken out of its main reservoir; the lead's the flow meter's. What the lead's let out, heard.)
        var flow = 0.0;
        (LeadExhaust, LeadDump) = (0.0, 0.0);
        foreach (var valve in valves)
            if (valve.Lead && valve.Emergency)
                LeadDump = ValveVent * cars[valve.Car].BrakePipe;
        for (var k = 0; k < relayCount; k++)
        {
            var (at, held, feeding) = relays[k];
            if (!feeding && at == lead)
                LeadExhaust = Exhaust * Math.Max(cars[at].BrakePipe - held, 0.0);
            if (!feeding)
                continue;
            var fed = Feed * Math.Max(held - cars[at].BrakePipe, 0.0);
            cars[at].MainReservoir = Math.Max(cars[at].MainReservoir - fed * h / cars[at].Def.Compressor.MainVolume, 0.0);
            if (at == lead)
                flow = fed / Atmosphere * 60.0;
        }

        Flow += (flow - Flow) * (1.0 - Math.Exp(-h));

        // (A car's quick service done once it's taken its drop off; each engine's own cylinder fed from its main reservoir.)
        foreach (var car in cars)
        {
            if (car.Valve == BrakeValve.Service && car.QuickFrom - car.BrakePipe >= QuickServiceDrop)
                car.QuickFrom = double.NaN;
            if (car.Systems is not null)
                Engine(car, c, h);
        }

        // (The pneumatic control switch: open once the lead's pipe's down past CutOffBelow; reset out of emergency, at idle, recharged.)
        if (lead < 0)
            PowerCutOff = false;
        else if (cars[lead].BrakePipe < CutOffBelow)
            PowerCutOff = true;
        else if (PowerCutOff && !c.Emergency && c.Notch == 0 && cars[lead].BrakePipe >= CutOffReset)
            PowerCutOff = false;
    }

    /// A car's control valve, by its state, over a step of h seconds: its reservoirs and cylinder moved as it is, and the vents it opens
    /// on its pipe added to the chain's solve (car i's).
    private void Valve(TrainCar car, int i, double h)
    {
        var engine = car.Systems is not null;
        var empty = !engine && car.Def.EmptyLoad < 1.0 && car.Lading < LoadedFrom;
        var (auxiliaryVolume, emergencyVolume) = (car.Def.AuxiliaryVolume, car.Def.EmergencyVolume);
        var cylinderVolume = empty ? car.Def.CylinderVolume / car.Def.EmptyLoad : car.Def.CylinderVolume;
        var cylinder = engine ? car.Pilot : car.Cylinder;
        var pipe = car.BrakePipe;

        // (Its emergency portion: a pipe falling faster than any service puts it in emergency, a moment after.)
        var rate = (pipe - car.LastPipe) / h;
        car.LastPipe = pipe;
        car.Sensed += (rate - car.Sensed) * (1.0 - Math.Exp(-h / Sensing));
        if (car.Valve != BrakeValve.Emergency && car.Tripping < 0.0 && car.Sensed < -EmergencyRate && pipe < car.Auxiliary - 2.0)
            car.Tripping = EmergencyDelay;
        if (car.Tripping >= 0.0)
        {
            car.Tripping -= h;
            if (car.Tripping < 0.0)
                (car.Valve, car.VentLeft, car.QuickFrom) = (BrakeValve.Emergency, VentSeconds, double.NaN);
        }

        switch (car.Valve)
        {
            case BrakeValve.Release when car.Auxiliary - pipe > ServiceSensitivity:
                (car.Valve, car.QuickFrom) = (BrakeValve.Service, pipe);
                break;
            case BrakeValve.Lap when car.Auxiliary - pipe > ApplySensitivity:
                car.Valve = BrakeValve.Service;
                break;
            case BrakeValve.Lap or BrakeValve.Service when pipe - car.Auxiliary > ReleaseSensitivity:
                car.Valve = BrakeValve.Release;
                break;
            case BrakeValve.Emergency:
                car.VentLeft = Math.Max(car.VentLeft - h, 0.0);
                if (car.VentLeft <= 0.0 && pipe - car.Auxiliary > ReleaseSensitivity)
                    car.Valve = BrakeValve.Release;
                break;
        }

        switch (car.Valve)
        {
            case BrakeValve.Service:
            {
                // (Its auxiliary feeds its cylinder till it's down to the pipe: then it laps.)
                var (auxiliary, filled) = Exchange(car.Auxiliary, auxiliaryVolume, cylinder, cylinderVolume, ServicePort, h);
                if (auxiliary < pipe + 0.1)
                {
                    var spare = car.Auxiliary - (pipe + 0.1);
                    (auxiliary, filled) = spare > 0.0 ? (pipe + 0.1, cylinder + spare * auxiliaryVolume / cylinderVolume) : (car.Auxiliary, cylinder);
                    car.Valve = BrakeValve.Lap;
                }

                (car.Auxiliary, cylinder) = (auxiliary, filled);
                if (!double.IsNaN(car.QuickFrom))
                    _diagonal[i] += QuickService;
                break;
            }
            case BrakeValve.Release:
            {
                // (Its cylinder empties (down to what its retainer holds); its reservoirs charge from the pipe.)
                var holds = engine ? 0.0 : car.Retainer switch { Retainer.LowPressure => 10.0, Retainer.HighPressure => 20.0, _ => 0.0 };
                cylinder = Vent(cylinder, cylinderVolume, ReleasePort, h, holds);
                var volume = _volume[i];
                if (pipe > car.Auxiliary)
                    (pipe, car.Auxiliary) = Exchange(pipe, volume, car.Auxiliary, auxiliaryVolume, Charging, h);
                if (pipe > car.EmergencyReservoir)
                    (pipe, car.EmergencyReservoir) = Exchange(pipe, volume, car.EmergencyReservoir, emergencyVolume, EmergencyCharging, h);
                car.BrakePipe = pipe;
                break;
            }
            case BrakeValve.Emergency:
            {
                // (Both its reservoirs dumped into its cylinder; its pipe vented while its vent's open.)
                (car.Auxiliary, cylinder) = Exchange(car.Auxiliary, auxiliaryVolume, cylinder, cylinderVolume, Dump, h);
                (car.EmergencyReservoir, cylinder) = Exchange(car.EmergencyReservoir, emergencyVolume, cylinder, cylinderVolume, Dump, h);
                if (car.VentLeft > 0.0)
                    _diagonal[i] += EmergencyVent;
                break;
            }
        }

        // (Its bleed rod held: its reservoirs and its cylinder let out. Empty, its valve's back at release, unless its pipe's charged.)
        if (!engine && car.BleedLeft > 0.0)
        {
            car.Auxiliary = Vent(car.Auxiliary, auxiliaryVolume, BleedPort, h, 0.0);
            car.EmergencyReservoir = Vent(car.EmergencyReservoir, emergencyVolume, BleedPort, h, 0.0);
            cylinder = Vent(cylinder, cylinderVolume, BleedPort, h, 0.0);
            car.BleedLeft = Math.Max(car.BleedLeft - h, 0.0);
            if (Math.Max(car.Auxiliary, Math.Max(car.EmergencyReservoir, cylinder)) < BledTo)
            {
                (car.Auxiliary, car.EmergencyReservoir, cylinder, car.BleedLeft) = (0.0, 0.0, 0.0, 0.0);
                if (pipe < ServiceSensitivity)
                    (car.Valve, car.VentLeft, car.QuickFrom) = (BrakeValve.Release, 0.0, double.NaN);
            }
        }

        if (engine)
            car.Pilot = cylinder;
        else
            car.Cylinder = cylinder;
    }

    /// An engine's brake cylinder fed from its main reservoir towards the more of its independent brake's pressure and its control
    /// valve's (less what's been bailed off: bailing holds off what's applied now; a further reduction applies again; and less what its
    /// dynamic brake interlock holds off: Train.Step).
    private static void Engine(TrainCar car, TrainControls c, double h)
    {
        car.Bailed = c.Bail ? car.Pilot : Math.Min(car.Bailed, car.Pilot);
        var wanted = Math.Min(Math.Max(Math.Clamp(c.Independent, 0.0, 1.0) * car.Def.Compressor.Independent, (car.Pilot - car.Bailed) * (1.0 - car.AutoHeld)), car.MainReservoir);
        if (wanted > car.Cylinder)
        {
            var filled = Math.Min(wanted, car.Cylinder + EngineFill * h);
            car.MainReservoir = Math.Max(car.MainReservoir - (filled - car.Cylinder) * car.Def.Compressor.Cylinders / car.Def.Compressor.MainVolume, 0.0);
            car.Cylinder = filled;
        }
        else
            car.Cylinder = Math.Max(wanted, car.Cylinder - EngineExhaust * h);
    }

    /// Air between two volumes through a port over a step of h seconds (each's pressure after): exactly, so it never overshoots.
    private static (double A, double B) Exchange(double a, double volumeA, double b, double volumeB, double conductance, double h)
    {
        var moved = (a - b) * volumeA * volumeB / (volumeA + volumeB) * (1.0 - Math.Exp(-conductance * h * (1.0 / volumeA + 1.0 / volumeB)));
        return (a - moved / volumeA, b + moved / volumeB);
    }

    /// A volume vented through a port over a step of h seconds, down to what's held in it at least.
    private static double Vent(double p, double volume, double conductance, double h, double held) =>
        p <= held ? p : held + (p - held) * Math.Exp(-conductance * h / volume);
}
