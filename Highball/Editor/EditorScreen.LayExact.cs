using Brutal.ImGuiApi;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static Highball.World.TrackGeometry;
using static RailWerkz.UI.Style;
using Part = Highball.World.TrackPart;

namespace Highball.Editor;

/// Laying track exactly (the Track tool's Lay page). A curve drawn to the pointer is free (ending on the pointer, any radius) or,
/// with Exact on, at the degree typed (to a hundredth). And once a line has a way it's going (it's started from a free end, or has a
/// part), a straight or a curve left or right of a length typed can be added to it, as a click would add one: so a curve of a known
/// radius and length can be laid off the end of a track, then a straight after it.
public sealed partial class EditorScreen
{
    private bool _curveExact;
    private float _curveDegree = 2f;

    /// The length of a part added exactly (metres), and the side a curve's added to.
    private float _exactLength = 100f;

    /// The fewest and most degrees a typed curve takes, and the longest part added (metres).
    private const float LeastDegree = 0.05f, MostDegree = 20f, LongestExact = 10000f;

    /// A curve leaving a place along a way, at a radius, bending round towards a point (where it's seen from the centre).
    private static Part CurveAtRadius((double X, double Z) from, (double X, double Z) t, (double X, double Z) to, double radius)
    {
        var (dx, dz) = (to.X - from.X, to.Z - from.Z);
        var (nx, nz) = (-t.Z, t.X);
        var side = dx * nx + dz * nz >= 0 ? 1.0 : -1.0;
        var centre = (X: from.X + nx * side * radius, Z: from.Z + nz * side * radius);
        var start = Math.Atan2(from.Z - centre.Z, from.X - centre.X);
        var end = Math.Atan2(to.Z - centre.Z, to.X - centre.X);
        var turn = Math.Sign(t.X * -Math.Sin(start) + t.Z * Math.Cos(start));
        var sweep = end - start;
        if (turn >= 0)
            while (sweep <= 0) sweep += Math.Tau;
        else
            while (sweep >= 0) sweep -= Math.Tau;
        sweep = Math.Clamp(sweep, -Math.Tau * 0.98, Math.Tau * 0.98);
        var part = new Part(true, from, default, centre, radius, start, sweep, (int)Math.Round(DegreesOf(radius)));
        return part with { To = part.At(1.0) };
    }

    /// A curve leaving a place along a way, at a radius, a length long, to the right (true) or the left.
    private static Part CurveOfLength((double X, double Z) from, (double X, double Z) t, double radius, double length, bool right)
    {
        var (nx, nz) = (-t.Z, t.X);
        var side = right ? 1.0 : -1.0;
        var centre = (X: from.X + nx * side * radius, Z: from.Z + nz * side * radius);
        var start = Math.Atan2(from.Z - centre.Z, from.X - centre.X);
        var turn = Math.Sign(t.X * -Math.Sin(start) + t.Z * Math.Cos(start));
        var sweep = Math.Clamp(turn * length / radius, -Math.Tau * 0.98, Math.Tau * 0.98);
        var part = new Part(true, from, default, centre, radius, start, sweep, (int)Math.Round(DegreesOf(radius)));
        return part with { To = part.At(1.0) };
    }

    /// The curve to the pointer as Curve draws it: exact at the degree typed, or free, ending on the pointer at whatever radius that takes.
    private Part CurveToPointer((double X, double Z) from, (double X, double Z) t, (double X, double Z) to) =>
        _curveExact ? CurveAtRadius(from, t, to, RadiusOf(Math.Clamp(_curveDegree, LeastDegree, MostDegree))) : ArcTo(from, t, to);

    /// The degree typed (to a hundredth), and the radius it is.
    private void DegreeRow(float width)
    {
        ImGui.SetNextItemWidth(width * 0.45f);
        var degree = _curveDegree;
        if (ImGui.InputFloat("##curvedegree", ref degree, 0.25f, 1f, "%.2f°"))
        {
            _curveDegree = Math.Clamp(degree, LeastDegree, MostDegree);
            if (_trackMode == TrackMode.Curve)
                _curveExact = true;
        }
        ImGui.SameLine();
        ImGui.TextColored(TextDim.Float4, "R " + Units.Radius(RadiusOf(_curveDegree)));
    }

    /// The Lay page's exact rows: with Curve, Free or Exact (and the degree, with its radius); then, once the line being laid
    /// has a way it's going, a length and Straight, Curve left and Curve right to add a part of it.
    private void ExactRows(float width)
    {
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        if (_trackMode == TrackMode.Curve)
        {
            Section("Curvature");
            if (Segment("Free##curveexact", !_curveExact, half, Accent))
                _curveExact = false;
            ImGui.SameLine();
            if (Segment("Exact##curveexact", _curveExact, half, Accent))
                _curveExact = true;
            // (Always there: a degree typed is laid exactly.)
            DegreeRow(width);
        }

        if (_trackMode is not (TrackMode.Straight or TrackMode.Curve) || !Laying || LineEnd().Direction is not { } way)
            return;
        Section("Add exactly");
        var perUnit = Units.Imperial ? Units.MetresPerFoot : 1.0;
        var shown = (float)(_exactLength / perUnit);
        ImGui.SetNextItemWidth(width * 0.45f);
        if (ImGui.InputFloat("##exactlength", ref shown, 10f, 100f, Units.Imperial ? "%.1f ft" : "%.1f m"))
            _exactLength = Math.Clamp((float)(shown * perUnit), 1f, LongestExact);
        // (A curve added is at the degree typed: typed here, unless it's just above.)
        if (_trackMode != TrackMode.Curve)
            DegreeRow(width);
        var radius = RadiusOf(Math.Clamp(_curveDegree, LeastDegree, MostDegree));
        var three = new float2((width - S(16f)) / 3f, 0f);
        var from = LineEnd().At;
        Part? added = null;
        if (ImGui.Button("Straight##exact", three))
            added = Part.Straight(from, (from.X + way.X * _exactLength, from.Z + way.Z * _exactLength));
        ImGui.SameLine();
        if (ImGui.Button("Curve left##exact", three))
            added = CurveOfLength(from, way, radius, _exactLength, false);
        ImGui.SameLine();
        if (ImGui.Button("Curve right##exact", three))
            added = CurveOfLength(from, way, radius, _exactLength, true);
        if (added is { } part)
        {
            _laying.Add(part);
            _layingTo.Add(null);
        }
    }
}
