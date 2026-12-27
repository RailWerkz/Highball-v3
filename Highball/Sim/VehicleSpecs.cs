using System.Xml.Linq;

namespace Highball.Sim;

/// One end of a vehicle's draft gear and its knuckle (its file's Coupler: <Coupler Travel="0.0825" Stiffness="32000" Solid="300000"
/// Damping="1200" SolidDamping="5000" Strength="1560" />, metres, kN a metre, kN a metre a second, kN): how far its gear travels past
/// the knuckles' play before it's solid, its rate and damping till then and once solid, and its knuckle's ultimate strength (AAR grade
/// E's, by default). A standard draft gear's, unless its file gives a cushioned car's (end-of-car cushioning travels far further, softer).
public readonly record struct DraftGear(double Travel, double Stiffness, double SolidStiffness, double Damping, double SolidDamping, double Strength)
{
    /// A standard AAR draft gear and a grade E knuckle (one end's: two coupled make a coupling with twice the travel, half the rate).
    public static readonly DraftGear Usual = new(0.0825, 3.2e7, 3.0e8, 1.2e6, 5.0e6, 1.56e6);

    /// Two ends coupled, as one coupling: their travels together, their rates and damping in series (each end gives as it's pressed).
    public static DraftGear Coupled(DraftGear a, DraftGear b) => new(a.Travel + b.Travel, Series(a.Stiffness, b.Stiffness),
        Series(a.SolidStiffness, b.SolidStiffness), Series(a.Damping, b.Damping), Series(a.SolidDamping, b.SolidDamping), Math.Min(a.Strength, b.Strength));

    private static double Series(double a, double b) => a * b / Math.Max(a + b, 1e-9);

    public static DraftGear Read(XElement? e)
    {
        var d = Usual;
        if (e is null)
            return d;
        return new DraftGear(Math.Clamp(e.Number("Travel", d.Travel), 0.01, 0.6), Math.Clamp(e.Number("Stiffness", d.Stiffness / 1000.0), 100.0, 1e6) * 1000.0,
            Math.Clamp(e.Number("Solid", d.SolidStiffness / 1000.0), 1000.0, 1e7) * 1000.0, Math.Clamp(e.Number("Damping", d.Damping / 1000.0), 1.0, 1e5) * 1000.0,
            Math.Clamp(e.Number("SolidDamping", d.SolidDamping / 1000.0), 1.0, 1e6) * 1000.0, Math.Clamp(e.Number("Strength", d.Strength / 1000.0), 100.0, 5000.0) * 1000.0);
    }
}

/// A vehicle's trucks (a shared truck's file, Trucks/<name>.xml; a vehicle's own Truck over that: <Truck Springs="9000" Snubbing="0.12"
/// WheelMass="250" WheelSurface="0.6" />, kN a metre, a share of critical, kg, m²): how stiff each truck's spring nests are together,
/// how much its snubbers damp the body's bounce on them, and each wheel's part that takes the brake heat and the surface the air cools.
public sealed record TruckDef(double Springs, double Snubbing, double WheelMass, double WheelSurface)
{
    /// A 70-ton freight truck's, about (a full load presses its springs about 1.75 in; a 33 in wheel's rim and tread).
    public static readonly TruckDef Usual = new(9.0e6, 0.12, 250.0, 0.6);

    public static TruckDef Read(XElement? e, TruckDef d)
    {
        if (e is null)
            return d;
        return new TruckDef(Math.Clamp(e.Number("Springs", d.Springs / 1000.0), 500.0, 1e5) * 1000.0, Math.Clamp(e.Number("Snubbing", d.Snubbing), 0.01, 1.0),
            Math.Clamp(e.Number("WheelMass", d.WheelMass), 50.0, 1500.0), Math.Clamp(e.Number("WheelSurface", d.WheelSurface), 0.1, 3.0));
    }
}

/// A locomotive's air (its file's Compressor: <Compressor Cfm="250" Draw="45" CutIn="130" CutOut="140" MainVolume="30" Cylinders="1.5"
/// Independent="72" />, cu ft a minute, kW, psi, cu ft): its compressor's delivery at its engine's top speed and its draw on its engine
/// while it pumps, its governor's cut-in and cut-out, its main reservoirs' volume, its brake cylinders' (all of them together), and
/// what its independent brake gives at full.
public sealed record CompressorDef(double Cfm, double Draw, double CutIn, double CutOut, double MainVolume, double Cylinders, double Independent)
{
    public static readonly CompressorDef Usual = new(250.0, 45000.0, 130.0, 140.0, 30.0, 1.5, 72.0);

    /// How fast it turns: driven off its engine's crankshaft, so many times its engine's speed (its file's Ratio; else 1), turning
    /// whenever its engine does, loaded or not; or, an electric one's (its file's MotorRpm), at that speed while it pumps, else still.
    public double Ratio { get; init; } = 1.0;
    public double MotorRpm { get; init; }

    public static CompressorDef Read(XElement? e)
    {
        var d = Usual;
        if (e is null)
            return d;
        var cutOut = Math.Clamp(e.Number("CutOut", d.CutOut), 100.0, 160.0);
        return new CompressorDef(Math.Clamp(e.Number("Cfm", d.Cfm), 20.0, 600.0), Math.Clamp(e.Number("Draw", d.Draw / 1000.0), 0.0, 200.0) * 1000.0,
            Math.Clamp(e.Number("CutIn", d.CutIn), 90.0, cutOut - 1.0), cutOut, Math.Clamp(e.Number("MainVolume", d.MainVolume), 5.0, 100.0),
            Math.Clamp(e.Number("Cylinders", d.Cylinders), 0.2, 10.0), Math.Clamp(e.Number("Independent", d.Independent), 20.0, 100.0))
        {
            Ratio = Math.Clamp(e.Number("Ratio", d.Ratio), 0.2, 5.0),
            MotorRpm = Math.Clamp(e.Number("MotorRpm", d.MotorRpm), 0.0, 5000.0),
        };
    }
}

/// A locomotive's traction gear (its file's Traction, beside its efforts: Auxiliary="0.03" ExciteUp="6" ExciteDown="3" DynamicUp="5"
/// DynamicSetup="4" MotorLimit="180" MotorSettles="1200" IdleBlowing="0.35" StillBlowing="0.15" LeastCut="0.2"): the share of its power
/// its base auxiliaries take (blowers, cooling, control), how long its alternator's field takes to build and fall and its grids to
/// load (seconds), how long its dynamic brake takes to set up, its motors' insulation limit (°C) and how long their temperature takes
/// to settle (seconds), an unprotected engine's blowers' cooling at idle and any engine's stopped (shares of full), and its wheel slip
/// control's least cut.
public sealed record MotorsDef(double Auxiliary, double ExciteUp, double ExciteDown, double DynamicUp, double DynamicSetup, double MotorLimit,
    double MotorSettles, double IdleBlowing, double StillBlowing, double LeastCut)
{
    public static readonly MotorsDef Usual = new(0.03, 6.0, 3.0, 5.0, 4.0, 180.0, 1200.0, 0.35, 0.15, 0.2);

    /// Its dynamic brake grids (its file's Traction GridRise, GridHot, GridMost, GridSettles: °C, seconds): how far over the air they
    /// settle at its grids' full power with their blowers at full (else 450), the temperature its dynamic brake starts to cut back at
    /// (else 600), and where it's cut right off (else 700), and how long their temperature takes to settle (else 90).
    public double GridRise { get; init; } = 450.0;
    public double GridHot { get; init; } = 600.0;
    public double GridMost { get; init; } = 700.0;
    public double GridSettles { get; init; } = 90.0;

    public static MotorsDef Read(XElement? e)
    {
        var d = Usual;
        if (e is null)
            return d;
        return new MotorsDef(Math.Clamp(e.Number("Auxiliary", d.Auxiliary), 0.0, 0.2), Math.Clamp(e.Number("ExciteUp", d.ExciteUp), 0.5, 30.0),
            Math.Clamp(e.Number("ExciteDown", d.ExciteDown), 0.5, 30.0), Math.Clamp(e.Number("DynamicUp", d.DynamicUp), 0.5, 30.0),
            Math.Clamp(e.Number("DynamicSetup", d.DynamicSetup), 0.0, 20.0), Math.Clamp(e.Number("MotorLimit", d.MotorLimit), 100.0, 250.0),
            Math.Clamp(e.Number("MotorSettles", d.MotorSettles), 60.0, 7200.0), Math.Clamp(e.Number("IdleBlowing", d.IdleBlowing), 0.0, 1.0),
            Math.Clamp(e.Number("StillBlowing", d.StillBlowing), 0.0, 1.0), Math.Clamp(e.Number("LeastCut", d.LeastCut), 0.0, 1.0))
        {
            GridRise = Math.Clamp(e.Number("GridRise", d.GridRise), 50.0, 1000.0),
            GridHot = Math.Clamp(e.Number("GridHot", d.GridHot), 100.0, 1000.0),
            GridMost = Math.Max(Math.Clamp(e.Number("GridMost", d.GridMost), 100.0, 1100.0), Math.Clamp(e.Number("GridHot", d.GridHot), 100.0, 1000.0) + 10.0),
            GridSettles = Math.Clamp(e.Number("GridSettles", d.GridSettles), 5.0, 1200.0),
        };
    }
}

/// A locomotive's engine cooling and oil (its file's Cooling: <Cooling Heat="10" Warm="77" ShuttersOpen="72" ShuttersShut="68"
/// FirstFan="79" FanStep="3" FanOff="4" FullWater="86" FanDraw="30" HotAlarm="96" DerateFrom="98" DerateTo="108" LeastPower="0.5"
/// Shutdown="113" Restart="105" OilIdle="30" OilFull="95" LowOil="12" />, MJ a degree, °C, kW, psi): its engine's heat (water and iron
/// together), its water placed ready, its shutters' and fans' switching, its water at full power with every fan turning, a fan's draw,
/// its hot engine alarm, a protected engine's derate (from, to, the least it cuts to), its shutdown and restart, and its oil pressure at
/// idle and notch 8 and the least it runs on.
public sealed record CoolingDef(double Heat, double Warm, double ShuttersOpen, double ShuttersShut, double FirstFan, double FanStep, double FanOff,
    double FullWater, double FanDraw, double HotAlarm, double DerateFrom, double DerateTo, double LeastPower, double Shutdown, double Restart,
    double OilIdle, double OilFull, double LowOil)
{
    public static readonly CoolingDef Usual = new(10e6, 77.0, 72.0, 68.0, 79.0, 3.0, 4.0, 86.0, 30000.0, 96.0, 98.0, 108.0, 0.5, 113.0, 105.0, 30.0, 95.0, 12.0);

    public static CoolingDef Read(XElement? e)
    {
        var d = Usual;
        if (e is null)
            return d;
        double C(string name, double fallback) => Math.Clamp(e.Number(name, fallback), 20.0, 150.0);
        var (from, to) = (C("DerateFrom", d.DerateFrom), C("DerateTo", d.DerateTo));
        return new CoolingDef(Math.Clamp(e.Number("Heat", d.Heat / 1e6), 1.0, 100.0) * 1e6, C("Warm", d.Warm), C("ShuttersOpen", d.ShuttersOpen),
            C("ShuttersShut", d.ShuttersShut), C("FirstFan", d.FirstFan), Math.Clamp(e.Number("FanStep", d.FanStep), 0.0, 20.0),
            Math.Clamp(e.Number("FanOff", d.FanOff), 0.5, 20.0), C("FullWater", d.FullWater), Math.Clamp(e.Number("FanDraw", d.FanDraw / 1000.0), 0.0, 200.0) * 1000.0,
            C("HotAlarm", d.HotAlarm), from, Math.Max(to, from + 1.0), Math.Clamp(e.Number("LeastPower", d.LeastPower), 0.0, 1.0), C("Shutdown", d.Shutdown),
            C("Restart", d.Restart), Math.Clamp(e.Number("OilIdle", d.OilIdle), 5.0, 150.0), Math.Clamp(e.Number("OilFull", d.OilFull), 5.0, 200.0),
            Math.Clamp(e.Number("LowOil", d.LowOil), 1.0, 100.0));
    }
}

/// A vehicle's electrics (its file's Electrical: <Electrical OpenVolts="58" ChargeVolts="8" Resistance="0.012" AmpHours="450"
/// AlternatorVolts="74" MostCharge="120" ControlAmps="30" CrankAmps="1400" Boot="6" Hep="50" />, volts, ohms, amp hours, amps, seconds,
/// kW): a locomotive's battery (its volts open flat and how many more full, its resistance and capacity), its auxiliary alternator's
/// volts and most charging current, what its control circuits and its cranking draw, and how long its computer takes to boot; a
/// passenger car's head end power draw (its lights, heat and air conditioning).
public sealed record ElectricalDef(double OpenVolts, double ChargeVolts, double Resistance, double AmpHours, double AlternatorVolts, double MostCharge,
    double ControlAmps, double CrankAmps, double Boot, double Hep)
{
    public static readonly ElectricalDef Usual = new(58.0, 8.0, 0.012, 450.0, 74.0, 120.0, 30.0, 1400.0, 6.0, 0.0);

    /// A passenger car's draw on head end power, unless its file says (watts).
    public const double PassengerHep = 50000.0;

    public static ElectricalDef Read(XElement? e, double hep)
    {
        var d = Usual with { Hep = hep };
        if (e is null)
            return d;
        return new ElectricalDef(Math.Clamp(e.Number("OpenVolts", d.OpenVolts), 12.0, 120.0), Math.Clamp(e.Number("ChargeVolts", d.ChargeVolts), 0.0, 30.0),
            Math.Clamp(e.Number("Resistance", d.Resistance), 0.001, 0.2), Math.Clamp(e.Number("AmpHours", d.AmpHours), 50.0, 2000.0),
            Math.Clamp(e.Number("AlternatorVolts", d.AlternatorVolts), 12.0, 150.0), Math.Clamp(e.Number("MostCharge", d.MostCharge), 5.0, 500.0),
            Math.Clamp(e.Number("ControlAmps", d.ControlAmps), 0.0, 200.0), Math.Clamp(e.Number("CrankAmps", d.CrankAmps), 100.0, 5000.0),
            Math.Clamp(e.Number("Boot", d.Boot), 0.0, 300.0), Math.Clamp(e.Number("Hep", d.Hep / 1000.0), 0.0, 300.0) * 1000.0);
    }
}
