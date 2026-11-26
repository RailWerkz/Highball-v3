using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using static Highball.World.TrackGeometry;
using static Highball.World.TrackNetwork;
using Part = Highball.World.TrackPart;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Track tool's Edit page. A click selects a node (one placed, not one made at a tile's edge) or, away from the nodes, the run of
/// track under the pointer (a run: segments through split nodes, from one placed node to the next); a click on nothing lets go. Delete
/// takes away what's selected: a run, or a node and every run from it (a node left with no track goes too).
///
/// The selected node has a gizmo: an arrow forward, the way the track goes there (out of it, at a free end, so dragging it extends the
/// track), and one across it, left and right. Dragging one moves the node along that line only, over the ground. The track either
/// side follows, keeping every joint in line (Reshaped). Let go, the runs are laid again (split at the tiles' edges afresh), as one
/// change to undo. Nodes not to be edited (at tiles' edges, between a join's arcs) are grey.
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

    /// The segments of a run, from one along it both ways through split nodes, and its two ends.
    private static (List<TrackSegment> Segments, TrackNode A, TrackNode B) RunOf(TrackSegment segment)
    {
        var segments = new List<TrackSegment> { segment };
        TrackNode Walk(TrackNode node, TrackSegment from, bool before)
        {
            while (node.Made && node.Segments.Count == 2)
            {
                var next = node.Segments[0] == from ? node.Segments[1] : node.Segments[0];
                if (segments.Contains(next))
                    break;
                if (before)
                    segments.Insert(0, next);
                else
                    segments.Add(next);
                (node, from) = (Other(next, node), next);
            }

            return node;
        }

        var a = Walk(segment.From, segment, true);
        var b = Walk(segment.To, segment, false);
        return (segments, a, b);
    }

    /// A run from a node: its segments in order away from it (through split nodes) to the node at its far end, the way it leaves the
    /// node, the way it leaves its far end (back towards the node), and whether it's all straight.
    private sealed record Run(List<TrackSegment> Segments, TrackNode End, (double X, double Z) AtNode, (double X, double Z) AtEnd, bool Straight);

    /// The runs from a node. (A run back round to the node itself is left out: it can't follow.)
    private static List<Run> Runs(TrackNode node)
    {
        var runs = new List<Run>();
        foreach (var first in node.Segments)
        {
            var (segments, parts) = (new List<TrackSegment>(), new List<Part>());
            var (at, segment) = (node, first);
            while (true)
            {
                segments.Add(segment);
                parts.Add(segment.From == at ? segment.Part : segment.Part.Reversed());
                var next = Other(segment, at);
                at = next;
                if (!next.Made || next.Segments.Count != 2 || next == node)
                    break;
                segment = next.Segments[0] == segment ? next.Segments[1] : next.Segments[0];
            }

            if (at == node)
                continue;
            // (The way to leave the far end: on in line with the track beyond it, where there's one track beyond, so a joint that's
            // kinked is put back in line; else the way the run leaves it.)
            var atEnd = parts[^1].Reversed().StartDirection() ?? (1.0, 0.0);
            if (at.Segments.Count == 2)
            {
                var beyond = at.Segments[0] == segments[^1] ? at.Segments[1] : at.Segments[0];
                if ((beyond.From == at ? beyond.Part.StartDirection() : beyond.Part.Reversed().StartDirection()) is { } away)
                    atEnd = (-away.X, -away.Z);
            }

            runs.Add(new Run(segments, at, parts[0].StartDirection() ?? (1.0, 0.0), atEnd, parts.All(p => !p.Curve)));
        }

        return runs;
    }

    /// The runs from a node with it moved to a place, each as parts from there to its far end (and which joints between them are
    /// inner). Every far end keeps the way it leaves (so what's beyond it stays in line). With track on more than one side, the node
    /// keeps the way the track goes through it too: each side's two arcs meeting smoothly (a biarc), so no joint kinks; a straight
    /// moved along itself stays straight. At a free end (one side), the run bends round to it from its far end, in line there (a
    /// straight moved along itself staying straight); a straight with nothing beyond its far end either just pivots.
    private static List<(Run Run, List<Part> Parts, bool[] Inner)> Reshaped(List<Run> runs, (double X, double Z) at)
    {
        var reshaped = new List<(Run, List<Part>, bool[])>();
        foreach (var run in runs)
        {
            var end = (run.End.X, run.End.Z);
            if (runs.Count < 2)
            {
                // (A straight with nothing beyond its far end just pivots; otherwise it eases out of the far end in line, as a curve.)
                var pivots = run.Straight && run.End.Segments.Count == 1;
                reshaped.Add((run, [pivots ? Part.Straight(at, end) : ArcTo(end, run.AtEnd, at).Reversed()], [false]));
                continue;
            }

            // (Both halves straight: they're in line, so one straight, with no joint.)
            var arcs = Biarc(end, run.AtEnd, at, (-run.AtNode.X, -run.AtNode.Z));
            if (!arcs[0].Curve && !arcs[1].Curve)
                reshaped.Add((run, [Part.Straight(at, end)], [false]));
            else
                reshaped.Add((run, [arcs[1].Reversed(), arcs[0].Reversed()], [true, false]));
        }

        return reshaped;
    }

    /// The way the track goes at a node: out of it at a free end, else along its first segment away from the node.
    private static (double X, double Z) Forward(TrackNode node)
    {
        if (IsFreeEnd(node))
            return EndOf(node).Out;
        var segment = node.Segments[0];
        return (segment.From == node ? segment.Part.StartDirection() : segment.Part.Reversed().StartDirection()) ?? (1.0, 0.0);
    }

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
            DeleteSelectedTrack();

        if (!over || _looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return;
        if (_selected is { } node && AxisUnderPointer(io.MousePos, source, node, origin, size) is not Axis.None and var axis)
        {
            // (Not if track runs from it round to itself: that couldn't follow it.)
            var runs = Runs(node);
            if (node.Segments.Any(s => !runs.Any(r => r.Segments.Contains(s))))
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

        _selected = NodeUnderPointer(io.MousePos, source, origin, size);
        _selectedRun = _selected is null && SegmentUnderPointer(io.MousePos, source, origin, size) is { } segment ? RunOf(segment).Segments : null;
    }

    /// The drag finished: if the node moved, its runs taken up (their segments and split nodes), the node put where it's got to, and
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
            TakeUp(run.Segments);
        var (x, z) = FromRoute(source, at);
        _network.MoveNode(node, at.X, source.HeightAt(x, z), at.Z);
        foreach (var (run, parts, inner) in reshaped)
            LayChain(source, parts, node, run.End, run.Segments[0].TrackType, inner);
        EndChange();
    }

    /// Segments taken away, and the split nodes between them.
    private void TakeUp(IEnumerable<TrackSegment> segments)
    {
        foreach (var segment in segments.ToList())
        {
            _network.RemoveSegment(segment);
            foreach (var end in (ReadOnlySpan<TrackNode>)[segment.From, segment.To])
                if (end.Made && end.Segments.Count == 0 && _network.Nodes.ContainsKey(end.Id))
                    _network.RemoveNode(end);
        }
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
        TakeUp(segments);
        foreach (var end in ends)
            if (end.Segments.Count == 0 && _network.Nodes.ContainsKey(end.Id))
                _network.RemoveNode(end);
        EndChange();
        (_selected, _selectedRun) = (null, null);
    }

    private void EndDrag()
    {
        _dragAxis = Axis.None;
        _dragRuns = null;
        _dragHidden.Clear();
    }

    /// The placed node under the pointer, if one's within EndPickPixels of it on screen.
    private TrackNode? NodeUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        TrackNode? best = null;
        var bestDistance = S(EndPickPixels) * S(EndPickPixels);
        foreach (var node in _visibleNodes)
        {
            if (node.Made || Project(Ground(source, (node.X, node.Z)), origin, size) is not { } at)
                continue;
            var d = at - mouse;
            var distance = d.X * d.X + d.Y * d.Y;
            if (distance < bestDistance)
                (best, bestDistance) = (node, distance);
        }

        return best;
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
        var hovered = _dragAxis == Axis.None ? NodeUnderPointer(mouse, source, origin, size) : null;
        if (_dragRuns is { } runs)
            foreach (var (_, parts, _) in Reshaped(runs, _dragAt))
                foreach (var part in parts)
                    DrawPart(draw, source, part, origin, size, Rgba.White, S(4f));

        foreach (var node in _visibleNodes)
        {
            if (node.Made || node == _selected)
                continue;
            if (Project(Ground(source, (node.X, node.Z)), origin, size) is { } at)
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
        var imperial = RailWerkz.Core.Settings.Settings.Current.Units == RailWerkz.Core.Settings.UnitSystem.Imperial;
        var node = new string[6];
        if (_selected is { } selected)
        {
            var (x, z) = _dragAxis != Axis.None ? _dragAt : (selected.X, selected.Z);
            node[0] = selected.Id.ToString(c);
            node[1] = string.Create(c, $"{x:0.000} m");
            node[2] = string.Create(c, $"{-z:0.000} m");
            node[3] = imperial ? string.Create(c, $"{selected.Y * 3.28084:0.0} ft") : string.Create(c, $"{selected.Y:0.00} m");
            node[4] = _regions.At(x, -z);
            var (i, j) = TileOf((x, z));
            node[5] = TileFiles.NameOf(new Tile(i, j));
        }

        Section("Node");
        DetailRows("##node", ["Id", "East", "North", "Height", "Region", "Tile"], node, width);

        var track = new string[3];
        if (_selectedRun is { Count: > 0 } run)
        {
            var length = run.Sum(s => s.Part.Length);
            track[0] = run[0].TrackType;
            track[1] = imperial ? string.Create(c, $"{length / 0.3048:0} ft") : string.Create(c, $"{length:0.0} m");
            var part = run[0].Part;
            track[2] = !part.Curve ? "Straight"
                : imperial ? string.Create(c, $"{1746.375 / part.Radius:0.0}°   R {part.Radius / 0.3048:0} ft")
                : string.Create(c, $"{1746.375 / part.Radius:0.0}°   R {part.Radius:0} m");
        }

        Section("Track");
        DetailRows("##track", ["Type", "Length", "Curve"], track, width);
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
