namespace Highball.Sim;

/// What a locomotive's gauges show (its model's <model>.gauges.json names them: Tools/Vehicles/es44ah.py), each a number; one that's
/// blank, NaN. In the units its cab's displays show them, a US engine's: miles an hour, pounds per square inch, cubic feet a minute,
/// gallons, thousands of pounds, feet; a state, 0 or 1 (or as its own says).
public enum Reading
{
    /// Its train's speed, and how fast it's changing (+ speeding up), in miles an hour a minute, and whether that's slowing (1).
    SpeedMph, AccelMphMin, AccelNegative,
    /// How far its train's gone since it was put on the track (feet, the last six figures).
    DistanceFeet,
    /// The distance counter of the train this player drives (feet: Screens.DistanceCounter; blank for any other).
    CounterFeet,
    /// Nothing (a readout left blank: JR's count-down, which the game hasn't).
    Blank,
    /// Its fuel (gallons, and a share of its tank).
    FuelGallons, FuelShare,
    /// Its traction motors' effort (thousands of pounds: - holding back in dynamic brake), the same unsigned, and every engine's in
    /// the train together.
    EffortKlb, EffortKlbAbs, ConsistEffortKlb,
    /// The brake pipe at the train's rear (its EOT's word: blank without one); the air flowing into the pipe at the lead's brake valve; its own main reservoir, brake
    /// cylinder, equalizing reservoir and brake pipe.
    RearBP, Flow, MR, BC, ER, BP,
    /// The throttle's notch (blank in dynamic brake), and the dynamic brake's (blank out of it).
    Notch, DynamicNotch,
    /// The train's engines making power, and all of them.
    EnginesOnline, Engines,
    /// Its road number (its digits).
    RoadNumber,
    /// The dynamic brake on; it the train's lead unit; its wheels slipping; its sanders on; the headlight off; the alerter's light lit;
    /// the train's rear moving, or stopped; its power cut off (PCS open).
    DynamicOn, Lead, Slipping, Sanding, LightsOff, Alerter, EotMoving, EotStopped, PcsOpen,
    /// Its reverser as its own cab has it (+1 forward, its own front's way; 0; -1), its dynamic brake setting up, idle (throttle and
    /// dynamic both off).
    Reverser, SettingUp, Idle,
    /// The automatic brake handle as its brake valve's display tells it: 0 release, 1 minimum, 2 service, 3 full service, 4 emergency;
    /// 5 trailing (not the lead).
    EbvHandle,
    /// Its traction motors' current (amps, Car.Amps: - in dynamic brake), as its load meter shows it.
    Amps,
    /// Its engine's speed (rpm); its cooling water's and lube oil's temperatures (°F); its lube oil's pressure (psi).
    EngineRpm, WaterF, OilF, OilPsi,
    /// Its turbocharger's boost (psi), its intake manifold's air (°F), its cooling water's and fuel's pressures (psi).
    BoostPsi, ManifoldF, WaterPsi, FuelPsi,
    /// Its air compressor's speed (rpm).
    CompressorRpm,
    /// Its battery's supply (volts) and current (amps: + charging, - discharging, as its ammeter shows it).
    BatteryVolts, BatteryAmps,
    /// Its hottest traction motor (°F).
    MotorF,
    /// Its main alternator's volts and current (amps: Car.MainVolts, MainAmps), and its dynamic brake grids' current (amps) and
    /// temperature (°F).
    MainVolts, MainAmps, GridAmps, GridF,
    /// How many radiator fans are turning; its shutters open (1).
    FansOn, ShuttersOpen,
    /// Its head end power's volts (its line's while it's giving it, else none) and current (amps: its share of the train's cars' draw, at
    /// those volts, three phase).
    HepVolts, HepAmps,
}

/// Every locomotive's readings (Reading) for this frame, worked out once a frame (Fill) for the poses drawn: kept by the vehicle's key,
/// its array reused frame to frame; its train's acceleration eased over AccelEase so the readout doesn't flicker.
public sealed class CabReadings
{
    private static readonly int Count = Enum.GetValues<Reading>().Length;

    /// How long the acceleration's eased over (seconds).
    private const double AccelEase = 1.0;

    /// Head end power's line volts (North America's: 480 V, three phase).
    private const double HepLine = 480.0;

    private const double Mph = RailWerkz.Core.Settings.Units.MphPerMetrePerSecond, Feet = 3.2808399, Gallons = 264.17205, Klb = 1.0 / 4448.2216;

    private readonly Dictionary<long, float[]> _values = [];
    private readonly Dictionary<int, (double Speed, double Accel)> _trains = [];

    /// Each locomotive's readings, by its key (VehiclePose.Key), for the trains given; seconds since the last frame; the alerter on the
    /// train this player drives (its id; none, -1) and whether its light's lit; what each train's distance counter shows (feet).
    public IReadOnlyDictionary<long, float[]> Fill(IEnumerable<Train> trains, double dt, int driven, bool alerterLit, Func<Train, double> counter)
    {
        var seen = new HashSet<int>();
        foreach (var train in trains)
        {
            seen.Add(train.Id);
            var speed = Math.Abs(train.Speed);
            var (last, accel) = _trains.TryGetValue(train.Id, out var was) ? was : (speed, 0.0);
            if (dt > 0.0)
                accel += ((speed - last) / dt - accel) * (1.0 - Math.Exp(-dt / AccelEase));
            _trains[train.Id] = (speed, accel);
            for (var i = 0; i < train.Cars.Count; i++)
                if (train.Cars[i].IsLocomotive)
                {
                    var key = train.Id * TrainPoses.KeysPerTrain + i;
                    if (!_values.TryGetValue(key, out var values))
                        _values[key] = values = new float[Count];
                    Read(train, i, accel, train.Id == driven && alerterLit, counter(train), values);
                }
        }

        foreach (var gone in _trains.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            _trains.Remove(gone);
            foreach (var key in _values.Keys.Where(k => k / TrainPoses.KeysPerTrain == gone).ToList())
                _values.Remove(key);
        }

        return _values;
    }

    private static void Read(Train train, int index, double accel, bool alerter, double counter, float[] v)
    {
        var car = train.Cars[index];
        var c = train.Controls;
        var s = car.Systems;
        var engines = train.Cars.Where(e => e.Systems is not null).ToList();
        var dynamic = c.Dynamic > 0.0;
        var lead = index == train.LeadUnit;
        var rear = train.Velocity.Length > 0 ? Math.Abs(train.Velocity[^1]) : 0.0;
        void Set(Reading r, double value) => v[(int)r] = (float)value;

        Set(Reading.SpeedMph, Math.Abs(train.Speed) * Mph);
        Set(Reading.AccelMphMin, accel * Mph * 60.0);
        Set(Reading.AccelNegative, accel * Mph * 60.0 <= -0.05 ? 1 : 0);
        Set(Reading.DistanceFeet, Math.Abs(train.Odometer) * Feet % 1_000_000.0);
        Set(Reading.CounterFeet, counter);
        Set(Reading.Blank, double.NaN);
        Set(Reading.FuelGallons, (s?.Fuel ?? 0.0) * Gallons);
        Set(Reading.FuelShare, s?.FuelShare ?? 0.0);
        Set(Reading.EffortKlb, Math.Abs(car.Effort) * Klb * (dynamic ? -1.0 : 1.0));
        Set(Reading.EffortKlbAbs, Math.Abs(car.Effort) * Klb);
        Set(Reading.ConsistEffortKlb, engines.Sum(e => Math.Abs(e.Effort)) * Klb);
        Set(Reading.Amps, car.Amps * (dynamic ? -1.0 : 1.0));
        double Fahrenheit(double celsius) => celsius * 9.0 / 5.0 + 32.0;
        var ambient = Fahrenheit(Train.Ambient);
        Set(Reading.EngineRpm, s?.Rpm ?? 0.0);
        Set(Reading.WaterF, s is null ? ambient : Fahrenheit(s.Water));
        Set(Reading.OilF, s is null ? ambient : Fahrenheit(s.Oil));
        Set(Reading.OilPsi, s?.OilPressure ?? 0.0);
        Set(Reading.BoostPsi, s?.BoostPsi ?? 0.0);
        Set(Reading.ManifoldF, s is null ? ambient : Fahrenheit(s.Manifold));
        Set(Reading.WaterPsi, s?.WaterPressure ?? 0.0);
        Set(Reading.FuelPsi, s?.FuelPressure ?? 0.0);
        var compressor = car.Def.Compressor;
        Set(Reading.CompressorRpm, compressor.MotorRpm > 0.0 ? car.Compressing ? compressor.MotorRpm : 0.0 : (s?.Rpm ?? 0.0) * compressor.Ratio);
        Set(Reading.BatteryVolts, s?.Volts ?? 0.0);
        Set(Reading.BatteryAmps, -(s?.Amps ?? 0.0));
        Set(Reading.MotorF, Fahrenheit(car.MotorTemperature));
        Set(Reading.MainVolts, car.MainVolts);
        Set(Reading.MainAmps, car.MainAmps);
        Set(Reading.GridAmps, car.GridAmps);
        Set(Reading.GridF, s is null ? ambient : Fahrenheit(s.Grid));
        Set(Reading.FansOn, s?.FansOn ?? 0);
        Set(Reading.ShuttersOpen, s?.Shutters == true ? 1 : 0);
        // (Head end power, as Train.Step shares it: the cars' draw between the engines giving it, each no more than it gives.)
        var giving = s is { Hep: true, State: EngineState.Running } && car.Def.Engine.HepPower > 0.0;
        var hepEngines = train.Cars.Count(e => e.Def.Electrical.Hep <= 0.0 && e.Systems is { Hep: true, State: EngineState.Running });
        var hepEach = giving && hepEngines > 0 ? Math.Min(train.Cars.Sum(e => e.Def.Electrical.Hep) / hepEngines, car.Def.Engine.HepPower) : 0.0;
        Set(Reading.HepVolts, giving ? HepLine : 0.0);
        Set(Reading.HepAmps, hepEach / (Math.Sqrt(3.0) * HepLine));
        Set(Reading.RearBP, train.HasEot ? train.Cars[^1].BrakePipe : double.NaN);
        Set(Reading.Flow, train.Air.Flow);
        Set(Reading.MR, car.MainReservoir);
        Set(Reading.BC, car.Cylinder);
        Set(Reading.ER, car.Equalizing);
        Set(Reading.BP, car.BrakePipe);
        Set(Reading.Notch, dynamic ? double.NaN : c.Notch);
        Set(Reading.DynamicNotch, dynamic ? Math.Round(c.Dynamic * TrainControls.Notches) : double.NaN);
        Set(Reading.EnginesOnline, engines.Count(e => e.Systems!.MakesPower));
        Set(Reading.Engines, engines.Count);
        var digits = new string([.. car.RoadNumber.Where(char.IsAsciiDigit).Take(7)]);
        Set(Reading.RoadNumber, digits.Length > 0 ? double.Parse(digits, System.Globalization.CultureInfo.InvariantCulture) : double.NaN);
        Set(Reading.DynamicOn, dynamic ? 1 : 0);
        Set(Reading.Lead, lead ? 1 : 0);
        Set(Reading.Slipping, s?.Slipping == true ? 1 : 0);
        Set(Reading.Sanding, s?.Sanding == true ? 1 : 0);
        Set(Reading.LightsOff, c.Front == Headlight.Off ? 1 : 0);
        Set(Reading.Alerter, alerter ? 1 : 0);
        Set(Reading.EotMoving, train.HasEot && rear > 0.1 ? 1 : 0);
        Set(Reading.EotStopped, train.HasEot && rear <= 0.1 ? 1 : 0);
        Set(Reading.PcsOpen, train.Air.PowerCutOff ? 1 : 0);
        Set(Reading.Reverser, c.Reverser * car.Facing * train.LeadFacing);
        Set(Reading.SettingUp, dynamic && car.DynamicSetup < car.Def.Motors.DynamicSetup ? 1 : 0);
        Set(Reading.Idle, c.Notch == 0 && !dynamic ? 1 : 0);
        Set(Reading.EbvHandle, !lead ? 5
            : c.Emergency ? 4
            : c.Automatic <= AirBrake.Released ? 0
            : c.Automatic >= 0.995 ? 3
            : AirBrake.Reduction(c.Automatic) <= AirBrake.MinimumReduction + 0.5 ? 1 : 2);
    }
}
