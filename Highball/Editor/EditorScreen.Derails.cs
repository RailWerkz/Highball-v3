using Brutal.ImGuiApi;
using Highball.Input;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// Derails with the Derail tool (ObjectKind.Derail, Plans/Derails.md): a click puts one on the rail nearest the pointer, in the gap between
/// two ties, its arrow the way it puts cars off; the flip key turns it to catch the other way. A click on one there selects it;
/// Delete takes it away.
public sealed partial class EditorScreen
{
    /// How far off a track the pointer may be for one to go on it (metres), and how long its arrow is and how far aside
    /// it ends (metres: about as a car goes off).
    private const double DerailReach = 4.0, DerailArrow = 6.0, DerailAside = 1.2;

    /// Whether the Derail tool puts them down (else it edits the one selected); whether one put down catches what runs from its track's
    /// To to its From; whether it starts flopped over off the rail; and where one would go, or why it can't.
    private bool _derailPlace, _derailBack, _derailOff;
    private RouteObject? _derailGhost;
    private string? _derailWhy;

    /// Once a frame with the Derail tool.
    private void DerailInput(bool over)
    {
        (_derailGhost, _derailWhy) = (null, null);
        if (_tool != Tool.Derail || !_world3D || _world.Terrain is not { } terrain)
            return;
        var io = ImGui.GetIO();
        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false) && ObjectKept() && _selectedObject is { Kind: ObjectKind.Derail } doomed)
        {
            BeginChange();
            _world.Track.DeleteObject(doomed);
            EndChange();
            _selectedObject = null;
            Sfx.Back();
        }

        if (_derailPlace && !io.WantTextInput && Bindings.Pressed("Junction.Flip"))
            _derailBack = !_derailBack;
        if (!over || _fly.Looking)
            return;
        var clicked = ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        if (DerailUnderPointer(io.MousePos, terrain.Source, _viewport.Min, _viewport.Max - _viewport.Min) is { } picked)
        {
            if (clicked)
            {
                ClearSelection();
                _selectedObject = picked;
            }

            return;
        }

        if (!_derailPlace)
        {
            if (clicked)
                ClearSelection();
            return;
        }

        if (_pointerGround is not { } ground)
            return;
        var p = terrain.Source.ToRoute(ground.X, ground.Z);
        if (_world.Track.SegmentsNear(p, DerailReach).MinBy(s => s.Part.DistanceTo(p)) is not { } segment)
            return;
        var t = segment.Part.NearestShare(p);
        var (at, way) = (segment.Part.At(t), segment.Part.DirectionAt(t));
        var onLeft = (p.X - at.X) * way.Z - (p.Z - at.Z) * way.X >= 0.0;
        (_derailGhost, _derailWhy) = _world.Track.PlanDerail(segment, t, onLeft, !_derailBack, _derailOff);
        if (!clicked)
            return;
        if (_derailGhost is not { } planned)
        {
            Say($"Derail not placed: {_derailWhy}", RailWerkz.Core.Logging.Log.Level.Warn);
            return;
        }

        BeginChange();
        var placed = _world.Track.PlaceObject(planned);
        EndChange();
        ClearSelection();
        _selectedObject = placed;
    }

    /// Where a derail's middle is, on its rail (the view's metres).
    private (double X, double Y, double Z) DerailMiddle(TerrainSource source, RouteObject o)
    {
        var placed = _world.Track.PlaceOf(o);
        var left = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, placed.Turn) * (float)(TrackCant.RailCentres * 0.5);
        var (x, z) = source.FromRoute((placed.X + left.X, placed.Z + left.Z));
        return (x, placed.Y + left.Y + DerailLift, z);
    }

    /// How high over its track's grade a derail's middle is, and how far from it a click still picks it (metres; no nearer than
    /// EndPickPixels on screen).
    private const double DerailLift = 0.4, DerailPick = 0.6;

    /// The derail under the pointer: the nearest on screen, or none.
    private RouteObject? DerailUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        RouteObject? best = null;
        var nearest = float.MaxValue;
        var right = _camera.Right;
        foreach (var o in _visibleObjects)
        {
            if (o.Kind != ObjectKind.Derail)
                continue;
            var (x, y, z) = DerailMiddle(source, o);
            if (Project((x, y, z), origin, size) is not { } at)
                continue;
            var reach = Project((x + right.X * DerailPick, y + right.Y * DerailPick, z + right.Z * DerailPick), origin, size) is { } edge ? Distance(at, edge) : 0f;
            var distance = Distance(at, mouse);
            if (distance < MathF.Max(reach, S(EndPickPixels)) && distance < nearest)
                (best, nearest) = (o, distance);
        }

        return best;
    }

    /// The Derail tool's settings.
    private void DerailSettings()
    {
        var flip = Bindings.Shortcut("Junction.Flip") is { Length: > 0 } key ? key : null;
        if (LineKey("Turn round", tip: flip is null ? "Catch cars coming the other way" : $"Catch cars coming the other way ({flip})"))
            _derailBack = !_derailBack;
        LineChoice("Starts", [(false, "On the rail"), (true, "Off")], _derailOff, off => _derailOff = off);
    }

    /// The derails in view, each a ring on its rail and an arrow from it the way it puts cars off; the one selected white; and the one
    /// that'd be put down, faint.
    private void DrawDerails(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        var selected = ObjectKept() ? _selectedObject : null;
        foreach (var o in _visibleObjects.Where(o => o.Kind == ObjectKind.Derail))
            Draw(o, ReferenceEquals(o, selected), 1f);
        if (_derailGhost is { } ghost)
            Draw(ghost, false, 0.6f);

        void Draw(RouteObject o, bool picked, float alpha)
        {
            var faces = TrackNetwork.WayOf(o.Heading);
            var rail = (X: o.X + faces.Z * TrackCant.RailCentres * 0.5, Z: o.Z - faces.X * TrackCant.RailCentres * 0.5);
            var catches = o.Model == TrackNetwork.DerailLeft ? 1.0 : -1.0;
            var to = (rail.X + faces.X * catches * DerailArrow + faces.Z * DerailAside, rail.Z + faces.Z * catches * DerailArrow - faces.X * DerailAside);
            if (Project(DerailMiddle(source, o), origin, size) is not { } at)
                return;
            if (Project(Lifted(source, to, 0.3), origin, size) is { } head)
                Arrow(draw, at, head, (picked ? Rgba.White : Accent).WithAlpha(alpha), picked);
            RingDot(draw, at, picked, true, alpha);
        }
    }

    /// A derail's own rows in the Inspector: how it starts, and turned to catch the other way.
    private void DerailRows(RouteObject derail, float width)
    {
        var starts = derail.StartsOff ? "Off" : "On";
        if (KindRow("Starts", "##derailstarts", [("On", "On the rail"), ("Off", "Off")], ref starts, width))
            Change(derail with { StartsOff = starts == "Off" });
        ImGui.Dummy(new float2(0f, S(2f)));
        if (Press("Turn round##turnderail", new float2(width, 0f)))
            Change(derail with { Model = derail.Model == TrackNetwork.DerailLeft ? TrackNetwork.DerailRight : TrackNetwork.DerailLeft });

        void Change(RouteObject changed)
        {
            BeginChange();
            _world.Track.Replace(derail, changed);
            EndChange();
            _selectedObject = changed;
        }
    }
}
