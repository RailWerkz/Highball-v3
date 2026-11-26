using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using static Highball.World.TrackGeometry;
using static Highball.World.TrackNetwork;
using Part = Highball.World.TrackPart;
using Run = Highball.World.TrackRun;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Track tool's Edit page. A click selects a node (one placed, not one made) or, away from the nodes, the run of track under the
/// pointer (a run: from one placed node to the next, through the tile edges and joints along it); a click on nothing lets go. Delete
/// takes away what's selected: a run, or a node and every run from it (a node left with no track goes too).
///
/// The selected node has a gizmo: an arrow forward, the way the track goes there (out of it, at a free end, so dragging it extends the
/// track), and one across it, left and right. Dragging one moves the node along that line only, over the ground. The track either
/// side follows, keeping every joint in line (Reshaped). Let go, the runs are laid again (split at the tiles' edges afresh), as one
/// change to undo. Nodes not to be edited are squares: red at a tile's edge, yellow at a joint. A junction's points and track select
/// the junction instead (EditorScreen.Junctions), and track a junction laid doesn't follow a node: its node isn't dragged.
public sealed partial class EditorScreen
{
    private TrackNode? _selected;
    private List<TrackSegment>? _selectedRun;

    /// The gizmo's arrow being dragged, the way it points (a unit vector, the route's metres), where the node started and has got to,
    /// how far along the arrow it was taken, the runs that follow the node, and the segments they had (not drawn while it's dragged).
    private enum Axis { None, Forward, Across }
    private Axis _dragAxis;
    private (double X, double Z) _dragWay, _dragStart, _dragAt;
    private double _dragGrab;
    private List<Run>? _dragRuns;
    private readonly HashSet<TrackSegment> _dragHidden = [];

    /// The gizmo's arrows, pixels long; how near the pointer has to be to one to take it, or to a run to select it.
    private const float GizmoPixels = 72f, GizmoPickPixels = 8f, RunPickPixels = 8f;

    private static readonly Rgba ForwardColor = Rgba.Hex(0xE5484D), AcrossColor = Rgba.Hex(0x3E8EF7);

    /// Once a frame on the Edit page: dragging an arrow moves the node along it; Delete takes away what's selected; otherwise a click
    /// takes an arrow of the selected node's gizmo, or selects the node or run under the pointer (or nothing).
    private void EditInput(bool over, TerrainSource source)
    {
        var io = ImGui.GetIO();
        var (min, max) = _viewport;
        var (origin, size) = (min, max - min);
        if (_selected is { } gone && !_network.Nodes.ContainsKey(gone.Id))
            _selected = null;
        if (_selectedRun is { } run && run.Any(s => !_network.Segments.ContainsKey(s.Id)))
            _selectedRun = null;
        if (!JunctionKept())
            (_selectedJunction, _sliding) = (null, false);

        if (_sliding)
        {
            SlideJunction(io.MousePos, source, origin, size);
            return;
        }

        if (_dragAxis != Axis.None && _selected is { } moving)
        {
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                CommitDrag(source, moving);
                return;
            }

            if (Pick(io.MousePos, origin, size, source) is { } ground)
            {
                var p = ToRoute(source, ground.X, ground.Z);
                var along = (p.X - _dragStart.X) * _dragWay.X + (p.Z - _dragStart.Z) * _dragWay.Z - _dragGrab;
                _dragAt = (_dragStart.X + _dragWay.X * along, _dragStart.Z + _dragWay.Z * along);
            }

            return;
        }

        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false))
        {
            if (_selectedJunction is not null)
                DeleteSelectedJunction(source);
            else
                DeleteSelectedTrack();
        }

        if (!over || _looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return;
        if (TakeJunctionArrow(io.MousePos, source, origin, size))
            return;
        if (_selected is { } node && AxisUnderPointer(io.MousePos, source, node, origin, size) is not Axis.None and var axis)
        {
            // (Not if track runs from it round to itself: that couldn't follow it; nor track a junction laid.)
            var runs = Runs(node);
            if (node.Segments.Any(s => !runs.Any(r => r.Segments.Contains(s))) || runs.Any(r => r.Segments.Any(_network.IsLeg)))
                return;
            var forward = Forward(node);
            _dragWay = axis == Axis.Forward ? forward : (-forward.Z, forward.X);
            (_dragAxis, _dragStart, _dragAt, _dragRuns) = (axis, (node.X, node.Z), (node.X, node.Z), runs);
            _dragHidden.Clear();
            foreach (var r in runs)
                _dragHidden.UnionWith(r.Segments);

            // (Where along the arrow it was taken, so the node doesn't jump to the pointer.)
            _dragGrab = 0.0;
            if (Pick(io.MousePos, origin, size, source) is { } grabbed)
            {
                var p = ToRoute(source, grabbed.X, grabbed.Z);
                _dragGrab = (p.X - node.X) * _dragWay.X + (p.Z - node.Z) * _dragWay.Z;
            }

            return;
        }

        // (A junction's marks first, then a node, then track: a junction's own selecting the junction.)
        (_selected, _selectedRun) = (null, null);
        _selectedJunction = JunctionUnderPointer(io.MousePos, source, origin, size);
        if (_selectedJunction is not null)
            return;
        _selected = NearestNode(io.MousePos, Editable);
        if (_selected is not null || SegmentUnderPointer(io.MousePos, source, origin, size) is not { } segment)
            return;
        _selectedJunction = _network.JunctionOfLeg(segment);
        if (_selectedJunction is null)
            _selectedRun = RunOf(segment).Segments;
    }

    /// Whether a node's one to edit: placed, and not a junction's (its points, or on track it laid).
    private bool Editable(TrackNode node) => !node.Made && _network.JunctionAt(node) is null && !node.Segments.Exists(_network.IsLeg);

    /// The drag finished: if the node moved, its runs taken up (their segments and made nodes), the node put where it's got to, and
    /// the runs laid again to it, as one change.
    private void CommitDrag(TerrainSource source, TrackNode node)
    {
        var runs = _dragRuns;
        var at = _dragAt;
        EndDrag();
        if (runs is null || Math.Abs(at.X - node.X) + Math.Abs(at.Z - node.Z) < 1e-3)
            return;

        BeginChange();
        var reshaped = Reshaped(runs, at);
        foreach (var run in runs)
            _network.TakeUp(run.Segments);
        var (x, z) = FromRoute(source, at);
        _network.MoveNode(node, at.X, source.HeightAt(x, z), at.Z);
        foreach (var (run, parts, inner) in reshaped)
            LayChain(source, parts, node, run.End, run.Segments[0].TrackType, inner);
        EndChange();
    }

    /// What's selected taken away, as one change: a run (and an end of it left with no track), or a node and every run from it (and
    /// the far ends left with none).
    private void DeleteSelectedTrack()
    {
        var segments = new HashSet<TrackSegment>();
        var ends = new HashSet<TrackNode>();
        if (_selected is { } node)
        {
            foreach (var segment in node.Segments.ToList())
            {
                var (run, a, b) = RunOf(segment);
                segments.UnionWith(run);
                ends.UnionWith([a, b]);
            }

            ends.Add(node);
        }
        else if (_selectedRun is { } selected)
        {
            var (run, a, b) = RunOf(selected[0]);
            segments.UnionWith(run);
            ends.UnionWith([a, b]);
        }
        else
            return;

        BeginChange();
        _network.TakeUp(segments, ends);
        EndChange();
        (_selected, _selectedRun) = (null, null);
    }

    private void EndDrag()
    {
        _dragAxis = Axis.None;
        _dragRuns = null;
        _dragHidden.Clear();
    }

    /// The segment under the pointer, if it passes within RunPickPixels of it on screen.
    private TrackSegment? SegmentUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        TrackSegment? best = null;
        var bestDistance = S(RunPickPixels);
        foreach (var segment in _visibleSegments)
        {
            var steps = Steps(source, segment.Part);
            float2? last = null;
            for (var k = 0; k <= steps; k++)
            {
                var at = Project(Ground(source, segment.Part.At(k / (double)steps)), origin, size);
                if (at is { } a && last is { } b)
                {
                    var distance = DistanceToLine(mouse, b, a);
                    if (distance < bestDistance)
                        (best, bestDistance) = (segment, distance);
                }

                last = at;
            }
        }

        return best;
    }

    /// The gizmo at a place on screen, pointing a way: its middle, and the tips of its arrows forward and across (as long as
    /// GizmoPixels where it is).
    private (float2 Middle, float2 Forward, float2 Across)? Gizmo(TerrainSource source, (double X, double Z) at, (double X, double Z) way, float2 origin, float2 size)
    {
        var middle = Ground(source, at);
        if (Project(middle, origin, size) is not { } centre)
            return null;
        var length = S(GizmoPixels) * Along(middle) * 2.0 * MathF.Tan(_camera.FieldOfView * 0.5f) / size.Y;
        var across = (X: -way.Z, Z: way.X);
        if (Project((middle.X + way.X * length, middle.Y, middle.Z + way.Z * length), origin, size) is not { } forward ||
            Project((middle.X + across.X * length, middle.Y, middle.Z + across.Z * length), origin, size) is not { } side)
            return null;
        return (centre, forward, side);
    }

    /// The selected node's arrow under the pointer, if it's near enough to one.
    private Axis AxisUnderPointer(float2 mouse, TerrainSource source, TrackNode node, float2 origin, float2 size)
    {
        if (node.Segments.Count == 0 || Gizmo(source, (node.X, node.Z), Forward(node), origin, size) is not { } gizmo)
            return Axis.None;
        var (forward, across) = (DistanceToLine(mouse, gizmo.Middle, gizmo.Forward), DistanceToLine(mouse, gizmo.Middle, gizmo.Across));
        var pick = S(GizmoPickPixels);
        if (forward > pick && across > pick)
            return Axis.None;
        return forward <= across ? Axis.Forward : Axis.Across;
    }

    private static float DistanceToLine(float2 p, float2 a, float2 b)
    {
        var ab = b - a;
        var t = Math.Clamp(((p.X - a.X) * ab.X + (p.Y - a.Y) * ab.Y) / MathF.Max(ab.X * ab.X + ab.Y * ab.Y, 1e-6f), 0f, 1f);
        var d = p - (a + ab * t);
        return MathF.Sqrt(d.X * d.X + d.Y * d.Y);
    }

    /// The Edit page over the 3D view: every placed node ringed (bigger under the pointer), the runs following a node being dragged,
    /// and the selected node's gizmo.
    private void DrawEdit(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        var mouse = ImGui.GetIO().MousePos;
        var hovered = _dragAxis == Axis.None ? NearestNode(mouse, Editable) : null;
        if (_dragRuns is { } runs)
            foreach (var (_, parts, _) in Reshaped(runs, _dragAt))
                foreach (var part in parts)
                    DrawPart(draw, source, part, origin, size, Rgba.White, S(4f));

        foreach (var node in _visibleNodes)
        {
            if (!Editable(node) || node == _selected)
                continue;
            if (ScreenOf(node) is { } at)
                draw.AddCircle(at, S(node == hovered ? 8f : 6f), NodeColor, 0, S(2f));
        }

        if (_selected is not { } selected || selected.Segments.Count == 0)
            return;
        var place = _dragAxis != Axis.None ? _dragAt : (selected.X, selected.Z);
        var forward = _dragAxis != Axis.None ? (_dragAxis == Axis.Forward ? _dragWay : (_dragWay.Z, -_dragWay.X)) : Forward(selected);
        if (Gizmo(source, place, forward, origin, size) is not { } gizmo)
            return;
        var taken = _dragAxis != Axis.None ? _dragAxis : AxisUnderPointer(mouse, source, selected, origin, size);
        if (_dragAxis != Axis.None)
        {
            // (The line it's moving along, faint, either way.)
            var tip = _dragAxis == Axis.Forward ? gizmo.Forward : gizmo.Across;
            var along = tip - gizmo.Middle;
            draw.AddLine(gizmo.Middle - along * 8f, gizmo.Middle + along * 8f, (_dragAxis == Axis.Forward ? ForwardColor : AcrossColor).WithAlpha(0.35f), S(1.5f));
        }

        Arrow(draw, gizmo.Middle, gizmo.Forward, ForwardColor, taken == Axis.Forward);
        Arrow(draw, gizmo.Middle, gizmo.Across, AcrossColor, taken == Axis.Across);
        draw.AddCircleFilled(gizmo.Middle, S(5f), NodeColor);
        draw.AddCircle(gizmo.Middle, S(9f), NodeColor, 0, S(2f));
    }

    /// An arrow of the gizmo: a shaft and a head, brighter and thicker when it's under the pointer or being dragged.
    private static void Arrow(ImDrawListPtr draw, float2 from, float2 to, Rgba color, bool lit)
    {
        var d = to - from;
        var length = MathF.Sqrt(d.X * d.X + d.Y * d.Y);
        if (length < 1f)
            return;
        d /= length;
        var side = new float2(-d.Y, d.X);
        var (head, half) = (S(12f), S(6f));
        var shade = lit ? color : color.WithAlpha(0.85f);
        draw.AddLine(from, to - d * head * 0.5f, shade, S(lit ? 4f : 3f));
        draw.AddTriangleFilled(to + d * head * 0.5f, to - d * head * 0.5f + side * half, to - d * head * 0.5f - side * half, shade);
    }

    /// The Edit page's details: the node selected (or being dragged), its id, where it is (the projection's metres east and north), its
    /// height, and the region and tile it's in; and the run selected, its track type, length and curve. The rows are there with
    /// nothing selected, empty.
    private void DrawNodeDetails(float width)
    {
        var c = CultureInfo.InvariantCulture;
        var node = new string[6];
        if (_selected is { } selected)
        {
            var (x, z) = _dragAxis != Axis.None ? _dragAt : (selected.X, selected.Z);
            node[0] = selected.Id.ToString(c);
            node[1] = string.Create(c, $"{x:0.000} m");
            node[2] = string.Create(c, $"{-z:0.000} m");
            node[3] = Units.Height(selected.Y);
            node[4] = _regions.At(x, -z);
            var (i, j) = Tiles.Under(x, z);
            node[5] = TileFiles.NameOf(new Tile(i, j));
        }

        Section("Node");
        DetailRows("##node", ["Id", "East", "North", "Height", "Region", "Tile"], node, width);

        var track = new string[3];
        if (_selectedRun is { Count: > 0 } run)
        {
            var length = run.Sum(s => s.Part.Length);
            track[0] = run[0].TrackType;
            track[1] = Units.Length(length);
            var part = run[0].Part;
            track[2] = part.Curve ? CurveLabel(part.Radius) : "Straight";
        }

        Section("Track");
        DetailRows("##track", ["Type", "Length", "Curve"], track, width);

        DrawJunctionDetails(width);
    }

    private static void DetailRows(string id, string[] labels, string[] values, float width)
    {
        if (!ImGui.BeginTable(id, 2, ImGuiTableFlags.SizingFixedFit, new float2(width, 0f)))
            return;
        ImGui.TableSetupColumn("label", ImGuiTableColumnFlags.WidthFixed, S(70f));
        ImGui.TableSetupColumn("value", ImGuiTableColumnFlags.WidthStretch);
        for (var k = 0; k < labels.Length; k++)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextColored(TextDim.Float4, labels[k]);
            ImGui.TableNextColumn();
            ImGui.TextColored(Text.Float4, values[k] ?? "");
        }

        ImGui.EndTable();
    }
}
