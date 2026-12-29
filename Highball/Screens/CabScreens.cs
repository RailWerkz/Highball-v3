using System.Globalization;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Highball.Screens.Xaml;
using Highball.Sim;
using Highball.World;
using RailWerkz.UI;

namespace Highball.Screens;

/// The stock screens of the cab ridden in (its Vehicle.xml's Screens: Sim.CabScreenFiles), drawn live from their layouts (XamlDrawer):
/// its two desk screens (GE's SDIS or Evolution, each worked by its own keys: Menu, F1 to F8 and the number keys under them) and its LED
/// speedometers (both alike). Their values are the engine's and its train's, as Run8's GE screen works them out; what the simulation
/// hasn't (the EOT's arming and comm test, the screens' own settings) the screens keep for themselves, for the engine this player
/// drives.
///
/// The keys: a page's soft keys' labels sit in eight columns over F1 to F8, a second row's over the number keys under them (2 to 9);
/// Menu goes back to the main page; on a page taking figures, the number keys type them.
public sealed class CabScreens : IDisposable
{
    /// How often they're drawn afresh (seconds).
    public const float Redraw = 0.25f;

    /// The desk screens' and speedometers' images' sizes (pixels): the layouts' 1024 x 768 and 980 square, twice and a little over.
    public static readonly int2 IfdPixels = new(2048, 1536), SpeedoPixels = new(1024, 1024);

    private readonly XamlDrawer _drawer = new();

    /// What each desk screen shows: Run8's page (0 main, 1 train information, 2 distributed power, 3 engine status, 4 locomotive
    /// monitor, 5 traction motors), the pack's menu page (nm.Page), the figures typed, its brightness and whether it's off.
    private sealed class Ifd
    {
        public int Run8;
        public string Page = "0000-0";
        public string Entry = "";
        public float Bright = 1f;
        public bool Off;
        public string Gauges = "This";
    }

    private readonly Ifd[] _ifds = [new(), new()];

    /// The engine whose screens these are (its pose's key), and what its screens keep for it.
    private long _engine = -1;
    private string _eotId = "", _comm = "", _auto = "Cut In", _indy = "Lead", _autoNew = "Cut In", _indyNew = "Lead";
    private EotArm _arm = EotArm.ArmNow;
    private double _armLeft, _commLeft;
    private float _target;
    private bool _slow, _dbOut, _selfLoad;
    private readonly bool[] _ssco = new bool[6], _tmco = new bool[6];
    private readonly List<string> _log = [];
    private int _logTop;

    private enum EotArm { ArmNow, Arming, Armed }

    private static readonly CultureInfo C = CultureInfo.InvariantCulture;
    private const double Mph = RailWerkz.Core.Settings.Units.MphPerMetrePerSecond, Feet = 3.2808399, Gallons = 264.17205, Tons = 1.0 / 907.18474;

    // ---- the keys ---------------------------------------------------------------------------------------------------------------

    /// Each page's keys: its column's key (F1 to F8, then the number keys 2 to 9 under them) and what it does.
    private static readonly Dictionary<string, Dictionary<string, string>> Keys = new()
    {
        ["0000-0-sdis"] = new() { ["F1"] = "0100-0", ["F2"] = "2000-0", ["F3"] = "2301-0", ["F4"] = "0000-0-evo", ["F5"] = "3000-0", ["F6"] = "1000-0", ["F8"] = "home" },
        ["0000-0-evo"] = new()
        {
            ["F1"] = "2000-0", ["F2"] = "2100-0", ["F4"] = "2301-0", ["F5"] = "5001-0", ["F6"] = "1300-0", ["F7"] = "1000-0",
            ["2"] = "dist", ["3"] = "1200-0", ["4"] = "4311-0", ["8"] = "3000-0", ["9"] = "more",
        },
        ["0100-0"] = new() { ["F1"] = "dist", ["F2"] = "1200-0", ["F3"] = "2100-0", ["F4"] = "5001-0", ["F5"] = "1300-0", ["F6"] = "4311-0", ["F8"] = "home" },
        ["1200-0"] = new() { ["F4"] = "preset", ["F5"] = "dist", ["F6"] = "way", ["F8"] = "home" },
        ["1200-1"] = new() { ["F4"] = "back", ["F7"] = "savepreset", ["F8"] = "1200-0" },
        ["2000-0"] = new() { ["F3"] = "2000-1", ["F8"] = "home" },
        ["2000-1"] = new() { ["F4"] = "auto", ["F6"] = "indy", ["F7"] = "savebrake", ["F8"] = "2000-0" },
        ["2100-0"] = new() { ["F3"] = "eotid", ["F5"] = "comm", ["F6"] = "2100-2", ["F7"] = "arm", ["F8"] = "home" },
        ["2100-1"] = new() { ["F2"] = "back", ["F7"] = "saveeot", ["F8"] = "2100-0" },
        ["2100-2"] = new() { ["F7"] = "disarm", ["F8"] = "2100-0" },
        ["5001-0"] = new() { ["F1"] = "down", ["F2"] = "up", ["F3"] = "clear", ["F8"] = "home" },
        ["1300-0"] = new() { ["F5"] = "1320-0", ["F8"] = "home" },
        ["1320-0"] = new() { ["F1"] = "slowoff", ["F4"] = "slower", ["F5"] = "current", ["F6"] = "faster", ["F8"] = "home" },
        ["1000-0"] = new() { ["F1"] = "dbout", ["F8"] = "home", ["7"] = "selfload", ["9"] = "1010-0" },
        ["1010-0"] = new()
        {
            ["F1"] = "ssco1", ["F2"] = "ssco2", ["F3"] = "ssco3", ["F4"] = "ssco4", ["F5"] = "ssco5", ["F6"] = "ssco6", ["F8"] = "home",
            ["2"] = "tmco1", ["3"] = "tmco2", ["4"] = "tmco3", ["5"] = "tmco4", ["6"] = "tmco5", ["7"] = "tmco6", ["9"] = "1000-0",
        },
        ["3000-0"] = new() { ["F1"] = "gauges-", ["F2"] = "gauges+", ["F3"] = "off", ["F5"] = "dim", ["F6"] = "bright", ["F8"] = "home" },
        ["4311-0"] = new() { ["F8"] = "home" },
        ["2301-0"] = new() { ["F8"] = "home" },
    };

    /// Run8's pages in the order More Menu steps through them, from the main page.
    private static readonly int[] More = [1, 3, 2, 5, 4, 0];

    /// A key of a desk screen's pressed (screen 1 or 2; key Menu, F1 to F8, Help, 0 to 9), for the engine it's on.
    public void Press(int screen, string key, bool evo, DistanceCounter counter)
    {
        var ifd = _ifds[Math.Clamp(screen - 1, 0, 1)];
        if (ifd.Off)
        {
            ifd.Off = false;
            return;
        }

        if (key == "Menu")
        {
            (ifd.Run8, ifd.Page, ifd.Entry) = (0, "0000-0", "");
            return;
        }

        if (ifd.Page is "1200-1" or "2100-1" && key.Length == 1 && char.IsDigit(key[0]))
        {
            if (ifd.Entry.Length < (ifd.Page == "1200-1" ? 6 : 5))
                ifd.Entry += key;
            return;
        }

        var page = ifd.Page == "0000-0" ? evo ? "0000-0-evo" : "0000-0-sdis" : ifd.Page;
        if (!Keys.TryGetValue(page, out var keys) || !keys.TryGetValue(key, out var does))
            return;
        if (ifd.Run8 != 0 && does != "more")
            ifd.Run8 = 0;
        if (char.IsDigit(does[0]))
        {
            (ifd.Page, ifd.Entry) = (does, "");
            return;
        }

        switch (does)
        {
            case "home":
                (ifd.Run8, ifd.Page) = (0, "0000-0");
                break;
            case "more":
                ifd.Run8 = More[(Array.IndexOf(More, ifd.Run8) + 1) % More.Length];
                break;
            case "dist":
                counter.Press();
                break;
            case "way" when !counter.Running:
                counter.Switch();
                break;
            case "preset" when counter.Down && !counter.Running:
                (ifd.Page, ifd.Entry) = ("1200-1", "");
                break;
            case "back":
                ifd.Entry = ifd.Entry.Length > 0 ? ifd.Entry[..^1] : "";
                break;
            case "savepreset":
                counter.PresetFeet = ifd.Entry.Length > 0 ? double.Parse(ifd.Entry, C) : null;
                (ifd.Page, ifd.Entry) = ("1200-0", "");
                break;
            case "auto":
                _autoNew = _autoNew == "Cut In" ? "Cut Out" : "Cut In";
                break;
            case "indy":
                _indyNew = _indyNew == "Lead" ? "Trail" : "Lead";
                break;
            case "savebrake":
                (_auto, _indy, ifd.Page) = (_autoNew, _indyNew, "2000-0");
                break;
            case "eotid" when _arm != EotArm.Armed && _arm != EotArm.Arming:
                (ifd.Page, ifd.Entry) = ("2100-1", "");
                break;
            case "saveeot":
                if (ifd.Entry.Length > 0)
                    (_eotId, _arm) = (ifd.Entry.PadLeft(5, '0'), EotArm.ArmNow);
                (ifd.Page, ifd.Entry) = ("2100-0", "");
                break;
            case "comm" when _comm != "Running":
                (_comm, _commLeft) = ("Running", 3.0);
                break;
            case "arm" when _arm == EotArm.ArmNow:
                (_arm, _armLeft) = (EotArm.Arming, 4.0);
                break;
            case "disarm":
                (_arm, ifd.Page) = (EotArm.ArmNow, "2100-0");
                Note("EOT Disarmed");
                break;
            case "down":
                _logTop = Math.Min(_logTop + 1, Math.Max(_log.Count - 9, 0));
                break;
            case "up":
                _logTop = Math.Max(_logTop - 1, 0);
                break;
            case "clear":
                _log.Clear();
                _logTop = 0;
                break;
            case "slowoff":
                (_slow, ifd.Page) = (false, "1300-0");
                break;
            case "slower":
                (_slow, _target) = (true, MathF.Max(_target - 0.5f, 0f));
                break;
            case "faster":
                (_slow, _target) = (true, MathF.Min(_target + 0.5f, 25f));
                break;
            case "current":
                (_slow, _target) = (true, _speed);
                break;
            case "dbout":
                _dbOut = !_dbOut;
                break;
            case "selfload":
                _selfLoad = !_selfLoad;
                break;
            case ['s', 's', 'c', 'o', var n]:
                _ssco[n - '1'] = !_ssco[n - '1'];
                break;
            case ['t', 'm', 'c', 'o', var n]:
                _tmco[n - '1'] = !_tmco[n - '1'];
                break;
            case "gauges-" or "gauges+":
                string[] all = ["This", "Other", "Both"];
                ifd.Gauges = all[(Array.IndexOf(all, ifd.Gauges) + (does == "gauges+" ? 1 : 2)) % 3];
                break;
            case "off":
                ifd.Off = true;
                break;
            case "dim":
                ifd.Bright = MathF.Max(ifd.Bright - 0.1f, 0.2f);
                break;
            case "bright":
                ifd.Bright = MathF.Min(ifd.Bright + 0.1f, 1f);
                break;
        }
    }

    private void Note(string message)
    {
        _log.Insert(0, $"{DateTime.Now:HH:mm} {message}");
        if (_log.Count > 50)
            _log.RemoveAt(_log.Count - 1);
    }

    // ---- drawing ----------------------------------------------------------------------------------------------------------------

    private float _speed;

    /// Draws the screens of an engine (a train's car: its readings, CabReadings') onto the cab's live screens; seconds since they were
    /// last drawn; the distance counter; the speed limit where the train is (mph; none, not known).
    public void Draw(VehicleMeshes meshes, Train train, int car, float[]? readings, double dt, DistanceCounter counter, double? limit)
    {
        var engine = train.Cars[car];
        if (engine.Def.Screens is not { } files)
            return;
        var key = train.Id * (long)TrainPoses.KeysPerTrain + car;
        if (key != _engine)
            Begin(key, train);
        Tick(dt, train);
        _speed = (float)(Math.Abs(train.Speed) * Mph);
        var values = Values(train, car, readings, counter, limit);
        if (files.IfdOf(engine.RoadNumber) is { } ifdFile && XamlLayout.Load(ifdFile) is { } ifd)
        {
            var evo = Path.GetFileNameWithoutExtension(ifdFile).Contains("Evo", StringComparison.OrdinalIgnoreCase);
            for (var k = 0; k < 2; k++)
            {
                var d = (k == 0 ? meshes.Ifd1 : meshes.Ifd2).Draw();
                var screen = _ifds[k];
                if (screen.Off)
                {
                    d.AddRectFilled(new float2(0f, 0f), new float2(IfdPixels.X, IfdPixels.Y), Rgba.Black, 0f, ImDrawFlags.None);
                    continue;
                }

                _drawer.Draw(d, ifd, name => Screen(name, screen, evo, values), new float2(IfdPixels.X, IfdPixels.Y));
                if (screen.Bright < 1f)
                    d.AddRectFilled(new float2(0f, 0f), new float2(IfdPixels.X, IfdPixels.Y), Rgba.Black.WithAlpha(1f - screen.Bright), 0f, ImDrawFlags.None);
            }
        }

        if (files.Speedo is { } speedoFile && XamlLayout.Load(speedoFile) is { } speedo)
        {
            var d = meshes.Speedo.Draw();
            var size = new float2(SpeedoPixels.X, SpeedoPixels.Y);
            if (files.SpeedoFace is { } face)
                _drawer.Picture(d, face, size);
            _drawer.Draw(d, speedo, name => values.TryGetValue(name, out var v) ? v : null, size);
        }
    }

    /// A screen's values: its own page's, then the engine's.
    private string? Screen(string name, Ifd ifd, bool evo, Dictionary<string, string> values) => name switch
    {
        "nm.Page" => ifd.Run8 == 0 ? ifd.Page : "",
        "nm.Code" => ifd.Page.Replace("-evo", "", StringComparison.Ordinal),
        "nm.Entry" or "nm.EotNew" => ifd.Entry,
        "nm.Gauges" => ifd.Gauges,
        "StandardUpperDisplay" => ifd.Run8 != 4 ? "Visible" : "Hidden",
        "StandardLowerScreen" => "Visible",
        "LocomotiveMonitorL3" => ifd.Run8 == 4 ? "Visible" : "Hidden",
        "MidScreenPage00" => ifd.Run8 == 0 ? "Visible" : "Hidden",
        "MidScreenPage01" => ifd.Run8 == 1 ? "Visible" : "Hidden",
        "MidScreenPage02" => ifd.Run8 == 3 ? "Visible" : "Hidden",
        "MidScreenPage03" => ifd.Run8 == 2 ? "Visible" : "Hidden",
        "MidScreenPage04" => ifd.Run8 == 5 ? "Visible" : "Hidden",
        "PageNumber" => ifd.Run8 == 4 ? "L 3" : "L 1",
        "PageSubNumber" => ifd.Run8 switch { 1 => "0000-1", 2 => "2301-0", 3 => "4000-1", 4 => "4700-0", 5 => "1010-0", _ => "0000-0" },
        "Button_Main" => Lit(ifd, "0100-0"),
        "Button_Train" => Lit(ifd, "2000-0", "2000-1"),
        "Button_DPU" => Lit(ifd, "2301-0"),
        "Button_EngMon" => Lit(ifd, "0000-0-evo"),
        "Button_SysStatus" => Lit(ifd, "3000-0"),
        "Button_TractionMotors" => Lit(ifd, "1000-0", "1010-0"),
        _ => values.TryGetValue(name, out var v) ? v : null,
    };

    private static string Lit(Ifd ifd, params string[] pages) => ifd.Run8 == 0 && pages.Contains(ifd.Page) ? "Gray" : "Black";

    /// Another engine ridden in: its screens on their main pages, what they keep its own.
    private void Begin(long key, Train train)
    {
        _engine = key;
        foreach (var ifd in _ifds)
            (ifd.Run8, ifd.Page, ifd.Entry, ifd.Off) = (0, "0000-0", "", false);
        _eotId = ((train.Id * 7919 + 4127) % 100000).ToString("00000", C);
        (_arm, _comm, _auto, _indy, _autoNew, _indyNew, _slow, _dbOut, _selfLoad) = (train.HasEot ? EotArm.Armed : EotArm.ArmNow, "", "Cut In", "Lead", "Cut In", "Lead", false, false, false);
        Array.Clear(_ssco);
        Array.Clear(_tmco);
        _log.Clear();
        _logTop = 0;
    }

    /// The EOT's arming and comm test going on.
    private void Tick(double dt, Train train)
    {
        if (_arm == EotArm.Arming && (_armLeft -= dt) <= 0.0)
        {
            _arm = train.HasEot ? EotArm.Armed : EotArm.ArmNow;
            Note(train.HasEot ? "EOT Armed" : "EOT Arming Failed");
        }

        if (_comm == "Running" && (_commLeft -= dt) <= 0.0)
        {
            _comm = train.HasEot ? "Passed" : "Failed";
            Note("EOT Comm Test " + _comm);
        }
    }

    // ---- values -----------------------------------------------------------------------------------------------------------------

    private static string I(double v) => double.IsFinite(v) ? Math.Round(v).ToString("0", C) : "0";

    private static string F(double v) => (double.IsFinite(v) ? v : 0.0).ToString("0.0", C);

    private static string Shown(bool on) => on ? "Visible" : "Hidden";

    private static double Reading(float[]? readings, Sim.Reading r) => readings is not null && float.IsFinite(readings[(int)r]) ? readings[(int)r] : 0.0;

    /// The engine's values, by the layouts' names (Run8's GE screen's, the pack's nm.*, a named element's @Name).
    private Dictionary<string, string> Values(Train train, int index, float[]? readings, DistanceCounter counter, double? limit)
    {
        var v = new Dictionary<string, string>(StringComparer.Ordinal);
        var car = train.Cars[index];
        var s = car.Systems;
        var c = train.Controls;
        var lead = index == train.LeadUnit;
        var dynamic = c.Dynamic > 0.0;
        var speed = Math.Abs(train.Speed) * Mph;
        var accel = Reading(readings, Sim.Reading.AccelMphMin);
        var engines = train.Cars.Where(e => e.Systems is not null).ToList();
        var trailing = train.Cars.Where(e => !e.IsLocomotive).ToList();
        var tons = trailing.Sum(e => e.Mass) * Tons;
        var feed = 90.0;

        // (The upper display: air, speed, the throttle, the ammeter.)
        v["ER_PSI"] = I(car.Equalizing);
        v["BP_PSI"] = I(car.BrakePipe);
        v["BC_PSI"] = I(car.Cylinder);
        v["MR_PSI"] = I(car.MainReservoir);
        v["BC_PSIColor"] = speed > 10.0 && car.Cylinder > 3.0 ? "Yellow" : "White";
        v["MR_PSIColor"] = car.MainReservoir > feed + 15.0 ? "White" : "Red";
        v["ERGraphPSI"] = F(Math.Clamp(car.Equalizing - 40.0, 0.0, 120.0) * 3.375);
        v["BPGraphPSI"] = F(Math.Clamp(car.BrakePipe - 40.0, 0.0, 120.0) * 3.375);
        v["FVBugX"] = F(2.0 + 272.0 * Math.Clamp((feed - 40.0) / 80.0, 0.0, 1.0));
        v["CFM"] = I(Math.Clamp(train.Air.Flow, 0.0, 200.0));
        v["nm.Rear"] = train.HasEot ? I(train.Cars[^1].BrakePipe) : "";
        v["Rear_PSI"] = train.HasEot ? I(train.Cars[^1].BrakePipe) : "***";
        v["SpeedMPHReadout"] = speed >= 100.0 ? I(speed) : F(speed);
        v["nm.Speed"] = F(speed);
        v["Accelerometer"] = F(Math.Clamp(accel, -99.0, 99.0));
        v["AccMphMin"] = F(Math.Round(accel));
        var amps = car.Amps;
        v["Amps"] = I(amps);
        v["AmmeterWidth"] = I(amps / 9.0);
        v["AmmeterDBModeRotation"] = dynamic ? "180" : "0";
        v["AmmeterGraphColor"] = dynamic ? "Yellow" : "LimeGreen";
        var effort = Math.Abs(car.Effort) / 4448.2216;
        v["nm.Effort"] = I(effort);
        v["nm.EffortBug"] = F(Math.Clamp(effort, 0.0, 200.0) * 1.24);
        v["nm.SpeedTurn"] = F(Math.Clamp(speed, 0.0, 80.0) * 3.65 - 146.0);
        var way = c.Reverser * car.Facing * train.LeadFacing;
        v["Reverser"] = !lead ? "MU" : way > 0 ? "Fwd" : way < 0 ? "Rev" : "N";
        (v["ThrottleNotch"], v["ThrottleNotchColor"]) = dynamic
            ? car.DynamicSetup < car.Def.Motors.DynamicSetup ? ("Set", "Yellow") : ("B" + Math.Round(c.Dynamic * TrainControls.Notches).ToString(C), "Yellow")
            : c.Notch == 0 ? ("Idle", "LimeGreen") : ("N" + c.Notch.ToString(C), "LimeGreen");
        var digits = new string([.. car.RoadNumber.Where(char.IsAsciiDigit)]);
        v["RoadNumber"] = digits;
        v["@NM_RoadMark"] = car.Livery.Mark;
        v["FuelGallons"] = I(Math.Round((s?.Fuel ?? 0.0) * Gallons / 10.0) * 10.0);
        v["FuelQtyGraph"] = I((s?.Fuel ?? 0.0) * Gallons * 0.0318);

        // (The lamps.)
        v["PCSOpen"] = Shown(train.Air.PowerCutOff);
        v["Sander"] = Shown(s?.Sanding == true);
        v["WheelSlip"] = Shown(s?.Slipping == true);
        v["HandBrake"] = Shown(train.Cars.Any(e => e.Handbrake));
        v["Alerter"] = Shown(Reading(readings, Sim.Reading.Alerter) > 0.5);
        v["Penalty"] = Shown(c.Emergency && lead);
        v["UnitAlarm"] = Shown(s?.Faults is { } faults && faults != default);
        v["Horn"] = Shown(c.Horn);
        v["Bell"] = Shown(c.Bell);
        v["EOTError"] = Shown(!train.HasEot);
        v["EOTMove"] = Shown(Reading(readings, Sim.Reading.EotMoving) > 0.5);
        v["WarningLine1"] = train.Air.PowerCutOff ? "PCS Open: Brake Pipe Reduced" : "";
        v["IndyBrakeState"] = _indy;
        v["TrainBrakeState"] = "FRT";

        // (Train information.)
        v["TrainSymbol"] = train.Symbol.Length > 0 ? train.Symbol : "None";
        v["LengthFt"] = I(Train.LengthOf(train.Cars) * Feet);
        v["TotalTons"] = I(tons);
        v["TOB"] = I(trailing.Count > 0 ? tons / trailing.Count : 0.0);
        v["HPT"] = (tons > 0.0 ? engines.Sum(e => e.Def.Power) / 745.7 / tons : 0.0).ToString("0.0", C);
        v["MphLimit"] = limit is { } mph ? I(mph) : I(car.Def.MaxSpeed * 0.6213712);
        v["TotalUnits"] = engines.Count.ToString(C);
        v["Loads"] = trailing.Count(e => e.Def.Loads && e.Lading > 0.5).ToString(C);
        v["Mtys"] = trailing.Count(e => !(e.Def.Loads && e.Lading > 0.5)).ToString(C);
        v["TotalAxles"] = train.Cars.Sum(e => e.Def.Axles).ToString(C);
        v["DBAxles"] = engines.Sum(e => e.Def.Axles).ToString(C);
        v["EOTID"] = train.HasEot ? _eotId : "None";

        // (Engine status and the locomotive monitor.)
        var state = s?.State ?? EngineState.Stopped;
        (v["EngineStatus"], v["EngineStatusColor"]) = state switch
        {
            EngineState.Running => (s!.MakesPower ? "Ready -- Power" : "Ready -- NP", "LimeGreen"),
            EngineState.Priming or EngineState.Cranking => ("Engine Start..", "Yellow"),
            _ => ("Engine Off", "Red"),
        };
        var rpm = s?.Rpm ?? 0.0;
        double Fahrenheit(double celsius) => celsius * 9.0 / 5.0 + 32.0;
        v["EngineRPM"] = I(rpm);
        v["TachometerWidth"] = I(Math.Clamp(rpm, 0.0, 1050.0) / 6.0);
        v["CompressorRPMWidth"] = I(Math.Clamp(Reading(readings, Sim.Reading.CompressorRpm), 0.0, 1050.0) / 6.0);
        v["EngineTempF"] = v["WaterTempF"] = I(Fahrenheit(s?.Water ?? Train.Ambient));
        v["OilTempF"] = I(Fahrenheit(s?.Oil ?? Train.Ambient));
        v["ManifoldTempF"] = I(Fahrenheit(s?.Manifold ?? Train.Ambient));
        v["TMTempF"] = I(Fahrenheit(car.MotorTemperature));
        v["OilPSI"] = I(s?.OilPressure ?? 0.0);
        v["WaterPSI"] = I(s?.WaterPressure ?? 0.0);
        v["FuelPSI"] = I(s?.FuelPressure ?? 0.0);
        var hp = Math.Abs(car.Effort * train.Speed) / 745.7;
        v["NetHP"] = I(dynamic ? 0.0 : hp);
        v["GrossHP"] = I(dynamic ? 0.0 : hp / 0.92 + (state == EngineState.Running ? 150.0 : 0.0));
        v["AltAmps"] = I(car.MainAmps);
        v["MainAltVolts"] = I(car.MainVolts);
        v["Fan1"] = s is { FansOn: > 0 } ? "On" : "Off";
        v["Fan2"] = s is { FansOn: > 1 } ? "On" : "Off";
        v["TMFan"] = state == EngineState.Running ? "On" : "Off";

        // (Traction motors.)
        for (var k = 1; k <= 6; k++)
        {
            var cut = _tmco[k - 1] || car.MotorCutOut;
            v["TM" + k] = cut ? "Cut Out" : "Normal";
            v["TMStatusColor" + k] = cut ? "Yellow" : "LimeGreen";
            v["TMTemp" + k] = I(Fahrenheit(car.MotorTemperature + (k - 3.5) * 0.6));
            v["nm.Ssco" + k] = _ssco[k - 1] ? "Out" : "In";
            v["nm.Tmco" + k] = _tmco[k - 1] ? "Out" : "In";
        }

        // (The distance counter.)
        var counted = counter.FeetFor(train);
        v["nm.Dist"] = double.IsFinite(counted) ? I(counted) : "0";
        v["DistanceCounter"] = counter.Running ? v["nm.Dist"] : "Off";
        v["nm.DistKey"] = counter.Running ? "Reset Counter" : "Start Counter";
        v["nm.DistDown"] = counter.Down ? "1" : "0";
        v["nm.DistRun"] = counter.Running ? "1" : "0";
        v["nm.Preset"] = I(counter.PresetFeet ?? Train.LengthOf(train.Cars) * Feet);

        // (The EOT.)
        var armed = train.HasEot && _arm == EotArm.Armed;
        v["nm.EotId"] = _eotId;
        for (var k = 0; k < 5; k++)
            v["nm.EotId" + (k + 1)] = _eotId[k].ToString();
        v["nm.Battery"] = train.HasEot ? ((train.Id * 13 + 7) % 40 + 5).ToString(C) : "0";
        v["nm.Comm"] = _comm;
        v["nm.ArmState"] = !train.HasEot ? "" : _arm.ToString();
        v["nm.Arm"] = !train.HasEot ? "No EOT" : _arm switch { EotArm.Armed => "Armed", EotArm.Arming => "Arming", _ => "Not Armed" };
        v["nm.Em"] = armed ? "Enabled" : "Disabled";
        v["nm.Marker"] = train.HasEot ? "On" : "Off";
        v["nm.EotError"] = train.HasEot && !armed ? "1" : "0";
        v["nm.EotMove"] = Reading(readings, Sim.Reading.EotMoving) > 0.5 ? "1" : "0";

        // (Air brake setup.)
        var trail = !lead;
        v["nm.Auto"] = trail ? "Cut Out" : _auto;
        v["nm.Indy"] = trail ? "Trail" : _indy;
        v["nm.AutoNew"] = _autoNew;
        v["nm.IndyNew"] = _indyNew;
        v["nm.AutoKey"] = _autoNew == "Cut In" ? "Auto Cut Out" : "Auto Cut In";
        v["nm.IndyKey"] = _indyNew == "Lead" ? "Indy Trail" : "Indy Lead";

        // (Messages, speed control, auto start and stop.)
        v["nm.Msg"] = armed || !train.HasEot ? "" : "EOT Not Armed";
        v["nm.MsgYellow"] = v["nm.Msg"].Length > 0 ? "1" : "0";
        for (var k = 0; k < 9; k++)
            v["nm.Log" + k] = _logTop + k < _log.Count ? _log[_logTop + k] : "";
        v["nm.AessRev"] = c.Reverser == 0 ? "1" : "0";
        v["nm.AessThr"] = c.Notch == 0 && !dynamic ? "1" : "0";
        v["nm.AessBrk"] = car.Cylinder > 10.0 ? "1" : "0";
        v["nm.AessStill"] = speed < 0.1 ? "1" : "0";
        v["nm.Full"] = "0";

        // (Distributed power: the lead, then each remote.)
        Dp(v, train);

        // (The LED speedometer.)
        var counterFeet = Reading(readings, Sim.Reading.DistanceFeet);
        v["@SpeedoSpeed"] = I(speed);
        v["@SpeedoDistance"] = I(counterFeet);
        var lit = Math.Min((int)Math.Ceiling(Math.Round(speed) / 2.0), 40);
        var dial = 685.0;
        v["SpeedLEDFives"] = string.Join(' ', Enumerable.Range(1, lit).Select(i => (dial * i / 40.0).ToString("0.###", C)));
        v["SpeedLEDOnes"] = "";
        return v;
    }

    private static void Dp(Dictionary<string, string> v, Train train)
    {
        var dp = train.Dp;
        var remotes = dp.Remotes;
        v["nm.DPState"] = dp.Lead is null ? "None" : remotes.Count == 0 ? "NoRemotes" : "Ok";
        v["nm.DPCommLost"] = remotes.Any(r => r.CommLost) ? "1" : "0";
        v["nm.DPFence"] = "";
        v["nm.DPMoveLock"] = "0";
        (v["nm.DPBackState"], v["nm.DPConfirm"], v["nm.DPTrainCheck"], v["nm.DPMore"], v["nm.DPLess"], v["nm.DPAsk"]) = ("", "", "0", "", "", "");
        (v["nm.DPKeyTrac"], v["nm.DPKeyIdle"], v["nm.DPKeyBrake"]) = ("0", "0", "0");
        v["FenceX"] = "-20";
        v["DPUThrottle"] = remotes.Count > 0 ? Notch(remotes[0].Applied.Notch, remotes[0].Applied.Dynamic) : "";
        var units = new List<(int Car, string Mode, DistributedPower.Remote? Remote)>();
        if (dp.Lead is { } lead)
            units.Add((lead.Head, "Lead", null));
        foreach (var r in remotes)
            units.Add((r.Group.Head, dp.Mode == DpMode.Synchronous ? "Sync" : "Indep", r));
        for (var k = 0; k < 7; k++)
        {
            var p = "nm.DP" + k;
            if (k >= units.Count || units[k].Car < 0 || units[k].Car >= train.Cars.Count)
            {
                v[p + "On"] = "0";
                foreach (var f in new[] { "Id", "Thr", "Load", "Bp", "Flow", "Mode", "Remote", "Er", "Bc", "Mr", "Lost", "Sel", "LoadCol" })
                    v[p + f] = "";
                continue;
            }

            var (index, mode, remote) = units[k];
            var car = train.Cars[index];
            var applied = remote?.Applied;
            var c = train.Controls;
            var (notch, dynamic) = applied is { } a ? (a.Notch, a.Dynamic) : (c.Notch, c.Dynamic);
            v[p + "On"] = "1";
            v[p + "Id"] = new string([.. car.RoadNumber.Where(char.IsAsciiDigit)]);
            v[p + "Thr"] = Notch(notch, dynamic);
            v[p + "Load"] = I(Math.Abs(car.Effort) / 4448.2216 / 1000.0 * 10.0);
            v[p + "LoadCol"] = dynamic > 0.0 ? "Y" : notch > 0 ? "G" : "W";
            v[p + "Bp"] = I(car.BrakePipe);
            v[p + "Flow"] = I(remote is null ? Math.Clamp(train.Air.Flow, 0.0, 200.0) : 0.0);
            v[p + "Mode"] = mode;
            v[p + "Remote"] = remote is null ? "Lead" : remote.Link == DpLink.Linked ? "Linked" : remote.Link.ToString();
            v[p + "Er"] = I(car.Equalizing);
            v[p + "Bc"] = I(car.Cylinder);
            v[p + "Mr"] = I(car.MainReservoir);
            v[p + "Lost"] = remote?.CommLost == true ? "1" : "0";
            v[p + "Sel"] = "0";
        }
    }

    private static string Notch(int notch, double dynamic) =>
        dynamic > 0.0 ? "DB" + Math.Round(dynamic * TrainControls.Notches).ToString(C) : notch > 0 ? "N" + notch.ToString(C) : "Idle";

    public void Dispose() => _drawer.Dispose();
}
