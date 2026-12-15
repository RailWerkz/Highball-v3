using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Input;
using Highball.Sim;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// F1 in a game: driving the train, with the mouse, from one panel along the bottom of the screen: a row of columns of even width and
/// padding, a hairline between each. Its speed, a large figure; the reverser (R, N, F), the sanders and
/// emergency, and bail-off (held); the throttle's notches (idle, 1 to 8; opened, the dynamic brake's let off) and the dynamic brake's
/// (off, set up, then its notches; taken up, the throttle's put to idle); the train's air brake (released, then its reduction to full service) and the
/// engines' independent; the lead unit's lamps (its headlight front and rear: off, dim, bright; its ditch lights); the lead unit's air
/// gauges (main reservoir, equalizing reservoir, brake pipe, brake cylinder); and what the train's doing (the air flowing into its brake
/// pipe, the hardest any coupling's working) with the one thing most worth the driver's notice.
/// Each control's sent to every engine as its consist takes it. Everything else is a vehicle's own (VehicleWindow).
public sealed class DriveHud
{
    public bool Shown { get; private set; }

    /// The gap between a column's rows.
    private static float RowGap => S(8f);

    /// How far up it's slid, and how tall it was last drawn (how far down it goes to be out of sight).
    private readonly RailWerkz.UI.Anim.Slide _slide = new();
    private float _height;

    /// How far down the screen its top was last drawn (the screen's bottom while it's out of sight): what's put above it keeps clear of it.
    public float Top { get; private set; } = float.MaxValue;

    /// Whether the speed's large type's been readied (its glyphs made at its sizes).
    private bool _readied;

    public void Update()
    {
        // (The speed's type made at its two sizes on the first frame, while the game's still loading, rather than when the panel's first
        // opened, where making it held up a frame.)
        if (!_readied)
        {
            const string Glyphs = "0123456789 MPHKM/";
            Canvas.TextSize(MonoBold, SpeedSize, Glyphs);
            Canvas.TextSize(MonoBold, SpeedSize * 0.5f, Glyphs);
            Canvas.TextSize(MonoBold, SpeedSize * 0.35f, "0123456789 GRADE+-.%");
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

    /// Drawn for a train (what it's doing: its speed, brakes and pull), with this player's controls for it (set here, sent as they change).
    public void Draw(float2 size, Train? train, TrainControls c, double grade)
    {
        // (Slid up from the bottom edge as it's shown, back down as it's put away; not to be used till it's all the way up.)
        var slid = _slide.Update(Shown && train is not null);
        Top = size.Y;
        if (!_slide.Seen || train is null)
            return;
        ImGui.SetNextWindowPos(new float2(size.X * 0.5f, size.Y - S(20f) + (_height + S(40f)) * (1f - slid)), ImGuiCond.Always, new float2(0.5f, 1f));
        ImGui.SetNextWindowBgAlpha(0.86f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(6f), S(14f)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, S(8f));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(4f), RowGap));
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new float2(S(16f), 0f));
        ImGui.PushStyleColor(ImGuiCol.TableBorderLight, Stroke.Float4);
        var inputs = _slide.Home && Shown ? ImGuiWindowFlags.None : ImGuiWindowFlags.NoInputs;
        PopOut.KeepNextIn();
        if (ImGui.Begin("##drive", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.AlwaysAutoResize | inputs)
            && ImGui.BeginTable("##columns", 7, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.NoHostExtendX))
        {
            var (narrow, wide) = (S(166f), S(196f));
            // (The speed's column as wide as three figures take, so it holds still as the speed changes.)
            var speedWidth = MathF.Max(narrow, Canvas.TextSize(MonoBold, SpeedSize, "000").X + S(16f));
            foreach (var width in new[] { speedWidth, narrow, wide, wide, wide, narrow, narrow })
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, width);
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            SpeedColumn(train, speedWidth, grade);
            ImGui.TableNextColumn();
            DirectionColumn(c, narrow);
            ImGui.TableNextColumn();
            PowerColumn(c, wide);
            ImGui.TableNextColumn();
            BrakeColumn(c, wide);
            ImGui.TableNextColumn();
            LampColumn(c, wide);
            ImGui.TableNextColumn();
            AirColumn(train, narrow);
            ImGui.TableNextColumn();
            ReadingColumn(train, c, narrow);
            ImGui.EndTable();
        }

        _height = ImGui.GetWindowHeight();
        Top = ImGui.GetWindowPos().Y;
        ImGui.End();
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(4);
    }

    /// How large the speed's written, and its units as written after it (MPH, KM/H).
    private static float SpeedSize => S(44f);
    private static string SpeedUnit => Units.Speed(0.0)[2..].ToUpperInvariant();

    /// Its speed, large, and under it its units half as large (in the units set), and under them the grade the lead unit's on (+ climbing
    /// towards the train's front): each centred across the column, together in the middle of its height (the readings' five rows).
    private static void SpeedColumn(Train train, float width, double grade)
    {
        var words = Units.Speed(Math.Abs(train.Speed));
        var figure = words[..words.IndexOf(' ')];
        var at = ImGui.GetCursorScreenPos();
        var height = ImGui.GetFrameHeight() * 5f + RowGap * 4f;
        ImGui.Dummy(new float2(width, height));
        var (size, small) = (SpeedSize, SpeedSize * 0.5f);
        var (big, unit) = (Canvas.TextSize(MonoBold, size, figure), Canvas.TextSize(MonoBold, small, SpeedUnit));
        var slope = string.Create(CultureInfo.InvariantCulture, $"GRADE {(grade >= 0.0005 ? "+" : grade <= -0.0005 ? "-" : "")}{Math.Abs(grade) * 100.0:0.00}%");
        var slopeSize = Canvas.TextSize(MonoBold, small * 0.7f, slope);
        var gap = RowGap;
        var top = at.Y + (height - big.Y - unit.Y - gap - slopeSize.Y) * 0.5f;
        var draw = ImGui.GetWindowDrawList();
        Canvas.Text(draw, MonoBold, size, new float2(at.X + (width - big.X) * 0.5f, top), Text, figure);
        Canvas.Text(draw, MonoBold, small, new float2(at.X + (width - unit.X) * 0.5f, top + big.Y), Text, SpeedUnit);
        Canvas.Text(draw, MonoBold, small * 0.7f, new float2(at.X + (width - slopeSize.X) * 0.5f, top + big.Y + unit.Y + gap), TextDim, slope);
    }

    /// The reverser, then the sanders and emergency side by side, then bail-off (on while it's held down).
    private static void DirectionColumn(TrainControls c, float width)
    {
        LabelRow("Reverser", "", width);
        var third = new float2((width - S(8f)) / 3f, 0f);
        foreach (var (label, way) in new[] { ("R", -1), ("N", 0), ("F", 1) })
        {
            if (way != -1)
                ImGui.SameLine();
            if (Segment(label + "##reverser", c.Reverser == way, third, Accent))
                Driving.Reverser(c, way);
        }

        var half = new float2((width - S(4f)) * 0.5f, 0f);
        if (Segment("Sand##sand", c.Sand, half, Accent))
            c.Sand = !c.Sand;
        ImGui.SameLine();
        if (Segment("Emergency##emergency", c.Emergency, half, Stop))
        {
            if (c.Emergency)
                Driving.Release(c);
            else
                Driving.Emergency(c);
        }
        Segment("Bail##bail", c.Bail, new float2(width, 0f), Accent);
        c.Bail = ImGui.IsItemActive();
    }

    /// The throttle's notches, then the dynamic brake's places (off, set up, its notches): each let off as the other's taken up (Driving).
    private static void PowerColumn(TrainControls c, float width)
    {
        var notch = Notches("##throttle", "Throttle", c.Notch, TrainControls.Notches, width, n => n == 0 ? "Idle" : $"Notch {n}", Accent);
        if (notch != c.Notch)
            Driving.Throttle(c, notch);
        var place = Driving.DynamicPlace(c);
        var set = Notches("##dynamic", "Dynamic brake", place, Driving.DynamicPlaces - 1, width, n => n == 0 ? "Off" : n == 1 ? "Set up" : $"Notch {n - 1}", Accent);
        if (set != place)
            Driving.Dynamic(c, set);
    }

    /// The train's air brake (its reduction shown), then the engines' independent: each a lever.
    private static void BrakeColumn(TrainControls c, float width)
    {
        // (The auto brake's handle released, or through its service range from its minimum reduction (Driving); moved off emergency,
        // out of it.)
        var auto = Lever("##automatic", "Auto Brake", (float)c.Automatic, width,
            v => v <= AirBrake.Released ? "Release" : string.Create(CultureInfo.InvariantCulture, $"{AirBrake.Reduction(v):0} psi"), Stop);
        if (auto != (float)c.Automatic)
        {
            if (auto <= AirBrake.Released)
                Driving.Release(c);
            else
                Driving.ServiceAt(c, (auto - Driving.AutoMinimum) / (1.0 - Driving.AutoMinimum));
        }

        var independent = Lever("##independent", "Ind Brake", (float)c.Independent, width, v => v <= 0.005f ? "Release" : $"{v * 100f:0}%", Accent);
        if (independent != (float)c.Independent)
            Driving.Independent(c, independent);
    }

    /// The lead unit's headlight at its front and at its rear, and its ditch lights: each a row, its name on the left.
    private static void LampColumn(TrainControls c, float width)
    {
        var name = S(44f);
        var cell = new float2((width - name - S(12f)) / 4f, 0f);
        Headlight Row(string end, Headlight at)
        {
            LabelRow(end, "", name);
            foreach (var (word, setting) in new[] { ("Off", Headlight.Off), ("Dim", Headlight.Dim), ("Medium", Headlight.Medium), ("Bright", Headlight.Bright) })
            {
                ImGui.SameLine(0f, setting == Headlight.Off ? 0f : S(4f));
                if (Segment($"{word}##{end}", at == setting, cell, Accent))
                    at = setting;
            }

            return at;
        }

        c.Front = Row("Front", c.Front);
        c.Rear = Row("Rear", c.Rear);
        LabelRow("Ditch", "", name);
        ImGui.SameLine(0f, 0f);
        if (Segment((c.Ditch ? "On" : "Off") + "##ditch", c.Ditch, new float2(width - name, 0f), Accent))
            c.Ditch = !c.Ditch;
    }

    /// The lead unit's air gauges: its main reservoir (MR), equalizing reservoir (ER), the brake pipe at it (BP) and its brake cylinder (BC);
    /// and its fuel left.
    private static void AirColumn(Train train, float width)
    {
        var lead = train.LeadUnit >= 0 ? train.Cars[train.LeadUnit] : train.Cars[0];
        var inv = CultureInfo.InvariantCulture;
        LabelRow("MR", string.Create(inv, $"{lead.MainReservoir:0} psi"), width);
        LabelRow("ER", string.Create(inv, $"{lead.Equalizing:0} psi"), width);
        LabelRow("BP", string.Create(inv, $"{lead.BrakePipe:0} psi"), width);
        LabelRow("BC", string.Create(inv, $"{lead.Cylinder:0} psi"), width);
        if (lead.Systems is { } s)
            LabelRow("Fuel", string.Create(inv, $"{s.FuelShare * 100.0:0}%"), width, s.FuelShare < LowFuel ? Stop : null);
    }

    /// The air flowing into the brake pipe at the lead's brake valve (its flow meter: cubic feet a minute), the lead's load meter (amps;
    /// an AC engine's effort, then its amps), the hardest any coupling's working (draft or buff), the hottest wheels in the train, and the one thing
    /// most worth noticing; each a row like the others' labels, its figure on the right.
    private static void ReadingColumn(Train train, TrainControls c, float width)
    {
        var inv = CultureInfo.InvariantCulture;
        var hardest = train.CouplerForce.Length == 0 ? 0.0 : train.CouplerForce.MaxBy(Math.Abs);
        LabelRow("Air flow", string.Create(inv, $"{train.Air.Flow:0} cfm"), width);
        if (train.LeadUnit >= 0)
        {
            // (A DC engine's load meter in amps; an AC engine's, as its cab shows it, its effort, its motors' amps under it. Red past its
            // continuous rating.)
            var (lead, def) = (train.Cars[train.LeadUnit], train.Cars[train.LeadUnit].Def);
            var over = lead.Effort > def.ContinuousEffort ? Stop : (Rgba?)null;
            if (def.Ac)
                LabelRow("Effort", Force(lead.Effort), width, over);
            LabelRow("Amps", string.Create(inv, $"{lead.Amps:0} A"), width, over);
        }
        else
            LabelRow("", "", width);
        LabelRow("Coupler", Math.Abs(hardest) < 500.0 ? Force(0.0) : $"{Force(Math.Abs(hardest))} {(hardest > 0.0 ? "draft" : "buff")}", width);
        LabelRow("Wheels", Units.Temperature(train.Cars.Max(car => car.WheelTemperature)), width);
        LabelRow("", Warning(train, c) ?? "", width, Stop);
    }

    /// The one thing most worth the driver's notice, if there's anything: the train in emergency (or its power still cut off after one),
    /// its wheels near fading their brakes (or faded), the lead's main reservoir low, its wheels spinning, no engine making power, or
    /// sanding with no sand left.
    private static string? Warning(Train train, TrainControls c)
    {
        var engines = train.Cars.Select(car => car.Systems).OfType<LocoSystems>().ToList();
        if (c.Emergency)
            return "In emergency";
        if (train.Air.PowerCutOff)
            return "Power cut off";
        if (engines.Any(e => e.Notice == LocoNotice.HotEngine))
            return "Engine shut down: hot";
        if (engines.Any(e => e.Notice == LocoNotice.LowOil))
            return "Engine shut down: low oil";
        if (engines.Any(e => e.Notice == LocoNotice.OutOfFuel))
            return "Out of fuel";
        if (engines.Any(e => e.Notice == LocoNotice.FuelPumpFailed))
            return "Fuel pump failed";
        if (engines.Any(e => e.Faults.HasFlag(LocoFault.Alternator)))
            return "Ground relay";
        if (engines.Any(e => e.Faults.HasFlag(LocoFault.DynamicBrake)))
            return "Dynamic brake fault";
        if (engines.Any(e => e.State == EngineState.Running && e.Water >= e.HotAlarm))
            return "Hot engine";
        var motors = train.Cars.Where(car => car.Systems is not null).ToList();
        if (motors.Any(car => car.MotorCutOut))
            return "Motor cut out";
        if (motors.Any(car => car.Def.MotorProtection && car.MotorTemperature >= car.Def.Motors.MotorLimit - 10.0))
            return "Power cut back: motors hot";
        if (motors.Any(car => car.MotorTemperature >= car.Def.Motors.MotorLimit - MotorWarning))
            return "Motors hot";
        var hottest = train.Cars.Max(car => car.WheelTemperature);
        if (hottest >= Train.FadeFrom)
            return "Brakes fading";
        if (hottest >= Train.FadeFrom - HotWarning)
            return "Wheels hot";
        if (train.LeadUnit >= 0 && train.Cars[train.LeadUnit].MainReservoir < LowMain)
            return "Main reservoir low";
        if (engines.Any(e => e.Faults.HasFlag(LocoFault.Turbo)))
            return "Turbo fault";
        if (engines.Any(e => e.Faults.HasFlag(LocoFault.Fan)))
            return "Radiator fan fault";
        if (engines.Any(e => e.FuelShare < LowFuel))
            return "Fuel low";
        if (engines.Any(e => e.WheelSlip > 0.05))
            return "Wheel slip";
        if (engines.Count > 0 && !engines.Any(e => e.MakesPower))
            return "No engine on line";
        if (c.Notch > 0 && motors.Any(car => car.PowerSetup > 0.0 && car.PowerSetup < car.Def.Motors.DynamicSetup))
            return "Switching to power";
        if (c.Sand && engines.Any(e => e.ControlPowered && e.Sand <= 0.0))
            return "Out of sand";
        return null;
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
