using System.Globalization;
using System.Xml.Linq;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using Highball.World;

namespace Highball.Sim;

/// What a vehicle is: a locomotive (it pulls) or any of the cars it pulls (their kind as their file names it).
public enum VehicleKind { Locomotive, Car }

/// What its brake shoes are: composition (today's) or cast iron (older equipment's).
public enum BrakeShoes { Composition, CastIron }

/// One of a vehicle's paint schemes: its id and name, its model (a .glb's full path), the road number it's given at first (an engine's;
/// none, empty), and the road numbers it may carry, First to Last (its railroad's for the class; none given, any); and the model of
/// its cab (a .glb's full path: its Body drawn in place of the model's, from the cab of the one ridden in), if it has one; and its
/// railroad's reporting mark, the letters an engine's known by with its number (CSXT 3000: its PTC's), if it has one (none, empty).
public sealed record Livery(string Id, string Name, string Model, string Number, int First = 0, int Last = int.MaxValue, string? Cab = null, string Mark = "")
{
    /// A road number as it's carried (its digits as typed, leading noughts dropped), if it's one this livery may carry; else none.
    public string? Carried(string text) =>
        text.Length is > 0 and <= VehiclePose.MostDigits && text.All(char.IsAsciiDigit) && int.Parse(text, CultureInfo.InvariantCulture) is var n && n >= First && n <= Last
            ? n.ToString(CultureInfo.InvariantCulture) : null;
}

/// A vehicle as its Vehicle.xml has it (Content/Meshes/RailVehicles/.../Vehicle.xml), in SI units: its sizes (metres), masses (kg),
/// traction (watts, newtons; a locomotive's), top speed (metres a second), how its model's put together (its own trucks, or the
/// shared freight trucks' model of a name; its model's materials left out), its liveries; and a locomotive's: whether its traction
/// motors are AC (else DC: how its wheel slip control acts), its diesel (EngineDef), and how much sand it carries (cubic metres).
public sealed record VehicleDef(string Id, string Name, VehicleKind Kind, string KindName, string Type, double Length, double TruckCentres,
    double FrontOverhang, int Axles, double WheelDiameter, double MassEmpty, double MassLoaded, double Adhesion, double Power,
    double StartingEffort, double ContinuousEffort, double DynamicEffort, double MaxSpeed, string? Trucks, string[] Hide,
    IReadOnlyList<Livery> Liveries, bool Ac, EngineDef Engine, double Sand)
{
    /// The group it's listed in (the Consist Creator's): Locomotives, Passenger, or its folder's under Freight (VehicleLibrary.Groups).
    public string Group { get; init; } = "";

    /// Whether it carries a load (a car whose loaded mass is more than its empty).
    public bool Loads => MassLoaded > MassEmpty;

    /// What's seen of its load (its file's Load; none, nothing is).
    public CarLoad? Load { get; init; }

    /// Its empty/load valve's proportion (a car built with one: empty, it brakes at about this share of its cylinder pressure loaded;
    /// 1, none).
    public double EmptyLoad { get; init; } = 1.0;

    /// Its braking ratio (its shoes' force at 50 psi in its cylinders as a share of its loaded weight), and what its shoes are. Its file's
    /// Brake Ratio and Shoes; else a locomotive's 0.30, a passenger car's 0.20, a freight car's 0.10 (cast iron's twice that).
    public double BrakeRatio { get; init; } = 0.10;
    public BrakeShoes Shoes { get; init; }

    /// A locomotive's traction motors: whether its computer protects them (cutting its power back as they get hot; its file's Traction
    /// Protection="None", an older engine's, not: its hottest motor cuts out), and what a DC engine's draw at its continuous effort (amps:
    /// its file's ContinuousAmps; else about 1,100).
    public bool MotorProtection { get; init; } = true;
    public double ContinuousAmps { get; init; } = 1100.0;

    /// A locomotive's main alternator: the most volts it puts on its traction circuit (a DC engine's motors (its file's Traction
    /// MostVolts; else 1,300), past which its motors' fields are weakened and their current, not their volts, rises with speed; an AC
    /// engine's DC link at full power (else 2,600)).
    public double MostVolts { get; init; } = 1300.0;

    /// A DC engine's motors' field steps (shares of their full field, strongest first: its file's Traction FieldSteps; else 1, 0.7 and
    /// 0.5, about a GE's shunting): as its speed brings its main alternator to its most volts its fields are shunted a step, the volts
    /// falling and the current rising for the same power; past its weakest, its motors' back EMF meets its most volts and its effort
    /// falls away.
    public double[] FieldSteps { get; init; } = [1.0, 0.7, 0.5];

    /// A locomotive's dynamic brake: the speed it reaches its most effort by (metres a second: its file's Traction DynamicFull, km/h;
    /// else 3), its grids' power limit above that (watts: DynamicPower, kW; else its most effort at 12 m/s), and whether it blends (its
    /// file's Blended="true": its own share of a train brake application taken by its dynamic brake first).
    public double DynamicFull { get; init; } = 3.0;

    /// A locomotive's fuel tank full (cubic metres: its file's Supplies Fuel; else 15).
    public double Fuel { get; init; } = 15.0;

    /// Its sounds (its file's Sounds; else none, each place on its body as its size puts it).
    public VehicleSounds Sounds { get; init; } = VehicleSounds.None;

    /// The Vehicle.xml it was read from.
    public string File { get; init; } = "";

    /// Where its engineer's eye is in its cab (body metres from its middle: X across it, Y up from the railhead, Z towards its front: its
    /// file's Cab At; else where a road engine's about, its length puts it).
    public (double X, double Y, double Z)? Cab { get; init; }

    public (double X, double Y, double Z) CabEye => Cab ?? (0.75, 3.7, Length * 0.5 - 4.5);

    /// How it rides on its springs (its file's Ride; else its group's: CarMotion).
    public VehicleRide Ride { get; init; } = VehicleRide.Default("", VehicleKind.Car);

    /// How it meets the air (its file's Air; else its group's: VehicleAir).
    public VehicleAir Air { get; init; } = VehicleAir.Default("", VehicleKind.Car);

    /// What it clears snow with at its ends (its file's Plow="Wedge" or "Flanger"; else a locomotive's pilot, a car's nothing).
    public SnowPlow Plow { get; init; }

    /// Whether its cab has PTC (its file's Cab Ptc="true"): driving it, PTC enforces the track's speed limits (Screens.Ptc).
    public bool Ptc { get; init; }

    /// Its cab's stock screens (its file's Screens: layouts beside it, Screens.CabScreens draws them), none for none.
    public CabScreenFiles? Screens { get; init; }

    /// Whether its cab eye window (Screens.CabEyeWindow) shows in its cab view though its file has its Cab At (its file's Cab
    /// Eye="true"), so its eye can be moved again.
    public bool CabEyeWindow { get; init; }

    /// Whether its cab is isolated (its file's Cab Isolated="true"): the whole cab on resilient mounts off the frame, so the track's and
    /// its engine's buzz and the sharp knocks reach the engineer softened, the slow sway and lean still coming through (App.CabRide).
    public bool CabIsolated { get; init; }

    /// Its ditch lights flashing, lit, while its horn's blown and for DitchFlash seconds after (its file's Lights DitchFlash; 0, none:
    /// they stay steady), one side then the other, each FlashRate times a minute (Lights FlashRate; else 60).
    public double DitchFlash { get; init; }
    public double FlashRate { get; init; } = 60.0;
    public double DynamicPower { get; init; }
    public bool Blended { get; init; }

    /// Its body's width (metres: its file's Size Width; else 3.2): the front a leading car pushes snow with.
    public double Width { get; init; } = 3.2;

    /// Its handbrake's ratio (of its loaded weight: its file's Brake Handbrake; else AAR's least, 0.11), and its brake gear's volumes
    /// (cu ft: Brake Cylinder, Auxiliary, Emergency; else an ABD car's, 10 in cylinder): an engine's control valve's (what its
    /// cylinders follow) as a car's.
    public double HandbrakeRatio { get; init; } = 0.11;
    public double CylinderVolume { get; init; } = 0.588;
    public double AuxiliaryVolume { get; init; } = 1.447;
    public double EmergencyVolume { get; init; } = 2.025;

    /// Each end's draft gear and knuckle (its file's Coupler: DraftGear), and its trucks (its shared truck's file, its own Truck over it:
    /// TruckDef).
    public DraftGear Gear { get; init; } = DraftGear.Usual;
    public TruckDef Truck { get; init; } = TruckDef.Usual;

    /// A locomotive's air, traction gear, cooling (its file's Compressor, Traction, Cooling: CompressorDef, MotorsDef, CoolingDef), and
    /// its sanders' flow (cubic metres a second: its file's Supplies SandFlow, cu ft a minute; else 0.6); any vehicle's electrics
    /// (ElectricalDef: a passenger car's head end power draw).
    public CompressorDef Compressor { get; init; } = CompressorDef.Usual;
    public MotorsDef Motors { get; init; } = MotorsDef.Usual;
    public CoolingDef Cooling { get; init; } = CoolingDef.Usual;
    public double SandFlow { get; init; } = 0.6 * CubicFootMinute;
    public ElectricalDef Electrical { get; init; } = ElectricalDef.Usual;

    /// A cubic foot a minute (cubic metres a second).
    public const double CubicFootMinute = 0.0283168 / 60.0;

    /// How far its truck pins are from its middle, along it (its front's +, its rear's -): its centres either side of the middle of its
    /// pulling faces, as its overhangs put them.
    public double FrontTruck => Length * 0.5 - FrontOverhang;
    public double RearTruck => FrontTruck - TruckCentres;
}

/// A locomotive's diesel: its governor's speed (rpm) at idle and in each notch, 1 to 8; how long it cranks before it runs, and how long
/// it takes to come up from idle to notch 8 and back down (seconds); and the share of its power it turns out in each notch, idle to 8
/// (its file's NotchPower; else not a straight line, as GE's and EMD's notch tables run: its speed and fuel both rise with the notch).
public sealed record EngineDef(double[] NotchRpm, double Crank, double SpoolUp, double SpoolDown)
{
    /// A GE 7FDL-16's, about: what a locomotive whose file says nothing of its engine has.
    public static readonly EngineDef Usual = new([440, 440, 515, 590, 665, 740, 815, 890, 1050], 15.0, 8.0, 5.0);

    public double[] NotchPower { get; init; } = [0.0, 0.06, 0.15, 0.27, 0.40, 0.53, 0.67, 0.83, 1.0];

    /// Its radiator fans (how many steps its cooling switches in: its file's Fans; else 2), what it burns for what it turns out (litres
    /// a kWh: FuelRate; else 0.23) and idling (litres an hour: IdleFuel; else 15).
    public int Fans { get; init; } = 2;
    public double FuelRate { get; init; } = 0.23;
    public double IdleFuel { get; init; } = 15.0;

    /// Its head end power, if it has it (a passenger engine's: its file's HepPower, kW; else none): the most its alternator gives the
    /// train's cars (watts), and the speed its engine's held at for it (rpm: HepRpm; else 900).
    public double HepPower { get; init; }
    public double HepRpm { get; init; } = 900.0;

    /// How fast its engine's speed comes up and goes down (rpm a second: its file's RpmUp, RpmDown; else from idle to notch 8 over its
    /// SpoolUp, and back over its SpoolDown).
    public double RpmUp { get; init; } = 40.0;

    /// The notch whose speed its engine's held at while its dynamic brake's on (its file's DynamicNotch; else 3).
    public int DynamicNotch { get; init; } = 3;
    public double RpmDown { get; init; } = 60.0;

    /// How long its fuel takes to prime before it cranks and it takes to run down stopped (seconds: its file's Prime, Stop; else 3 and
    /// 8), and the share of its power a turbocharger fault leaves it (Turbo; else 0.6).
    public double PrimeSeconds { get; init; } = 3.0;
    public double StopSeconds { get; init; } = 8.0;
    public double TurboPower { get; init; } = 0.6;

    /// Its turbocharger's boost at full power (psi over the air's: its file's Boost; else 30), and how long it takes to spool up to what
    /// its fuel asks and to fall back (seconds: TurboSpool, TurboDrop; else 2.8 and 0.7, as the exhaust was tuned to look).
    public double Boost { get; init; } = 30.0;
    public double TurboSpool { get; init; } = 2.8;
    public double TurboDrop { get; init; } = 0.7;

    /// Its cooling water pump's pressure at its top speed (psi: its file's WaterPsi; else 45: engine-driven, as its speed squared), and
    /// its fuel pump's (FuelPsi; else 60: electric, its relief valve's).
    public double WaterPsi { get; init; } = 45.0;
    public double FuelPsi { get; init; } = 60.0;

    /// The governor setting (0 idle to 1 notch 8) its speed first reaches so many rpm at (notch 8's, if it never does).
    public double RevsAt(double rpm)
    {
        for (var k = 0; k < NotchRpm.Length - 1; k++)
            if (rpm <= NotchRpm[k + 1])
                return (k + Math.Clamp((rpm - NotchRpm[k]) / Math.Max(NotchRpm[k + 1] - NotchRpm[k], 1.0), 0.0, 1.0)) / (NotchRpm.Length - 1);
        return 1.0;
    }

    /// The share of its power it's turning out at a governor setting (0 idle to 1 notch 8): its notches' shares, between them.
    public double PowerAt(double revs)
    {
        var at = Math.Clamp(revs, 0.0, 1.0) * (NotchPower.Length - 1);
        var k = Math.Min((int)at, NotchPower.Length - 2);
        return NotchPower[k] + (NotchPower[k + 1] - NotchPower[k]) * (at - k);
    }

    /// Its speed (rpm) at a governor setting (0 idle to 1 notch 8), between its notches'.
    public double RpmAt(double revs)
    {
        var at = Math.Clamp(revs, 0.0, 1.0) * (NotchRpm.Length - 1);
        var k = Math.Min((int)at, NotchRpm.Length - 2);
        return NotchRpm[k] + (NotchRpm[k + 1] - NotchRpm[k]) * (at - k);
    }
}

/// A vehicle's sounds, as its Vehicle.xml's Sounds element has them: its engine's sound set (the prime mover's, as the FMOD project
/// names its folder: GEVO, EMD645 and so on), its horn and bell (their recordings' names), and where each of its sounds comes from on
/// its body (metres from its middle: X to its right, Y up from the railhead, Z towards its front), by name: Engine, Exhaust, Fan1 to
/// Fan8, Compressor, Dynamic (its grids), Horn, Bell.
public sealed record VehicleSounds(string Engine, string Horn, string Bell, IReadOnlyDictionary<string, (double X, double Y, double Z)> Sources)
{
    /// How many dynamic brake grid blowers it has (its file's Blowers; else 1): Dynamic, then Dynamic2 behind it.
    public int Blowers { get; init; } = 1;

    /// How long before its engine's caught (the end of its Crank) its running sound starts crossfading in under its start recording
    /// (seconds; its file's StartFade, else 2.5): as Run8 brings its idle in, done as it runs.
    public double StartFade { get; init; } = 2.5;

    /// Its bell rung as its horn's blown, left ringing till it's stopped (its file's AutoBell: true; else not), as an engine with an
    /// automatic bell has it.
    public bool AutoBell { get; init; }

    public static readonly VehicleSounds None = new("", "", "", new Dictionary<string, (double, double, double)>());

    /// Where one of its sounds comes from: its file's, else as a vehicle so long has it about (a road engine's layout: its cab at the
    /// front, its engine and stack behind, its fans and compressor at the rear).
    public (double X, double Y, double Z) At(string name, double length)
    {
        if (Sources.TryGetValue(name, out var at))
            return at;
        var half = length * 0.5;
        return name switch
        {
            "Exhaust" => (0.0, 4.4, half * 0.15),
            "Horn" => (0.0, 4.5, half * 0.55),
            "Bell" => (0.0, 1.3, half * 0.8),
            "Compressor" => (0.0, 1.6, -half * 0.55),
            "Dynamic" => (0.0, 4.4, half * 0.35),
            "Dynamic2" => (0.0, 4.4, half * 0.35 - 2.4),
            _ when name.StartsWith("Fan", StringComparison.Ordinal) && int.TryParse(name.AsSpan(3), out var k) => (0.0, 4.4, -half * 0.45 - (k - 1) * 1.6),
            _ => (0.0, 2.5, 0.0),
        };
    }

    public static VehicleSounds Read(XElement? sounds)
    {
        if (sounds is null)
            return None;
        var sources = new Dictionary<string, (double, double, double)>();
        foreach (var source in sounds.Elements("Source"))
            if ((string?)source.Attribute("Name") is { Length: > 0 } name && ((string?)source.Attribute("At") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var x, var y, var z]
                && double.TryParse(x, CultureInfo.InvariantCulture, out var sx) && double.TryParse(y, CultureInfo.InvariantCulture, out var sy)
                && double.TryParse(z, CultureInfo.InvariantCulture, out var sz))
                sources[name] = (sx, sy, sz);
        return new VehicleSounds((string?)sounds.Attribute("Engine") ?? "", (string?)sounds.Attribute("Horn") ?? "", (string?)sounds.Attribute("Bell") ?? "", sources)
        {
            Blowers = Math.Clamp((int?)sounds.Attribute("Blowers") ?? 1, 1, 4),
            StartFade = Math.Clamp((double?)sounds.Attribute("StartFade") ?? 2.5, 0.1, 10.0),
            AutoBell = (bool?)sounds.Attribute("AutoBell") ?? false,
        };
    }
}

/// The shared coupler (Couplers/Coupler.xml): its model (its knuckle shut, and open), the height of its pivot over the railhead, how far
/// its knuckle's nose is from it, and how far that nose stands past its pulling face (metres; two coupled overlap by twice this).
public sealed record CouplerDef(string Model, string OpenModel, double Height, double Reach, double KnuckleNose);

/// Every vehicle there is (each Vehicle.xml under Content/Meshes/RailVehicles), by id, in their names' order; the shared coupler; and
/// where the shared freight trucks' models are. Read once.
public static class VehicleLibrary
{
    private static List<VehicleDef>? _all;
    private static CouplerDef? _coupler;

    public static string Folder => ContentPath.Get(Path.Combine("Meshes", "RailVehicles"));

    public static IReadOnlyList<VehicleDef> All => _all ??= Read();

    public static VehicleDef? Find(string id) => All.FirstOrDefault(v => v.Id == id);

    /// The groups vehicles are listed in: Locomotives, Passenger (when there's a Passenger folder), then each folder under Freight, by name.
    public static IReadOnlyList<string> Groups => _groups ??= [Locomotives, .. (Directory.Exists(Path.Combine(Folder, Passenger)) ? [Passenger] : new string[0]), .. (Directory.Exists(Path.Combine(Folder, "Freight"))
        ? Directory.GetDirectories(Path.Combine(Folder, "Freight")) : []).Select(Path.GetFileName).OfType<string>().Order(StringComparer.OrdinalIgnoreCase)];

    /// A group's name as it's shown: its folder's, its words apart (CoveredHoppers: Covered hoppers).
    public static string GroupName(string group) =>
        string.Concat(group.Select((c, i) => i > 0 && char.IsUpper(c) ? $" {char.ToLowerInvariant(c)}" : c.ToString()));

    private static List<string>? _groups;
    private const string Locomotives = "Locomotives";

    /// The passenger cars' group (what head end power feeds).
    public const string Passenger = "Passenger";

    /// A vehicle's group, by where its Vehicle.xml is: under Freight, the folder it's in there; else the first folder it's in.
    private static string GroupOf(string folder) =>
        Path.GetRelativePath(Folder, folder).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) is var parts && parts[0] == "Freight" && parts.Length > 1
            ? parts[1] : parts[0];

    public static CouplerDef Coupler => _coupler ??= ReadCoupler();

    /// A shared freight truck's model (Trucks/<name>.glb).
    public static string TruckModel(string name) => Path.Combine(Folder, "Trucks", name + ".glb");

    private static List<VehicleDef> Read()
    {
        var found = new List<VehicleDef>();
        if (!Directory.Exists(Folder))
            return found;
        foreach (var file in Directory.EnumerateFiles(Folder, "Vehicle.xml", SearchOption.AllDirectories))
        {
            try
            {
                found.Add(ReadVehicle(file));
            }
            catch (Exception e) when (e is IOException or System.Xml.XmlException or FormatException or InvalidDataException)
            {
                Log.Warn($"Vehicles: {Path.GetRelativePath(Folder, file)}: {e.Message}");
            }
        }

        return [.. found.OrderBy(v => v.Kind).ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// A livery's Numbers, "first-last": the road numbers it may carry (none given, any).
    private static (int First, int Last) Numbers(XElement livery) =>
        ((string?)livery.Attribute("Numbers"))?.Split('-') is [var first, var last] && int.TryParse(first, CultureInfo.InvariantCulture, out var a) &&
        int.TryParse(last, CultureInfo.InvariantCulture, out var b) ? (a, b) : (0, int.MaxValue);

    private static double Number(XElement? e, string name, double fallback = 0.0) =>
        (string?)e?.Attribute(name) is { } text ? double.Parse(text, CultureInfo.InvariantCulture) : fallback;

    private static VehicleDef ReadVehicle(string file)
    {
        var root = XDocument.Load(file).Root ?? throw new InvalidDataException("empty");
        var folder = Path.GetDirectoryName(file)!;
        var (size, mass, traction, speed, model) = (root.Element("Size"), root.Element("Mass"), root.Element("Traction"), root.Element("Speed"), root.Element("Model"));
        var kindName = (string?)root.Attribute("Kind") ?? "Car";
        var liveries = root.Element("Liveries")?.Elements("Livery")
            .Select(l => new Livery((string)l.Attribute("Id")!, (string?)l.Attribute("Name") ?? (string)l.Attribute("Id")!,
                Path.GetFullPath(Path.Combine(folder, (string)l.Attribute("Model")!)), (string?)l.Attribute("Number") ?? "", Numbers(l).First, Numbers(l).Last,
                (string?)l.Attribute("Cab") is { } cab ? Path.GetFullPath(Path.Combine(folder, cab)) : null, (string?)l.Attribute("Mark") ?? ""))
            .ToList() ?? [];
        if (liveries.Count == 0)
            throw new InvalidDataException("no liveries");
        var trucks = (string?)model?.Attribute("Trucks");
        var engine = root.Element("Engine") is { } e
            ? new EngineDef(((string?)e.Attribute("NotchRpm") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(n => double.Parse(n, CultureInfo.InvariantCulture)).ToArray() is { Length: TrainControls.Notches + 1 } rpm
                    ? rpm : throw new InvalidDataException("Engine NotchRpm wants idle and eight notches"),
                Number(e, "Crank", EngineDef.Usual.Crank), Number(e, "SpoolUp", EngineDef.Usual.SpoolUp), Number(e, "SpoolDown", EngineDef.Usual.SpoolDown))
            {
                NotchPower = (string?)e.Attribute("NotchPower") is { } powers
                    ? powers.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(n => double.Parse(n, CultureInfo.InvariantCulture)).ToArray() is
                        { Length: TrainControls.Notches + 1 } kw && kw[^1] > 0.0
                        ? [.. kw.Select(p => Math.Clamp(p / kw[^1], 0.0, 1.0))]
                        : throw new InvalidDataException("Engine NotchPower wants idle and eight notches, notch 8 the most")
                    : EngineDef.Usual.NotchPower,
                Fans = Math.Clamp((int)Number(e, "Fans", 2), 1, 8),
                FuelRate = Math.Clamp(Number(e, "FuelRate", 0.23), 0.1, 1.0),
                IdleFuel = Math.Clamp(Number(e, "IdleFuel", 15.0), 0.0, 100.0),
                HepPower = Math.Clamp(Number(e, "HepPower", 0.0), 0.0, 2000.0) * 1000.0,
                HepRpm = Math.Clamp(Number(e, "HepRpm", 900.0), 200.0, 1200.0),
                DynamicNotch = Math.Clamp((int)Number(e, "DynamicNotch", 3.0), 0, TrainControls.Notches),
                RpmUp = Math.Clamp(Number(e, "RpmUp", (rpm[^1] - rpm[0]) / Math.Max(Number(e, "SpoolUp", EngineDef.Usual.SpoolUp), 1.0)), 1.0, 500.0),
                RpmDown = Math.Clamp(Number(e, "RpmDown", (rpm[^1] - rpm[0]) / Math.Max(Number(e, "SpoolDown", EngineDef.Usual.SpoolDown), 1.0)), 1.0, 500.0),
                PrimeSeconds = Math.Clamp(Number(e, "Prime", 3.0), 0.0, 30.0),
                StopSeconds = Math.Clamp(Number(e, "Stop", 8.0), 1.0, 60.0),
                TurboPower = Math.Clamp(Number(e, "Turbo", 0.6), 0.1, 1.0),
                Boost = Math.Clamp(Number(e, "Boost", 30.0), 1.0, 80.0),
                TurboSpool = Math.Clamp(Number(e, "TurboSpool", 2.8), 0.1, 30.0),
                TurboDrop = Math.Clamp(Number(e, "TurboDrop", 0.7), 0.1, 30.0),
                WaterPsi = Math.Clamp(Number(e, "WaterPsi", 45.0), 5.0, 120.0),
                FuelPsi = Math.Clamp(Number(e, "FuelPsi", 60.0), 5.0, 150.0),
            }
            : EngineDef.Usual;
        var brake = root.Element("Brake");
        var shoes = (string?)brake?.Attribute("Shoes") == "CastIron" ? BrakeShoes.CastIron : BrakeShoes.Composition;
        var usualRatio = (kindName == "Locomotive" ? 0.30 : GroupOf(folder) == "Passenger" ? 0.20 : 0.10) * (shoes == BrakeShoes.CastIron ? 2.0 : 1.0);
        return new VehicleDef(
            (string?)root.Attribute("Id") ?? throw new InvalidDataException("no Id"),
            (string?)root.Attribute("Name") ?? "",
            kindName == "Locomotive" ? VehicleKind.Locomotive : VehicleKind.Car,
            kindName,
            (string?)root.Attribute("Type") ?? "",
            Number(size, "Length"), Number(size, "TruckCentres"), Number(size, "FrontOverhang"), (int)Number(size, "Axles", 4), Number(size, "WheelDiameter", 0.838),
            Number(mass, "Empty"), Number(mass, "Loaded", Number(mass, "Empty")),
            Number(traction, "Adhesion"), Number(traction, "Power") * 1000.0, Number(traction, "StartingEffort") * 1000.0,
            Number(traction, "ContinuousEffort") * 1000.0, Number(traction, "DynamicEffort") * 1000.0,
            Number(speed, "Max", 100.0) / 3.6,
            trucks == "Own" ? null : trucks,
            ((string?)model?.Attribute("Hide") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries),
            liveries,
            (string?)traction?.Attribute("Kind") != "DC",
            engine,
            Number(root.Element("Supplies"), "Sand"))
        {
            Load = CarLoad.Read(root.Element("Load"), folder),
            Group = GroupOf(folder), File = file, EmptyLoad = Math.Clamp(Number(brake, "EmptyLoad", 1.0), 0.2, 1.0),
            BrakeRatio = Math.Clamp(Number(brake, "Ratio", usualRatio), 0.01, 1.0), Shoes = shoes,
            MotorProtection = (string?)traction?.Attribute("Protection") != "None", ContinuousAmps = Number(traction, "ContinuousAmps", 1100.0),
            MostVolts = Math.Clamp(Number(traction, "MostVolts", (string?)traction?.Attribute("Kind") != "DC" ? 2600.0 : 1300.0), 300.0, 5000.0),
            FieldSteps = (string?)traction?.Attribute("FieldSteps") is { } steps
                ? steps.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(n => Math.Clamp(double.Parse(n, CultureInfo.InvariantCulture), 0.2, 1.0))
                    .OrderDescending().ToArray() is { Length: > 0 } fields ? fields : [1.0]
                : [1.0, 0.7, 0.5],
            DynamicFull = Math.Max(Number(traction, "DynamicFull", 10.8), 1.0) / 3.6,
            DynamicPower = Number(traction, "DynamicPower", Number(traction, "DynamicEffort") * 12.0) * 1000.0,
            Blended = (string?)traction?.Attribute("Blended") == "true",
            Fuel = Math.Max(Number(root.Element("Supplies"), "Fuel", 15.0), 0.1),
            Sounds = VehicleSounds.Read(root.Element("Sounds")),
            Cab = ((string?)root.Element("Cab")?.Attribute("At") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var cx, var cy, var cz]
                ? (double.Parse(cx, CultureInfo.InvariantCulture), double.Parse(cy, CultureInfo.InvariantCulture), double.Parse(cz, CultureInfo.InvariantCulture))
                : null,
            Ptc = (string?)root.Element("Cab")?.Attribute("Ptc") == "true",
            CabEyeWindow = (string?)root.Element("Cab")?.Attribute("Eye") == "true",
            Screens = CabScreenFiles.Read(root.Element("Screens"), folder),
            CabIsolated = (string?)root.Element("Cab")?.Attribute("Isolated") == "true",
            DitchFlash = Math.Clamp(Number(root.Element("Lights"), "DitchFlash"), 0.0, 120.0),
            FlashRate = Math.Clamp(Number(root.Element("Lights"), "FlashRate", 60.0), 20.0, 200.0),
            Ride = VehicleRide.Read(root.Element("Ride"), GroupOf(folder), kindName == "Locomotive" ? VehicleKind.Locomotive : VehicleKind.Car),
            Plow = (string?)root.Attribute("Plow") switch
            {
                "Wedge" => SnowPlow.Wedge,
                "Flanger" => SnowPlow.Flanger,
                "None" => SnowPlow.None,
                _ => kindName == "Locomotive" ? SnowPlow.Pilot : SnowPlow.None,
            },
            Air = VehicleAir.Read(root.Element("Air"), GroupOf(folder), kindName == "Locomotive" ? VehicleKind.Locomotive : VehicleKind.Car),
            Width = Math.Clamp(Number(size, "Width", 3.2), 1.0, 5.0),
            HandbrakeRatio = Math.Clamp(Number(brake, "Handbrake", 0.11), 0.0, 0.5),
            CylinderVolume = Math.Clamp(Number(brake, "Cylinder", 0.588), 0.1, 5.0),
            AuxiliaryVolume = Math.Clamp(Number(brake, "Auxiliary", 1.447), 0.2, 10.0),
            EmergencyVolume = Math.Clamp(Number(brake, "Emergency", 2.025), 0.2, 10.0),
            Gear = DraftGear.Read(root.Element("Coupler")),
            Truck = TruckDef.Read(root.Element("Truck"), trucks is null or "Own" ? TruckDef.Usual : TruckOf(trucks)),
            Compressor = CompressorDef.Read(root.Element("Compressor")),
            Motors = MotorsDef.Read(traction),
            Cooling = CoolingDef.Read(root.Element("Cooling")),
            SandFlow = Math.Clamp(Number(root.Element("Supplies"), "SandFlow", 0.6), 0.0, 10.0) * VehicleDef.CubicFootMinute,
            Electrical = ElectricalDef.Read(root.Element("Electrical"), GroupOf(folder) == Passenger ? ElectricalDef.PassengerHep : 0.0),
        };
    }

    /// A shared truck's own figures (its file beside its model, Trucks/<name>.xml: TruckDef; none, the usual), read once each.
    private static readonly Dictionary<string, TruckDef> _trucks = [];

    private static TruckDef TruckOf(string name)
    {
        if (_trucks.TryGetValue(name, out var known))
            return known;
        var file = Path.Combine(Folder, "Trucks", name + ".xml");
        var truck = TruckDef.Usual;
        try
        {
            if (File.Exists(file))
                truck = TruckDef.Read(XDocument.Load(file).Root, TruckDef.Usual);
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or FormatException)
        {
            Log.Warn($"Vehicles: Trucks/{name}.xml: {e.Message}");
        }

        return _trucks[name] = truck;
    }

    private static CouplerDef ReadCoupler()
    {
        var file = Path.Combine(Folder, "Couplers", "Coupler.xml");
        var root = XDocument.Load(file).Root ?? throw new InvalidDataException("Coupler.xml is empty");
        var model = Path.Combine(Folder, "Couplers", (string?)root.Attribute("Model") ?? "coupler.glb");
        var open = (string?)root.Attribute("OpenModel") is { } named ? Path.Combine(Folder, "Couplers", named) : model;
        return new CouplerDef(model, open, Number(root, "Height"), Number(root, "Reach"), Number(root, "KnuckleNose"));
    }
}

/// What a vehicle clears snow off the track with: nothing (its trucks and underframe plough it, badly), a locomotive's pilot (fine in
/// shallow snow, not deep), a flanger's blade (scrapes the rails' flangeways clear), or a wedge plow (built for deep snow and drifts).
public enum SnowPlow
{
    None,
    Pilot,
    Flanger,
    Wedge,
}

/// A cab's stock screens' layouts (its file's Screens: Ifd, the desk screens'; IfdFor "first-last file", another for those road
/// numbers; Speedo, the LED speedometers', SpeedoFace the face under it), full paths.
public sealed record CabScreenFiles(string? Ifd, (int First, int Last, string File)[] IfdFor, string? Speedo, string? SpeedoFace)
{
    public static CabScreenFiles? Read(XElement? e, string folder)
    {
        if (e is null)
            return null;
        string? At(string? name) => name is null ? null : Path.GetFullPath(Path.Combine(folder, name));
        var ifdFor = ((string?)e.Attribute("IfdFor") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Split(' ', 2) is [var range, var file] && range.Split('-') is [var a, var b]
                && int.TryParse(a, CultureInfo.InvariantCulture, out var first) && int.TryParse(b, CultureInfo.InvariantCulture, out var last)
                ? (first, last, At(file.Trim())!) : throw new InvalidDataException("Screens IfdFor wants \"first-last file\""))
            .ToArray();
        return new CabScreenFiles(At((string?)e.Attribute("Ifd")), ifdFor, At((string?)e.Attribute("Speedo")), At((string?)e.Attribute("SpeedoFace")));
    }

    /// The desk screens' layout for a road number.
    public string? IfdOf(string number) =>
        int.TryParse(new string(number.Where(char.IsDigit).ToArray()), CultureInfo.InvariantCulture, out var n) && IfdFor.FirstOrDefault(f => n >= f.First && n <= f.Last) is { File: { } file }
            ? file : Ifd;
}
