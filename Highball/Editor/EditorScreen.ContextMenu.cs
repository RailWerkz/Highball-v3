using Brutal.ImGuiApi;
using Highball.App;
using Highball.Input;
using Highball.World;
using RailWerkz.UI;
using static Highball.World.TrackNetwork;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The right-click menu over the view: a quick right click (let go where it was pressed, soon, without looking round or flying)
/// opens it; holding the right button still looks round (3D) or pans (2D) as before. Its title names what's under the pointer (a
/// signal, an object, a junction, a node, track, a road, or the ground); Select makes that the selection (and brings the Inspector to
/// the front); then the menu bar's own menus that apply to it, the same items as there.
public sealed partial class EditorScreen
{
    /// What the right click's on: the kind, its thing, and its name.
    private readonly record struct Hit(SelKind Kind, object? Thing, string Name);

    private const string ContextMenuId = "##viewcontext";

    /// The right button's press: where, how long ago, how far the mouse has moved since; and what the open menu's for.
    private float2? _rightFrom;
    private double _rightHeld;
    private float _rightMoved;
    private Hit _contextHit;

    /// A click shorter than this (seconds), moving less than this (pixels), opens the menu.
    private const double ContextClickSeconds = 0.4;
    private const float ContextClickPixels = 4f;

    /// Once a frame, after the view's drawn: the right click watched, and the menu drawn while it's open.
    private void ContextMenuInput()
    {
        var io = ImGui.GetIO();
        var mouse = io.MousePos;
        var (min, max) = _viewport;
        var over = !Keyboard.PointerBlocked && mouse.X >= min.X && mouse.Y >= min.Y && mouse.X < max.X && mouse.Y < max.Y;
        // (Not with the board's tool on, where the right button lets go of what's carried; nor while track's being laid.)
        var allowed = _tool != Tool.Board && !Laying;
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            (_rightFrom, _rightHeld, _rightMoved) = (over && allowed ? mouse : null, 0.0, 0f);
        else if (_rightFrom is not null && ImGui.IsMouseDown(ImGuiMouseButton.Right))
        {
            _rightHeld += io.DeltaTime;
            var delta = MouseInput.Delta;
            _rightMoved += MathF.Abs(delta.X) + MathF.Abs(delta.Y) + MathF.Abs(io.MouseDelta.X) + MathF.Abs(io.MouseDelta.Y);
            if (Bindings.Down("Camera.Forward") || Bindings.Down("Camera.Back") || Bindings.Down("Camera.Left") || Bindings.Down("Camera.Right"))
                _rightFrom = null;
        }
        else if (_rightFrom is { } from && ImGui.IsMouseReleased(ImGuiMouseButton.Right))
        {
            _rightFrom = null;
            var near = MathF.Abs(mouse.X - from.X) + MathF.Abs(mouse.Y - from.Y);
            if (over && allowed && _rightHeld < ContextClickSeconds && _rightMoved < S(ContextClickPixels) && near < S(ContextClickPixels))
            {
                _contextHit = HitAt(mouse);
                ImGui.OpenPopup(ContextMenuId);
            }
        }

        DrawContextMenu();
    }

    /// What's under the pointer, first found of: a signal, an object, a junction, a node, track, a road; or the ground.
    private Hit HitAt(float2 mouse)
    {
        if (!_world3D || _world.Terrain is not { } terrain)
            return new Hit(SelKind.None, null, "Map");
        var source = terrain.Source;
        var (origin, size) = (_viewport.Min, _viewport.Max - _viewport.Min);
        if (DerailUnderPointer(mouse, source, origin, size) is { } derail)
            return new Hit(SelKind.Object, derail, $"{ObjectName(derail)} {derail.Id}");
        if (WorkSignUnderPointer(mouse, source, origin, size) is { } sign)
            return new Hit(SelKind.Object, sign, $"{ObjectName(sign)} {sign.Id}");
        if (SignalUnderPointer(mouse, source, origin, size) is { } signal)
            return new Hit(SelKind.Signal, signal, $"Signal {signal.Id}");
        if (BridgeSpanUnderPointer(mouse, source, origin, size) is { } span && SegmentUnderPointer(mouse, source, origin, size) is null)
            return new Hit(SelKind.Object, span, $"Bridge span {span.Id}");
        if ((HouseUnderPointer(mouse, source, origin, size) ?? ObjectUnderPointer(mouse, source, origin, size, o => o.Kind is not (ObjectKind.Derail or ObjectKind.WorkSign))) is { } routeObject)
            return new Hit(SelKind.Object, routeObject, $"{ObjectName(routeObject)} {routeObject.Id}");
        if (JunctionUnderPointer(mouse, source, origin, size) is { } junction)
            return new Hit(SelKind.Junction, junction, NameOf(junction));
        if (NearestNode(mouse, Editable) is { } node)
            return new Hit(SelKind.Node, node, NameOf(node));
        if (SegmentUnderPointer(mouse, source, origin, size) is { } segment)
        {
            if (_world.Track.JunctionOfLeg(segment) is { } leg)
                return new Hit(SelKind.Junction, leg, NameOf(leg));
            var run = RunOf(segment).Segments;
            return new Hit(SelKind.Run, run, RunLabel(run));
        }

        if (RoadUnderPointer(mouse, source, origin, size) is { } road)
            return new Hit(SelKind.Road, road, $"Road {road.Id}");
        if (Pick(mouse, origin, size, source) is { } ground)
        {
            var p = source.ToRoute(ground.X, ground.Z);
            if (_world.Roads.AreasNear(p, 0.0).FirstOrDefault(a => a.Building == 0 && Outline.Contains(a.Corners, p)) is { } area)
                return new Hit(SelKind.Area, area, $"Surface {area.Id}");
        }

        return new Hit(SelKind.None, null, "Ground");
    }

    private void DrawContextMenu()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(10f), S(7f)));
        if (!ImGui.BeginPopup(ContextMenuId))
        {
            ImGui.PopStyleVar(2);
            return;
        }

        var hit = _contextHit;
        ImGui.TextColored(TextDim.Float4, hit.Name);
        ImGui.Separator();
        if (hit.Kind != SelKind.None && ImGui.MenuItem("Select"))
        {
            SelectHit(hit);
            _focusInspector = true;
            _editSelectedNext = true;
        }

        if (hit.Kind != SelKind.None)
            ImGui.Separator();
        switch (hit.Kind)
        {
            case SelKind.Node or SelKind.Run or SelKind.Junction:
                // (From a free end: Lay track started there.)
                if (hit.Thing is TrackNode end && TakesTrack(end) && ImGui.MenuItem("Lay from here"))
                {
                    SetVerb(Verb.LayTrack);
                    if (_trackMode is not (TrackMode.Straight or TrackMode.Curve))
                        _trackMode = TrackMode.Straight;
                    ClearLine();
                    (_layStart, _layFrom) = ((end.X, end.Z), end);
                }

                TrackMenu();
                SignalsMenu();
                break;
            case SelKind.Signal:
                SignalsMenu();
                break;
            case SelKind.Object when hit.Thing is RouteObject { Kind: ObjectKind.Bridge or ObjectKind.Tunnel }:
                TrackMenu();
                break;
            case SelKind.Object when hit.Thing is RouteObject { Kind: ObjectKind.SignalBridge or ObjectKind.SignalHouse }:
                SignalsMenu();
                break;
            case SelKind.Object or SelKind.Road or SelKind.Area:
                SceneryMenu();
                break;
            default:
                TrackMenu();
                SceneryMenu();
                TerrainMenu();
                break;
        }

        ImGui.EndPopup();
        ImGui.PopStyleVar(2);
    }

    /// What was right-clicked made the selection (nothing else selected), if it's still there.
    private void SelectHit(Hit hit)
    {
        ClearSelection();
        switch (hit.Thing)
        {
            case TrackSignal signal when _world.Track.Signals.ContainsKey(signal.Id): _selectedSignal = signal; break;
            case RouteObject routeObject when _world.Track.Objects.ContainsKey(routeObject.Id): _selectedObject = routeObject; break;
            case TrackJunction junction when _world.Track.Junctions.ContainsKey(junction.Id): _selectedJunction = junction; break;
            case TrackNode node when _world.Track.Nodes.ContainsKey(node.Id): _selected = node; break;
            case List<TrackSegment> run when run.Count > 0 && _world.Track.Segments.ContainsKey(run[0].Id): _selectedRun = RunOf(run[0]).Segments; break;
            case RoadSegment road when _world.Roads.Segments.ContainsKey(road.Id): _selectedRoad = road; break;
            case RoadArea area when _world.Roads.Areas.ContainsKey(area.Id): _selectedArea = area; break;
        }
    }
}
