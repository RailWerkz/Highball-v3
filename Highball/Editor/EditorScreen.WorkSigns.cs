using Brutal.ImGuiApi;
using Highball.Input;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// Men at work signs with the Work sign tool (ObjectKind.WorkSign, Plans/HighStandAndWorkSign.md): a click puts one on the tie nearest the
/// pointer, in the middle of the track; the flip key turns it round. A click on one there selects it; Delete takes it away.
public sealed partial class EditorScreen
{
    /// How high over its track's grade the middle of a sign's plate is, and how far from it a click still picks it (metres; no nearer than
    /// EndPickPixels on screen); and how long its arrow is, the way
    /// it protects: on past it from where it's read.
    private const double SignLift = 1.4, SignPick = 0.35, SignArrow = 3.0;

    /// Whether the tool puts them down (else it edits the one selected), whether one put down faces its track's From, and where one would
    /// go.
    private bool _workSignPlace, _workSignBack;
    private RouteObject? _workSignGhost;

    /// Once a frame with the Work sign tool.
    private void WorkSignInput(bool over)
    {
        _workSignGhost = null;
        if (_tool != Tool.WorkSign || !_world3D || _world.Terrain is not { } terrain)
            return;
        var io = ImGui.GetIO();
        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false) && ObjectKept() && _selectedObject is { Kind: ObjectKind.WorkSign } doomed)
        {
            BeginChange();
            _world.Track.DeleteObject(doomed);
            EndChange();
            _selectedObject = null;
            Sfx.Back();
        }

        if (_workSignPlace && !io.WantTextInput && Bindings.Pressed("Junction.Flip"))
            _workSignBack = !_workSignBack;
        if (!over || _fly.Looking)
            return;
        var clicked = ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        if (WorkSignUnderPointer(io.MousePos, terrain.Source, _viewport.Min, _viewport.Max - _viewport.Min) is { } picked)
        {
            if (clicked)
            {
                ClearSelection();
                _selectedObject = picked;
            }

            return;
        }

        if (!_workSignPlace)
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
        (_workSignGhost, var why) = _world.Track.PlanWorkSign(segment, segment.Part.NearestShare(p), !_workSignBack);
        if (!clicked)
            return;
        if (_workSignGhost is not { } planned)
        {
            Say($"Men at work sign not placed: {why}", RailWerkz.Core.Logging.Log.Level.Warn);
            return;
        }

        BeginChange();
        var placed = _world.Track.PlaceObject(planned);
        EndChange();
        ClearSelection();
        _selectedObject = placed;
    }

    /// The middle of a sign's plate (the view's metres).
    private (double X, double Y, double Z) WorkSignMiddle(TerrainSource source, RouteObject o)
    {
        // (Lying: back from its foot.)
        var (faces, back) = (TrackNetwork.WayOf(o.Heading), o.StartsOff ? 0.86 : 0.0);
        var (x, z) = source.FromRoute((o.X - faces.X * back, o.Z - faces.Z * back));
        return (x, _world.Track.PlaceOf(o).Y + (o.StartsOff ? TrackMesh.TieMiddle(false) + 0.06 : SignLift), z);
    }

    /// The sign under the pointer: the nearest on screen, or none.
    private RouteObject? WorkSignUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        RouteObject? best = null;
        var nearest = float.MaxValue;
        var right = _camera.Right;
        foreach (var o in _visibleObjects)
        {
            if (o.Kind != ObjectKind.WorkSign)
                continue;
            var (x, y, z) = WorkSignMiddle(source, o);
            if (Project((x, y, z), origin, size) is not { } at)
                continue;
            var reach = Project((x + right.X * SignPick, y + right.Y * SignPick, z + right.Z * SignPick), origin, size) is { } edge ? Distance(at, edge) : 0f;
            var distance = Distance(at, mouse);
            if (distance < MathF.Max(reach, S(EndPickPixels)) && distance < nearest)
                (best, nearest) = (o, distance);
        }

        return best;
    }

    /// The tool's settings.
    private void WorkSignSettings()
    {
        var flip = Bindings.Shortcut("Junction.Flip") is { Length: > 0 } key ? key : null;
        if (LineKey("Turn round", tip: flip is null ? "Protect the other way along the track" : $"Protect the other way along the track ({flip})"))
            _workSignBack = !_workSignBack;
    }

    /// The signs in view, each a ring at its plate and an arrow the way it protects; the one selected white; and the one that'd be put down,
    /// faint.
    private void DrawWorkSigns(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        var selected = ObjectKept() ? _selectedObject : null;
        foreach (var o in _visibleObjects.Where(o => o.Kind == ObjectKind.WorkSign))
            Draw(o, ReferenceEquals(o, selected), 1f);
        if (_workSignGhost is { } ghost)
            Draw(ghost, false, 0.6f);

        void Draw(RouteObject o, bool picked, float alpha)
        {
            var (x, y, z) = WorkSignMiddle(source, o);
            if (Project((x, y, z), origin, size) is not { } at)
                return;
            var faces = TrackNetwork.WayOf(o.Heading);
            var (tx, tz) = source.FromRoute((o.X - faces.X * SignArrow, o.Z - faces.Z * SignArrow));
            if (Project((tx, y, tz), origin, size) is { } head)
                Arrow(draw, at, head, (picked ? Rgba.White : Accent).WithAlpha(alpha), picked);
            // (The one that'd be put down: the line up from its tie too.)
            if (ReferenceEquals(o, _workSignGhost) && Project((x, y - SignLift + TrackMesh.TieMiddle(false), z), origin, size) is { } foot)
                draw.AddLine(foot, at, Accent.WithAlpha(alpha), S(2f));
            RingDot(draw, at, picked, true, alpha);
        }
    }

    /// A sign's own rows in the Inspector: whether it's up or down as the route's opened, and turned round.
    private void WorkSignRows(RouteObject sign, float width)
    {
        var starts = sign.StartsOff ? "Down" : "Up";
        if (KindRow("Starts", "##signstarts", [("Up", "Up"), ("Down", "Down")], ref starts, width))
            Change(sign with { StartsOff = starts == "Down" });
        ImGui.Dummy(new float2(0f, S(2f)));
        if (Press("Turn round##turnsign", new float2(width, 0f)))
            Change(sign with { Heading = (sign.Heading + 180.0) % 360.0 });

        void Change(RouteObject changed)
        {
            BeginChange();
            _world.Track.Replace(sign, changed);
            EndChange();
            _selectedObject = changed;
        }
    }
}
