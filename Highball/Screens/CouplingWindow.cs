using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Sim;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The coupling selected in a game (a coupler clicked within GameScreen's reach), on a card that looks as the vehicle window's does and
/// slides in and out where it does. Between two cars: their knuckles (coupled, and what they're carrying; or apart, and how far), the
/// pin lifted to uncouple them, and uncoupled, each knuckle opened or shut; their air hose (joined or parted) and the angle cock either side of it, the brake pipe each side and
/// how the air stands across it; and the steps to uncouple them, each ticked as it's done. At a train's end: its angle cock, and
/// whether it's venting, and its knuckle opened or shut; at its rear, the EOT or flag hung on it. Each is a command (only for whoever may work the train: Simulation.May); why the last couldn't be done shown
/// under it.
public sealed class CouplingWindow
{
    private static float Inner => S(300f);

    private readonly RailWerkz.UI.Anim.Slide _slide = new();

    /// The coupling shown (its train, and the coupling: car Coupling and the next; -1 the train's front, its last car its rear), kept
    /// while it slides out; how tall the card came out last frame, and how far down it is.
    private (Train Train, int Coupling)? _shown;
    public float Height { get; private set; }
    private float _y;

    /// Drawn for a coupling of a train (none: slid out), whether the player may work it, what's done with a command, what's done when
    /// it's closed, and the room down the screen it's kept within (top and bottom).
    public void Draw(float2 size, Train? train, int coupling, bool worked, Action<Command> send, Action close, float top, float bottom)
    {
        var showing = train is not null && coupling >= -1 && coupling < train.Cars.Count;
        if (showing)
            _shown = (train!, coupling);
        var slid = _slide.Update(showing);
        if (!_slide.Seen || _shown is not var (shownTrain, shownCoupling) || shownCoupling >= shownTrain.Cars.Count)
            return;
        (train, coupling) = (shownTrain, shownCoupling);

        var (margin, width) = (S(16f), Inner + S(24f));
        var (above, below) = (MathF.Max(top, 0f) + margin, MathF.Min(bottom, size.Y) - margin);
        var y = top <= 0f ? above : MathF.Max(above, (above + below - Height) * 0.5f);
        _y = _slide.Home && !RailWerkz.UI.Anim.Tween.ReduceMotion ? _y + (y - _y) * (1f - MathF.Exp(-ImGui.GetIO().DeltaTime * 10f)) : y;
        ImGui.SetNextWindowPos(new float2(size.X - margin - width + (width + margin * 2f) * (1f - slid), _y), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(width, 0f), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(12f), S(12f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(4f), S(4f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(6f), S(4f)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, S(6f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Surface.WithAlpha(0.9f).Float4);
        ImGui.PushStyleColor(ImGuiCol.Border, Stroke.Float4);
        ImGui.PushFont(MonoBold, S(12f));
        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoScrollbar
            | ImGuiWindowFlags.AlwaysAutoResize | (_slide.Home && showing ? ImGuiWindowFlags.None : ImGuiWindowFlags.NoInputs);
        PopOut.KeepNextIn();
        if (ImGui.Begin("##coupling", flags))
        {
            Height = ImGui.GetWindowHeight();
            var end = coupling < 0 || coupling >= train.Cars.Count - 1;
            var title = coupling < 0 ? "FRONT OF THE TRAIN" : end ? "REAR OF THE TRAIN"
                : string.Create(CultureInfo.InvariantCulture, $"COUPLING  CAR {coupling + 1} | CAR {coupling + 2}");
            if (OverlayCard.Title(title) && showing)
                close();
            ImGui.BeginDisabled(!worked);
            if (end)
                End(train, coupling < 0 ? 0 : train.Cars.Count - 1, rear: coupling >= 0, send);
            else
                Between(train, coupling, send);
            ImGui.EndDisabled();
        }

        ImGui.End();
        ImGui.PopFont();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(5);
    }

    /// A car as it's named here: its place in the train, and its road number or its kind.
    private static string Named(Train train, int car)
    {
        var vehicle = train.Cars[car];
        return string.Create(CultureInfo.InvariantCulture, $"CAR {car + 1}  ") + (vehicle.RoadNumber.Length > 0 ? vehicle.RoadNumber : vehicle.Def.Name).ToUpperInvariant();
    }

    /// A train's end: the angle cock there, the brake pipe, and whether it's venting.
    private static void End(Train train, int car, bool rear, Action<Command> send)
    {
        var vehicle = train.Cars[car];
        Section(rear ? "REAR OF THE TRAIN" : "FRONT OF THE TRAIN");
        Reading("CAR", Named(train, car), Inner);
        Cock(train, car, rear, "ANGLE COCK", send);
        Reading("BP", string.Create(CultureInfo.InvariantCulture, $"{vehicle.BrakePipe:0} PSI"), Inner);
        var open = vehicle.CockAt(rear) != AngleCock.Closed;
        Reading("AIR", open ? "OPEN: VENTING" : "CLOSED", Inner, open ? Stop : Clear);

        if (rear)
        {
            var hung = vehicle.DeviceAt(rear: true);
            Section("END OF TRAIN");
            Reading("DEVICE", hung switch { EndDevice.Eot => "EOT", EndDevice.Flag => "FLAG", _ => "NONE" }, Inner);
            void Hang(string label, EndDevice device)
            {
                if (hung != device && ImGui.Button(label, new float2(Inner, 0f)))
                    send(new EndDeviceCommand(train.Id, device));
            }

            Hang("ADD EOT", EndDevice.Eot);
            Hang("ADD FLAG", EndDevice.Flag);
            Hang("REMOVE", EndDevice.None);
        }

        // (Its knuckle: one broken where the train parted stays broken at the end it's left on.)
        var broken = vehicle.KnuckleBroken(rear);
        Section("KNUCKLE");
        Reading("KNUCKLE", broken ? "BROKEN" : "GOOD", Inner, broken ? Stop : Clear);
        if (broken && ImGui.Button("FIT A NEW KNUCKLE", new float2(Inner, 0f)))
            send(new KnuckleCommand(train.Id, rear ? train.Cars.Count - 1 : -1));
        Knuckle(train, car, rear, "KNUCKLE", send);
    }

    /// A coupling between two cars: its knuckles, its hose and cocks, and the steps to uncouple it.
    private static void Between(Train train, int k, Action<Command> send)
    {
        var inv = CultureInfo.InvariantCulture;
        var (ahead, behind) = (train.Cars[k], train.Cars[k + 1]);
        var (coupled, hose) = (train.Coupled[k], train.Hose[k]);
        var (aheadCock, behindCock) = (ahead.CockAt(rear: true), behind.CockAt(rear: false));
        var apart = Math.Max(train.Extension[k], 0.0);

        Section(coupled ? "KNUCKLES  COUPLED" : "KNUCKLES  UNCOUPLED");
        Reading("AHEAD", Named(train, k), Inner);
        Reading("BEHIND", Named(train, k + 1), Inner);
        if (coupled)
        {
            var force = train.CouplerForce[k];
            var amount = Units.Imperial ? string.Create(inv, $"{Math.Abs(force) / 4448.2216:0} KLBS") : string.Create(inv, $"{Math.Abs(force) / 1000.0:0} KN");
            Reading("FORCE", (force > 1.0 ? "PULLING  " : force < -1.0 ? "PUSHING  " : "SLACK  ") + amount, Inner);
            if (ImGui.Button("UNCOUPLE", new float2(Inner, 0f)))
                send(new UncoupleCommand(train.Id, k));
            if (hose && (aheadCock != AngleCock.Closed || behindCock != AngleCock.Closed))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Stop.Float4);
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + Inner);
                ImGui.TextWrapped("AIR IS THROUGH: CLOSE THE COCKS AND PART THE HOSE FIRST");
                ImGui.PopTextWrapPos();
                ImGui.PopStyleColor();
            }
        }
        else
            Reading("APART", Units.Length(apart).ToUpperInvariant(), Inner);
        if (train.KnuckleBrokenAt(k))
        {
            Reading("KNUCKLE", "BROKEN", Inner, Stop);
            if (ImGui.Button("FIT A NEW KNUCKLE", new float2(Inner, 0f)))
                send(new KnuckleCommand(train.Id, k));
        }

        // (Uncoupled, each knuckle opened or shut by hand: one open, they couple as they meet.)
        if (!coupled)
        {
            Knuckle(train, k, true, string.Create(inv, $"CAR {k + 1} KNUCKLE"), send);
            Knuckle(train, k + 1, false, string.Create(inv, $"CAR {k + 2} KNUCKLE"), send);
        }

        Section(hose ? "AIR HOSE  JOINED" : "AIR HOSE  PARTED");
        var far = !hose && Math.Abs(train.Extension[k]) > Simulation.HoseJoins;
        ImGui.BeginDisabled(far);
        if (ImGui.Button(hose ? "PART THE HOSE" : far ? "TOO FAR APART TO JOIN" : "JOIN THE HOSE", new float2(Inner, 0f)))
            send(new HoseCommand(train.Id, k, !hose));
        ImGui.EndDisabled();
        Cock(train, k, true, string.Create(inv, $"CAR {k + 1} REAR COCK"), send);
        Cock(train, k + 1, false, string.Create(inv, $"CAR {k + 2} FRONT COCK"), send);
        Reading("PIPE AHEAD", string.Create(inv, $"{ahead.BrakePipe:0} PSI"), Inner);
        Reading("PIPE BEHIND", string.Create(inv, $"{behind.BrakePipe:0} PSI"), Inner);
        var (words, colour) = !hose && (aheadCock != AngleCock.Closed || behindCock != AngleCock.Closed) ? ("COCK OPEN, NO HOSE: VENTING", Stop)
            : !hose || aheadCock == AngleCock.Closed || behindCock == AngleCock.Closed ? ("AIR CUT OFF HERE", Accent)
            : aheadCock == AngleCock.Partial || behindCock == AngleCock.Partial ? ("COCK PART OPEN: AIR THROTTLED", Accent)
            : ("AIR THROUGH", Clear);
        Reading("AIR", words, Inner, colour);

        Section("TO UNCOUPLE");
        Step("1", "CLOSE BOTH ANGLE COCKS", aheadCock == AngleCock.Closed && behindCock == AngleCock.Closed);
        Step("2", "PART THE HOSE", !hose);
        Step("3", "BUNCH THE SLACK, UNCOUPLE", !coupled);
        Step("4", "DRAW THE CARS APART", !coupled && apart > Train.ArmedPast);
    }

    /// A step to uncouple, ticked once it's done.
    private static void Step(string number, string what, bool done) =>
        Reading(number, (done ? "DONE  " : "") + what, Inner, done ? Clear : TextDim);

    /// A car's knuckle at its end towards its train's rear (or front): shut or open.
    private static void Knuckle(Train train, int car, bool rear, string name, Action<Command> send)
    {
        LabelRow(name, "", Inner);
        var half = new float2((Inner - S(4f)) / 2f, 0f);
        var open = train.Cars[car].KnuckleOpen(rear);
        if (Segment($"SHUT##knuckle{car}{rear}", !open, half, Accent) && open)
            send(new KnuckleOpenCommand(train.Id, car, rear, false));
        ImGui.SameLine();
        if (Segment($"OPEN##knuckle{car}{rear}", open, half, Accent) && !open)
            send(new KnuckleOpenCommand(train.Id, car, rear, true));
    }

    /// A car's angle cock at its end towards its train's rear (or front): closed, partly open or open.
    private static void Cock(Train train, int car, bool rear, string name, Action<Command> send)
    {
        LabelRow(name, "", Inner);
        var third = new float2((Inner - S(8f)) / 3f, 0f);
        var now = train.Cars[car].CockAt(rear);
        foreach (var (label, cock) in new[] { ("CLOSED", AngleCock.Closed), ("PARTIAL", AngleCock.Partial), ("OPEN", AngleCock.Open) })
        {
            if (cock != AngleCock.Closed)
                ImGui.SameLine();
            if (Segment($"{label}##cock{car}{rear}", now == cock, third, Accent) && now != cock)
                send(new CockCommand(train.Id, car, rear, cock));
        }
    }
}
