using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Surfaces page's parking bays (World.BayRow), on the surface selected: a row drawn by two clicks along its back line (the bays
/// standing off it toward the surface's middle, or both sides of it, a double row), selected once it's drawn; Fill laying double rows
/// across the whole surface; Clear taking them all away. A click on a row's back line selects it, its ends ringed; an end dragged
/// moves it, set once let go; the window's settings change the row selected (else the next one drawn), Flip side puts its bays on the
/// other side of its back line, Mirror leans them the other way along it; Delete takes the selected row away. Its ends, drawn or
/// dragged, snap as a surface's corners do (to a road's node or a crossing road's end, or a surface's corner). Each change one change
/// to undo, with the surface.
public sealed partial class EditorScreen
{
    /// The settings a row's drawn in (or the selected one has): its angle, whether it's double, its bays' width and depth.
    private static readonly string[] BayAngles = ["90°", "60°", "45°"];
    private string _bayAngle = BayAngles[0];
    private bool _bayDouble;
    private float _bayWidth = (float)BayRow.UsualWidth, _bayDepth = (float)BayRow.UsualDepth;

    /// Whether a row's being drawn (and where it started, once it has); the row selected (its number on the surface, -1: none), the end
    /// of it being dragged (0 its A, 1 its B, -1 none) and where it's got to.
    private bool _bayDrawing;
    private (double X, double Z)? _bayStart;
    private int _selectedBay = -1, _bayEnd = -1;
    private (double X, double Z) _bayDragAt;

    private int BayAngle => int.Parse(_bayAngle.TrimEnd('°'), System.Globalization.CultureInfo.InvariantCulture);

    /// The selected surface's bays in the window: the row settings (the selected row's, changed as they're changed), then Draw row,
    /// Fill and Clear.
    private void BaySettings(RoadArea area, float width)
    {
        Section("Bays");
        var row = _selectedBay >= 0 && _selectedBay < area.Bays.Length ? area.Bays[_selectedBay] : null;
        if (row is not null && !ImGui.IsAnyItemActive())
            (_bayAngle, _bayDouble, _bayWidth, _bayDepth) = ($"{row.Angle}°", row.Double, (float)row.Width, (float)row.Depth);
        var changed = Choice("Angle", "##bayangle", BayAngles, ref _bayAngle, width);
        var wasDouble = _bayDouble;
        Toggle("##baydouble", "Double row (back to back)", ref _bayDouble, width);
        changed |= wasDouble != _bayDouble;
        Slider("##baywidth", "Bay width", ref _bayWidth, 2.2f, 4.0f, width, "", true, v => Units.Length(v));
        changed |= ImGui.IsItemDeactivatedAfterEdit();
        ImGui.Dummy(new float2(0f, S(2f)));
        Slider("##baydepth", "Bay depth", ref _bayDepth, 4.0f, 7.0f, width, "", true, v => Units.Length(v));
        changed |= ImGui.IsItemDeactivatedAfterEdit();
        if (changed && row is not null)
            SetBays(area, [.. area.Bays.Select((r, k) => k == _selectedBay ? r with { Angle = BayAngle, Double = _bayDouble, Width = _bayWidth, Depth = _bayDepth } : r)]);

        // (The selected row turned over: its bays on the other side of its back line; or leaning the other way along it, its ends
        // swapped (which swaps its sides too, so its bays are put back on the side they were).)
        if (row is not null)
        {
            ImGui.Dummy(new float2(0f, S(2f)));
            var half = new float2((width - S(8f)) * 0.5f, 0f);
            var selected = _selectedBay;
            ImGui.BeginDisabled(row.Double);
            if (Segment("Flip side##bayflip", false, half, Accent))
            {
                SetBays(area, [.. area.Bays.Select((r, k) => k == selected ? r with { Left = !r.Left } : r)]);
                _selectedBay = selected;
            }
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(row.Angle == 90);
            if (Segment("Mirror##baymirror", false, half, Accent))
            {
                SetBays(area, [.. area.Bays.Select((r, k) => k == selected ? r with { A = r.B, B = r.A, Left = !r.Left } : r)]);
                _selectedBay = selected;
            }
            ImGui.EndDisabled();
        }

        ImGui.Dummy(new float2(0f, S(2f)));
        var third = new float2((width - S(16f)) / 3f, 0f);
        if (Segment("Draw row##baydraw", _bayDrawing, third, Accent))
            (_bayDrawing, _bayStart) = (!_bayDrawing, null);
        ImGui.SameLine();
        if (Segment("Fill##bayfill", false, third, Accent) && BayRow.Fill(area.Corners, BayAngle, _bayWidth, _bayDepth) is { Length: > 0 } filled)
            SetBays(area, filled);
        ImGui.SameLine();
        ImGui.BeginDisabled(area.Bays.Length == 0);
        if (Segment("Clear##bayclear", false, third, Accent))
            SetBays(area, []);
        ImGui.EndDisabled();
    }

    /// A surface's rows of bays changed, as one change to undo; none selected after.
    private void SetBays(RoadArea area, BayRow[] bays)
    {
        BeginChange();
        _world.Roads.SetArea(area, area.Look with { Bays = bays });
        EndChange();
        (_selectedBay, _bayEnd) = (-1, -1);
    }

    /// Editing the selected surface's bays, before its corners: drawing a row, dragging a row's end, Delete with a row selected, a press
    /// on the selected row's end or a click on a row's back line. Whether it took the input.
    private bool BayInput(RoadArea area, bool over, TerrainSource source, float2 origin, float2 size)
    {
        var io = ImGui.GetIO();
        var at = SurfaceSnap(source, origin, size, null, guides: false) is { } snapped ? (snapped.X, snapped.Z) : ((double X, double Z)?)null;
        if (_bayEnd >= 0 && _selectedBay >= 0 && _selectedBay < area.Bays.Length)
        {
            if (at is { } p)
                _bayDragAt = p;
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                return true;
            var moved = area.Bays[_selectedBay] is var r && _bayEnd == 0 ? r with { A = _bayDragAt } : r with { B = _bayDragAt };
            var selected = _selectedBay;
            SetBays(area, [.. area.Bays.Select((row, k) => k == selected ? moved : row)]);
            _selectedBay = selected;
            return true;
        }

        if (_bayDrawing)
        {
            if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false))
            {
                if (_bayStart is not null)
                    Sfx.Back();
                (_bayDrawing, _bayStart) = (false, null);
            }

            if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) || at is not { } p)
                return true;
            if (_bayStart is not { } start)
            {
                _bayStart = p;
                return true;
            }

            // (The bays toward the surface's middle.)
            var (cx, cz) = (area.Corners.Average(c => c.X), area.Corners.Average(c => c.Z));
            var left = JunctionGeometry.LeftOf((p.X - start.X, p.Z - start.Z));
            var row = new BayRow(start, p, BayAngle, _bayDouble, (cx - start.X) * left.X + (cz - start.Z) * left.Z >= 0.0, _bayWidth, _bayDepth);
            SetBays(area, [.. area.Bays, row]);
            (_bayStart, _selectedBay) = (null, area.Bays.Length);
            return true;
        }

        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false) && _selectedBay >= 0 && _selectedBay < area.Bays.Length)
        {
            var doomed = _selectedBay;
            SetBays(area, [.. area.Bays.Where((_, k) => k != doomed)]);
            Sfx.Back();
            return true;
        }

        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return false;
        var mouse = io.MousePos;
        if (_selectedBay >= 0 && _selectedBay < area.Bays.Length)
        {
            var selected = area.Bays[_selectedBay];
            foreach (var (end, place) in (ReadOnlySpan<(int, (double X, double Z))>)[(0, selected.A), (1, selected.B)])
                if (Project(Ground(source, place), origin, size) is { } ring && Distance(ring, mouse) < S(RoadSnapPixels))
                {
                    (_bayEnd, _bayDragAt) = (end, place);
                    return true;
                }
        }

        for (var k = 0; k < area.Bays.Length; k++)
            if (Project(Ground(source, area.Bays[k].A), origin, size) is { } a && Project(Ground(source, area.Bays[k].B), origin, size) is { } b &&
                DistanceToLine(mouse, a, b) < S(RoadSnapPixels))
            {
                (_selectedBay, _bayDrawing) = (k, false);
                return true;
            }

        _selectedBay = -1;
        return false;
    }

    /// The selected surface's rows drawn over it: each back line (the one selected white, its ends ringed, an end being dragged where
    /// it's got to); drawing one, from where it started to the pointer.
    private void DrawBays(ImDrawListPtr draw, RoadArea area, TerrainSource source, float2 origin, float2 size)
    {
        for (var k = 0; k < area.Bays.Length; k++)
        {
            var row = area.Bays[k];
            var picked = k == _selectedBay;
            var (a, b) = picked && _bayEnd >= 0 ? (_bayEnd == 0 ? (_bayDragAt, row.B) : (row.A, _bayDragAt)) : (row.A, row.B);
            DrawPart(draw, source, TrackPart.Straight(a, b), origin, size, picked ? Rgba.White : NodeColor, S(picked ? 3f : 2f));
            if (picked)
                foreach (var end in (ReadOnlySpan<(double X, double Z)>)[a, b])
                    if (Project(Ground(source, end), origin, size) is { } ring)
                        RingDot(draw, ring, false, false);
        }

        if (_bayDrawing && _bayStart is { } start && SurfaceSnap(source, origin, size, null, guides: false) is { } to)
            DrawPart(draw, source, TrackPart.Straight(start, (to.X, to.Z)), origin, size, Rgba.White.WithAlpha(0.6f), S(2f));
    }
}
