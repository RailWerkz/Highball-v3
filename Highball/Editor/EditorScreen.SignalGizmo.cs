using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The selected signal's gizmo (on the ground, not a bridge): an arrow along the track (red) sliding its mast along from its joint, and
/// one across it (blue) taking it nearer the track or further out. Let go, it's changed as one change to undo.
public sealed partial class EditorScreen
{
    private enum SignalHandle { None, Along, Across }
    private SignalHandle _signalHandle;
    private TrackSignal? _signalFrom, _signalTo;
    private double _signalGrab;

    /// The selected signal's arrows on screen, if it's on the ground: its mast's foot, the tip along the track, the tip across it.
    private (float2 Middle, float2 Along, float2 Across)? SignalGizmo(TrackSignal signal, TerrainSource source, float2 origin, float2 size)
    {
        if (_world.Track.MastOf(signal) is not { OnBridge: false } mast)
            return null;
        return Gizmo(source, mast.At, mast.Way, origin, size) is { } g ? (g.Middle, g.Forward, g.Across) : null;
    }

    /// The signal gizmo's input: a drag carried on (let go, the change made), or a click on an arrow taking it. Whether it had the pointer.
    private bool SignalGizmoInput(bool over, TerrainSource source, float2 origin, float2 size)
    {
        var mouse = ImGui.GetIO().MousePos;
        if (_signalHandle != SignalHandle.None && _signalFrom is { } start)
        {
            if (Pick(mouse, origin, size, source) is { } ground && _world.Track.MastOf(start) is { } mast)
            {
                var p = source.ToRoute(ground.X, ground.Z);
                var (dx, dz) = (p.X - mast.At.X, p.Z - mast.At.Z);
                var side = JunctionGeometry.SideOf(mast.Way, start.Side);
                var (outNow, alongNow) = (start.Out > 0.0 ? start.Out : start.Dwarf ? TrackNetwork.DwarfOffset : TrackNetwork.MastOffset, start.Along);
                _signalTo = _signalHandle == SignalHandle.Along
                    ? start with { Along = Math.Clamp(alongNow + dx * mast.Way.X + dz * mast.Way.Z - _signalGrab, -TrackNetwork.MostAlong, TrackNetwork.MostAlong) }
                    : start with { Out = Math.Clamp(outNow + dx * side.X + dz * side.Z - _signalGrab, TrackNetwork.LeastOut, TrackNetwork.MostOut) };
            }

            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                return true;
            var to = _signalTo;
            (_signalHandle, _signalFrom, _signalTo) = (SignalHandle.None, null, null);
            if (to is not null && (to.Out != start.Out || to.Along != start.Along) && SignalKept())
            {
                BeginChange();
                _world.Track.Replace(start, to);
                EndChange();
                _selectedSignal = to;
            }

            return true;
        }

        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) || !SignalKept() || _selectedSignal is not { } selected
            || SignalGizmo(selected, source, origin, size) is not { } gizmo || Pick(mouse, origin, size, source) is not { } grabbed
            || _world.Track.MastOf(selected) is not { } at)
            return false;
        var (alongPick, acrossPick) = (DistanceToLine(mouse, gizmo.Middle, gizmo.Along), DistanceToLine(mouse, gizmo.Middle, gizmo.Across));
        if (alongPick > S(GizmoPickPixels) && acrossPick > S(GizmoPickPixels))
            return false;
        var q = source.ToRoute(grabbed.X, grabbed.Z);
        var (gx, gz) = (q.X - at.At.X, q.Z - at.At.Z);
        var away = JunctionGeometry.SideOf(at.Way, selected.Side);
        _signalHandle = alongPick <= acrossPick ? SignalHandle.Along : SignalHandle.Across;
        _signalGrab = _signalHandle == SignalHandle.Along ? gx * at.Way.X + gz * at.Way.Z : gx * away.X + gz * away.Z;
        (_signalFrom, _signalTo) = (selected, selected);
        return true;
    }

    /// The selected signal's gizmo (where it's being dragged to), the arrow under the pointer or being dragged lit.
    private void DrawSignalGizmo(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        if (!SignalKept() || (_signalTo ?? _selectedSignal) is not { } signal || SignalGizmo(signal, source, origin, size) is not { } g)
            return;
        var mouse = ImGui.GetIO().MousePos;
        var idle = _signalHandle == SignalHandle.None;
        if (_signalTo is { } moving && _world.Track.MastOf(moving) is { } at)
            Mast(draw, source, at.At, at.Way, moving.Heads, Rgba.White, false, 0.6f, origin, size);
        Arrow(draw, g.Middle, g.Along, ForwardColor, _signalHandle == SignalHandle.Along || idle && DistanceToLine(mouse, g.Middle, g.Along) <= S(GizmoPickPixels));
        Arrow(draw, g.Middle, g.Across, AcrossColor, _signalHandle == SignalHandle.Across || idle && DistanceToLine(mouse, g.Middle, g.Across) <= S(GizmoPickPixels));
    }
}
