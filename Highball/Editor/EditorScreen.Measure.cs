using System.Globalization;
using Brutal.ImGuiApi;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// Measure (3D): each click on the ground adds a point; the line through them is drawn, and its panel shows the whole length, the last
/// leg's length, rise and grade, and the radius and degree of the curve through the last three points (in plan). Backspace takes the
/// last point back; Clear takes them all. Each click says the totals in the Console.
public sealed partial class EditorScreen
{
    /// The points clicked, in the world (as the ground under the pointer is).
    private readonly List<(double X, double Y, double Z)> _measured = [];

    private void MeasureInput(bool over)
    {
        if (_tool != Tool.Measure || !_world3D)
            return;
        var io = ImGui.GetIO();
        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Backspace, false) && _measured.Count > 0)
            _measured.RemoveAt(_measured.Count - 1);
        if (!over || _fly.Looking || _pointerGround is not { } ground || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return;
        _measured.Add(ground);
        if (_measured.Count >= 2)
            Say($"Measured {MeasureSummary()}");
    }

    private static double Plan((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
        Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));

    /// The radius of the circle through three points in plan, or null if they're in a line.
    private static double? RadiusThrough((double X, double Y, double Z) a, (double X, double Y, double Z) b, (double X, double Y, double Z) c)
    {
        var (ab, bc, ca) = (Plan(a, b), Plan(b, c), Plan(c, a));
        var cross = (b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X);
        return Math.Abs(cross) < 1e-6 ? null : ab * bc * ca / (2.0 * Math.Abs(cross));
    }

    /// The degree of a curve of a radius (arc definition: the angle a 100 ft arc turns through).
    private static double DegreeOf(double radius) => 5729.578 / (radius / Units.MetresPerFoot);

    private string MeasureSummary()
    {
        var total = 0.0;
        for (var k = 1; k < _measured.Count; k++)
            total += Plan(_measured[k - 1], _measured[k]);
        var (a, b) = (_measured[^2], _measured[^1]);
        var leg = Plan(a, b);
        var rise = b.Y - a.Y;
        var c = CultureInfo.InvariantCulture;
        var text = string.Create(c, $"{Units.Distance(total)}, last leg {Units.Length(leg)}, {(rise >= 0 ? "+" : "-")}{Units.Height(Math.Abs(rise))} ({(leg > 0 ? rise / leg * 100.0 : 0.0):0.00} %)");
        if (_measured.Count >= 3 && RadiusThrough(_measured[^3], a, b) is { } r)
            text += string.Create(c, $", radius {Units.Radius(r)} ({DegreeOf(r):0.00}°)");
        return text;
    }

    private void DrawMeasureWindow()
    {
        var width = S(340f);
        if (!BeginToolWindow("Measure", ref width))
            return;
        var c = CultureInfo.InvariantCulture;
        var total = 0.0;
        for (var k = 1; k < _measured.Count; k++)
            total += Plan(_measured[k - 1], _measured[k]);
        var rows = new List<(string, string)> { ("Points", _measured.Count.ToString(c)), ("Length", Units.Distance(total)) };
        if (_measured.Count >= 2)
        {
            var (a, b) = (_measured[^2], _measured[^1]);
            var leg = Plan(a, b);
            rows.Add(("Last leg", Units.Length(leg)));
            rows.Add(("Rise", (b.Y >= a.Y ? "+" : "-") + Units.Height(Math.Abs(b.Y - a.Y))));
            rows.Add(("Grade", string.Create(c, $"{(leg > 0 ? (b.Y - a.Y) / leg * 100.0 : 0.0):0.00} %")));
        }

        if (_measured.Count >= 3 && RadiusThrough(_measured[^3], _measured[^2], _measured[^1]) is { } r)
        {
            rows.Add(("Radius", Units.Radius(r)));
            rows.Add(("Degree", string.Create(c, $"{DegreeOf(r):0.00}°")));
        }

        Rows("##measure", [.. rows], width);
        ImGui.Spacing();
        ImGui.BeginDisabled(_measured.Count == 0);
        if (ImGui.Button("Clear##measure", new float2(width, 0f)))
            _measured.Clear();
        ImGui.EndDisabled();
        EndToolWindow();
    }

    /// The measured line in the view: its legs and its points.
    private void DrawMeasured(ImDrawListPtr draw)
    {
        if (_tool != Tool.Measure || !_world3D || _measured.Count == 0)
            return;
        var (min, max) = _viewport;
        var (origin, size) = (min, max - min);
        draw.PushClipRect(min, max, true);
        float2? last = null;
        foreach (var p in _measured)
        {
            var at = Project((p.X, p.Y + 0.3, p.Z), origin, size);
            if (at is { } here && last is { } before)
                draw.AddLine(before, here, Rgba.Hex(0xF2D43D), S(2.5f));
            if (at is { } dot)
            {
                draw.AddCircleFilled(dot, S(4.5f), Rgba.Hex(0xF2D43D));
                draw.AddCircle(dot, S(4.5f), Rgba.Hex(0x101114), 0, 1f);
            }

            last = at;
        }

        draw.PopClipRect();
    }
}
