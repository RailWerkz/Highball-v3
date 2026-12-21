using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// Signal houses and relay cases with the Signalling tool (ObjectKind.SignalHouse, Plans/SignalHouses.md): put down by hand on the
/// Signals page (the model chosen there), its door towards the nearest track; editing, a ring over each to pick it by, the one selected
/// moved or turned with the objects' gizmo (Move, Rotate), Delete taking it away.
public sealed partial class EditorScreen
{
    /// Whether the Signals page puts down signal houses, and the model one put down is.
    private bool _placeHouses;
    private string _houseModel = "house_case";

    /// How high over the ground a house's ring is drawn, metres.
    private const double HouseRingLift = 1.2;

    /// Whether a signal house selected is being edited with the Signalling tool (its gizmo up).
    private bool HouseEdited => _tool == Tool.Signalling && !_signallingPlace && ObjectKept() && _selectedObject is { Kind: ObjectKind.SignalHouse };

    /// The signal house (or propane tank) under the pointer: the nearest whose box the pointer's ray goes through, else whose ring
    /// it's on; or none.
    private RouteObject? HouseUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        var houses = _visibleObjects.Where(o => o.Kind == ObjectKind.SignalHouse).ToList();
        var tanY = MathF.Tan(_camera.FieldOfView * 0.5f);
        var (u, v) = ((mouse.X - origin.X) / size.X * 2f - 1f, 1f - (mouse.Y - origin.Y) / size.Y * 2f);
        var d = _camera.Forward + _camera.Right * (u * tanY * size.X / size.Y) + _camera.Up * (v * tanY);
        var from = source.ToRoute(_camera.X, _camera.Z);
        var hit = houses.Select(o => (House: o, At: HouseHit(o, (from.X, _camera.Y, from.Z), (d.X, d.Y, d.Z))))
            .Where(h => h.At is not null).OrderBy(h => h.At!.Value).Select(h => h.House).FirstOrDefault();
        return hit ?? houses.Select(o => (House: o, At: Project(Lifted(source, (o.X, o.Z), HouseRingLift), origin, size)))
            .Where(h => h.At is { } at && Distance(at, mouse) < S(SpotPixels))
            .OrderBy(h => Distance(h.At!.Value, mouse)).Select(h => h.House).FirstOrDefault();
    }

    /// A signal house's (or tank's) box to pick it by, as Tools/Models/blender/houses.py builds them with their pads: half along its
    /// door's wall, half across it, how high, metres.
    private static (double Along, double Across, double Height) HouseBox(string model) => model switch
    {
        "house_case" => (0.85, 0.4, 2.1),
        "house_6x8" => (1.4, 1.05, 2.85),
        TrackNetwork.PropaneTank => (2.9, 0.85, 1.65),
        _ => (2.05, 1.5, 3.15),
    };

    /// How far along a ray (the route's metres, from a point a way) it first goes into a house's box, or none.
    private static double? HouseHit(RouteObject house, (double X, double Y, double Z) from, (double X, double Y, double Z) way)
    {
        // (Into the house's own frame: x along its door's wall, z the way its door faces.)
        var door = TrackNetwork.WayOf(house.Heading);
        var (ax, az) = (-door.Z, door.X);
        var (rx, rz) = (from.X - house.X, from.Z - house.Z);
        var box = HouseBox(house.Model);
        var (low, high) = (house.Y - 0.3, house.Y + box.Height);
        Span<(double From, double Way, double Min, double Max)> slabs =
        [
            (rx * ax + rz * az, way.X * ax + way.Z * az, -box.Along, box.Along),
            (from.Y, way.Y, low, high),
            (rx * door.X + rz * door.Z, way.X * door.X + way.Z * door.Z, -box.Across, box.Across),
        ];
        var (near, far) = (0.0, double.MaxValue);
        foreach (var (start, step, min, max) in slabs)
        {
            if (Math.Abs(step) < 1e-9)
            {
                if (start < min || start > max)
                    return null;
                continue;
            }
            var (t0, t1) = ((min - start) / step, (max - start) / step);
            (near, far) = (Math.Max(near, Math.Min(t0, t1)), Math.Min(far, Math.Max(t0, t1)));
            if (near > far)
                return null;
        }

        return near;
    }

    /// Once a frame on the Signals page putting down houses: a click on a house selects it, anywhere else puts one down there (its
    /// door towards the nearest track); Delete takes the one selected away.
    private void HouseInput(bool over, TerrainSource source)
    {
        var io = ImGui.GetIO();
        var (origin, size) = (_viewport.Min, _viewport.Max - _viewport.Min);
        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false) && ObjectKept() && _selectedObject is { Kind: ObjectKind.SignalHouse } doomed)
        {
            BeginChange();
            _world.Track.DeleteObject(doomed);
            EndChange();
            _selectedObject = null;
            Sfx.Back();
        }

        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) || _pointerGround is not { } ground)
            return;
        if (HouseUnderPointer(io.MousePos, source, origin, size) is { } picked)
        {
            ClearSelection();
            _selectedObject = picked;
            return;
        }

        var p = source.ToRoute(ground.X, ground.Z);
        var heading = 0.0;
        if (_world.Track.SegmentsNear(p, HouseFacingReach).MinBy(s => s.Part.DistanceTo(p)) is { } track)
        {
            var foot = track.Part.At(track.Part.NearestShare(p));
            if (Math.Abs(foot.X - p.X) + Math.Abs(foot.Z - p.Z) > 1e-6)
                heading = TrackNetwork.BearingOf((foot.X - p.X, foot.Z - p.Z));
        }

        BeginChange();
        var placed = _world.Track.PlaceObject(new RouteObject
        {
            Kind = ObjectKind.SignalHouse, Model = _houseModel, X = p.X, Y = HeightAt(source)(p.X, p.Z), Z = p.Z, Heading = heading,
        });
        EndChange();
        ClearSelection();
        _selectedObject = placed;
    }

    /// How far off a house put down by hand looks for the track its door faces, metres.
    private const double HouseFacingReach = 40.0;

    /// The signal houses with the Signalling tool: editing or putting them down, a ring over each to pick it by (the one selected in
    /// the accent); the one selected's gizmo.
    private void DrawHouses(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        if (_tool != Tool.Signalling || _signallingPlace && !(_signalPage == SignalPage.Signals && _placeHouses))
            return;
        foreach (var house in _visibleObjects.Where(o => o.Kind == ObjectKind.SignalHouse))
            if (Project(Lifted(source, (house.X, house.Z), HouseRingLift), origin, size) is { } at)
                RingDot(draw, at, ReferenceEquals(house, _selectedObject) && ObjectKept());
        DrawObjectGizmo(draw, source, origin, size);
    }
}
