using Brutal.ImGuiApi;
using Highball.App;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The selected object's gizmo, in the Objects tool's Edit: which one's shown is chosen on a card at the viewport's bottom-left (as the
/// 2D | 3D switch is at its top-left). Move: a free object's two arrows, north and east, each moving it along that line; a trackside
/// one's single arrow along the track, sliding it along the track (round its curves, its side and offset kept, facing as it should).
/// (In EDITOR_V5 the two are forward, the way it faces, and sideways; and Alt and the wheel turn it: WheelTurn.)
/// (A light or pole by track has its two arrows and the ring too: one on a utility line's marker is turned along the line, not the track.)
/// (A signal house's two arrows along and out from the track nearest it instead.) Rotate (free objects, lights and poles): a ring round it on the ground with a knob on it the way it faces, dragged round. Let go, it's changed as
/// one change to undo.
public sealed partial class EditorScreen
{
    private enum ObjectGizmo { Move, Rotate }
    private ObjectGizmo _objectGizmo = ObjectGizmo.Move;

    /// What of the gizmo's being dragged; the object as it was, and as it's been dragged to; where the drag was taken (along the arrow,
    /// round the ring, or how far out). Wheel: turned by Alt and the wheel, no handle held.
    private enum GizmoHandle { None, North, East, Track, Away, Ring, Wheel }
    private GizmoHandle _gizmoHandle;
    private RouteObject? _gizmoFrom, _gizmoTo;
    private double _gizmoGrab;

    /// How far out a rotate ring is from an object, metres (a building's, past the furthest its footprint reaches from its foot).
    private double GizmoReach(RouteObject o) =>
        (o.Kind == ObjectKind.Structure && FootprintOf(o.Whole) is var (x0, z0, x1, z1) ? Math.Max(Math.Max(-x0, x1), Math.Max(-z0, z1)) : 3.0) + 2.0;

    /// Whether the selected object's gizmo is up: the Objects tool, editing, with one selected (or a signal house, edited with the
    /// Signalling tool); Select's got none, but while the wheel's turning it.
    private bool GizmoShown => ObjectEdited && (_gizmoHandle == GizmoHandle.Wheel || !(_selectMode && _selectVerb == Verb.Select));

    /// Whether there's an object selected, being edited in 3D.
    private bool ObjectEdited => (ObjectTool && !_objectsPlace || HouseEdited) && _world3D && ObjectKept();

    /// Whether an object can be turned: a free one, or a light or pole, by track or not (the rest by track face as it runs).
    private static bool Turns(RouteObject o) => !o.ByTrack || o.Kind is ObjectKind.Pole or ObjectKind.Light;

    /// How far a notch of the wheel turns an object, degrees.
    private const float WheelTurnStep = 5f;

    /// EDITOR_V5, before the camera has the wheel: with Alt held over the view, the wheel turns the building being placed, or the free
    /// object selected (shown by its ring as it's turned, and changed as one change to undo once Alt's let go or the mouse clicked).
    /// Nothing there to turn, or looking round, the wheel's the camera's lens as ever.
    private void WheelTurn(bool over)
    {
        if (!_v5)
            return;
        var io = ImGui.GetIO();
        var alt = ImGui.IsKeyDown(ImGuiKey.LeftAlt) || ImGui.IsKeyDown(ImGuiKey.RightAlt);
        if (_gizmoHandle == GizmoHandle.Wheel && (!alt || ImGui.IsMouseClicked(ImGuiMouseButton.Left) || ImGui.IsMouseClicked(ImGuiMouseButton.Right) ||
                                                  !ObjectEdited || !ReferenceEquals(_selectedObject, _gizmoFrom)))
            LetGoOfGizmo();
        if (!alt || !over || _fly.Looking || io.MouseWheel == 0f)
            return;
        var by = io.MouseWheel * WheelTurnStep;
        if (_tool == Tool.Buildings && _objectsPlace && _world3D && _structureModel is not null)
            _buildingTurn = Turned(_buildingTurn + by);
        else if (ObjectEdited && _gizmoHandle is GizmoHandle.None or GizmoHandle.Wheel && _selectedObject is { } o && Turns(o) && !_world.Track.IsJoined(o))
        {
            var turned = _gizmoTo ?? o;
            (_gizmoHandle, _gizmoFrom, _gizmoTo) = (GizmoHandle.Wheel, o, turned with { Heading = ((turned.Heading + by) % 360.0 + 360.0) % 360.0 });
        }
        else
            return;
        io.MouseWheel = 0f;
    }

    /// What's been dragged or turned let go of: changed as it was left, if it's still there and it's moved.
    private void LetGoOfGizmo()
    {
        var (from, to) = (_gizmoFrom, _gizmoTo);
        (_gizmoHandle, _gizmoFrom, _gizmoTo) = (GizmoHandle.None, null, null);
        if (from is null || to is null || to == from || !_world.Track.Objects.TryGetValue(from.Id, out var known) || !ReferenceEquals(known, from))
            return;
        BeginChange();
        _world.Track.Replace(from, to);
        EndChange();
        if (ReferenceEquals(_selectedObject, from))
            _selectedObject = to;
    }

    /// The handle the pointer's on: a knob before the arrows (one can run through it), then the nearer arrow.
    private static GizmoHandle HandleUnder(float2 mouse, List<(GizmoHandle Handle, float2 From, float2 To)> handles)
    {
        var (under, nearest) = (GizmoHandle.None, S(GizmoPickPixels));
        foreach (var (handle, a, b) in handles)
        {
            if (a == b && Distance2(mouse, a) <= S(10f))
                return handle;
            if (a != b && DistanceToLine(mouse, a, b) is var away && away <= nearest)
                (under, nearest) = (handle, away);
        }

        return under;
    }

    /// The handles of the selected object's gizmo on screen: each one, from where to where (an arrow's middle to its tip; a knob's
    /// place twice).
    private List<(GizmoHandle Handle, float2 From, float2 To)> GizmoHandles(RouteObject o, TerrainSource source, float2 origin, float2 size)
    {
        var handles = new List<(GizmoHandle, float2, float2)>();
        var at = (o.X, o.Z);
        // (A building joined to track stays where it is.)
        if (_world.Track.IsJoined(o))
            return handles;
        // (A trackside object moves along its track, or nearer it and further off on its side.)
        switch (Turns(o) ? _objectGizmo : ObjectGizmo.Move)
        {
            case ObjectGizmo.Move when o.ByTrack:
                if (_world.Track.TrackBeside(o) is { } track && Gizmo(source, at, track.Way, origin, size) is { } along)
                {
                    handles.Add((GizmoHandle.Track, along.Middle, along.Forward));
                    var away = AwayFromTrack(track);
                    if (Gizmo(source, at, (away.Z, -away.X), origin, size) is { } off)
                        handles.Add((GizmoHandle.Away, off.Middle, off.Across));
                }

                if (_v4 && Turns(o))
                    goto default;
                break;
            case ObjectGizmo.Move:
                if (Gizmo(source, at, GizmoNorth(o), origin, size) is { } axes)
                {
                    handles.Add((GizmoHandle.North, axes.Middle, axes.Forward));
                    handles.Add((GizmoHandle.East, axes.Middle, axes.Across));
                }

                // (EDITOR_V4's Move turns it too: the ring with the arrows.)
                if (_v4)
                    goto default;
                break;
            default:
                var way = TrackNetwork.WayOf(o.Heading);
                var reach = GizmoReach(o);
                if (Project(Ground(source, (o.X + way.X * reach, o.Z + way.Z * reach)), origin, size) is { } knob)
                    handles.Add((GizmoHandle.Ring, knob, knob));
                break;
        }

        return handles;
    }

    /// The gizmo's input, in the Objects tool's Edit: a drag carried on (and let go, the change made), or a click on a handle taking it.
    /// Whether it had the pointer.
    private bool GizmoInput(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        // (Turned by the wheel: WheelTurn's.)
        if (_gizmoHandle == GizmoHandle.Wheel)
            return true;
        if (_gizmoHandle != GizmoHandle.None && _gizmoFrom is { } start)
        {
            if (Pick(mouse, origin, size, source) is { } ground)
                _gizmoTo = Dragged(start, source.ToRoute(ground.X, ground.Z), source) ?? _gizmoTo;
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                return true;
            LetGoOfGizmo();
            return true;
        }

        if (!GizmoShown || _selectedObject is not { } selected || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return false;
        var handle = HandleUnder(mouse, GizmoHandles(selected, source, origin, size));
        if (handle == GizmoHandle.None || Pick(mouse, origin, size, source) is not { } grabbed)
            return false;
        var p = source.ToRoute(grabbed.X, grabbed.Z);
        (_gizmoHandle, _gizmoFrom, _gizmoTo) = (handle, selected, selected);
        var axis = GizmoAxis(selected, handle);
        _gizmoGrab = handle switch
        {
            GizmoHandle.North or GizmoHandle.East => (p.X - selected.X) * axis.X + (p.Z - selected.Z) * axis.Z,
            GizmoHandle.Track => _world.Track.TrackBeside(selected) is { } track ? (p.X - selected.X) * track.Way.X + (p.Z - selected.Z) * track.Way.Z : 0.0,
            GizmoHandle.Away => _world.Track.TrackBeside(selected) is { } track && AwayFromTrack(track) is var away
                ? (p.X - selected.X) * away.X + (p.Z - selected.Z) * away.Z : 0.0,
            _ => TrackNetwork.BearingOf((p.X - selected.X, p.Z - selected.Z)),
        };
        return true;
    }

    /// The way a free object's Move gizmo's first arrow points (blue; its second, red, square to it): the way it faces in EDITOR_V5,
    /// north in the others, or a signal house's
    /// straight out from the track nearest it, so its arrows run along and away from that track.
    private (double X, double Z) GizmoNorth(RouteObject o)
    {
        var p = (o.X, o.Z);
        if (o.Kind != ObjectKind.SignalHouse || _world.Track.SegmentsNear(p, HouseFacingReach).MinBy(s => s.Part.DistanceTo(p)) is not { } track)
            return _v5 ? TrackNetwork.WayOf(o.Heading) : (0.0, -1.0);
        var share = track.Part.NearestShare(p);
        var (foot, way) = (track.Part.At(share), track.Part.DirectionAt(share));
        var (x, z) = (-way.Z, way.X);
        return (o.X - foot.X) * x + (o.Z - foot.Z) * z < 0.0 ? (-x, -z) : (x, z);
    }

    /// The line a Move arrow moves its object along (unit, in the route's metres): the first arrow's way, or the second's, square to it
    /// as it's drawn (Gizmo's across).
    private (double X, double Z) GizmoAxis(RouteObject o, GizmoHandle handle)
    {
        var north = GizmoNorth(o);
        return handle == GizmoHandle.North ? north : (-north.Z, north.X);
    }

    /// The way straight out from a trackside object's track to its side (unit, in the route's metres).
    private static (double X, double Z) AwayFromTrack((TrackSegment Segment, double T, (double X, double Z) Way, bool Left) track)
    {
        var left = JunctionGeometry.LeftOf(track.Way);
        return track.Left ? left : (-left.X, -left.Z);
    }

    /// How near its track a trackside object can be brought (a little more than nothing: nothing would set it free), metres.
    private const double NearestTrackside = 0.01;

    private static float Distance2(float2 a, float2 b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// An object as the handle being dragged takes it, the pointer at a place: moved along its line (or the track), or turned.
    private RouteObject? Dragged(RouteObject start, (double X, double Z) p, TerrainSource source)
    {
        switch (_gizmoHandle)
        {
            case GizmoHandle.North or GizmoHandle.East:
            {
                var axis = GizmoAxis(start, _gizmoHandle);
                var along = (p.X - start.X) * axis.X + (p.Z - start.Z) * axis.Z - _gizmoGrab;
                var (x, z) = (start.X + axis.X * along, start.Z + axis.Z * along);
                // (A sign on the ground as it's drawn; the rest at the height they're laid at.)
                var (wx, wz) = source.FromRoute((x, z));
                return _world.Track.OnRails(start with { X = x, Z = z, Y = start.Kind == ObjectKind.Sign && !start.ByTrack ? source.HeightAt(wx, wz) : HeightFor(start, source, (x, z)), Tile = Tiles.Under((x, z)) });
            }
            case GizmoHandle.Track:
            {
                if (_world.Track.TrackBeside(start) is not { } track)
                    return null;
                var along = (p.X - start.X) * track.Way.X + (p.Z - start.Z) * track.Way.Z - _gizmoGrab;
                return _world.Track.SlidAlong(start, along) is { } slid ? slid with { Y = HeightAt(source)(slid.X, slid.Z) } : null;
            }
            case GizmoHandle.Away:
            {
                if (_world.Track.TrackBeside(start) is not { } track)
                    return null;
                var away = AwayFromTrack(track);
                var offset = Math.Max(start.Offset + (p.X - start.X) * away.X + (p.Z - start.Z) * away.Z - _gizmoGrab, NearestTrackside);
                var foot = track.Segment.Part.At(track.T);
                var (x, z) = (foot.X + away.X * offset, foot.Z + away.Z * offset);
                // (Still facing as it did: a pole put down on a utility line's marker stays turned along that line.)
                return start with { X = x, Z = z, Y = HeightAt(source)(x, z), Offset = offset, Tile = Tiles.Under((x, z)) };
            }
            case GizmoHandle.Ring:
                return start with { Heading = ((start.Heading + TrackNetwork.BearingOf((p.X - start.X, p.Z - start.Z)) - _gizmoGrab) % 360.0 + 360.0) % 360.0 };
            default:
                return null;
        }
    }

    /// The selected object's gizmo: its arrows (red, blue), or its ring and knob; the one under the pointer or being dragged lit.
    private void DrawObjectGizmo(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        if (!GizmoShown || (_gizmoTo ?? _selectedObject) is not { } o)
            return;
        var mouse = ImGui.GetIO().MousePos;
        if ((_objectGizmo == ObjectGizmo.Rotate || _v4) && Turns(o) && !_world.Track.IsJoined(o))
            Ring(draw, source, (o.X, o.Z), GizmoReach(o), AcrossColor.WithAlpha(0.6f), origin, size);
        var handles = GizmoHandles(o, source, origin, size);
        var held = _gizmoHandle switch
        {
            GizmoHandle.None => HandleUnder(mouse, handles),
            GizmoHandle.Wheel => GizmoHandle.Ring,
            _ => _gizmoHandle,
        };
        foreach (var (handle, a, b) in handles)
        {
            var lit = handle == held;
            var color = handle is GizmoHandle.East or GizmoHandle.Away ? AcrossColor : handle is GizmoHandle.Ring ? AcrossColor : ForwardColor;
            if (a != b)
            {
                Arrow(draw, a, b, color, lit);
                continue;
            }

            draw.AddCircleFilled(a, S(lit ? 8f : 6.5f), Rgba.Hex(0x101114, 0.85f));
            draw.AddCircleFilled(a, S(lit ? 6.5f : 5f), color);
        }
    }
}
