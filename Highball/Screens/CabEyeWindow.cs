using Brutal.ImGuiApi;
using Highball.Sim;
using RailWerkz.Core.Logging;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// In the cab view of a vehicle whose file has no Cab At yet (or asks for it: Cab Eye="true"): where the engineer's eye is in the cab, moved by hand. A plan of the cab's end of the vehicle seen from above (its
/// front up) with the eye on it, dragged across and along; a bar beside it for its height, dragged up and down (Shift held: a fifth as
/// far). The camera moves with it as it's dragged; each time it's let go the place is logged (as Vehicle.xml's Cab At would have it).
public sealed class CabEyeWindow
{
    /// The eye's place for each kind of vehicle as it's been moved (its id's), till the game's left.
    private readonly Dictionary<string, (double X, double Y, double Z)> _eyes = [];

    /// How much of the vehicle the plan shows (metres: across it, back from its front), and how much height the bar does.
    private const float Across = 4f, Back = 6f, Low = 2.5f, High = 5f;

    /// How far across its body and how tall a road engine's drawn on the plan (metres).
    private const float BodyWidth = 3.1f;

    /// The eye for a kind of vehicle: as it's been moved, else its file's.
    public (double X, double Y, double Z) Eye(VehicleDef def) => _eyes.TryGetValue(def.Id, out var eye) ? eye : def.CabEye;

    /// The window, for the vehicle ridden in (side: which way its X goes on the screen, +1 to the right looking ahead along it).
    public void Draw(float2 size, VehicleDef def, float side)
    {
        var eye = Eye(def);
        var half = (float)(def.Length * 0.5);
        var scale = S(52f);
        var plan = new float2(Across * scale, Back * scale);
        var bar = new float2(S(44f), plan.Y);
        ImGui.SetNextWindowPos(new float2(size.X - plan.X - bar.X - S(120f), size.Y * 0.18f), ImGuiCond.FirstUseEver);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(16f), S(14f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(10f), S(8f)));
        if (ImGui.Begin($"{def.Name} cab eye###cabeye", ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.AlwaysAutoResize))
        {
            var list = ImGui.GetWindowDrawList();
            var fine = ImGui.GetIO().KeyShift ? 0.2f : 1f;
            var delta = ImGui.GetIO().MouseDelta * fine;
            var moved = eye;

            // (The plan: the vehicle's end, its front at the top, the eye a ring on it.)
            var corner = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##cabplan", plan);
            var planActive = ImGui.IsItemActive();
            var planHovered = ImGui.IsItemHovered();
            if (planActive)
                moved = (Math.Clamp(moved.X + side * delta.X / scale, -Across * 0.5, Across * 0.5), moved.Y, Math.Clamp(moved.Z - delta.Y / scale, half - Back, half));
            float2 OnPlan(double x, double z) => corner + new float2(plan.X * 0.5f + side * (float)x * scale, (float)(half - z) * scale);
            list.AddRectFilled(corner, corner + plan, Surface, S(4f));
            for (var m = 1; m < Back; m++)
                list.AddLine(OnPlan(-Across * 0.5, half - m), OnPlan(Across * 0.5, half - m), Stroke.WithAlpha(0.35f));
            list.AddLine(OnPlan(0, half), OnPlan(0, half - Back), Stroke.WithAlpha(0.35f));
            var (bodyA, bodyB) = (OnPlan(-BodyWidth * 0.5, half), OnPlan(BodyWidth * 0.5, half - Back));
            list.AddRect(new float2(MathF.Min(bodyA.X, bodyB.X), bodyA.Y), new float2(MathF.Max(bodyA.X, bodyB.X), bodyB.Y + S(2f)), StrokeStrong, 0f, ImDrawFlags.None, S(2f));
            var tip = OnPlan(0, half) + new float2(0f, S(6f));
            list.AddTriangleFilled(tip, tip + new float2(-S(7f), S(10f)), tip + new float2(S(7f), S(10f)), TextDim);
            var dot = OnPlan(moved.X, moved.Z);
            var lit = planActive || planHovered ? Accent : Text;
            list.AddLine(new float2(corner.X, dot.Y), new float2(corner.X + plan.X, dot.Y), lit.WithAlpha(0.4f));
            list.AddLine(new float2(dot.X, corner.Y), new float2(dot.X, corner.Y + plan.Y), lit.WithAlpha(0.4f));
            list.AddCircleFilled(dot, S(7f), lit);
            list.AddCircle(dot, S(11f), lit, 0, S(2f));
            list.AddRect(corner, corner + plan, Stroke, S(4f));

            // (The bar: its height, the eye's a line across it.)
            ImGui.SameLine();
            var top = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##cabheight", bar);
            var barActive = ImGui.IsItemActive();
            var barHovered = ImGui.IsItemHovered();
            var barScale = bar.Y / (High - Low);
            if (barActive)
                moved = (moved.X, Math.Clamp(moved.Y - delta.Y / barScale, Low, High), moved.Z);
            list.AddRectFilled(top, top + bar, Surface, S(4f));
            for (var m = 3; m < High; m++)
                list.AddLine(top + new float2(0f, (High - m) * barScale), top + new float2(bar.X, (High - m) * barScale), Stroke.WithAlpha(0.35f));
            var level = top.Y + (float)(High - moved.Y) * barScale;
            var barLit = barActive || barHovered ? Accent : Text;
            list.AddRectFilled(new float2(top.X + S(4f), level - S(3f)), new float2(top.X + bar.X - S(4f), level + S(3f)), barLit, S(2f));
            list.AddRect(top, top + bar, Stroke, S(4f));

            // (Where it is now, to read.)
            ImGui.PushStyleColor(ImGuiCol.Text, TextDim);
            ImGui.Text(FormattableString.Invariant($"X {moved.X:0.000}   Y {moved.Y:0.000}   Z {moved.Z:0.000}"));
            ImGui.PopStyleColor();

            if (moved != eye)
                _eyes[def.Id] = moved;
            if (!planActive && !barActive && _dragging)
                Log.Info(FormattableString.Invariant($"Cab eye for {def.Id}: <Cab At=\"{moved.X:0.000} {moved.Y:0.000} {moved.Z:0.000}\" />"));
            _dragging = planActive || barActive;
        }

        ImGui.End();
        ImGui.PopStyleVar(2);
    }

    private bool _dragging;
}
