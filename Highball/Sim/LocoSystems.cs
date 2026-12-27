namespace Highball.Sim;

/// Where a locomotive's diesel is in its life: stopped, its fuel primed, cranking, running, or running down.
public enum EngineState : byte { Stopped, Priming, Cranking, Running, Stopping }

/// What a locomotive's switches are asked to do (LocoCommand): its battery switch, its control, fuel pump and lights breakers and its
/// isolation switch thrown over; its engine started or shut down; or the whole of it started up (every switch on, its engine started
/// once its computer's up, put on line once it runs) or shut down (its engine stopped, then every switch off); or, for the whole train
/// (LocoCommand.AllEngines), its air charged at once (ChargeAir: Auto AB, Simulation.Charge).
public enum LocoAction : byte { Battery, Control, FuelPump, Lights, Isolation, Start, Stop, StartUp, ShutDown, Hep, ChargeAir }

/// A locomotive's own switches set by hand in its cab, beyond its breakers (LocoAction), each at a position (LocoSystems.SwitchAt):
/// MuLights its MU headlight setup switch (MuLights); EngineControl its engine control switch (EngineControl: at run it's on line, as
/// its isolation switch); EngineRun, GenField and DynamicBrake its console's breakers (1 in, 0 out: without engine run or gen field it
/// makes no power, its engine idling; without dynamic brake, no dynamic braking); ShortHoodHeadlights and LongHoodHeadlights its panel's
/// headlight breakers (without one, the headlight at that end dark).
public enum LocoSwitch : byte { MuLights, EngineControl, EngineRun, GenField, DynamicBrake, ShortHoodHeadlights, LongHoodHeadlights }

/// Where a locomotive's engine control switch is turned, as its panel has it: jog, start, isolate or run (on line).
public enum EngineControl : byte { Jog, Start, Isolate, Run }

/// Where a locomotive's MU headlight setup switch is set, as its panel has it: which of its headlights the lead engine's headlight
/// switches work. Single or middle: alone, its own (its Front its short hood's, its Rear its long hood's); in the middle of a consist,
/// none. Leading unit, short or long hood leading: the lead's Front switch its headlight at that end; its Rear switch sent down the
/// train (the MU trainline) to the trailing unit. Trailing unit, short or long hood trailing: its headlight at that end lit by the lead's
/// Rear switch.
public enum MuLights : byte { SingleOrMiddle, LeadShortHood, LeadLongHood, TrailShortHood, TrailLongHood }

/// Why a locomotive's engine stopped or wouldn't start, the last time it did (as its cab would say it).
public enum LocoNotice : byte
{
    None, ControlPowerLost, FuelPumpOff, NoBattery, NoControlPower, ComputerBooting, NoFuelPump, OnLine, OutOfFuel, HotEngine, LowOil, FuelPumpFailed,
}

/// What's gone wrong with a locomotive and stays wrong till it's reset (LocoSystems.Wear): its turbocharger (less power), its main
/// alternator (a ground relay: no traction; reset by its isolation switch), its dynamic brake (none; reset by its isolation switch), a
/// radiator fan (one fewer cooling). Restarting its engine clears them all.
[Flags]
public enum LocoFault : byte { None = 0, Turbo = 1, Alternator = 2, DynamicBrake = 4, Fan = 8 }

/// One locomotive's own systems, as v2's ran them. Its battery (32 cells, 450 Ah) works its control circuits, fuel pump and lights,
/// and cranks its engine; once the engine runs, the auxiliary alternator holds the supply at AlternatorVolts and charges it again
/// (cranking draws over a thousand amps, so the volts sag, and the lamps dim with them). Its computer boots once control power's on.
/// Its engine starts only with the battery on, the control and fuel pump breakers in, the computer up and the isolation switch at
/// start/stop: it primes, cranks, then runs, and shuts itself down if it loses control power or its fuel pump. Running and on line
/// (isolation at run), its governor brings it up to the throttle's notch and down again as fast as its engine's spool lets it, and
/// its traction can't ask for more of its power than the engine's turning out (Train.Step). Its sanders put sand down (as long as it
/// has some) and add SandGrip to its wheels' grip; its wheel slip control cuts its traction back while its wheels spin, more quickly
/// and lightly with AC motors than DC.
public sealed class LocoSystems(VehicleDef def)
{
    public bool Battery { get; private set; }
    public bool ControlBreaker { get; private set; }
    public bool FuelPumpBreaker { get; private set; }
    public bool LightsBreaker { get; private set; }

    /// The isolation switch at run: its engine running, it takes the throttle and makes power (at start/stop, it idles).
    public bool OnLine { get; private set; }

    /// Its battery's charge (LowestCharge to 1), the supply's volts, and the amps out of the battery (- charging).
    public double Charge { get; private set; } = 1.0;
    public double Volts { get; private set; }
    public double Amps { get; private set; }

    /// How long its control power's been on, seconds (its computer's up once it's been on BootSeconds).
    public double Booted { get; private set; }

    public EngineState State { get; private set; }

    /// Seconds left of what its engine's doing (priming, cranking, running down).
    public double StateLeft { get; private set; }

    /// Its governor's setting: 0 idle to 1 notch 8.
    public double Revs { get; private set; }

    /// Its engine's speed while it runs (rpm): following the speed its governor's set for (EngineDef.RpmAt), no faster than its engine
    /// comes up or down (EngineDef.RpmUp, RpmDown), easing in at the end.
    private double _rpm;

    /// The sand left (cubic metres), and whether it's going down now.
    public double Sand { get; private set; } = def.Sand;
    public bool Sanding { get; private set; }

    /// Whether its wheels are spinning, its wheel slip control's cut (1 none, down to LeastCut), and how much they've been spinning,
    /// eased (0 to 1: what the cab shows).
    public bool Slipping { get; private set; }
    public double SlipControl { get; private set; } = 1.0;
    public double WheelSlip { get; private set; }

    public LocoNotice Notice { get; private set; }

    /// Its fuel left (cubic metres); its cooling water's and lube oil's temperatures (°C); how many of its radiator fans are turning and
    /// whether its shutters are open; and what's gone wrong with it.
    public double Fuel { get; private set; } = def.Fuel;
    public double Water { get; private set; } = Train.Ambient;
    public double Oil { get; private set; } = Train.Ambient;
    public int FansOn { get; private set; }
    public bool Shutters { get; private set; }
    public LocoFault Faults { get; private set; }

    /// Its turbocharger's boost (a share of its full boost, EngineDef.Boost: following what its fuel asks, as fast as it spools), the air
    /// in its intake manifold (°C: heated by the turbocharger's squeezing it, brought towards its water through its aftercooler), and
    /// its dynamic brake grids (°C).
    public double Boost { get; private set; }

    /// The fuel its governor's giving (a share of full: its speed's share, more with its load), which its boost follows: while that's
    /// ahead of its boost, its exhaust smokes (Exhaust).
    public double Fuelling { get; private set; }
    public double Manifold { get; private set; } = Train.Ambient;
    public double Grid { get; private set; } = Train.Ambient;

    /// Whether its head end power's switched on (an engine that has it: EngineDef.HepPower): its engine held at HepRpm or over while
    /// it runs, on line or not, its alternator powering the train's cars (Train.Step).
    public bool Hep { get; private set; }

    /// Whether, once its engine's running, it goes on line by itself (started up); how long till it's started, once its computer's up,
    /// when it's being started up (else less than nought); and whether, once its engine's stopped, every switch goes off (shut down).
    private bool _onLineOnceRunning, _switchOffOnceStopped;
    private double _startIn = -1.0;

    // --- The battery and supply (v2's). ---

    /// Its battery's volts open: OpenVolts with it flat, ChargeVolts more full; its resistance (ohms) and its amp hours (its own:
    /// ElectricalDef); and the least charge it's let go down to.
    private double OpenVolts => def.Electrical.OpenVolts;
    private double ChargeVolts => def.Electrical.ChargeVolts;
    private double InternalResistance => def.Electrical.Resistance;
    private double AmpHours => def.Electrical.AmpHours;
    private const double LowestCharge = 0.35;

    /// Its auxiliary alternator's volts and the most it charges with (amps: its own), and the resistance it charges through (ohms).
    private double AlternatorVolts => def.Electrical.AlternatorVolts;
    private double MostCharge => def.Electrical.MostCharge;
    private const double ChargeResistance = 0.08;

    /// What its control circuits draw and its cranking at first (amps: its own); its fuel pump's draw, and how much of its cranking draw
    /// it eases off, and over how long (seconds).
    private double ControlAmps => def.Electrical.ControlAmps;
    private double CrankAmps => def.Electrical.CrankAmps;
    private const double PumpAmps = 12.0, CrankEase = 0.45, CrankEaseSeconds = 4.5;

    /// A headlight's draw, bright, medium (halfway) and dim, and a ditch light pair's (amps).
    public const double BrightAmps = 9.0, MediumAmps = (BrightAmps + DimAmps) * 0.5, DimAmps = 4.0, DitchAmps = 8.0;

    /// The least volts its control circuits work on; and while its engine's cranking, the battery dragged down by the starter, the least
    /// they ride through.
    private const double ControlVolts = 40.0, CrankingVolts = 30.0;

    /// How long its computer takes to boot, its fuel to prime, and its engine to run down (seconds: its own, ElectricalDef and EngineDef;
    /// its boot a tenth as long, ArcadeBoot, with the Computer boot setting Arcade); the wait between engines started up together.
    private double BootSeconds => def.Electrical.Boot * BootScale;
    private const double ArcadeBoot = 0.1;

    /// How long a computer takes to boot as a share of its own time, as the Computer boot setting has it (sent between games as its own
    /// time, so a joined game shows its computer up as the host's does).
    public static double BootScale => RailWerkz.Core.Settings.Settings.Current.ComputerBoot == 0 ? ArcadeBoot : 1.0;
    private double PrimeSeconds => def.Engine.PrimeSeconds;
    private double StopSeconds => def.Engine.StopSeconds;
    public const double StartApart = 3.0;

    // --- The governor. ---

    /// Its governor's least setting in gear (the reverser out of neutral). With the dynamic brake on it's held at one notch's speed
    /// (EngineDef.DynamicNotch).
    private const double GearIdle = 0.08;

    /// How quickly its engine's speed closes on its governor's at the end (a share of what's left, a second).
    private const double RpmEase = 0.9;

    // --- Sand and wheel slip. ---

    /// Its sanders' flow (cubic metres a second: its own, VehicleDef.SandFlow), and how much sand adds to its wheels' grip.
    private double SandFlow => def.SandFlow;
    public static double SandGrip => Tuning.Now.SandGrip;

    /// How much of its sanders its lead truck's sand works (its leading truck's of its two), and so how much of its wheels it sands.
    public const double LeadTruckShare = 0.5;

    /// How much of its wheels it's sanding (0 none, LeadTruckShare its lead truck's alone, 1 every one), as its last step left it.
    public double Sanded { get; private set; }

    /// Its wheel slip control's least cut (its own: MotorsDef), and how quickly its spinning shown follows (seconds).
    private double LeastCut => def.Motors.LeastCut;
    private const double SlipEase = 0.3;

    // --- Fuel, cooling water and oil. ---

    /// Diesel's energy (joules a litre), the share of what's burned that goes into the cooling water; and its engine's heat (its water
    /// and iron together: joules a degree; its own, as all its cooling below is: CoolingDef).
    private const double FuelEnergy = 36e6, ToWater = 0.28;
    private double EngineHeat => def.Cooling.Heat;

    /// Its water placed ready (°C); its shutters' opening and shutting temperatures; its first fan's, each next fan's step above that, and
    /// how far under its own each goes off again.
    private double Warm => def.Cooling.Warm;
    private double ShuttersOpen => def.Cooling.ShuttersOpen;
    private double ShuttersShut => def.Cooling.ShuttersShut;
    private double FirstFan => def.Cooling.FirstFan;
    private double FanStep => def.Cooling.FanStep;
    private double FanOff => def.Cooling.FanOff;

    /// Its water at full power with every fan turning (°C: what its radiators are sized for), and what the air takes through them with
    /// its shutters open and its fans stopped, and shut (shares of all its fans').
    private double FullWater => def.Cooling.FullWater;
    private const double OpenAir = 0.1, ShutAir = 0.01;

    /// A hot engine: its alarm; a protected engine (its computer watching) cutting its power back from EngineDerateFrom to LeastPower
    /// at EngineDerateTo; any shut down at HotShutdown, and not started again till it's under RestartBelow (°C).
    public double HotAlarm => def.Cooling.HotAlarm;
    private double EngineDerateFrom => def.Cooling.DerateFrom;
    private double EngineDerateTo => def.Cooling.DerateTo;
    private double LeastPower => def.Cooling.LeastPower;
    private double HotShutdown => def.Cooling.Shutdown;
    private double RestartBelow => def.Cooling.Restart;

    /// Its oil: how far over its water it runs at idle and at full power (°C), how long it takes to follow (seconds); its pressure at
    /// idle and notch 8 (psi: its own), falling as it gets hot past OilThins, and the least it runs on (its own).
    private const double OilOver = 6.0, OilOverFull = 12.0, OilEase = 180.0, OilThins = 100.0;
    private double OilIdle => def.Cooling.OilIdle;
    private double OilFull => def.Cooling.OilFull;
    private double LowOilPressure => def.Cooling.LowOil;

    /// The power a turbocharger fault leaves (a share: its own, EngineDef), and how long an engine runs, on average, between faults
    /// (seconds). (A radiator fan's draw on its engine: its own, CoolingDef.FanDraw.)
    private double TurboPower => def.Engine.TurboPower;
    private static double FaultEvery => Tuning.Now.FaultHours * 3600.0;

    public bool ControlPowered => Battery && ControlBreaker && Volts >= (State == EngineState.Cranking ? CrankingVolts : ControlVolts);

    public bool ComputerReady => ControlPowered && Booted >= BootSeconds;

    /// Running and on line, its engine run and gen field breakers in: it takes the throttle.
    public bool MakesPower => State == EngineState.Running && OnLine && In(LocoSwitch.EngineRun) && In(LocoSwitch.GenField);

    /// Whether one of its breakers set as a switch (LocoSwitch) is in.
    public bool In(LocoSwitch s) => SwitchAt(s) != 0;

    /// Its engine's speed (rpm): its governor's while it runs, low while it cranks, falling as it runs down.
    public double Rpm => State switch
    {
        EngineState.Running => _rpm,
        EngineState.Cranking => def.Engine.NotchRpm[0] * 0.25,
        EngineState.Stopping => _rpm * StateLeft / StopSeconds,
        _ => 0.0,
    };

    /// How bright its lamps are for the supply's volts (1 at the alternator's; none with its lights breaker out).
    public double LampBrightness => Battery && LightsBreaker ? Math.Clamp(Math.Pow(Volts / AlternatorVolts, 3.4), 0.0, 1.0) : 0.0;

    /// Its sand left as a share of full.
    public double SandShare => def.Sand > 0.0 ? Sand / def.Sand : 0.0;

    /// Its fuel left as a share of full.
    public double FuelShare => def.Fuel > 0.0 ? Fuel / def.Fuel : 0.0;

    /// Its oil pressure (psi): with its speed, falling as its oil gets hot, and as it runs down.
    public double OilPressure => State switch
    {
        EngineState.Running => OilAt(Revs),
        EngineState.Stopping => OilAt(0.0) * StateLeft / StopSeconds,
        _ => 0.0,
    };

    /// Its boost (psi over the air's).
    public double BoostPsi => Boost * def.Engine.Boost;

    /// Its cooling water's pressure (psi): its engine-driven pump's, as the square of its speed, over the head of water standing in it.
    public double WaterPressure => Rpm > 0.0 ? WaterHead + def.Engine.WaterPsi * Math.Pow(Rpm / Math.Max(def.Engine.NotchRpm[^1], 1.0), 2.0) : WaterHead;

    /// Its fuel's pressure (psi): its electric fuel pump's (its breaker in, on control power) at its relief valve's, a little under that
    /// as its engine burns more, falling away as its tank runs dry and the pump draws air.
    public double FuelPressure => FuelPumpBreaker && ControlPowered && Fuel > 0.0
        ? def.Engine.FuelPsi * (1.0 - FuelDemandDrop * Revs) * Math.Clamp(FuelShare / DryShare, 0.0, 1.0) : 0.0;

    /// How much an engine's fuel pressure drops at notch 8, the share of a full tank its pump starts drawing air under, and the water
    /// standing in its pipes (psi).
    private const double FuelDemandDrop = 0.12, DryShare = 0.01, WaterHead = 3.0;

    /// The air (absolute psi); its turbocharger's compressor's efficiency; its aftercooler's (the share of the gap to the water it closes);
    /// its boost at idle (a share of full); how long its manifold air takes to follow (seconds).
    private const double AirPsi = 14.7, CompressorEfficiency = 0.78, Aftercooler = 0.8, IdleBoost = 0.03, ManifoldEase = 30.0;

    /// Its dynamic brake grids' blowers (driven off the grids' own current: their cooling at none, the rest coming in with the grids'
    /// power, full from FullBlowAt of it).
    private const double StillGrid = 0.15, FullBlowAt = 0.6;

    /// Its grids for a step of h seconds, putting so much (watts) into them: heated by it, cooled by their blowers; returns the share
    /// of its dynamic brake they let it have (cut back from their hot temperature to nothing at their most).
    public double Grids(double h, double watts)
    {
        var m = def.Motors;
        var share = def.DynamicPower > 0.0 ? Math.Max(watts, 0.0) / def.DynamicPower : 0.0;
        var blowing = StillGrid + (1.0 - StillGrid) * Math.Min(share / FullBlowAt, 1.0);
        Grid += (share * m.GridRise - blowing * (Grid - Train.Ambient)) * h / m.GridSettles;
        return Math.Clamp((m.GridMost - Grid) / (m.GridMost - m.GridHot), 0.0, 1.0);
    }

    private double OilAt(double revs) => (OilIdle + (OilFull - OilIdle) * revs) * Math.Clamp(1.0 - (Oil - OilThins) / 40.0, 0.2, 1.0);

    /// The share of its power its engine can turn out: less with its turbocharger faulted, and a protected engine's cut back as it gets
    /// hot.
    public double PowerShare => (Faults.HasFlag(LocoFault.Turbo) ? TurboPower : 1.0)
        * (def.MotorProtection ? Math.Clamp(1.0 - (Water - EngineDerateFrom) / (EngineDerateTo - EngineDerateFrom) * (1.0 - LeastPower), LeastPower, 1.0) : 1.0);

    /// Its own switches set by hand (LocoSwitch), each at a position: its breakers in, its engine control off run (where it's turned
    /// while it's off line: its isolation switch says whether it's at run).
    private readonly byte[] _switches = [(byte)MuLights.SingleOrMiddle, (byte)EngineControl.Isolate, 1, 1, 1, 1, 1];

    public const int SwitchCount = 7;

    /// The most each switch's position may be.
    private static int MostOf(LocoSwitch s) => s switch
    {
        LocoSwitch.MuLights => (int)MuLights.TrailLongHood,
        LocoSwitch.EngineControl => (int)EngineControl.Run,
        _ => 1,
    };

    public byte SwitchAt(LocoSwitch s) => s == LocoSwitch.EngineControl && OnLine ? (byte)EngineControl.Run : _switches[(int)s];

    /// One of its switches set (its engine control at run put on line, anywhere else off line, as its isolation switch).
    public void Set(LocoSwitch s, int position)
    {
        if ((int)s >= SwitchCount)
            return;
        var at = (byte)Math.Clamp(position, 0, MostOf(s));
        if (s == LocoSwitch.EngineControl)
        {
            if (at == (byte)EngineControl.Run)
            {
                if (!OnLine)
                    Do(LocoAction.Isolation);
                return;
            }

            if (OnLine)
                Do(LocoAction.Isolation);
        }

        _switches[(int)s] = at;
    }

    public MuLights MuLights => (MuLights)_switches[(int)LocoSwitch.MuLights];

    /// Put on the track ready to go: battery on, every breaker in, its computer up, its engine running and on line, its head end power
    /// on if asked (if it has it).
    public void Ready(bool hep)
    {
        Hep = hep && def.Engine.HepPower > 0.0;
        (Battery, ControlBreaker, FuelPumpBreaker, LightsBreaker, OnLine) = (true, true, true, true, true);
        (Volts, Booted, State, Revs, _rpm, Notice) = (AlternatorVolts, def.Electrical.Boot, EngineState.Running, 0.0, def.Engine.NotchRpm[0], LocoNotice.None);
        (Fuel, Water, Oil, FansOn, Shutters, Faults) = (def.Fuel, Warm, Warm + OilOver, 0, true, LocoFault.None);
        (Boost, Manifold, Grid) = (IdleBoost, Warm, Train.Ambient);
    }

    /// One of its switches thrown, or its engine started (if it can be: else why not, its notice) or shut down.
    public void Do(LocoAction action)
    {
        switch (action)
        {
            case LocoAction.Battery:
                Battery = !Battery;
                break;
            case LocoAction.Control:
                ControlBreaker = !ControlBreaker;
                break;
            case LocoAction.FuelPump:
                FuelPumpBreaker = !FuelPumpBreaker;
                break;
            case LocoAction.Lights:
                LightsBreaker = !LightsBreaker;
                break;
            case LocoAction.Isolation:
                OnLine = !OnLine;
                if (!OnLine && _switches[(int)LocoSwitch.EngineControl] == (byte)EngineControl.Run)
                    _switches[(int)LocoSwitch.EngineControl] = (byte)EngineControl.Isolate;
                if (!OnLine)
                    Faults &= ~(LocoFault.Alternator | LocoFault.DynamicBrake);
                break;
            case LocoAction.Start:
                Start(false);
                break;
            case LocoAction.Stop:
                Stop(LocoNotice.None);
                break;
            case LocoAction.StartUp:
                StartUp(0.0);
                break;
            case LocoAction.ShutDown:
                ShutDown();
                break;
            case LocoAction.Hep:
                Hep = !Hep && def.Engine.HepPower > 0.0;
                break;
        }
    }

    /// The whole of it started up: every switch on, its engine started after a wait (seconds) once its computer's up, and put on line
    /// once it runs.
    public void StartUp(double after)
    {
        (Battery, ControlBreaker, FuelPumpBreaker, LightsBreaker, Notice, _switchOffOnceStopped) = (true, true, true, true, LocoNotice.None, false);
        if (State == EngineState.Stopped)
            _startIn = after;
    }

    /// The whole of it shut down: its engine stopped, then, once it's stopped, off line and every switch off.
    public void ShutDown()
    {
        _startIn = -1.0;
        Stop(LocoNotice.None);
        _switchOffOnceStopped = true;
    }

    /// Its engine started, going on line once it's running if asked to (taken off line to start, as it must be); if it can't start,
    /// why not.
    private void Start(bool onLine)
    {
        if (State != EngineState.Stopped)
            return;
        var why = !Battery ? LocoNotice.NoBattery : !ControlPowered ? LocoNotice.NoControlPower : !ComputerReady ? LocoNotice.ComputerBooting
            : !FuelPumpBreaker ? LocoNotice.NoFuelPump : Fuel <= 0.0 ? LocoNotice.OutOfFuel : Water >= RestartBelow ? LocoNotice.HotEngine
            : OnLine && !onLine ? LocoNotice.OnLine : LocoNotice.None;
        Notice = why;
        if (why != LocoNotice.None)
            return;
        if (onLine)
            OnLine = false;
        (State, StateLeft, _onLineOnceRunning, Faults) = (EngineState.Priming, PrimeSeconds, onLine, LocoFault.None);
    }

    /// Its engine shut down (running down over StopSeconds), and why.
    public void Stop(LocoNotice why)
    {
        if (State is EngineState.Stopped or EngineState.Stopping)
            return;
        (State, StateLeft, Notice, _onLineOnceRunning) = (EngineState.Stopping, StopSeconds, why, false);
    }

    /// Runs on for a step of h seconds, with the lead's controls (its notch, reverser and dynamic brake), whether it's asked to sand,
    /// what its lamps draw (amps), and whether it's asked to sand its lead truck alone (the lead engine's lead sand).
    public void Step(double h, int notch, int reverser, double dynamic, bool sand, double lamps, bool leadSand = false)
    {
        // (The supply: the alternator's while the engine runs, charging the battery; else the battery's, sagging under its load.)
        if (!Battery)
            (Volts, Amps) = (0.0, 0.0);
        else
        {
            var open = OpenVolts + ChargeVolts * Charge;
            if (State == EngineState.Running)
                (Volts, Amps) = (AlternatorVolts, -Math.Clamp((AlternatorVolts - open) / ChargeResistance, 0.0, MostCharge));
            else
            {
                var load = (ControlBreaker ? ControlAmps : 0.0) + (FuelPumpBreaker ? PumpAmps : 0.0) + (LightsBreaker ? lamps : 0.0);
                if (State == EngineState.Cranking)
                    load += CrankAmps * (1.0 - CrankEase * Math.Min((def.Engine.Crank - StateLeft) / CrankEaseSeconds, 1.0));
                (Volts, Amps) = (Math.Max(open - load * InternalResistance, 0.0), load);
            }

            Charge = Math.Clamp(Charge - Amps * h / 3600.0 / AmpHours, LowestCharge, 1.0);
        }

        Booted = ControlPowered ? Booted + h : 0.0;

        // (Being started up: its engine started once its wait's out and its computer's up. Being shut down: off line and every switch
        // off once its engine's stopped.)
        if (_startIn >= 0.0)
        {
            _startIn = Math.Max(_startIn - h, 0.0);
            if (_startIn <= 0.0 && ComputerReady)
            {
                _startIn = -1.0;
                Start(onLine: true);
            }
        }

        if (_switchOffOnceStopped && State == EngineState.Stopped)
            (OnLine, LightsBreaker, FuelPumpBreaker, ControlBreaker, Battery, _switchOffOnceStopped) = (false, false, false, false, false, false);

        // (Its engine through its start, and run down; shut down if it loses control power or its fuel pump.)
        if (State is EngineState.Priming or EngineState.Cranking or EngineState.Running)
        {
            if (!ControlPowered)
                Stop(LocoNotice.ControlPowerLost);
            else if (!FuelPumpBreaker)
                Stop(LocoNotice.FuelPumpOff);
        }

        StateLeft = Math.Max(StateLeft - h, 0.0);
        if (StateLeft <= 0.0)
            switch (State)
            {
                case EngineState.Priming:
                    (State, StateLeft) = (EngineState.Cranking, def.Engine.Crank);
                    break;
                case EngineState.Cranking:
                    (State, Revs, _rpm, Notice) = (EngineState.Running, 0.0, def.Engine.NotchRpm[0], LocoNotice.None);
                    OnLine |= _onLineOnceRunning;
                    _onLineOnceRunning = false;
                    break;
                case EngineState.Stopping:
                    (State, Revs) = (EngineState.Stopped, 0.0);
                    break;
            }

        // (Its governor: up to the notch (in gear, at least GearIdle; its dynamic brake notch's while that's on), eased in at the end.)
        var target = !MakesPower ? 0.0
            : dynamic > 0.0 ? def.Engine.DynamicNotch / (double)TrainControls.Notches
            : Math.Max(notch / (double)TrainControls.Notches, reverser != 0 ? GearIdle : 0.0);
        if (Hep && State == EngineState.Running)
            target = Math.Max(target, def.Engine.RevsAt(def.Engine.HepRpm));
        var change = target - Revs;
        var rate = (change > 0.0 ? 1.0 / def.Engine.SpoolUp : 1.0 / def.Engine.SpoolDown) * Math.Min(1.0, 0.25 + 4.0 * Math.Abs(change));
        Revs += Math.Clamp(change, -rate * h, rate * h);
        if (State == EngineState.Running)
        {
            var towards = (def.Engine.RpmAt(target) - _rpm) * RpmEase;
            _rpm += (towards > 0.0 ? Math.Min(def.Engine.RpmUp, towards) : Math.Max(-def.Engine.RpmDown, towards)) * h;
        }

        Sanded = !ControlPowered || Sand <= 0.0 ? 0.0 : sand ? 1.0 : leadSand ? LeadTruckShare : 0.0;
        Sanding = Sanded > 0.0;
        if (Sanding)
            Sand = Math.Max(Sand - SandFlow * Sanded * h, 0.0);
    }

    /// Its engine's fuel, water, oil and turbocharger run on for a step of h seconds, turning out so much (watts: its auxiliaries and its
    /// traction), its traction loaded so far (a share of its full).
    /// Fuel burned while it runs (its idle's, more with its speed, and its rate for what it turns out), stopping it once it's gone. Its
    /// water heated by what's burned and cooled through its radiators, its shutters and fans switching in and out with its temperature
    /// (its shutters work on control power, so a stopped engine still cools), shut down too hot. Its oil following its water, hotter
    /// the harder it works, shut down if its pressure falls too low.
    public void Run(double h, double output, double load)
    {
        var engine = def.Engine;
        var running = State == EngineState.Running;
        var burning = running ? (engine.IdleFuel * Rpm / Math.Max(engine.NotchRpm[0], 1.0) + engine.FuelRate * Math.Max(output, 0.0) / 1000.0) / 3.6e6 : 0.0;
        Fuel = Math.Max(Fuel - burning * h, 0.0);
        if (running && Fuel <= 0.0)
            Stop(LocoNotice.OutOfFuel);

        var fans = Math.Max(engine.Fans, 1);
        Shutters = (running || ControlPowered) && (Shutters ? Water > ShuttersShut : Water >= ShuttersOpen);
        var on = 0;
        while (running && on < fans && (Water >= FirstFan + FanStep * on || (on < FansOn && Water > FirstFan + FanStep * on - FanOff)))
            on++;
        FansOn = Faults.HasFlag(LocoFault.Fan) ? Math.Min(on, fans - 1) : on;
        var full = engine.FuelRate * def.Power / 3.6e6 * FuelEnergy * ToWater;
        var all = full / (FullWater - Train.Ambient);
        var air = Shutters ? OpenAir + (1.0 - OpenAir) * FansOn / fans : ShutAir;
        Water += (burning * 1000.0 * FuelEnergy * ToWater - air * all * (Water - Train.Ambient)) * h / EngineHeat;
        if (running && Water >= HotShutdown)
            Stop(LocoNotice.HotEngine);

        var share = def.Power > 0.0 ? Math.Clamp(output / def.Power, 0.0, 1.0) : 0.0;
        var oil = running ? Water + OilOver + (OilOverFull - OilOver) * share : Water;
        Oil += (oil - Oil) * (1.0 - Math.Exp(-h / OilEase));
        if (State == EngineState.Running && OilPressure < LowOilPressure)
            Stop(LocoNotice.LowOil);

        // (Its turbocharger: spooling towards what its fuel asks (a little at idle; less with it faulted, so it smokes), slower up than
        // down. The air it squeezes heated as an adiabatic compressor's, then through its aftercooler, cooled by its water (and at idle
        // warmed by it); the manifold's following.)
        Fuelling = running ? Revs * (0.35 + 0.65 * Math.Clamp(load, 0.0, 1.0)) : 0.0;
        var boost = running ? Math.Max(IdleBoost, Fuelling) * (Faults.HasFlag(LocoFault.Turbo) ? TurboPower : 1.0) : 0.0;
        Boost += (boost - Boost) * (1.0 - Math.Exp(-h / (boost > Boost ? engine.TurboSpool : engine.TurboDrop)));
        var kelvin = Train.Ambient + 273.15;
        var squeezed = Train.Ambient + kelvin * (Math.Pow(1.0 + BoostPsi / AirPsi, 0.2857) - 1.0) / CompressorEfficiency;
        var manifold = squeezed + Aftercooler * (Water - squeezed);
        Manifold += (manifold - Manifold) * (1.0 - Math.Exp(-h / ManifoldEase));
    }

    /// The odd fault while its engine runs, on average one every FaultEvery (the host's, its own dice: Simulation.Advance): its
    /// turbocharger, its main alternator, its dynamic brake, a radiator fan, or its fuel pump (its engine stopping).
    public void Wear(double h, Random random)
    {
        if (State != EngineState.Running || random.NextDouble() >= h / FaultEvery)
            return;
        switch (random.Next(5))
        {
            case 0: Faults |= LocoFault.Turbo; break;
            case 1: Faults |= LocoFault.Alternator; break;
            case 2: Faults |= LocoFault.DynamicBrake; break;
            case 3: Faults |= LocoFault.Fan; break;
            default: Stop(LocoNotice.FuelPumpFailed); break;
        }
    }

    /// What its traction pulls with (newtons, a magnitude) for what it's asking for and its wheels' grip, over a step of h seconds: its
    /// wheels start to spin once what it asks for (as its wheel slip control lets it) is more than they grip, and grip again once it's
    /// well under (AC motors sooner); while they spin, it pulls with only part of their grip, and its control cuts back what it asks
    /// for, letting it back as they grip.
    public double Adhere(double asked, double grip, double h)
    {
        var (regrip, spinning, cut, uncut) = def.Ac ? (0.97, 0.90, 3.0, 0.6) : (0.85, 0.75, 0.9, 0.18);
        if (!Slipping && asked * SlipControl > grip)
            Slipping = true;
        else if (Slipping && asked * SlipControl < grip * regrip)
            Slipping = false;
        SlipControl = Slipping ? Math.Max(SlipControl - cut * h, LeastCut) : Math.Min(SlipControl + uncut * h, 1.0);
        WheelSlip += ((Slipping ? 1.0 : 0.0) - WheelSlip) * (1.0 - Math.Exp(-h / SlipEase));
        return Slipping ? grip * spinning : Math.Min(asked * SlipControl, grip);
    }

    /// Its state as a host's snapshot carries it, and back (a joined player's copy: Net.Protocol).
    public LocoState Save() => new(Battery, ControlBreaker, FuelPumpBreaker, LightsBreaker, OnLine, Charge, Booted, State, StateLeft, Revs, Sand,
        Sanding, Slipping, SlipControl, WheelSlip, Notice, Fuel, Water, Oil, FansOn, Shutters, Faults, Hep, _rpm, [.. _switches])
        { Boost = Boost, Manifold = Manifold, Grid = Grid };

    public void Take(LocoState s)
    {
        for (var k = 0; k < SwitchCount && k < s.Switches.Length; k++)
            _switches[k] = (byte)Math.Clamp((int)s.Switches[k], 0, MostOf((LocoSwitch)k));
        (Battery, ControlBreaker, FuelPumpBreaker, LightsBreaker, OnLine, Charge, Booted, State, StateLeft, Revs, Sand, Sanding, Slipping, SlipControl, WheelSlip, Notice,
            Fuel, Water, Oil, FansOn, Shutters, Faults, Hep, _rpm) =
        (s.Battery, s.Control, s.FuelPump, s.Lights, s.OnLine, s.Charge, s.Booted, s.State, s.StateLeft, s.Revs, s.Sand, s.Sanding, s.Slipping, s.SlipControl,
            s.WheelSlip, s.Notice, s.Fuel, s.Water, s.Oil, s.FansOn, s.Shutters, s.Faults, s.Hep && def.Engine.HepPower > 0.0, s.Rpm);
        (Boost, Manifold, Grid) = (Math.Clamp(s.Boost, 0.0, 1.0), double.IsFinite(s.Manifold) ? s.Manifold : Water, double.IsFinite(s.Grid) ? s.Grid : Train.Ambient);
    }
}

/// A locomotive's systems' state, as a host's snapshot carries it (LocoSystems.Save, Take).
public readonly record struct LocoState(bool Battery, bool Control, bool FuelPump, bool Lights, bool OnLine, double Charge, double Booted, EngineState State,
    double StateLeft, double Revs, double Sand, bool Sanding, bool Slipping, double SlipControl, double WheelSlip, LocoNotice Notice, double Fuel, double Water,
    double Oil, int FansOn, bool Shutters, LocoFault Faults, bool Hep, double Rpm, byte[] Switches)
{
    /// Its turbocharger's boost (a share), its manifold air and its grids (°C): saves from before them take the air's.
    public double Boost { get; init; }
    public double Manifold { get; init; } = Train.Ambient;
    public double Grid { get; init; } = Train.Ambient;
}
