using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Bridges & Tunnels tool's Retaining wall page (World.WallNetwork). Placing: each click a point along the wall's face at its foot;
/// Enter or a double click lays it, Backspace takes the last point off, Esc lets it go. The side it holds up is the higher ground's;
/// Flip, in the Inspector, turns it round. A point by another wall's end snaps to it, and the two are joined. Selecting: a click by a wall
/// picks it, on one of its points that point; with Move, a press on a point drags it. Delete takes the point away, or the wall with none
/// picked. The rest is set in the Inspector (WallSection).
public sealed partial class EditorScreen
{
    /// The points of the wall being laid (the route's metres), and the wall picked (its id).
    private readonly List<(double X, double Z)> _wallPoints = [];
    private int? _wallPicked;

    /// The picked wall's picked point; where it's being dragged to (the route's metres); a slider's value while it's held (which, what).
    private int? _wallPoint;
    private (double X, double Z)? _wallDragTo;
    private (string Id, float Value)? _wallSlider;

    /// How near the pointer has to be to a wall to pick it (pixels).
    private const float WallPickPixels = 12f;

    /// How near a point has to be to another wall's end to snap to it (pixels).
    private const float WallSnapPixels = 14f;

    /// The most a wall's top can be set over its foot (metres).
    private const float WallHighest = 15f;

    private RetainingWall? WallPicked() => _wallPicked is { } id && _world.Walls.Walls.TryGetValue(id, out var wall) ? wall : null;

    /// The wall being laid laid, as one change to undo; then picked.
    private void LayWall()
    {
        if (_wallPoints.Count < 2 || _world.Terrain is not { } terrain)
            return;
        var look = new WallLook([.. _wallPoints], true);
        if (look.Length < WallLine.Shortest)
            return;
        BeginChange();
        _wallPicked = _world.Walls.Add(look with { HighLeft = AsJoined(look) ?? LeftHigher(look, terrain.Source) }).Id;
        _wallPoint = null;
        EndChange();
        _wallPoints.Clear();
    }

    /// Which side a wall laid from or to another's end holds up: the side the other does. Null with neither end at one.
    private bool? AsJoined(WallLook look)
    {
        foreach (var other in _world.Walls.Walls.Values)
        {
            if (look.Points[0] == other.Look.End || look.Points[^1] == other.Look.Start)
                return true;
            if (look.Points[0] == other.Look.Start || look.Points[^1] == other.Look.End)
                return false;
        }

        return null;
    }

    /// The end of another wall by the pointer, or (corners) the corner of a bridge's outline, if there's one near enough.
    private (double X, double Z)? WallEndUnder(float2 mouse, int? but, TerrainSource source, float2 origin, float2 size, bool corners = true)
    {
        (double X, double Z)? best = null;
        var nearest = S(WallSnapPixels);
        foreach (var wall in WallsInView(source))
            if (wall.Id != but)
                foreach (var end in new[] { wall.Look.Points[0], wall.Look.Points[^1] })
                    if (Project(Ground(source, end), origin, size) is { } at && Distance(at, mouse) is var d && d < nearest)
                        (best, nearest) = (end, d);
        // (On its deck, or at the ground under it.)
        foreach (var (_, deck) in corners ? OutlinesInView(source) : [])
            foreach (var corner in deck.Corners)
                foreach (var at in new[] { Project(Ground(source, corner), origin, size), OutlineOnScreen(corner, deck.Height(corner.X, corner.Z), source, origin, size) })
                    if (at is { } on && Distance(on, mouse) is var d && d < nearest)
                        (best, nearest) = (corner, d);
        return best;
    }

    /// Whether a point of a wall can be moved there: its stretches either side still long enough to be ones, and the wall.
    private static bool WallPointFits(WallLook look, int point, (double X, double Z) to)
    {
        double Apart(int k) => Math.Sqrt(Math.Pow(look.Points[k].X - to.X, 2) + Math.Pow(look.Points[k].Z - to.Z, 2));
        return (point == 0 || Apart(point - 1) >= 0.5) && (point == look.Points.Length - 1 || Apart(point + 1) >= 0.5) &&
               WallMoved(look, point, to).Length >= WallLine.Shortest;
    }

    private static WallLook WallMoved(WallLook look, int point, (double X, double Z) to) =>
        look with { Points = [.. look.Points.Select((p, k) => k == point ? to : p)] };

    private void ChangeWall(RetainingWall wall, WallLook look)
    {
        BeginChange();
        _world.Walls.Set(wall, look);
        EndChange();
    }

    /// A point added half way from the picked one to the next (from the last, to the one before it; with none picked, along the longest
    /// stretch), and picked.
    private void AddWallPoint(RetainingWall wall)
    {
        var points = wall.Look.Points;
        double Long(int k) => Math.Pow(points[k + 1].X - points[k].X, 2) + Math.Pow(points[k + 1].Z - points[k].Z, 2);
        var after = _wallPoint is { } picked ? Math.Min(picked, points.Length - 2) : Enumerable.Range(0, points.Length - 1).MaxBy(Long);
        ChangeWall(wall, wall.Look with
        {
            Points = [.. points[..(after + 1)], ((points[after].X + points[after + 1].X) * 0.5, (points[after].Z + points[after + 1].Z) * 0.5), .. points[(after + 1)..]],
            Tops = wall.Look.Tops is { } tops ? [.. tops[..(after + 1)], (tops[after] + tops[after + 1]) * 0.5, .. tops[(after + 1)..]] : null,
        });
        _wallPoint = after + 1;
    }

    private void DeleteWallPoint(RetainingWall wall, int point)
    {
        var look = wall.Look with
        {
            Points = [.. wall.Look.Points.Where((_, k) => k != point)],
            Tops = wall.Look.Tops is { } tops ? [.. tops.Where((_, k) => k != point)] : null,
        };
        if (look.Points.Length < 2 || look.Length < WallLine.Shortest)
            return;
        ChangeWall(wall, look);
        _wallPoint = null;
    }

    /// Whether the ground's higher on a wall's left than on its right, all along it.
    private static bool LeftHigher(WallLook look, TerrainSource source)
    {
        var more = 0.0;
        for (var k = 0; k + 1 < look.Points.Length; k++)
        {
            var (a, b) = (look.Points[k], look.Points[k + 1]);
            var (dx, dz) = (b.X - a.X, b.Z - a.Z);
            var length = Math.Sqrt(dx * dx + dz * dz);
            var steps = Math.Max(1, (int)Math.Ceiling(length));
            for (var n = 0; n < steps && length > 0.01; n++)
            {
                var at = (X: a.X + dx * (n + 0.5) / steps, Z: a.Z + dz * (n + 0.5) / steps);
                var out_ = (X: dz / length * WallLine.Reach, Z: -dx / length * WallLine.Reach);
                var (left, right) = (source.FromRoute((at.X + out_.X, at.Z + out_.Z)), source.FromRoute((at.X - out_.X, at.Z - out_.Z)));
                more += (source.UnwalledHeightAt(left.X, left.Z) - source.UnwalledHeightAt(right.X, right.Z)) * length / steps;
            }
        }

        return more >= 0.0;
    }

    private void FlipWall(RetainingWall wall) => ChangeWall(wall, wall.Look with { HighLeft = !wall.Look.HighLeft });

    private void DeleteWall(RetainingWall wall)
    {
        BeginChange();
        _world.Walls.Remove(wall);
        EndChange();
        ClearWall();
        Sfx.Back();
    }

    private void ClearWall() => (_wallPicked, _wallPoint, _wallDragTo, _wallSlider) = (null, null, null, null);

    /// Once a frame on the Retaining wall page.
    private void WallInput(bool over, TerrainSource source, float2 origin, float2 size)
    {
        var io = ImGui.GetIO();
        if (_selectMode)
            _wallPoints.Clear();
        var picked = WallPicked();
        if (picked is null)
            ClearWall();
        else if (_wallPoint >= picked.Look.Points.Length)
            (_wallPoint, _wallDragTo) = (null, null);

        // (A point dragged: only its outline till it's let go.)
        if (_wallDragTo is { } to && picked is not null && _wallPoint is { } held)
        {
            _structureClicked = true;
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                _wallDragTo = null;
                if (to != picked.Look.Points[held])
                    ChangeWall(picked, WallMoved(picked.Look, held, to));
            }
            else if (ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            {
                var end = held == 0 || held == picked.Look.Points.Length - 1;
                var at = end ? WallEndUnder(io.MousePos, picked.Id, source, origin, size) : null;
                if (at is null && Pick(io.MousePos, origin, size, source) is { } ground)
                    at = source.ToRoute(ground.X, ground.Z);
                if (at is { } there && WallPointFits(picked.Look, held, there))
                    _wallDragTo = there;
            }

            return;
        }

        if (!io.WantTextInput)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Backspace, false) && _wallPoints.Count > 0)
                _wallPoints.RemoveAt(_wallPoints.Count - 1);
            if (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false))
                LayWall();
            if (ImGui.IsKeyPressed(ImGuiKey.Delete, false) && _wallPoints.Count == 0 && picked is not null)
            {
                if (_wallPoint is { } point && picked.Look.Points.Length > 2)
                {
                    DeleteWallPoint(picked, point);
                    Sfx.Back();
                }
                else
                    DeleteWall(picked);
                return;
            }
        }

        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return;
        if (_selectMode)
        {
            // (The picked wall's points first, then the others'.)
            foreach (var wall in WallsInView(source).OrderBy(w => w.Id != _wallPicked))
                for (var k = 0; k < wall.Look.Points.Length; k++)
                    if (Project(Ground(source, wall.Look.Points[k]), origin, size) is { } ring && Distance(ring, io.MousePos) < S(SpotPixels))
                    {
                        ClearSelection();
                        (_wallPicked, _wallPoint, _wallDragTo) = (wall.Id, k, PartsMove ? wall.Look.Points[k] : null);
                        _structureClicked = true;
                        return;
                    }

            _wallPoint = null;
            _wallPicked = WallUnderPointer(io.MousePos, source, origin, size)?.Id;
            if (_wallPicked is not null)
            {
                ClearSelection();
                _structureClicked = true;
            }

            return;
        }

        _structureClicked = true;
        if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && _wallPoints.Count >= 2)
        {
            LayWall();
            return;
        }

        if (Pick(io.MousePos, origin, size, source) is not { } pressed)
            return;
        var p = WallEndUnder(io.MousePos, null, source, origin, size) ?? source.ToRoute(pressed.X, pressed.Z);
        if (_wallPoints.Count == 0)
            ClearWall();
        if (_wallPoints.Count == 0 || Math.Abs(_wallPoints[^1].X - p.X) + Math.Abs(_wallPoints[^1].Z - p.Z) > 0.5)
            _wallPoints.Add(p);
    }

    /// A wall's points on the screen along its foot, a metre or so apart (none where one's behind the camera).
    private IEnumerable<(float2? From, float2? To)> WallOnScreen(IReadOnlyList<(double X, double Z)> points, TerrainSource source, float2 origin, float2 size)
    {
        for (var k = 0; k + 1 < points.Count; k++)
        {
            var (a, b) = (points[k], points[k + 1]);
            var steps = Math.Clamp((int)Math.Ceiling(Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z)) / 2.0), 1, 200);
            float2? last = null;
            for (var n = 0; n <= steps; n++)
            {
                var at = Project(Ground(source, (a.X + (b.X - a.X) * n / steps, a.Z + (b.Z - a.Z) * n / steps)), origin, size);
                if (n > 0)
                    yield return (last, at);
                last = at;
            }
        }
    }

    private RetainingWall? WallUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        RetainingWall? best = null;
        var nearest = S(WallPickPixels);
        foreach (var wall in WallsInView(source))
            foreach (var (from, to) in WallOnScreen(wall.Look.Points, source, origin, size))
                if (from is { } a && to is { } b && DistanceToLine(mouse, a, b) is var d && d < nearest)
                    (best, nearest) = (wall, d);
        return best;
    }

    private IEnumerable<RetainingWall> WallsInView(TerrainSource source)
    {
        var (x, z) = source.ToRoute(_camera.X, _camera.Z);
        return _world.Walls.Walls.Values.Where(w => w.Look.Points.Any(p => (p.X - x) * (p.X - x) + (p.Z - z) * (p.Z - z) < 1500.0 * 1500.0));
    }

    /// Each wall's foot near the camera and its points (the picked one's white; a dragged point where it's got to), and the one being
    /// laid, on to the pointer.
    private void DrawWalls(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        void Line(IReadOnlyList<(double X, double Z)> points, Rgba color, float thick)
        {
            foreach (var (from, to) in WallOnScreen(points, source, origin, size))
                if (from is { } a && to is { } b)
                    draw.AddLine(a, b, color, thick);
        }

        foreach (var wall in WallsInView(source))
        {
            var mine = wall.Id == _wallPicked;
            var points = wall.Look.Points;
            if (mine && _wallDragTo is { } to && _wallPoint is { } held && held < points.Length)
                points = WallMoved(wall.Look, held, to).Points;
            Line(points, mine ? Rgba.White : Accent.WithAlpha(0.9f), S(mine ? 3f : 2f));
            for (var k = 0; k < points.Length; k++)
                if (Project(Ground(source, points[k]), origin, size) is { } at)
                    RingDot(draw, at, mine && _wallPoint == k, k == 0 || k == points.Length - 1);
        }

        if (_wallPoints.Count == 0)
            return;
        var laying = new List<(double X, double Z)>(_wallPoints);
        if (Pick(ImGui.GetIO().MousePos, origin, size, source) is { } pointer)
            laying.Add(WallEndUnder(ImGui.GetIO().MousePos, null, source, origin, size) ?? source.ToRoute(pointer.X, pointer.Z));
        Line(laying, Rgba.White.WithAlpha(0.8f), S(3f));
        foreach (var point in _wallPoints)
            if (Project(Ground(source, point), origin, size) is { } at)
                RingDot(draw, at, false, true, 0.8f);
    }

    /// A slider for one of a wall's sizes (metres), set once it's let go: one change to undo.
    private void WallSize(string id, string label, double stored, float least, float most, float width, Action<double> set)
    {
        var value = _wallSlider is { } held && held.Id == id ? held.Value : (float)stored;
        var was = value;
        Slider($"##wall{id}", label, ref value, least, most, width, "", true,
            v => Units.Imperial ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{v / Units.MetresPerFoot:0.0} ft") : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{v:0.00} m"));
        if (value != was)
        {
            var step = Units.Imperial ? Units.MetresPerFoot / 12.0 : 0.05;
            _wallSlider = (id, Math.Clamp((float)(Math.Round(value / step) * step), least, most));
        }

        if (_wallSlider is not { } now || now.Id != id || ImGui.IsMouseDown(ImGuiMouseButton.Left))
            return;
        _wallSlider = null;
        set(now.Value);
    }

    /// The Retaining wall section, with a wall picked: its length; its top, following the ground or its height set at each point (over
    /// its foot there); how thick it is and how far the ground's shaped; what it's made of; what's along its top; a point added or taken
    /// away; the side it holds up flipped; the wall taken away.
    private void WallSection(float width)
    {
        if (WallPicked() is not { } wall)
            return;
        var look = wall.Look;
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        var third = new float2((width - S(10f)) / 3f, 0f);
        Section("Retaining wall");
        ImGui.TextWrapped(Distance(look.Length));

        Section("Top");
        if (Segment("Follows ground##walltop", look.Tops is null, half, Accent) && look.Tops is not null)
            ChangeWall(wall, look with { Tops = null });
        ImGui.SameLine();
        // (Set from where it is now, so nothing moves till a height's changed.)
        if (Segment("Set heights##walltop", look.Tops is not null, half, Accent) && look.Tops is null &&
            Enumerable.Range(0, look.Points.Length).Select(k => _world.WallHeights(wall, k)).ToArray() is var now && now.All(h => h is not null))
        {
            ChangeWall(wall, look with { Tops = [.. now.Select(h => (double)h!.Value.Top)] });
            _wallPoint ??= 0;
        }

        if (look.Tops is { } tops && _wallPoint is { } point && point < tops.Length && _world.WallHeights(wall, point) is { } heights)
            WallSize($"height{point}", $"Height at point {point + 1}", Math.Max(tops[point] - heights.Foot, 0.0), 0f, WallHighest, width,
                v => ChangeWall(wall, look with { Tops = [.. tops.Select((t, k) => k == point ? heights.Foot + v : t)] }));

        Section("Size");
        WallSize("thick", "Thickness", look.Thick, (float)WallLine.ThickLeast, (float)WallLine.ThickMost, width, v => ChangeWall(wall, look with { Thick = v }));
        WallSize("reach", "Reach", look.Reach, (float)WallLine.ReachLeast, (float)WallLine.ReachFurthest, width, v => ChangeWall(wall, look with { Reach = v }));
        if (MaterialRow("Material", "wallmaterial", look.Material, "Bridge.Deck", ["Concrete", "Masonry"], false, width, out var material))
            ChangeWall(wall, look with { Material = material });

        Section("Along the top");
        foreach (var (edge, name) in (ReadOnlySpan<(WallEdge, string)>)[(WallEdge.None, "None"), (WallEdge.Parapet, "Parapet"), (WallEdge.Railing, "Railing")])
        {
            if (edge != WallEdge.None)
                ImGui.SameLine();
            if (Segment($"{name}##walledge", look.Edge == edge, third, Accent) && look.Edge != edge)
                ChangeWall(wall, look with { Edge = edge });
        }

        Section("Points");
        if (Segment("Add point##wall", false, half, Accent))
            AddWallPoint(wall);
        ImGui.SameLine();
        ImGui.BeginDisabled(_wallPoint is null || look.Points.Length <= 2);
        if (Segment("Delete point##wall", false, half, Accent) && _wallPoint is { } doomed)
            DeleteWallPoint(wall, doomed);
        ImGui.EndDisabled();
        if (Segment("Flip##wall", false, half, Accent))
            FlipWall(wall);
        ImGui.SameLine();
        if (Segment("Delete wall##wall", false, half, Accent))
            DeleteWall(wall);
    }
}
