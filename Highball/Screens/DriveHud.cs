using System.Globalization;
using Brutal.ImGuiApi;
using Highball.Sim;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// F1 in a game: driving the train, with the mouse, along the bottom of the screen. Its speed and whether the camera follows it (Follow:
/// ChaseCamera), then the lead engine's controls (sent to every engine in it): the reverser (R, N, F), the throttle (idle, notches 1 to
/// 8) and the sanders, the dynamic brake (taken up, the throttle's put to
/// idle; the throttle opened, it's let off), the train's air brake (released to full service; emergency), the engines' independent
/// brake, every car's handbrake, and the lead engine's lights (its headlight front and rear: off, dim, bright; its ditch lights; Adjust
/// opens its kind's lamps' settings, LocoLightsWindow); then
/// what the brakes and engines are doing (the brake pipe's and the lead's brake cylinder's
/// pressures, the engines' pull) and the one thing most worth the driver's notice.
public sealed class DriveHud
{
    public bool Shown { get; private set; }

    /// Whether the camera follows the train.
    public bool Follow { get; private set; }

    /// The lead engine's lamps' settings (Adjust, under Lights).
    private readonly LocoLightsWindow _lights = new();

    public void Update()
    {
        if (ImGui.IsKeyPressed(ImGuiKey.F1, false))
            Shown = !Shown;
    }

    /// Drawn for a train (what it's doing: its speed, brakes and pull, its handbrakes set), with this player's controls for it (set here,
    /// sent as they change), and what's done when its handbrakes are set or let off (on: set).
    public void Draw(float2 size, Train? train, TrainControls c, Action<bool> handbrakes)
    {
        _lights.Draw(size, Shown ? train : null);
        if (!Shown || train is null)
            return;
        var column = S(150f);
        var width = column * 7f + S(16f) * 8f;
        ImGui.SetNextWindowPos(new float2((size.X - width) * 0.5f, size.Y - S(24f)), ImGuiCond.Always, new float2(0f, 1f));
        ImGui.SetNextWindowSize(new float2(width, 0f), ImGuiCond.Always);
        ImGui.SetNextWindowBgAlpha(0.72f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(16f), S(12f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(16f), S(6f)));
        if (ImGui.Begin("##drive", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.AlwaysAutoResize))
        {
            var lead = train.Cars[0];
            var inv = CultureInfo.InvariantCulture;

            // (Speed, and the reverser.)
            Column(column, "Speed", () =>
            {
                ImGui.PushFont(MonoBold, S(26f));
                ImGui.Text(Units.Speed(Math.Abs(train.Speed)));
                ImGui.PopFont();
                var third = new float2((column - S(8f)) / 3f, 0f);
                foreach (var (label, way) in new[] { ("R", -1), ("N", 0), ("F", 1) })
                {
                    if (way != -1)
                        ImGui.SameLine(0f, S(4f));
                    if (Segment(label + "##reverser", c.Reverser == way, third, Accent))
                        c.Reverser = way;
                }

                if (Segment("Follow##follow", Follow, new float2(column, 0f), Accent))
                    Follow = !Follow;
            });

            Column(column, "Throttle", () =>
            {
                var notch = c.Notch;
                ImGui.SetNextItemWidth(column);
                if (ImGui.SliderInt("##throttle", ref notch, 0, TrainControls.Notches, notch == 0 ? "Idle" : "Notch %d"))
                {
                    c.Notch = notch;
                    if (notch > 0)
                        c.Dynamic = 0.0;
                }

                if (Segment("Sand##sand", c.Sand, new float2(column, 0f), Accent))
                    c.Sand = !c.Sand;
            });

            Column(column, "Dynamic brake", () =>
            {
                if (Percent("##dynamic", c.Dynamic, column, "Off") is { } dynamic)
                {
                    c.Dynamic = dynamic;
                    if (dynamic > 0.0)
                        c.Notch = 0;
                }
            });

            Column(column, "Train brake", () =>
            {
                if (Percent("##automatic", c.Automatic, column, "Release") is { } automatic)
                    c.Automatic = automatic;
                if (Segment("Emergency##emergency", c.Emergency, new float2(column, 0f), Stop))
                    c.Emergency = !c.Emergency;
            });

            Column(column, "Independent", () =>
            {
                if (Percent("##independent", c.Independent, column, "Release") is { } independent)
                    c.Independent = independent;
            });

            Column(column, "Handbrakes", () =>
            {
                var set = train.Cars.Count(car => car.Handbrake);
                var half = new float2((column - S(4f)) * 0.5f, 0f);
                if (ImGui.Button("Set all", half))
                    handbrakes(true);
                ImGui.SameLine(0f, S(4f));
                if (ImGui.Button("Release", half))
                    handbrakes(false);
                ImGui.TextColored(TextDim.Float4, string.Create(inv, $"{set} of {train.Cars.Count} set"));
            });

            Column(column, "Lights", () =>
            {
                c.Front = Switch("Front", c.Front, column);
                c.Rear = Switch("Rear", c.Rear, column);
                var half = new float2((column - S(4f)) * 0.5f, 0f);
                if (Segment("Ditch##ditch", c.Ditch, half, Accent))
                    c.Ditch = !c.Ditch;
                ImGui.SameLine(0f, S(4f));
                if (Segment("Adjust##locolights", _lights.Shown, half, Accent))
                    _lights.Shown = !_lights.Shown;
            });

            // (What the brakes and the engines are doing, under them.)
            ImGui.NewLine();
            var pull = train.Traction - Math.Sign(train.Speed) * train.Dynamic;
            ImGui.TextColored(TextDim.Float4, string.Create(inv,
                $"Brake pipe {lead.BrakePipe:0} psi    Brake cylinder {lead.Cylinder:0} psi    {(train.Dynamic > 1.0 ? "Dynamic" : "Pull")} {Force(train.Dynamic > 1.0 ? train.Dynamic : Math.Abs(pull))}"));
            if (Warning(train, c) is { } warning)
            {
                ImGui.SameLine(0f, S(24f));
                ImGui.TextColored(Stop.Float4, warning);
            }
        }

        ImGui.End();
        ImGui.PopStyleVar(2);
    }

    /// The one thing most worth the driver's notice, if there's anything: the train in emergency, its wheels spinning, no engine making
    /// power, or sanding with no sand left.
    private static string? Warning(Train train, TrainControls c)
    {
        var engines = train.Cars.Select(car => car.Systems).OfType<LocoSystems>().ToList();
        if (c.Emergency)
            return "In emergency";
        if (engines.Any(e => e.WheelSlip > 0.05))
            return "Wheel slip";
        if (engines.Count > 0 && !engines.Any(e => e.MakesPower))
            return "No engine on line";
        if (c.Sand && engines.Any(e => e.ControlPowered && e.Sand <= 0.0))
            return "Out of sand";
        return null;
    }

    /// A control's column: its name over it.
    private static void Column(float width, string name, Action draw)
    {
        ImGui.BeginGroup();
        ImGui.TextColored(TextDim.Float4, name);
        ImGui.PushItemWidth(width);
        draw();
        ImGui.PopItemWidth();
        ImGui.EndGroup();
        ImGui.SameLine();
    }

    /// A headlight's switch: its end's name, then Off, Dim and Bright, the one it's at lit.
    private static Headlight Switch(string end, Headlight at, float width)
    {
        var third = new float2((width - S(8f)) / 3f, 0f);
        ImGui.TextColored(TextDim.Float4, end);
        foreach (var (label, setting) in new[] { ("Off", Headlight.Off), ("Dim", Headlight.Dim), ("Bright", Headlight.Bright) })
        {
            if (setting != Headlight.Off)
                ImGui.SameLine(0f, S(4f));
            if (Segment($"{label}##{end}", at == setting, third, Accent))
                at = setting;
        }

        return at;
    }

    /// A handle from 0 to 1, shown as a percentage (none: its name for that); its new place if it's moved.
    private static double? Percent(string id, double value, float width, string none)
    {
        var percent = (float)(value * 100.0);
        ImGui.SetNextItemWidth(width);
        return ImGui.SliderFloat(id, ref percent, 0f, 100f, percent <= 0f ? none : "%.0f%%") ? percent / 100.0 : null;
    }

    /// A force as the units set show it: thousands of pounds, or kilonewtons.
    private static string Force(double newtons) => Units.Imperial
        ? string.Create(CultureInfo.InvariantCulture, $"{newtons / 4448.2216:0} klbf")
        : string.Create(CultureInfo.InvariantCulture, $"{newtons / 1000.0:0} kN");
}
