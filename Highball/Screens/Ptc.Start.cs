using Highball.Sim;
using Highball.World;

namespace Highball.Screens;

/// What the PTC's screen shows: the map, its second page of keys over it, the consist as it was accepted; the steps of starting it up,
/// in their order; and what it asks of its own, or of a key pressed.
public enum PtcPage
{
    Map, Menu, Consist, Directives,
    Erase, Railroads, WaitConfiguration, Terms, Logon, EmployeeId, Pin, WaitVerification, Clearance, TrainId, Accept, Modify, Number, Locos, Loco,
    DepartBegin, DepartTest, DepartHeard, Track, TrackConfirm, Direction,
    RestrictOn, RestrictOff, CutOutAsk, Degraded, Switch, Reverse, ReverseConfirm, Directive, Zone, ZoneConfirm, Sharing, Sync, Permit,
}

/// An engine in the consist as the crew have it: its mark and number, its place, whether it's running, and which way it faces (unknown
/// till it's given: only the lead's is).
public sealed class PtcLoco(string name, int position)
{
    public string Name { get; } = name;
    public int Position { get; set; } = position;
    public bool Running { get; set; } = true;
    public string Orientation { get; set; } = "UNKNOWN";
}

/// The consist as the crew have it: read from the train (Of), then whatever they make of it. What the PTC goes by is this, right or wrong.
public sealed class PtcConsist
{
    public string Type { get; set; } = "FREIGHT";
    public List<PtcLoco> Locos { get; private set; } = [];
    public string Dp { get; private init; } = "(NO DP)";

    /// The cars' weight (short tons), the cars with brakes that work, the cars' axles, the train's length (feet), its loaded and empty
    /// cars, and the fastest it may go (mph: 0, none).
    public int Tons { get; set; }
    public int Brakes { get; set; }
    public int Axles { get; set; }
    public int Length { get; set; }
    public int Loaded { get; set; }
    public int Empty { get; set; }
    public int Speed { get; set; }

    public int Cars => Loaded + Empty;

    /// The same again, changed apart from this one.
    public PtcConsist Copy()
    {
        var copy = (PtcConsist)MemberwiseClone();
        copy.Locos = [.. Locos.Select(l => new PtcLoco(l.Name, l.Position) { Running = l.Running, Orientation = l.Orientation })];
        return copy;
    }
    public bool OrientationKnown => Locos.Count > 0 && Locos[0].Orientation != "UNKNOWN";
    public bool TonsRight => Cars == 0 || Tons > 0;
    public bool BrakesRight => Cars == 0 ? Brakes == 0 : Brakes > 0 && Brakes <= Cars;
    public bool AxlesRight => Cars == 0 ? Axles == 0 : Axles >= Cars * 2;
    public bool LengthRight => Length > 0;

    /// Whether it can be accepted: nothing missing, nothing that can't be.
    public bool Right => OrientationKnown && TonsRight && BrakesRight && AxlesRight && LengthRight;

    public static PtcConsist Of(Train train)
    {
        const double tons = 907.18474, feet = 0.3048;
        var cars = train.Cars.Where(c => !c.IsLocomotive).ToList();
        var loaded = cars.Count(c => c.Def.Loads && c.Lading >= 0.5);
        var remotes = train.Dp.Remotes.Where(r => r.Link == DpLink.Linked).Select(r => (r.Group.Head + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        var speeds = train.Cars.Select(c => c.Def.MaxSpeed).Where(s => s > 0.0).ToList();
        // (The engines, the lead first.)
        var engines = train.Cars.Select((c, i) => (Car: c, At: i)).Where(e => e.Car.IsLocomotive).OrderBy(e => e.At != train.LeadUnit)
            .Select((e, k) => new PtcLoco(Ptc.NameOf(e.Car), k + 1)).ToList();
        return new PtcConsist
        {
            Locos = engines,
            Dp = remotes.Count > 0 ? $"(DP: {string.Join(", ", remotes)})" : "(NO DP)",
            Tons = (int)Math.Round(cars.Sum(c => c.Mass) / tons),
            Brakes = cars.Count,
            Axles = cars.Sum(c => c.Def.Axles),
            Length = (int)Math.Round(Train.LengthOf(train.Cars) / feet),
            Loaded = loaded,
            Empty = cars.Count - loaded,
            Speed = speeds.Count > 0 ? (int)Math.Round(speeds.Min() * RailWerkz.Core.Settings.Units.MphPerMetrePerSecond) : 0,
        };
    }
}

/// An engine's last departure test: when, where, who by, and whether it passed.
public sealed record DepartureTest(DateTime At, double Latitude, double Longitude, string Location, string Employee, bool Passed);

/// Its starting up: the steps its crew take it through with its eight keys, from cut out to enforcing (PtcPage), and its keys.
public sealed partial class Ptc
{
    public PtcState State { get; private set; } = PtcState.CutOut;

    public PtcPage Page { get; private set; }

    /// How long its start-up test takes once its engine's control power's on, and it takes over a request of the office (seconds).
    private const double SelfTestSeconds = 6.0, WaitSeconds = 4.0;

    /// The least brake pipe a departure test's begun at, how far its brake application has to take it down (psi), and how long it's
    /// given to (seconds); how long a test that's passed is good for (hours).
    public const double LeastPipe = 80.0;
    private const double PipeDrop = 15.0, TestSeconds = 60.0, TestGoodFor = 96.0;

    /// The fastest the track the train's on can be picked at (mph), and how far it rolls before its way along the track's plain (metres:
    /// 40 feet).
    private const double PickMph = 19.0, RollsFor = 12.2;

    private Train? _train;
    private Railway? _railway;
    private double _v, _wait, _rolled;

    /// The engine it's on (NameOf, and its kind), and the symbol its train had.
    private string _engine = "", _symbol = "";

    /// Each engine's last departure test.
    private readonly Dictionary<string, DepartureTest> _tests = [];

    /// The consist as the crew have it.
    public PtcConsist? Consist { get; private set; }

    /// Whether it's been told which track it's on (its map's shown).
    public bool Located { get; private set; }

    /// The list on its page and the row picked out; what's typed, and which of it is next.
    public List<string> Rows { get; private set; } = [];
    public int Row { get; private set; }
    public int[] Digits { get; private set; } = [];
    public int Digit { get; private set; }

    /// The railroads picked, the one logged on to, its crew's employee ID, the train's ID, and the track picked.
    private readonly HashSet<string> _picked = [];
    public string Railroad { get; private set; } = "";
    public string Employee { get; private set; } = "";
    public string TrainName { get; private set; } = "";
    public string TrackPicked { get; private set; } = "";

    /// Whether the track picked isn't the one it's on, and whether the way given isn't the way it faces: found out once it's rolled
    /// RollsFor, and asked again (the way then not told by its rolling).
    private bool _wrongTrack, _wrongWay, _mustSay;

    /// The track it's taken to be on (its kind: what was picked, till that's found out).
    public string? OnTrack => _wrongTrack ? TrackPicked.Split('\t')[0] : Last?.Track;

    /// The consist's engines as they were when their list was opened.
    private List<PtcLoco> _locosWere = [];

    /// What a number being typed into the consist is for (its fields, one after another).
    private readonly Queue<string> _asking = [];
    public string Asking => _asking.Count > 0 ? _asking.Peek() : "";

    /// The engine being changed (its list's row), as it'll be.
    public PtcLoco? Changing { get; private set; }

    /// A departure test under way: the brake pipe it began at, how long it's been going, and whether the pipe's come down.
    public double PipeAtFirst { get; private set; }
    private double _testing;
    public double Pipe => _train is { LeadUnit: >= 0 } train ? train.Cars[train.LeadUnit].BrakePipe : 0.0;

    /// Whether it's holding the brakes on: its penalty, or its departure test's application.
    public bool Holding => Penalty || Page == PtcPage.DepartTest;

    /// Whether its alert's to be sounded (once: taken as it's asked).
    private bool _alert;

    public bool TakeAlert()
    {
        var was = _alert;
        _alert = false;
        return was;
    }

    /// An engine's mark and number.
    public static string NameOf(TrainCar car) => car.Livery.Mark.Length > 0 ? $"{car.Livery.Mark} {car.RoadNumber}" : car.RoadNumber;

    private static DateTime Now => SkyClock.Now is var s ? new DateTime(s.SkyYear, s.SkyMonth, s.SkyDay).AddHours(s.SkyHour) : default;

    public DepartureTest? LastTest => _tests.GetValueOrDefault(_engine);

    /// Whether it needs a departure test: none passed on its engine, or not for TestGoodFor hours.
    public bool DepartNeeded => LastTest is not { Passed: true } test || Math.Abs((Now - test.At).TotalHours) >= TestGoodFor;

    private bool Stopped => _v < Moving;

    /// The consist as it was before it was begun to be changed, once running (put back if the train's moved off); and whether restricted
    /// mode's being turned off.
    private PtcConsist? _consistWas;
    private bool _turningOff;

    /// Whether it's parked (Park On): moved, it brakes.
    public bool Parked { get; private set; }

    /// What it was told gone, and cut out.
    private void StartOver()
    {
        (State, Page, Located, Consist, Changing) = (PtcState.CutOut, PtcPage.Map, false, null, null);
        (Railroad, Employee, TrainName, TrackPicked) = ("", "", "", "");
        (_wrongTrack, _wrongWay, _mustSay) = (false, false, false);
        (_consistWas, _turningOff, Parked, _degrading) = (null, false, false, null);
        _picked.Clear();
        _asking.Clear();
        ForgetOrders();
        Quiet();
    }

    /// Cut out again if the engine it's on isn't the one it was, its train's symbol's been changed, or (not driving) someone else has it.
    private void Follow(Train? train, IReadOnlyList<Train> trains)
    {
        if (train is null || train.LeadUnit < 0)
        {
            if (_engine.Length > 0 && trains.Any(t => t.Driver != Train.NoDriver && t.LeadUnit >= 0 && KeyOf(t.Cars[t.LeadUnit]) == _engine))
                (_engine, _symbol) = ("", "");
            return;
        }

        var engine = train.Cars[train.LeadUnit];
        var powered = engine.Systems is not { } systems || systems.ControlPowered;
        if (KeyOf(engine) != _engine || train.Symbol != _symbol)
        {
            (_engine, _symbol) = (KeyOf(engine), train.Symbol);
            StartOver();
        }

        if (!powered)
        {
            StartOver();
            (State, _wait) = (PtcState.SelfTest, SelfTestSeconds);
        }
    }

    private static string KeyOf(TrainCar car) => $"{car.Def.Id}|{car.LiveryIndex}|{car.RoadNumber}";

    /// A frame of its starting up: what's waited for come, the departure test's brakes watched, the way the train rolls told.
    private void Run(double dt, Train train)
    {
        if (State == PtcState.SelfTest)
        {
            if (train.Cars[train.LeadUnit].Systems is not { ControlPowered: false } && (_wait -= dt) <= 0.0)
                State = PtcState.CutOut;
            return;
        }

        switch (Page)
        {
            case PtcPage.WaitConfiguration when (_wait -= dt) <= 0.0 && _linked:
                Page = PtcPage.Terms;
                break;
            case PtcPage.WaitVerification when (_wait -= dt) <= 0.0:
                Type(PtcPage.Clearance, 4);
                break;
            case PtcPage.DepartTest:
                _testing += dt;
                if (Pipe <= PipeAtFirst - PipeDrop)
                    (Page, _alert) = (PtcPage.DepartHeard, true);
                else if (_testing >= TestSeconds)
                    Tested(false);
                break;
            case PtcPage.Track or PtcPage.TrackConfirm when _v * Mph > PickMph:
                Page = PtcPage.Map;
                break;
            case PtcPage.Direction:
                _rolled += _v * dt;
                if (_rolled >= RollsFor && !_mustSay)
                    (State, Page, _rolled) = (PtcState.Active, PtcPage.Map, 0.0);
                break;
            case PtcPage.RestrictOn or PtcPage.RestrictOff or PtcPage.CutOutAsk when !Stopped:
                Page = PtcPage.Map;
                break;
            // (The consist's only changed standing: moved off, it's as it was.)
            case PtcPage.Accept or PtcPage.Modify or PtcPage.Number or PtcPage.Locos or PtcPage.Loco when State != PtcState.Initializing && !Stopped:
                Consist = _consistWas ?? Consist;
                (Page, _turningOff, _consistWas) = (PtcPage.Map, false, null);
                break;
        }

        // (In restricted mode it doesn't follow where the train gets to.)
        if (State == PtcState.Restricted && Located && (_rolled += _v * dt) >= RollsFor)
            Located = false;

        // (On the wrong track, or facing the wrong way: found out as it rolls.)
        if (State != PtcState.Active || !(_wrongTrack || _wrongWay))
            return;
        _rolled += _v * dt;
        if (_rolled < RollsFor)
            return;
        var then = _wrongTrack ? PtcPage.Track : PtcPage.Direction;
        (_wrongTrack, _wrongWay) = (false, false);
        Degrade(then);
    }

    /// What each of its eight keys is on the page shown (none: dark); ^ v &lt; &gt; arrows.
    public string[] Keys => State == PtcState.SelfTest || State == PtcState.Restricted && OverSpeed ? [] : Page switch
    {
        PtcPage.Map when State == PtcState.CutOut =>
            [Stopped ? "Init" : "", Stopped ? "Depart Test" : "", "", "", Consist is not null && _v * Mph <= PickMph ? "Cut In" : "", "", "", ""],
        PtcPage.Map => ["Mandatory Directives", "Consist", "", !Stopped ? "" : State == PtcState.Active ? "Restricted Mode On" : State == PtcState.Restricted ? "Restricted Mode Off" : "",
            "", "", "", "Menu 1"],
        PtcPage.Menu => [Stopped ? "Init" : "", Stopped ? "Depart Test" : "", _v * Mph <= PickMph && State != PtcState.Restricted ? "Select Location" : "",
            "", Stopped ? "Cut Out" : "", Parked ? "Park Off" : Stopped && _reverser == 0 ? "Park On" : "", Stopped ? "Crew Logoff" : "", "Main"],
        PtcPage.Consist => [Stopped ? "Modify" : "", "", "", "", "", "", "", "Main"],
        PtcPage.Directives => ["", "", "", "", "", "", "", "Main"],
        PtcPage.Erase => ["YES", "", "", "", "", "", "", "NO"],
        PtcPage.Railroads => ["Cancel", "Show All Railroads", "^", "v", "Add", "", "", _picked.Count > 0 ? "Submit" : ""],
        PtcPage.Terms => ["Accept", "", "", "", "", "", "", "Cancel"],
        PtcPage.Logon => ["Cancel", "", "^", "v", "Select", "", "", Railroad.Length > 0 ? "Submit" : ""],
        PtcPage.EmployeeId or PtcPage.Pin => ["^", "v", "<", ">", "", "", "Done", "Cancel"],
        PtcPage.Clearance => ["^", "v", "<", ">", "", "", "Submit", "Cancel"],
        PtcPage.Number => ["^", "v", "<", ">", "", "", Asking == LocoNumber && Digits.All(d => d == 0) ? "" : "Enter", "Cancel"],
        PtcPage.TrainId => ["Yes", "", "", "", "", "", "", "No"],
        PtcPage.Accept => ["Modify", "", "", "", "", State == PtcState.Initializing ? "Request New Consist" : "", "", Consist is { Right: true } ? "Accept" : ""],
        PtcPage.Modify => ["Train Type", "Locos", "Weight", "Operative Brakes", "Length", "Car/Axle Counts", "Eqp-Spd Restrict",
            State == PtcState.Initializing || _turningOff || Consist is { Right: true } ? "Accept" : ""],
        PtcPage.Locos => ["Cancel", "Enter", "", "^", "v", "Modify Loco", Consist is { Locos.Count: < 8 } ? "Add Loco" : "", ""],
        PtcPage.Loco => ["Cancel", "Enter", "", Row == 0 ? "^" : "", "^", "^", "^", "^"],
        PtcPage.DepartBegin => ["", "", "", "", Stopped && Pipe >= LeastPipe ? "Begin Test" : "", "", "", "Cancel"],
        PtcPage.DepartTest => ["", "", "", "Fail Test", "", "", "", ""],
        PtcPage.DepartHeard => ["", "", "", "Fail Test", "", "Re-run Audible Test", "", "Pass Test"],
        PtcPage.Track => ["Cancel", "", "^", "v", Rows.Count > 0 ? "Select" : "", Located ? "Select Direction" : "", "Unmapped Track", ""],
        PtcPage.TrackConfirm => ["YES", "", "", "", "", "", "", "NO"],
        PtcPage.Directive or PtcPage.Sharing or PtcPage.Permit => ["", "", "", "", "Acknowledge", "", "", ""],
        PtcPage.Sync => ["", "", "Acknowledge", "", "", "", "", ""],
        PtcPage.Reverse or PtcPage.Zone => ["", "", "", "", "Received", "", "", ""],
        PtcPage.ReverseConfirm or PtcPage.ZoneConfirm => ["", "", "", "", "Confirm", "", "", ""],
        PtcPage.Switch or PtcPage.RestrictOn or PtcPage.RestrictOff or PtcPage.CutOutAsk => ["YES", "", "", "", "", "", "", "NO"],
        PtcPage.Degraded => ["", "", _degrading > 0.0 || Stopped ? "Acknowledge" : "", "", "", "", "", ""],
        PtcPage.Direction => ["", Ways.Low, "", Ways.High, "", "Cancel", "", ""],
        _ => [],
    };

    /// What it asks over its keys (up to two lines), none, empty.
    public string Prompt => Page switch
    {
        PtcPage.Erase => "THIS WILL ERASE EXISTING TRAIN DATA.\nDO YOU WANT TO CONTINUE?",
        PtcPage.Railroads => "SELECT RAILROADS FOR INITIALIZATION",
        PtcPage.Terms => "PRESS KEY TO ACCEPT TERMS OR CANCEL",
        PtcPage.Logon => "SELECT RAILROAD FOR LOGON",
        PtcPage.TrainId => $"{TrainName} SELECTED FOR {Railroad}\nIS THIS CORRECT?",
        PtcPage.RestrictOn => "THIS WILL ONLY ALLOW TRAIN MOVEMENT AT RESTRICTED SPEED.\nDO YOU WANT TO TURN ON RESTRICTED MODE?",
        PtcPage.RestrictOff => "DO YOU WANT TO TURN OFF RESTRICTED MODE?",
        PtcPage.Switch => "VERIFY POSITION OF SWITCH IS CORRECT",
        PtcPage.Reverse or PtcPage.ReverseConfirm => "PRESS KEY WHEN YOU HAVE PERMISSION TO MAKE A REVERSE\nMOVEMENT OUTSIDE THE LIMITS OF THE BLOCK",
        PtcPage.Clearance when _refused => "CLEARANCE NUMBER NOT VALID",
        PtcPage.Directive when NewOrder is { } order => $"{KindOf(order)} {DetailOf(order)}\n{order.Limits.ToUpperInvariant()}",
        PtcPage.Zone or PtcPage.ZoneConfirm when ZoneAsked is { } zone => $"PRESS KEY WHEN YOU HAVE PERMISSION FROM\nFOREMAN {zone.Name} TO ENTER THE WORK ZONE",
        PtcPage.Sharing => $"JOINT OCCUPANCY WITH TRAIN {SharingName}",
        PtcPage.Permit => NewPermit is { Permit: PtcPermit.Restricted } ? "DISPATCHER PERMITS MOVEMENT\nAT RESTRICTED SPEED" : "DISPATCHER AUTHORIZES PTC CUT OUT",
        PtcPage.Sync => "SYNCHRONIZATION ERROR. PRESS KEY TO ACKNOWLEDGE\nTHAT THE SYSTEM WILL BE DISABLING ENFORCEMENT",
        PtcPage.CutOutAsk => "ARE YOU SURE YOU WANT TO CUT OUT?",
        PtcPage.Degraded => "PRESS KEY TO ACKNOWLEDGE DEGRADED SYSTEM STATE",
        PtcPage.Accept when _turningOff => "RESTRICTED MODE WILL NOT BE TURNED OFF UNTIL\nCONSIST DATA HAS BEEN MODIFIED OR ACCEPTED",
        PtcPage.Accept when Consist is { Right: true } => "PRESS KEY TO MODIFY OR ACCEPT CONSIST DATA\nOR REQUEST NEW CONSIST DATA",
        PtcPage.Accept => "PRESS KEY TO MODIFY CONSIST DATA\nOR REQUEST NEW CONSIST DATA",
        PtcPage.Modify => "PRESS ACCEPT KEY TO MAKE CHANGES EFFECTIVE",
        PtcPage.DepartBegin when Pipe < LeastPipe => "BRAKE PIPE MUST BE 80 PSI OR MORE\nTO BEGIN DEPARTURE TEST",
        PtcPage.DepartBegin => "BEGIN DEPARTURE TEST",
        PtcPage.DepartHeard => "PLEASE VERIFY WHETHER YOU HEARD THE AUDIBLE ALERT",
        PtcPage.Track => "SELECT CURRENT TRACK",
        PtcPage.TrackConfirm => $"YOU SELECTED {string.Join(' ', TrackPicked.Split('\t', StringSplitOptions.RemoveEmptyEntries))}.\nIS THIS CORRECT?",
        PtcPage.Direction => "WHAT TIMETABLE DIRECTION WOULD YOUR TRAIN TRAVEL\nWITH THE REVERSER IN THE FORWARD POSITION?",
        _ => "",
    };

    /// The two ways along the track the train's on: South and North, or West and East, as it mostly runs from the far end of what's
    /// read behind to the far end ahead; and whether it faces the second.
    private (string Low, string High, bool FacesHigh) Ways
    {
        get
        {
            if (_railway is not { } railway || Last is not { Ahead.Count: > 0 } look)
                return ("South", "North", true);
            var ahead = railway.Place(look.Ahead[^1].Leg, look.Ahead[^1].To).At;
            var behind = look.Behind.Count > 0 ? railway.Place(look.Behind[^1].Leg, look.Behind[^1].To).At : railway.Place(look.Ahead[0].Leg, look.Ahead[0].From).At;
            return Math.Abs(ahead.X - behind.X) > Math.Abs(ahead.Z - behind.Z) ? ("West", "East", ahead.X > behind.X) : ("South", "North", ahead.Z < behind.Z);
        }
    }

    /// One of its eight keys pressed (1 to 8), or (0) its dimmer, where the engine driven has it.
    public void Press(int key)
    {
        if (TrainId < 0 || _train is not { } train || _railway is not { } railway)
            return;
        if (key == 0)
        {
            _dim = (_dim + 1) % Dims.Length;
            return;
        }

        var keys = Keys;
        if (key > keys.Length || keys[key - 1] is not { Length: > 0 } label)
            return;
        switch (Page, label)
        {
            case (PtcPage.Railroads or PtcPage.Logon or PtcPage.Locos or PtcPage.Track, "^" or "v"):
                Row = Math.Clamp(Row + (label == "^" ? -1 : 1), 0, Math.Max(Rows.Count - 1, 0));
                return;
            case (PtcPage.EmployeeId or PtcPage.Pin or PtcPage.Clearance or PtcPage.Number, "^" or "v"):
                Digits[Digit] = (Digits[Digit] + (label == "^" ? 1 : 9)) % 10;
                return;
            case (PtcPage.EmployeeId or PtcPage.Pin or PtcPage.Clearance or PtcPage.Number, "<" or ">"):
                Digit = Math.Clamp(Digit + (label == "<" ? -1 : 1), 0, Digits.Length - 1);
                return;
            case (PtcPage.Loco, "^") when Changing is { } loco:
                Turn(loco, key - 4);
                return;

            // (The map's keys.)
            case (PtcPage.Map, "Menu 1"):
                Page = PtcPage.Menu;
                return;
            case (PtcPage.Map, "Consist"):
                Page = PtcPage.Consist;
                return;
            case (PtcPage.Map, "Mandatory Directives"):
                Page = PtcPage.Directives;
                return;
            case (PtcPage.Directive, "Acknowledge"):
                if (NewOrder is { } told)
                    _acknowledged.Add(told.Id);
                (Page, _readIn) = (PtcPage.Map, 0.0);
                return;
            case (PtcPage.Zone, "Received"):
                Page = PtcPage.ZoneConfirm;
                return;
            case (PtcPage.ZoneConfirm, "Confirm"):
                if (ZoneAsked is { } zone)
                    _permitted.Add(zone.Id);
                (Page, _readIn) = (PtcPage.Map, 0.0);
                return;
            case (PtcPage.Sharing, "Acknowledge"):
                if (NewSharing is { } other)
                    _sharingTold.Add(other);
                Page = PtcPage.Map;
                return;
            case (PtcPage.Permit, "Acknowledge"):
                _permitTold = NewPermit?.Id ?? _permitTold;
                Page = PtcPage.Map;
                return;
            case (PtcPage.Sync, "Acknowledge"):
                (State, Page, _syncing, _outOfStep) = (PtcState.Disengaged, PtcPage.Map, null, true);
                Quiet();
                return;
            case (_, "Main"):
                Page = PtcPage.Map;
                return;
            case (_, "Crew Logoff"):
                StartOver();
                return;
            case (_, "Select Location"):
                Locate(train, railway);
                return;
            case (PtcPage.Map, "Restricted Mode On"):
                Page = PtcPage.RestrictOn;
                return;
            case (PtcPage.Map, "Restricted Mode Off"):
                Page = PtcPage.RestrictOff;
                return;
            case (PtcPage.RestrictOn, "YES"):
                (State, Page, _rolled) = (PtcState.Restricted, PtcPage.Map, 0.0);
                (_wrongTrack, _wrongWay) = (false, false);
                Quiet();
                return;
            case (PtcPage.RestrictOff, "YES"):
                (Page, _turningOff) = (PtcPage.Accept, true);
                return;
            case (_, "Park On" or "Park Off"):
                (Parked, _parkedMoving, Page) = (!Parked, 0.0, PtcPage.Map);
                return;
            case (_, "Cut Out"):
                Page = PtcPage.CutOutAsk;
                return;
            case (PtcPage.CutOutAsk, "YES"):
                (State, Page, Located, Parked) = (PtcState.CutOut, PtcPage.Map, false, false);
                Quiet();
                return;
            case (PtcPage.RestrictOn or PtcPage.RestrictOff or PtcPage.CutOutAsk, "NO"):
                Page = PtcPage.Map;
                return;
            case (_, "Cut In"):
                State = PtcState.Disengaged;
                Locate(train, railway);
                return;
            case (PtcPage.Switch, "YES" or "NO"):
                if (SwitchAsked is { } asked)
                {
                    if (label == "NO")
                        _notRight = asked;
                    else if (Lined(asked) is { } set)
                        _memory.Right.Add((asked, set));
                }

                (Page, _readIn, Last) = (PtcPage.Map, 0.0, label == "NO" ? Last : Last is { } l ? l with { Stops = l.Stops.FindAll(s => s.Kind != TargetKind.Switch || s.Id != SwitchAsked) } : null);
                return;
            case (PtcPage.Reverse, "Received"):
                Page = PtcPage.ReverseConfirm;
                return;
            case (PtcPage.ReverseConfirm, "Confirm"):
                _reverseOk = Last?.Fence?.Id ?? -1;
                (Page, _readIn, Last) = (PtcPage.Map, 0.0, Last is { } back ? back with { Fence = null } : null);
                return;
            case (PtcPage.Degraded, "Acknowledge"):
                _degrading = null;
                if (_then == PtcPage.Map)
                    Page = PtcPage.Map;
                else if (_then == PtcPage.Track)
                {
                    Located = false;
                    Locate(train, railway);
                }
                else
                    (_mustSay, _rolled, Page) = (true, 0.0, PtcPage.Direction);
                return;
            case (PtcPage.Track, "Select Direction"):
                (Page, _rolled, _mustSay) = (PtcPage.Direction, 0.0, true);
                return;
            case (_, "Depart Test"):
                Page = PtcPage.DepartBegin;
                return;
            case (_, "Init"):
                Page = PtcPage.Erase;
                return;

            // (Starting up.)
            case (PtcPage.Erase, "YES"):
                StartOver();
                State = PtcState.Initializing;
                Show(PtcPage.Railroads, Near());
                return;
            case (PtcPage.Erase, "NO"):
                Page = PtcPage.Map;
                return;
            case (PtcPage.Railroads, "Show All Railroads"):
                Show(PtcPage.Railroads, [.. RuleSets.List.Select(r => r.Railroad).Distinct()]);
                return;
            case (PtcPage.Railroads, "Add") when Row < Rows.Count:
                _picked.Add(Rows[Row]);
                return;
            case (PtcPage.Railroads, "Submit"):
                (Page, _wait) = (PtcPage.WaitConfiguration, WaitSeconds);
                return;
            case (PtcPage.Terms, "Accept"):
                Show(PtcPage.Logon, [.. _picked.Order(StringComparer.Ordinal)]);
                return;
            case (PtcPage.Logon, "Select") when Row < Rows.Count:
                Railroad = Rows[Row];
                return;
            case (PtcPage.Logon, "Submit"):
                Type(PtcPage.EmployeeId, 7);
                return;
            case (PtcPage.EmployeeId, "Done"):
                Employee = string.Concat(Digits);
                Type(PtcPage.Pin, 8);
                return;
            case (PtcPage.Pin, "Done"):
                (Page, _wait) = (PtcPage.WaitVerification, WaitSeconds);
                return;
            case (PtcPage.Clearance, "Submit"):
                // (The number the dispatcher has for it, on their board.)
                _refused = _signals is { } office && Digits.Aggregate(0, (n, d) => n * 10 + d) != office.ClearanceOf(train.Id);
                if (_refused)
                {
                    Type(PtcPage.Clearance, 4);
                    return;
                }

                TrainName = DispatchBoard.NameOf(train).ToUpperInvariant();
                Show(PtcPage.TrainId, [TrainName]);
                return;
            case (PtcPage.TrainId, "Yes"):
                (Consist, Page) = (PtcConsist.Of(train), PtcPage.Accept);
                return;
            case (PtcPage.TrainId, "No"):
                Type(PtcPage.Clearance, 4);
                return;

            // (The consist.)
            case (PtcPage.Accept, "Request New Consist"):
                Consist = PtcConsist.Of(train);
                return;
            case (PtcPage.Accept or PtcPage.Consist, "Modify"):
                _consistWas = State == PtcState.Initializing ? null : Consist?.Copy();
                Page = PtcPage.Modify;
                return;
            case (PtcPage.Accept, "Accept"):
                (State, Located, _turningOff) = (PtcState.Disengaged, false, false);
                Locate(train, railway);
                return;
            case (PtcPage.Modify, "Accept"):
                _consistWas = null;
                Page = State == PtcState.Initializing || _turningOff ? PtcPage.Accept : PtcPage.Consist;
                return;
            case (PtcPage.Modify, "Train Type") when Consist is { } consist:
                consist.Type = consist.Type == "FREIGHT" ? "PASSENGER" : "FREIGHT";
                return;
            case (PtcPage.Modify, "Locos") when Consist is { } consist:
                _locosWere = [.. consist.Locos];
                Show(PtcPage.Locos, [.. consist.Locos.Select(l => l.Name)]);
                return;
            case (PtcPage.Modify, "Weight"):
                Ask("TRAILING TONNAGE");
                return;
            case (PtcPage.Modify, "Operative Brakes"):
                Ask("OPERATIVE BRAKE COUNT");
                return;
            case (PtcPage.Modify, "Length"):
                Ask("TOTAL LENGTH");
                return;
            case (PtcPage.Modify, "Car/Axle Counts"):
                Ask("LOADED CAR COUNT", "EMPTY CAR COUNT", "AXLE COUNT");
                return;
            case (PtcPage.Modify, "Eqp-Spd Restrict"):
                Ask("EQUIPMENT SPEED RESTRICTION");
                return;
            case (PtcPage.Number, "Enter"):
                Asked();
                return;
            case (PtcPage.Number, "Cancel"):
                Page = Asking == LocoNumber ? PtcPage.Locos : PtcPage.Modify;
                _asking.Clear();
                return;
            case (PtcPage.Locos, "Cancel" or "Enter") when Consist is { } consist:
                if (label == "Cancel")
                {
                    consist.Locos.Clear();
                    consist.Locos.AddRange(_locosWere);
                }

                Page = PtcPage.Modify;
                return;
            case (PtcPage.Locos, "Add Loco"):
                _asking.Clear();
                _asking.Enqueue(LocoNumber);
                Type(PtcPage.Number, 4);
                return;
            case (PtcPage.Locos, "Modify Loco") when Consist is { } consist && Row < consist.Locos.Count:
                var was = consist.Locos[Row];
                (Changing, Page) = (new PtcLoco(was.Name, was.Position) { Running = was.Running, Orientation = was.Orientation }, PtcPage.Loco);
                return;
            case (PtcPage.Loco, "Enter" or "Cancel") when Consist is { } consist:
                if (label == "Enter" && Changing is { } changed)
                    consist.Locos[Row] = changed;
                (Changing, Page) = (null, PtcPage.Locos);
                return;

            // (The departure test.)
            case (PtcPage.DepartBegin, "Begin Test"):
                (Page, PipeAtFirst, _testing) = (PtcPage.DepartTest, Pipe, 0.0);
                return;
            case (PtcPage.DepartBegin, "Cancel"):
                Page = PtcPage.Map;
                return;
            case (_, "Re-run Audible Test"):
                _alert = true;
                return;
            case (_, "Fail Test"):
                Tested(false);
                return;
            case (_, "Pass Test"):
                Tested(true);
                return;

            // (Which track, and which way.)
            case (PtcPage.Track, "Select") when Row < Rows.Count:
                (TrackPicked, Page) = (Rows[Row], PtcPage.TrackConfirm);
                return;
            case (PtcPage.Track, "Unmapped Track"):
                (State, Located, Page) = (PtcState.Disengaged, false, PtcPage.Map);
                Quiet();
                return;
            case (PtcPage.Track, "Cancel"):
                Page = PtcPage.Map;
                return;
            case (PtcPage.TrackConfirm, "NO"):
                Page = PtcPage.Track;
                return;
            case (PtcPage.TrackConfirm, "YES"):
                (State, Located, Page, _rolled) = (PtcState.Disengaged, true, PtcPage.Direction, 0.0);
                (_wrongTrack, _wrongWay, _mustSay) = (Tracks(railway) is [var own, ..] && TrackPicked != own, false, false);
                Quiet();
                return;
            case (PtcPage.Direction, "Cancel"):
                Page = PtcPage.Map;
                return;
            case (PtcPage.Direction, _):
                (State, Page, _rolled) = (PtcState.Active, PtcPage.Map, 0.0);
                (_wrongWay, _mustSay) = ((label == Ways.High) != Ways.FacesHigh, false);
                return;

            // (Anything else given up: cut out again.)
            case (_, "Cancel"):
                StartOver();
                return;
        }
    }

    private void Show(PtcPage page, List<string> rows) => (Page, Rows, Row) = (page, rows, 0);

    private void Type(PtcPage page, int digits) => (Page, Digits, Digit) = (page, new int[digits], 0);

    /// Numbers of the consist's asked for, one after another, each as it is to be changed.
    private void Ask(params string[] fields)
    {
        _asking.Clear();
        foreach (var field in fields)
            _asking.Enqueue(field);
        AskNext();
    }

    private const string LocoNumber = "LOCOMOTIVE NUMBER";

    private void AskNext()
    {
        if (_asking.Count == 0 || Consist is not { } c)
        {
            Page = PtcPage.Modify;
            return;
        }

        var (value, digits) = Asking switch
        {
            "TRAILING TONNAGE" => (c.Tons, 5),
            "OPERATIVE BRAKE COUNT" => (c.Brakes, 3),
            "TOTAL LENGTH" => (c.Length, 5),
            "LOADED CAR COUNT" => (c.Loaded, 3),
            "EMPTY CAR COUNT" => (c.Empty, 3),
            "AXLE COUNT" => (c.Axles, 4),
            _ => (c.Speed, 2),
        };
        Type(PtcPage.Number, digits);
        for (var k = digits - 1; k >= 0; k--, value /= 10)
            Digits[k] = value % 10;
    }

    private void Asked()
    {
        if (Consist is { } c && _asking.TryDequeue(out var field))
        {
            if (field == LocoNumber)
            {
                // (An engine put on the end of the list: the railroad logged on to's.)
                c.Locos.Add(new PtcLoco($"{Railroad} {string.Concat(Digits).TrimStart('0')}", c.Locos.Count + 1));
                Show(PtcPage.Locos, [.. c.Locos.Select(l => l.Name)]);
                Row = c.Locos.Count - 1;
                return;
            }

            var value = Digits.Aggregate(0, (n, d) => n * 10 + d);
            switch (field)
            {
                case "TRAILING TONNAGE": c.Tons = value; break;
                case "OPERATIVE BRAKE COUNT": c.Brakes = value; break;
                case "TOTAL LENGTH": c.Length = value; break;
                case "LOADED CAR COUNT": c.Loaded = value; break;
                case "EMPTY CAR COUNT": c.Empty = value; break;
                case "AXLE COUNT": c.Axles = value; break;
                default: c.Speed = value; break;
            }
        }

        AskNext();
    }

    /// One of an engine's boxes stepped on: which way it faces, whether it's running, its place's hundreds, tens and units.
    private static void Turn(PtcLoco loco, int box)
    {
        switch (box)
        {
            case 0:
                loco.Orientation = loco.Orientation switch { "UNKNOWN" => "FRONT", "FRONT" => "REAR", _ => "UNKNOWN" };
                break;
            case 1:
                loco.Running = !loco.Running;
                break;
            default:
                var place = box switch { 2 => 100, 3 => 10, _ => 1 };
                loco.Position += loco.Position / place % 10 == 9 ? -9 * place : place;
                break;
        }
    }

    /// A departure test finished: put down against the engine; passed, on to which track it's on where it's initialized and not told.
    private void Tested(bool passed)
    {
        var (latitude, longitude) = (0.0, 0.0);
        var location = "";
        if (_railway is { } railway && Last is { Ahead.Count: > 0 } look)
        {
            var at = railway.Place(look.Ahead[0].Leg, look.Ahead[0].From).At;
            location = look.Ahead[0].Leg.Segment.Name ?? "";
            (latitude, longitude) = Tiles.Inverse(at.X, -at.Z);
        }

        _tests[_engine] = new DepartureTest(Now, latitude, longitude, location, Employee, passed);
        if (!passed && State is (PtcState.Active or PtcState.Restricted))
            State = PtcState.Disengaged;
        Page = passed ? PtcPage.Map : PtcPage.DepartBegin;
        if (passed && State == PtcState.Disengaged && !Located && _train is { } train && _railway is { } on)
            Locate(train, on);
    }

    /// Which track it's on asked: its departure test first, where it needs one; the track under its cab, then those close by.
    private void Locate(Train train, Railway railway)
    {
        if (DepartNeeded)
        {
            Page = PtcPage.DepartBegin;
            return;
        }

        Show(PtcPage.Track, Tracks(railway));
    }

    /// The track under its cab, then those close by.
    private List<string> Tracks(Railway railway)
    {
        var rows = new List<string>();
        if (Last is { Ahead.Count: > 0 } look)
        {
            var own = look.Ahead[0].Leg;
            var (x, _, z) = railway.Place(own, look.Ahead[0].From).At;
            rows = [.. railway.Network.SegmentsNear((x, z), Beside).Where(s => s.Part.DistanceTo((x, z)) <= Beside)
                .OrderBy(s => s != own.Segment).ThenBy(s => s.Part.DistanceTo((x, z)))
                .Select(s => $"{s.TrackType.ToUpperInvariant()}\t{s.Name}\t{(RuleSets.Of(s.RuleSet) ?? RuleSets.Default).Railroad}").Distinct()];
        }

        return rows;
    }

    /// How far to the side a track's offered as the one the train's on (metres).
    private const double Beside = 30.0;

    /// The railroads of the track by the train: its signal rules'.
    private List<string> Near() => Last is { } look
        ? [.. look.Ahead.Concat(look.Behind).Select(s => (RuleSets.Of(s.Leg.Segment.RuleSet) ?? RuleSets.Default).Railroad).Where(r => r.Length > 0).Distinct()]
        : [];

    /// Whether a railroad in its list's been picked (for the list: added; for logging on to: the one).
    public bool Picked(string railroad) => Page == PtcPage.Logon ? railroad == Railroad : _picked.Contains(railroad);
}
