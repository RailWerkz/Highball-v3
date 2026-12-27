using Brutal.ImGuiApi;
using Highball.Input;
using Highball.World;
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
/// change to undo. Nodes not to be edited are squares: red at a tile's edge, yellow at a curve joint. A junction's points and track select
/// the junction instead (EditorScreen.Junctions), and track a junction laid doesn't follow a node: its node isn't dragged.
public sealed partial class EditorScreen
{
    private TrackNode? _selected;
    private List<TrackSegment>? _selectedRun;

    /// The gizmo's arrow being dragged, the way it points (a unit vector, the route's metres), where the node started and has got to,
    /// how far along the arrow it was taken, the runs that follow the node, and the segments they had (not drawn while it's dragged).
    private enum Axis { None, Forward, Across, Free }
    private Axis _dragAxis;
    private (double X, double Z) _dragWay, _dragStart, _dragAt;
    private double _dragGrab;

    /// Moving freely: where the node was taken from, from the node.
    private (double X, double Z) _dragOffset;
    private List<Run>? _dragRuns;
    private readonly HashSet<TrackSegment> _dragHidden = [];

    /// The gizmo's arrows, pixels long; how near the pointer has to be to one to take it, or to a run to select it.
    private const float GizmoPixels = 72f, GizmoPickPixels = 8f, RunPickPixels = 8f;

    /// How far Page Up and Page Down raise and lower the selected node (metres): 2 in, or with Shift 1 ft.
    private const double Nudge = 0.0508, NudgeShift = 0.3048;

    /// Page Up and Page Down raise and lower the selected node (held there: the track graded through it at that height), each press
    /// one change to undo, holding the key repeating it; Home lets it go, back to the height it'd be laid at there (the track beside
    /// it, or the ground under the trackbed).
    private void NudgeInput(TrackNode node, TerrainSource source, bool shift)
    {
        var step = shift ? NudgeShift : Nudge;
        double? height = Bindings.Pressed("Node.Raise") ? node.Y + step : Bindings.Pressed("Node.Lower") ? node.Y - step : null;
        var release = height is null && node.Held && Bindings.Pressed("Node.Release");
        if (height is null && !release)
            return;
        if (release)
        {
            var (x, z) = source.FromRoute((node.X, node.Z));
            height = _world.Track.TrackHeightNear((node.X, node.Z), node) ?? source.GroundAt(x, z);
        }

        BeginChange();
        _world.Track.HoldNode(node, !release, height!.Value);
        EndChange();
    }

    private static readonly Rgba ForwardColor = Rgba.Hex(0xE5484D), AcrossColor = Rgba.Hex(0x3E8EF7);

    /// Once a frame on the Edit page: dragging an arrow moves the node along it; Delete takes away what's selected; otherwise a click
    /// takes an arrow of the selected node's gizmo, or selects the node or run under the pointer (or nothing).
    private void EditInput(bool over, TerrainSource source)
    {
        var io = ImGui.GetIO();
        var (min, max) = _viewport;
        var (origin, size) = (min, max - min);
        if (_selected is { } gone && !_world.Track.Nodes.ContainsKey(gone.Id))
            _selected = null;
        if (_selectedRun is { } run && run.Any(s => !_world.Track.Segments.ContainsKey(s.Id)))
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

            if (Pick(io.MousePos, origin, size, source) is { } ground && _dragAxis == Axis.Free)
            {
                // (Free: anywhere in plan, where the pointer is less where the node was taken from.)
                var p = source.ToRoute(ground.X, ground.Z);
                _dragAt = (p.X - _dragOffset.X, p.Z - _dragOffset.Z);
            }
            else if (Pick(io.MousePos, origin, size, source) is { } ground2)
            {
                var p = source.ToRoute(ground2.X, ground2.Z);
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
            Sfx.Back();
        }

        if (!io.WantTextInput && _selected is { } nudged)
            NudgeInput(nudged, source, io.KeyShift);

        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return;
        if (_editSplit)
        {
            SplitAtPointer(io.MousePos, source, origin, size);
            return;
        }

        if (TakeJunctionArrow(io.MousePos, source, origin, size))
            return;
        // (The selected node itself taken: it's moved freely in plan, both ways at once.)
        var free = _selected is { } taken && AxisUnderPointer(io.MousePos, source, taken, origin, size) == Axis.None && NearestNode(io.MousePos, Editable) == taken;
        if (_selected is { } node && (free ? Axis.Free : AxisUnderPointer(io.MousePos, source, node, origin, size)) is not Axis.None and var axis)
        {
            // (Not if track runs from it round to itself: that couldn't follow it; nor track a junction laid.)
            var runs = Runs(node);
            if (node.Segments.Any(s => !runs.Any(r => r.Segments.Contains(s))) || runs.Any(r => r.Segments.Any(_world.Track.IsLeg)))
                return;
            var forward = Forward(node);
            _dragWay = axis == Axis.Forward ? forward : (-forward.Z, forward.X);
            (_dragAxis, _dragStart, _dragAt, _dragRuns) = (axis, (node.X, node.Z), (node.X, node.Z), runs);
            _dragHidden.Clear();
            foreach (var r in runs)
                _dragHidden.UnionWith(r.Segments);

            // (Where along the arrow it was taken, so the node doesn't jump to the pointer.)
            (_dragGrab, _dragOffset) = (0.0, (0.0, 0.0));
            if (Pick(io.MousePos, origin, size, source) is { } grabbed)
            {
                var p = source.ToRoute(grabbed.X, grabbed.Z);
                _dragGrab = (p.X - node.X) * _dragWay.X + (p.Z - node.Z) * _dragWay.Z;
                _dragOffset = (p.X - node.X, p.Z - node.Z);
            }

            return;
        }

        // (A junction's marks first, then a node, then track: a junction's own selecting the junction.)
        ClearSelection();
        _selectedJunction = JunctionUnderPointer(io.MousePos, source, origin, size);
        if (_selectedJunction is not null)
            return;
        _selected = NearestNode(io.MousePos, Editable);
        if (_selected is not null || SegmentUnderPointer(io.MousePos, source, origin, size) is not { } segment)
            return;
        _selectedJunction = _world.Track.JunctionOfLeg(segment);
        if (_selectedJunction is null)
            _selectedRun = RunOf(segment).Segments;
    }

    /// Whether a click on the Edit page splits the track (Split track) rather than selecting.
    private bool _editSplit;

    /// The track under the pointer split there, as one change; the new node selected. Where it can't be, said why.
    private void SplitAtPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        if (SegmentUnderPointer(mouse, source, origin, size) is not { } segment || Pick(mouse, origin, size, source) is not { } hit)
            return;
        var at = source.ToRoute(hit.X, hit.Z);
        BeginChange();
        var (node, why) = _world.Track.SplitHere(segment, at);
        EndChange();
        if (node is null)
        {
            Say($"Track not split: {why}", RailWerkz.Core.Logging.Log.Level.Warn);
            return;
        }

        ClearSelection();
        _selected = node;
    }

    /// Whether a node's one to edit: placed, and not a junction's (its points, or on track it laid) or a building's.
    private bool Editable(TrackNode node) => !node.Made && _world.Track.JunctionAt(node) is null && !node.Segments.Exists(_world.Track.IsFixed);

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
            _world.Track.TakeUp(run.Segments);
        var (x, z) = source.FromRoute(at);
        _world.Track.MoveNode(node, at.X, node.Held ? node.Y : _world.Track.TrackHeightNear(at, node) ?? source.GroundAt(x, z), at.Z);
        foreach (var (run, parts, inner) in reshaped)
        {
            var first = run.Segments[0];
            LayChain(source, parts, node, run.End, first.TrackType, inner, first.SpeedLimit, first.Name, osmSpeed: false,
                ruleSet: first.RuleSet, ride: new SegmentRide(first.Cant, first.Rail, first.Ties, first.Look), number: first.Number, paved: first.Paved);
        }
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

        if (segments.All(s => s.Building != 0))
        {
            Say("Track not deleted: it goes with its building", RailWerkz.Core.Logging.Log.Level.Warn);
            return;
        }

        BeginChange();
        _world.Track.TakeUp(segments, ends);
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

    /// A ring dot on screen, the editor's mark for something to pick, the same in every tool: blue (NodeColor), white only once it's
    /// selected; filled, a dot in it; faded so far (alpha) for one that'd go down placing.
    private static void RingDot(ImDrawListPtr draw, float2 p, bool picked, bool filled = true, float alpha = 1f)
    {
        var color = (picked ? Rgba.White : NodeColor).WithAlpha(alpha);
        draw.AddCircle(p, S(9f), Rgba.Hex(0x101114, 0.6f), 0, S(4f));
        draw.AddCircle(p, S(9f), color, 0, S(2f));
        if (filled)
            draw.AddCircleFilled(p, S(3.5f), color);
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
                RingDot(draw, at, false, node == hovered);
        }

        if (_selected is not { } selected || selected.Segments.Count == 0)
            return;
        var place = _dragAxis != Axis.None ? _dragAt : (selected.X, selected.Z);
        var forward = _dragAxis is Axis.Forward or Axis.Across ? (_dragAxis == Axis.Forward ? _dragWay : (_dragWay.Z, -_dragWay.X)) : Forward(selected);
        if (Gizmo(source, place, forward, origin, size) is not { } gizmo)
            return;
        var taken = _dragAxis != Axis.None ? _dragAxis : AxisUnderPointer(mouse, source, selected, origin, size);
        if (_dragAxis is Axis.Forward or Axis.Across)
        {
            // (The line it's moving along, faint, either way.)
            var tip = _dragAxis == Axis.Forward ? gizmo.Forward : gizmo.Across;
            var along = tip - gizmo.Middle;
            draw.AddLine(gizmo.Middle - along * 8f, gizmo.Middle + along * 8f, (_dragAxis == Axis.Forward ? ForwardColor : AcrossColor).WithAlpha(0.35f), S(1.5f));
        }

        Arrow(draw, gizmo.Middle, gizmo.Forward, ForwardColor, taken == Axis.Forward);
        Arrow(draw, gizmo.Middle, gizmo.Across, AcrossColor, taken == Axis.Across);
        RingDot(draw, gizmo.Middle, true);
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
}
