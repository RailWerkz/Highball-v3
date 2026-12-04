namespace Highball.Sim;

/// Where a locomotive's diesel is in its life: stopped, its fuel primed, cranking, running, or running down.
public enum EngineState : byte { Stopped, Priming, Cranking, Running, Stopping }

/// What a locomotive's switches are asked to do (LocoCommand): its battery switch, its control, fuel pump and lights breakers and its
/// isolation switch thrown over; its engine started or shut down; or the whole of it started up (every switch on, its engine started
/// once its computer's up, put on line once it runs) or shut down (its engine stopped, then every switch off).
public enum LocoAction : byte { Battery, Control, FuelPump, Lights, Isolation, Start, Stop, StartUp, ShutDown, Hep }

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

    /// Whether its head end power's switched on (an engine that has it: EngineDef.HepPower): its engine held at HepRpm or over while
    /// it runs, on line or not, its alternator powering the train's cars (Train.Step).
    public bool Hep { get; private set; }

    /// Whether, once its engine's running, it goes on line by itself (started up); how long till it's started, once its computer's up,
    /// when it's being started up (else less than nought); and whether, once its engine's stopped, every switch goes off (shut down).
    private bool _onLineOnceRunning, _switchOffOnceStopped;
    private double _startIn = -1.0;

    // --- The battery and supply (v2's). ---

    /// A cell's volts open: OpenVolts with the battery flat, ChargeVolts more full; its resistance (ohms), its amp hours, and the least
    /// charge it's let go down to.
    private const double OpenVolts = 58.0, ChargeVolts = 8.0, InternalResistance = 0.012, AmpHours = 450.0, LowestCharge = 0.35;

    /// The auxiliary alternator's volts, the resistance it charges through (ohms) and the most it charges with (amps).
    private const double AlternatorVolts = 74.0, ChargeResistance = 0.08, MostCharge = 120.0;

    /// What its control circuits and fuel pump draw (amps); what cranking draws at first, how much of that it eases off, and over how
    /// long (seconds).
    private const double ControlAmps = 30.0, PumpAmps = 12.0, CrankAmps = 1400.0, CrankEase = 0.45, CrankEaseSeconds = 4.5;

    /// A headlight's draw, bright and dim, and a ditch light pair's (amps).
    public const double BrightAmps = 9.0, DimAmps = 4.0, DitchAmps = 8.0;

    /// The least volts its control circuits work on.
    private const double ControlVolts = 40.0;

    /// How long its computer takes to boot, its fuel to prime, and its engine to run down (seconds); the wait between engines started up
    /// together.
    private const double BootSeconds = 6.0, PrimeSeconds = 3.0, StopSeconds = 8.0;
    public const double StartApart = 3.0;

    // --- The governor. ---

    /// Its governor's least setting in gear (the reverser out of neutral). With the dynamic brake on it's held at one notch's speed
    /// (EngineDef.DynamicNotch).
    private const double GearIdle = 0.08;

    /// How quickly its engine's speed closes on its governor's at the end (a share of what's left, a second).
    private const double RpmEase = 0.9;

    // --- Sand and wheel slip. ---

    /// The sanders' flow (cubic metres a second: about 0.6 cu ft a minute), and how much they add to its wheels' grip.
    private const double SandFlow = 0.6 * 0.0283168 / 60.0;
    public const double SandGrip = 1.2;

    /// Its wheel slip control's least cut, and how quickly its spinning shown follows (seconds).
    private const double LeastCut = 0.2, SlipEase = 0.3;

    // --- Fuel, cooling water and oil. ---

    /// Diesel's energy (joules a litre), the share of what's burned that goes into the cooling water, and the engine's heat (its water
    /// and iron together: joules a degree).
    private const double FuelEnergy = 36e6, ToWater = 0.28, EngineHeat = 10e6;

    /// Its water placed ready (°C); its shutters' opening and shutting temperatures; its first fan's, each next fan's step above that, and
    /// how far under its own each goes off again.
    public const double Warm = 77.0;
    private const double ShuttersOpen = 72.0, ShuttersShut = 68.0, FirstFan = 79.0, FanStep = 3.0, FanOff = 4.0;

    /// Its water at full power with every fan turning (°C: what its radiators are sized for), and what the air takes through them with
    /// its shutters open and its fans stopped, and shut (shares of all its fans').
    private const double FullWater = 86.0, OpenAir = 0.1, ShutAir = 0.01;

    /// A hot engine: its alarm; a protected engine (its computer watching) cutting its power back from EngineDerateFrom to LeastPower
    /// at EngineDerateTo; any shut down at HotShutdown, and not started again till it's under RestartBelow (°C).
    public const double HotAlarm = 96.0;
    private const double EngineDerateFrom = 98.0, EngineDerateTo = 108.0, LeastPower = 0.5, HotShutdown = 113.0, RestartBelow = 105.0;

    /// Its oil: how far over its water it runs at idle and at full power (°C), how long it takes to follow (seconds); its pressure at
    /// idle and notch 8 (psi), falling as it gets hot past OilThins, and the least it runs on.
    private const double OilOver = 6.0, OilOverFull = 12.0, OilEase = 180.0, OilIdle = 30.0, OilFull = 95.0, OilThins = 100.0, LowOilPressure = 12.0;

    /// A radiator fan's draw on the engine (watts), the power a turbocharger fault leaves (a share), and how long an engine runs, on
    /// average, between faults (seconds).
    public const double FanDraw = 30000.0;
    private const double TurboPower = 0.6, FaultEvery = 25.0 * 3600.0;

    public bool ControlPowered => Battery && ControlBreaker && Volts >= ControlVolts;

    public bool ComputerReady => ControlPowered && Booted >= BootSeconds;

    /// Running and on line: it takes the throttle.
    public bool MakesPower => State == EngineState.Running && OnLine;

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

    private double OilAt(double revs) => (OilIdle + (OilFull - OilIdle) * revs) * Math.Clamp(1.0 - (Oil - OilThins) / 40.0, 0.2, 1.0);

    /// The share of its power its engine can turn out: less with its turbocharger faulted, and a protected engine's cut back as it gets
    /// hot.
    public double PowerShare => (Faults.HasFlag(LocoFault.Turbo) ? TurboPower : 1.0)
        * (def.MotorProtection ? Math.Clamp(1.0 - (Water - EngineDerateFrom) / (EngineDerateTo - EngineDerateFrom) * (1.0 - LeastPower), LeastPower, 1.0) : 1.0);

    /// Put on the track ready to go: battery on, every breaker in, its computer up, its engine running and on line, its head end power
    /// on if asked (if it has it).
    public void Ready(bool hep)
    {
        Hep = hep && def.Engine.HepPower > 0.0;
        (Battery, ControlBreaker, FuelPumpBreaker, LightsBreaker, OnLine) = (true, true, true, true, true);
        (Volts, Booted, State, Revs, _rpm, Notice) = (AlternatorVolts, BootSeconds, EngineState.Running, 0.0, def.Engine.NotchRpm[0], LocoNotice.None);
        (Fuel, Water, Oil, FansOn, Shutters, Faults) = (def.Fuel, Warm, Warm + OilOver, 0, true, LocoFault.None);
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
    /// and what its lamps draw (amps).
    public void Step(double h, int notch, int reverser, double dynamic, bool sand, double lamps)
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

        Sanding = sand && ControlPowered && Sand > 0.0;
        if (Sanding)
            Sand = Math.Max(Sand - SandFlow * h, 0.0);
    }

    /// Its engine's fuel, water and oil run on for a step of h seconds, turning out so much (watts: its auxiliaries and its traction).
    /// Fuel burned while it runs (its idle's, more with its speed, and its rate for what it turns out), stopping it once it's gone. Its
    /// water heated by what's burned and cooled through its radiators, its shutters and fans switching in and out with its temperature
    /// (its shutters work on control power, so a stopped engine still cools), shut down too hot. Its oil following its water, hotter
    /// the harder it works, shut down if its pressure falls too low.
    public void Run(double h, double output)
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
        Sanding, Slipping, SlipControl, WheelSlip, Notice, Fuel, Water, Oil, FansOn, Shutters, Faults, Hep, _rpm);

    public void Take(LocoState s) =>
        (Battery, ControlBreaker, FuelPumpBreaker, LightsBreaker, OnLine, Charge, Booted, State, StateLeft, Revs, Sand, Sanding, Slipping, SlipControl, WheelSlip, Notice,
            Fuel, Water, Oil, FansOn, Shutters, Faults, Hep, _rpm) =
        (s.Battery, s.Control, s.FuelPump, s.Lights, s.OnLine, s.Charge, s.Booted, s.State, s.StateLeft, s.Revs, s.Sand, s.Sanding, s.Slipping, s.SlipControl,
            s.WheelSlip, s.Notice, s.Fuel, s.Water, s.Oil, s.FansOn, s.Shutters, s.Faults, s.Hep && def.Engine.HepPower > 0.0, s.Rpm);
}

/// A locomotive's systems' state, as a host's snapshot carries it (LocoSystems.Save, Take).
public readonly record struct LocoState(bool Battery, bool Control, bool FuelPump, bool Lights, bool OnLine, double Charge, double Booted, EngineState State,
    double StateLeft, double Revs, double Sand, bool Sanding, bool Slipping, double SlipControl, double WheelSlip, LocoNotice Notice, double Fuel, double Water,
    double Oil, int FansOn, bool Shutters, LocoFault Faults, bool Hep, double Rpm);
