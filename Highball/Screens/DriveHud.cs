using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Input;
using Highball.Sim;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// F1 in a game: driving the train, with the mouse, from a strip along the bottom of the screen. Along its top the warning lamps, dark
/// till there's something to tell (what it is, pointed at). Under them, on the left, its handles standing side by side: the reverser,
/// the throttle (idle, 1 to 8; opened, the dynamic brake's let off), the dynamic brake (off, set up, then its notches; taken up, the
/// throttle's put to idle), the train's air brake and the engines' independent, with bail-off (held). In its middle the lead unit's
/// air on two dials (equalizing and main reservoirs; brake pipe and brake cylinder), the speed on a larger one, its effort on another
/// (its dynamic brake's on the blue side; a DC engine's motors' amps), and the hardest any coupling's working, the hottest wheels, the
/// air flowing into the brake pipe, its fuel and the grade. On the right the lead unit's lamps, the sanders and emergency.
/// Each control's sent to every engine as its consist takes it. Everything else is a vehicle's own (VehicleWindow).
public sealed class DriveHud
{
    public bool Shown { get; private set; }

    /// How far up it's slid.
    private readonly RailWerkz.UI.Anim.Slide _slide = new();

    /// How far down the screen its top was last drawn (what it stands on while it's out of sight): what's put above it keeps clear of it.
    public float Top { get; private set; } = float.MaxValue;

    /// How far across the screen it reaches, from where.
    public float Left { get; private set; }
    public float Right { get; private set; }

    /// Whether any of it's in sight.
    public bool Seen => _slide.Seen;

    /// Whether its large type's been readied (its glyphs made at its sizes).
    private bool _readied;

    /// Its size at 1080 lines, inside its frame: across, its lamps' row, and all of it.
    private const float Across = 1412f, LampsHeight = 28f, High = LampsHeight + 158f;

    public void Update()
    {
        // (The dials' large type made on the first frame, while the game's still loading, rather than when the dash's first opened, where
        // making it held up a frame.)
        if (!_readied)
        {
            Canvas.TextSize(MonoBold, S(11f * 1.75f), "0123456789");
            Canvas.TextSize(MonoBold, S(13.328f * 1.75f), "0123456789");
            _readied = true;
        }

        if (Bindings.Pressed("Window.Drive"))
            Toggle();
    }

    /// Shown or put away (its key, or the menu bar's Train menu).
    public void Toggle()
    {
        Shown = !Shown;
        Sfx.Toggle();
    }

    /// Drawn for a train (what it's doing: its speed, brakes and pull), standing on what's along the bottom of the screen (its top,
    /// bottom: TrainStrips), with this player's controls for it (set here, sent as they change).
    public void Draw(float2 size, float bottom, Train? train, TrainControls c, double grade)
    {
        // (Slid up from the bottom edge as it's shown, back down as it's put away; not to be used till it's all the way up.)
        var slid = _slide.Update(Shown && train is not null);
        Top = bottom;
        if (!_slide.Seen || train is null)
            return;
        var k = MathF.Min(S(1f), size.X / 1920f);
        var rim = Casing.Rim(k);
        var box = new float2(MathF.Round(Across * k), MathF.Round(High * k)) + new float2(rim, rim) * 2f;
        Left = MathF.Round((size.X - box.X) * 0.5f);
        Right = Left + box.X;
        Top = bottom - box.Y + (box.Y + size.Y - bottom) * (1f - slid);
        Panel("##drive", new float2(Left, Top), box, _slide.Home && Shown, (draw, at) =>
        {
            Warnings(draw, at, k, train, c);
            Handles(draw, at + new float2(0f, LampsHeight * k), k, c);
            Dials(draw, at + new float2(0f, LampsHeight * k), k, train, grade);
            Switches(draw, at + new float2(0f, LampsHeight * k), k, c);
            // (The lines let in between them.)
            var line = MathF.Max(1f, MathF.Floor(k));
            var under = MathF.Round(at.Y + LampsHeight * k);
            draw.AddRectFilled(new float2(at.X, under), new float2(at.X + Across * k, under + line), BevelDark);
            foreach (var x in new[] { 430f, 1142f })
            {
                var from = MathF.Round(at.X + x * k);
                draw.AddRectFilled(new float2(from, under), new float2(from + line, at.Y + High * k), BevelDark);
                draw.AddRectFilled(new float2(from + line, under), new float2(from + line * 2f, at.Y + High * k), BevelLight);
            }
        }, rim);
    }

    /// A panel fixed on the screen, drawn by hand from its top left corner; in a frame so wide (rim), from inside that.
    internal static void Panel(string id, float2 at, float2 size, bool used, Action<ImDrawListPtr, float2> draw, float rim = 0f)
    {
        // (Its corners each on a whole pixel, so it meets the panel beside it with no gap.)
        var end = new float2(MathF.Round(at.X + size.X), MathF.Round(at.Y + size.Y));
        at = new float2(MathF.Round(at.X), MathF.Round(at.Y));
        size = end - at;
        ImGui.SetNextWindowPos(at, ImGuiCond.Always);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0f, 0f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, new float2(1f, 1f));
        PopOut.KeepNextIn();
        if (ImGui.Begin(id, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking
            | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollWithMouse | (used ? ImGuiWindowFlags.None : ImGuiWindowFlags.NoInputs)))
        {
            var list = ImGui.GetWindowDrawList();
            Bevel(list, at, at + size, Surface.WithAlpha(1f), false);
            if (rim > 0f)
                Casing.Draw(list, at, at + size, rim);
            draw(list, at + new float2(rim, rim));
        }

        ImGui.End();
        ImGui.PopStyleVar(4);
    }

    // --- The left: its handles. ---

    private static readonly (float, string)[] ThrottlePlaces = [.. Enumerable.Range(0, 9).Select(n => (n / 8f, n % 2 == 0 ? n.ToString(CultureInfo.InvariantCulture) : ""))];
    private static readonly (float, string)[] DynamicPlaces = [.. Enumerable.Range(0, 10).Select(n => (n / 9f, n == 0 ? "Off" : n is 5 or 9 ? (n - 1).ToString(CultureInfo.InvariantCulture) : ""))];

    /// The automatic brake's handle: released at its foot, its minimum reduction a little up it, full service at its head (and in
    /// emergency, there too).
    private const float MinimumAt = 0.1f;
    private static readonly (float, string)[] AutomaticPlaces = [(0f, "Off"), (MinimumAt, ""), (1f, "Full")];
    private static readonly (float, string)[] IndependentPlaces = [(0f, "Off"), (1f, "Full")];

    /// The type its words are in, and its figures.
    private const float Small = 12.5f, Figure = 12f;

    /// Each handle in its own column: its name, where it's set, and the handle.
    private static void Handles(ImDrawListPtr draw, float2 at, float k, TrainControls c)
    {
        const float Label = 9f, Setting = 25f, Head = 45f, Foot = 149f;
        float2 P(float x, float y) => at + new float2(x, y) * k;
        void Name(float x, string name, string setting, Rgba? colour = null)
        {
            Instruments.Words(draw, Small * k, P(x, Label), TextDim, name);
            Instruments.Figures(draw, 13f * k, P(x, Setting), colour ?? Accent, setting, bold: true);
        }

        Name(15f, "Reverser", "");
        var way = 28f;
        foreach (var (word, to) in new[] { ("Forward", 1), ("Neutral", 0), ("Reverse", -1) })
        {
            if (Instruments.Key(draw, "##" + word, word, P(15f, way), P(83f, way + 39f), k, c.Reverser == to, type: Small))
                Driving.Reverser(c, to);
            way += 41f;
        }

        Name(91f, "Throttle", c.Notch == 0 ? "Idle" : $"Notch {c.Notch}");
        var notch = (int)MathF.Round(Instruments.Slot(draw, "##throttle", c.Notch / 8f, ThrottlePlaces, true, P(91f, Head), P(157f, Foot), k) * 8f);
        if (notch != c.Notch)
            Driving.Throttle(c, notch);

        var place = Driving.DynamicPlace(c);
        Name(169f, "Dynamic", place == 0 ? "Off" : place == 1 ? "Set up" : $"Notch {place - 1}");
        var set = (int)MathF.Round(Instruments.Slot(draw, "##dynamic", place / 9f, DynamicPlaces, true, P(169f, Head), P(235f, Foot), k) * 9f);
        if (set != place)
            Driving.Dynamic(c, set);

        // (Moved off emergency, the train's out of it.)
        var service = Driving.Service(c);
        Name(247f, "Automatic", c.Emergency ? "Emergency" : service is null ? "Release"
            : string.Create(CultureInfo.InvariantCulture, $"{AirBrake.Reduction(c.Automatic):0} psi off"), c.Emergency ? Stop : null);
        var handle = c.Emergency ? 1f : service is { } share ? MinimumAt + (1f - MinimumAt) * (float)share : 0f;
        var automatic = Instruments.Slot(draw, "##automatic", handle, AutomaticPlaces, false, P(247f, Head), P(327f, Foot), k);
        if (automatic != handle)
        {
            if (automatic < MinimumAt * 0.5f)
                Driving.Release(c);
            else
                Driving.ServiceAt(c, (automatic - MinimumAt) / (1f - MinimumAt));
        }

        Name(339f, "Independent", c.Independent <= 0.005 ? "Release" : string.Create(CultureInfo.InvariantCulture, $"{c.Independent * 100.0:0}%"));
        var independent = Instruments.Slot(draw, "##independent", (float)c.Independent, IndependentPlaces, false, P(339f, Head), P(415f, 121f), k);
        if (independent != (float)c.Independent)
            Driving.Independent(c, independent);
        Instruments.Key(draw, "##bail", "Bail off", P(339f, 127f), P(411f, Foot), k, c.Bail, type: Small);
        c.Bail = ImGui.IsItemActive();
    }

    // --- The right: its lamps, the sanders and emergency. ---

    private static readonly (string Name, Headlight At)[] LampPlaces = [("Off", Headlight.Off), ("Dim", Headlight.Dim), ("Med", Headlight.Medium), ("Bright", Headlight.Bright)];

    private static void Switches(ImDrawListPtr draw, float2 at, float k, TrainControls c)
    {
        const float Left = 1151f, Right = 1397f, Keys = 1193f, Gap = 2f;
        float2 P(float x, float y) => at + new float2(x, y) * k;
        Headlight Row(string name, float y, Headlight now)
        {
            Instruments.Words(draw, Small * k, P(Left, y + 4f), TextDim, name);
            var width = (Right - Keys + Gap) / LampPlaces.Length;
            for (var i = 0; i < LampPlaces.Length; i++)
                if (Instruments.Key(draw, $"##{name}{i}", LampPlaces[i].Name, P(Keys + i * width, y), P(Keys + (i + 1) * width - Gap, y + 24f), k, now == LampPlaces[i].At, type: Small))
                    now = LampPlaces[i].At;
            return now;
        }

        Instruments.Words(draw, Small * k, P(Left, 9f), TextDim, "Headlights");
        c.Front = Row("Front", 31f, c.Front);
        c.Rear = Row("Rear", 60f, c.Rear);
        if (Instruments.Key(draw, "##ditch", "Ditch lights", P(Left, 90f), P(1273f, 114f), k, c.Ditch, type: Small))
            c.Ditch = !c.Ditch;
        if (Instruments.Key(draw, "##sand", "Sand", P(1275f, 90f), P(Right, 114f), k, c.Sand, type: Small))
            c.Sand = !c.Sand;
        if (Instruments.Key(draw, "##emergency", "Emergency", P(Left, 121f), P(Right, 149f), k, c.Emergency, danger: true, type: 14f))
        {
            if (c.Emergency)
                Driving.Release(c);
            else
                Driving.Emergency(c);
        }
    }

    // --- The middle: its dials. ---

    /// How wide the gauges beside the speed's are.
    private const float SmallDial = 130f;

    private static void Dials(ImDrawListPtr draw, float2 at, float k, Train train, double grade)
    {
        var inv = CultureInfo.InvariantCulture;
        float2 P(float x, float y) => at + new float2(x, y) * k;
        var lead = train.LeadUnit >= 0 ? train.Cars[train.LeadUnit] : train.Cars[0];
        Instruments.SmallAirDial(draw, P(501f, 79f), SmallDial * k, k, "EQ", lead.Equalizing, "MR", lead.MainReservoir);
        Instruments.SmallAirDial(draw, P(634f, 79f), SmallDial * k, k, "BP", lead.BrakePipe, "BC", lead.Cylinder);

        // (The speed, red past the most its slowest car's made for.)
        var per = Units.Imperial ? Units.MphPerMetrePerSecond : 3.6;
        var speed = Math.Abs(train.Speed) * per;
        var most = train.Cars.Min(car => car.Def.MaxSpeed) * per;
        var step = Units.Imperial ? 20.0 : 40.0;
        var top = Math.Max(Units.Imperial ? 80.0 : 120.0, Math.Ceiling((most + 5.0) / 20.0) * 20.0);
        if (top > step * 6.0)
            step *= 2.0;
        top = Math.Ceiling(top / step) * step;
        Instruments.Dial(draw, P(773f, 79f), 142f * k, k, new Instruments.Scale(0.0, top, step), [new Instruments.Hand(speed, Accent, 7f)],
            most > 0.0 && most < top ? [new Instruments.Zone(most, top, Stop)] : [], "", string.Create(inv, $"{speed:0}"), Units.Imperial ? "mph" : "km/h");

        LoadDial(draw, P(912f, 79f), k, lead);

        const float Across = 148f, Pitch = 29.5f;
        var y = 9f;
        void Bar(string name, string figure, double share, Rgba colour, bool bothWays = false, Rgba? figureColour = null)
        {
            Instruments.Bar(draw, name, figure, share, colour, P(985f, y), Across * k, k, bothWays, figureColour, Small);
            y += Pitch;
        }

        var hardest = train.CouplerForce.Length == 0 ? 0.0 : train.CouplerForce.MaxBy(Math.Abs);
        var slack = Math.Abs(hardest) < 500.0;
        Bar("Coupler", slack ? Force(0.0) : $"{Force(Math.Abs(hardest))} {(hardest > 0.0 ? "draft" : "buff")}", slack ? 0.0 : hardest / CouplerFull, hardest > 0.0 ? Approach : Info, bothWays: true);
        var hottest = train.Cars.Max(car => car.WheelTemperature);
        Bar("Wheels", Units.Temperature(hottest), hottest / Train.FadeFrom, hottest >= Train.FadeFrom ? Stop : hottest >= Train.FadeFrom - HotWarning ? Approach : Accent);
        Bar("Air flow", string.Create(inv, $"{train.Air.Flow:0} cfm"), train.Air.Flow / FlowFull, Accent);
        if (lead.Systems is { } s)
            Bar("Fuel", string.Create(inv, $"{s.FuelShare * 100.0:0}%"), s.FuelShare, s.FuelShare < LowFuel ? Stop : Accent, figureColour: s.FuelShare < LowFuel ? Stop : null);

        // (The grade the lead unit's on, + climbing towards the train's front.)
        Instruments.Words(draw, Small * k, P(985f, 131f), TextDim, "Grade");
        Instruments.Figures(draw, Figure * k, P(985f + Across, 131.5f), Text,
            string.Create(inv, $"{(grade >= 0.00005 ? "+" : grade <= -0.00005 ? "-" : "")}{Math.Abs(grade) * 100.0:0.00}%"), Align.Right);
    }

    /// The lead unit's load meter: an AC engine's effort, as its cab shows it, or a DC engine's motors' amps; its dynamic brake's below
    /// nought, on the blue side. Red past its continuous rating.
    private static void LoadDial(ImDrawListPtr draw, float2 middle, float k, TrainCar lead)
    {
        var def = lead.Def;
        var inv = CultureInfo.InvariantCulture;
        var amps = lead.Systems is not null && !def.Ac;
        // (In its dial's units: thousands of pounds, kilonewtons, or amps, a DC engine's going as its effort.)
        var per = amps ? def.ContinuousAmps / Math.Max(def.ContinuousEffort, 1.0) : Units.Imperial ? 1.0 / 4448.2216 : 1.0 / 1000.0;
        var (pull, hold) = (def.StartingEffort * per, def.DynamicEffort * per);
        if (pull <= 0.0)
            (pull, hold) = Units.Imperial ? (200.0, 100.0) : (900.0, 450.0);
        var step = DialSteps.FirstOrDefault(s => Math.Ceiling(pull / s) + Math.Ceiling(hold / s) <= 6.0, DialSteps[^1]);
        var scale = new Instruments.Scale(-Math.Ceiling(hold / step) * step, Math.Ceiling(pull / step) * step, step, Unsigned: true);
        var now = (amps ? lead.Amps : lead.Effort * per) * (lead.DynamicLoad > 0.0 ? -1.0 : 1.0);
        List<Instruments.Zone> zones = [];
        if (hold > 0.0)
            zones.Add(new Instruments.Zone(scale.Low, 0.0, Info));
        if (def.ContinuousEffort > 0.0)
            zones.Add(new Instruments.Zone(def.ContinuousEffort * per, scale.High, Stop));
        Instruments.Dial(draw, middle, SmallDial * k, k, scale, [new Instruments.Hand(now, Accent)], System.Runtime.InteropServices.CollectionsMarshal.AsSpan(zones),
            amps ? "Motors" : "Effort", string.Create(inv, $"{Math.Abs(now):0}"), amps ? "amps" : Units.Imperial ? "klbs" : "kN", Over(lead) ? Stop : null);

        // (An AC engine's motors' amps, its dial showing its effort: pointed at.)
        if (lead.Systems is not null && def.Ac && ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(middle - new float2(SmallDial, SmallDial) * 0.5f * k, middle + new float2(SmallDial, SmallDial) * 0.5f * k))
            Tip(string.Create(inv, $"Motors {lead.Amps:0} amps"), k);
    }

    private static readonly double[] DialSteps = [10.0, 20.0, 25.0, 50.0, 100.0, 200.0, 250.0, 500.0, 1000.0, 2000.0];

    /// Whether an engine's working past its continuous rating.
    private static bool Over(TrainCar car) => car.Systems is not null && car.Effort > car.Def.ContinuousEffort;

    /// The bars' full scales: the brake pipe's flow (cubic feet a minute), and a coupling's force either way (newtons: 400,000 lb).
    private const double FlowFull = 100.0, CouplerFull = 1_779_000.0;

    // --- Its warning lamps. ---

    private static readonly string[] LampNames = ["Emergency", "Power cut off", "Engine", "Ground relay", "Motors", "Dynamic brake", "Wheel slip", "Sand", "Fuel", "Main res. low", "Brakes fading", "Wheels hot"];

    /// The lamps, side by side: each lit in the colour of the worst of what it's for, or dark; pointed at, what that is.
    private static void Warnings(ImDrawListPtr draw, float2 at, float k, Train train, TrainControls c)
    {
        const float Edge = 3f, Gap = 2f;
        var lit = Lit(train, c);
        var wide = (Across - Edge * 2f + Gap) / LampNames.Length;
        for (var i = 0; i < LampNames.Length; i++)
        {
            var (min, max) = (at + new float2(Edge + i * wide, 3f) * k, at + new float2(Edge + (i + 1) * wide - Gap, 25f) * k);
            var why = lit.Where(w => w.Lamp == LampNames[i]).ToList();
            Instruments.Lamp(draw, LampNames[i], why.Count == 0 ? null : why[0].Colour, min, max, k, Small);
            if (why.Count > 0 && ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(min, max))
                Tip(string.Join("\n", why.Select(w => w.Words)), k);
        }
    }

    private static void Tip(string words, float k)
    {
        ImGui.PushFont(WordFont, 14f * k);
        ImGui.SetTooltip(words);
        ImGui.PopFont();
    }

    /// What lights them: the lamp, what it is in words, and its colour (stop, or approach for what's still to be watched), a lamp's worst
    /// first.
    private static List<(string Lamp, string Words, Rgba Colour)> Lit(Train train, TrainControls c)
    {
        List<(string Lamp, string Words, Rgba Colour)> lit = [];
        void When(bool so, string lamp, string words, Rgba colour)
        {
            if (so)
                lit.Add((lamp, words, colour));
        }

        var motors = train.Cars.Where(car => car.Systems is not null).ToList();
        var engines = motors.Select(car => car.Systems!).ToList();
        var hottest = train.Cars.Max(car => car.WheelTemperature);
        When(c.Emergency, "Emergency", "In emergency", Stop);
        When(train.Air.PowerCutOff, "Power cut off", "Power cut off", Stop);
        When(engines.Any(e => e.Notice == LocoNotice.HotEngine), "Engine", "Engine shut down: hot", Stop);
        When(engines.Any(e => e.Notice == LocoNotice.LowOil), "Engine", "Engine shut down: low oil", Stop);
        When(engines.Any(e => e.State == EngineState.Running && e.Water >= e.HotAlarm), "Engine", "Hot engine", Approach);
        When(engines.Any(e => e.Faults.HasFlag(LocoFault.Turbo)), "Engine", "Turbo fault", Approach);
        When(engines.Any(e => e.Faults.HasFlag(LocoFault.Fan)), "Engine", "Radiator fan fault", Approach);
        When(engines.Count > 0 && !engines.Any(e => e.MakesPower), "Engine", "No engine on line", Approach);
        When(engines.Any(e => e.Faults.HasFlag(LocoFault.Alternator)), "Ground relay", "Ground relay", Stop);
        When(motors.Any(car => car.MotorCutOut), "Motors", "Motor cut out", Stop);
        When(motors.Any(car => car.Def.MotorProtection && car.MotorTemperature >= car.Def.Motors.MotorLimit - 10.0), "Motors", "Power cut back: motors hot", Approach);
        When(motors.Any(car => car.MotorTemperature >= car.Def.Motors.MotorLimit - MotorWarning), "Motors", "Motors hot", Approach);
        When(c.Notch > 0 && motors.Any(car => car.PowerSetup > 0.0 && car.PowerSetup < car.Def.Motors.DynamicSetup), "Motors", "Switching to power", Info);
        When(engines.Any(e => e.Faults.HasFlag(LocoFault.DynamicBrake)), "Dynamic brake", "Dynamic brake fault", Stop);
        When(engines.Any(e => e.WheelSlip > 0.05), "Wheel slip", "Wheel slip", Approach);
        When(c.Sand && engines.Any(e => e.ControlPowered && e.Sand <= 0.0), "Sand", "Out of sand", Approach);
        When(c.Sand, "Sand", "Sanding", Clear);
        When(engines.Any(e => e.Notice == LocoNotice.OutOfFuel), "Fuel", "Out of fuel", Stop);
        When(engines.Any(e => e.Notice == LocoNotice.FuelPumpFailed), "Fuel", "Fuel pump failed", Stop);
        When(engines.Any(e => e.FuelShare < LowFuel), "Fuel", "Fuel low", Approach);
        When(train.LeadUnit >= 0 && train.Cars[train.LeadUnit].MainReservoir < LowMain, "Main res. low", "Main reservoir low", Stop);
        When(hottest >= Train.FadeFrom, "Brakes fading", "Brakes fading", Stop);
        When(hottest >= Train.FadeFrom - HotWarning, "Wheels hot", "Wheels hot", Approach);
        return lit;
    }

    /// Below this the lead's main reservoir's low (psi: well under its compressor's cut-in).
    private const double LowMain = 100.0;

    /// Below this an engine's fuel's low (a share of its tank).
    private const double LowFuel = 0.1;

    /// How far short of fading its wheels are hot enough to warn of, and short of their limit its motors (°C).
    private const double HotWarning = 40.0, MotorWarning = 25.0;

    /// A force as the units set show it: thousands of pounds (klbs, as railroaders write it), or kilonewtons.
    internal static string Force(double newtons) => Units.Imperial
        ? string.Create(CultureInfo.InvariantCulture, $"{newtons / 4448.2216:0} klbs")
        : string.Create(CultureInfo.InvariantCulture, $"{newtons / 1000.0:0} kN");
}
