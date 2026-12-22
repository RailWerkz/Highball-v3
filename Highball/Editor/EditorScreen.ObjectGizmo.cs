using Brutal.ImGuiApi;
using Highball.App;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The selected object's gizmo, in the Objects tool's Edit: which one's shown is chosen on a card at the viewport's bottom-left (as the
/// 2D | 3D switch is at its top-left). Move: a free object's two arrows, north and east, each moving it along that line; a trackside
/// one's single arrow along the track, sliding it along the track (round its curves, its side and offset kept, facing as it should).
/// (A signal house's two arrows along and out from the track nearest it instead.) Rotate (free objects only): a ring round it on the ground with a knob on it the way it faces, dragged round. Let go, it's changed as
/// one change to undo.
public sealed partial class EditorScreen
{
    private enum ObjectGizmo { Move, Rotate }
    private ObjectGizmo _objectGizmo = ObjectGizmo.Move;

    /// What of the gizmo's being dragged; the object as it was, and as it's been dragged to; where the drag was taken (along the arrow,
    /// round the ring, or how far out).
    private enum GizmoHandle { None, North, East, Track, Away, Ring }
    private GizmoHandle _gizmoHandle;
    private RouteObject? _gizmoFrom, _gizmoTo;
    private double _gizmoGrab;

    /// How far out a rotate ring is from an object, metres (a building's, past the furthest its footprint reaches from its foot).
    private double GizmoReach(RouteObject o) =>
        (o.Kind == ObjectKind.Structure && FootprintOf(o.Model) is var (x0, z0, x1, z1) ? Math.Max(Math.Max(-x0, x1), Math.Max(-z0, z1)) : 3.0) + 2.0;

    /// Whether the selected object's gizmo is up: the Objects tool, editing, with one selected (or a signal house, edited with the
    /// Signalling tool).
    private bool GizmoShown => (ObjectTool && !_objectsPlace || HouseEdited) && _world3D && ObjectKept() && !(_selectMode && _selectVerb == Verb.Select);

    /// The handles of the selected object's gizmo on screen: each one, from where to where (an arrow's middle to its tip; a knob's
    /// place twice).
    private List<(GizmoHandle Handle, float2 From, float2 To)> GizmoHandles(RouteObject o, TerrainSource source, float2 origin, float2 size)
    {
        var handles = new List<(GizmoHandle, float2, float2)>();
        var at = (o.X, o.Z);
        // (A trackside object moves along its track, or nearer it and further off on its side: it's turned with it.)
        switch (o.ByTrack ? ObjectGizmo.Move : _objectGizmo)
        {
            case ObjectGizmo.Move when o.ByTrack:
                if (_world.Track.TrackBeside(o) is { } track && Gizmo(source, at, track.Way, origin, size) is { } along)
                {
                    handles.Add((GizmoHandle.Track, along.Middle, along.Forward));
                    var away = AwayFromTrack(track);
                    if (Gizmo(source, at, (away.Z, -away.X), origin, size) is { } off)
                        handles.Add((GizmoHandle.Away, off.Middle, off.Across));
                }

                break;
            case ObjectGizmo.Move:
                if (Gizmo(source, at, GizmoNorth(o), origin, size) is { } axes)
                {
                    handles.Add((GizmoHandle.North, axes.Middle, axes.Forward));
                    handles.Add((GizmoHandle.East, axes.Middle, axes.Across));
                }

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
        if (_gizmoHandle != GizmoHandle.None && _gizmoFrom is { } start)
        {
            if (Pick(mouse, origin, size, source) is { } ground)
                _gizmoTo = Dragged(start, source.ToRoute(ground.X, ground.Z), source) ?? _gizmoTo;
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                return true;
            var to = _gizmoTo;
            (_gizmoHandle, _gizmoFrom, _gizmoTo) = (GizmoHandle.None, null, null);
            if (to is not null && to != start)
            {
                BeginChange();
                _world.Track.Replace(start, to);
                EndChange();
                _selectedObject = to;
            }

            return true;
        }

        if (!GizmoShown || _selectedObject is not { } selected || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return false;
        foreach (var (handle, a, b) in GizmoHandles(selected, source, origin, size))
        {
            var near = a == b ? Distance2(mouse, a) <= S(10f) : DistanceToLine(mouse, a, b) <= S(GizmoPickPixels);
            if (!near || Pick(mouse, origin, size, source) is not { } grabbed)
                continue;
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

        return false;
    }

    /// The way a free object's Move gizmo's first arrow points (blue; its second, red, square to it): north, or a signal house's
    /// straight out from the track nearest it, so its arrows run along and away from that track.
    private (double X, double Z) GizmoNorth(RouteObject o)
    {
        var p = (o.X, o.Z);
        if (o.Kind != ObjectKind.SignalHouse || _world.Track.SegmentsNear(p, HouseFacingReach).MinBy(s => s.Part.DistanceTo(p)) is not { } track)
            return (0.0, -1.0);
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
                return start with { X = x, Z = z, Y = start.Kind == ObjectKind.Sign && !start.ByTrack ? source.HeightAt(wx, wz) : HeightAt(source)(x, z), Tile = Tiles.Under((x, z)) };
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
        if (_objectGizmo == ObjectGizmo.Rotate)
            Ring(draw, source, (o.X, o.Z), GizmoReach(o), AcrossColor.WithAlpha(0.6f), origin, size);
        foreach (var (handle, a, b) in GizmoHandles(o, source, origin, size))
        {
            var lit = _gizmoHandle == handle || (_gizmoHandle == GizmoHandle.None && (a == b ? Distance2(mouse, a) <= S(10f) : DistanceToLine(mouse, a, b) <= S(GizmoPickPixels)));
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
