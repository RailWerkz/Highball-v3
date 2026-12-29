using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Logging;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Fence tool: chain link fences (World.FenceNetwork). Laying: each click a point along it; Enter or a double click lays it, Backspace
/// takes the last point off, Esc lets it go. A click by another fence's post, or by its own first point, goes on that; the two fences share the post
/// from then on. Selecting: a click on a fence picks it, on one of its points that point; with Move a point's dragged, every fence that
/// shares it going with it; Delete takes the point away, or the whole fence.
public sealed partial class EditorScreen
{
    /// The points of the fence being laid (the route's metres), and the fence picked (its id).
    private readonly List<(double X, double Z)> _fencePoints = [];
    private int? _fencePicked;

    /// The picked fence's point picked, and where it's being dragged to.
    private int? _fencePoint;
    private (double X, double Z)? _fenceDragTo;

    /// How high the fences laid are (feet), whether they have barbed wire, and their colour.
    private int _fenceHeight = 6;
    private bool _fenceBarbed;
    private FenceColor _fenceColor;

    /// How near the pointer has to be to a fence's foot or top to pick it (pixels), and how far off fences are picked and marked (metres).
    private const float FencePickPixels = 8f;
    private const double FenceMarkReach = 1500.0;

    /// How near the pointer has to be to a post to go on it (pixels, and metres on the ground), the nearest two of a fence's points are to
    /// each other, and how near two are to be the same place (they're saved to the millimetre).
    private const float FenceSnapPixels = 14f;
    private const double FenceSnapReach = 25.0, FenceApart = 0.5, FenceSame = 0.003;

    /// The fence being laid laid, as one change to undo; then picked.
    private void LayFence()
    {
        if (_fencePoints.Count < 2 || new FenceLook([.. _fencePoints]) { Height = _fenceHeight, Barbed = _fenceBarbed, Color = _fenceColor } is not { Length: >= FenceLine.Shortest } look)
            return;
        BeginChange();
        (_fencePicked, _fencePoint) = (_world.Fences.Add(look).Id, null);
        foreach (var point in look.Points)
            ShareFencePost(point);
        EndChange();
        _fencePoints.Clear();
    }

    private static double FenceGap((double X, double Z) a, (double X, double Z) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));

    /// A fence with a post at a place but no point there given one, so the post stays put whatever's done to the rest of it.
    private void ShareFencePost((double X, double Z) at)
    {
        foreach (var fence in _world.FencePostsNear(at, FenceSame).Select(p => p.Fence).Distinct().ToList())
        {
            if (!_world.Fences.Items.TryGetValue(fence, out var other) || other.Look.Points is not { } points || points.Any(p => FenceGap(p, at) < FenceSame))
                continue;
            for (var k = 0; k + 1 < points.Length; k++)
                if (Math.Abs(FenceGap(points[k], at) + FenceGap(at, points[k + 1]) - FenceGap(points[k], points[k + 1])) < FenceSame)
                {
                    _world.Fences.Set(other, other.Look.With(k, at));
                    break;
                }
        }
    }

    /// The post by the pointer, if there's one near enough: another fence's (but those given), or one of the places given.
    private (double X, double Z)? FencePostUnder(float2 mouse, TerrainSource source, float2 origin, float2 size, IEnumerable<(double X, double Z)> own, Func<int, bool>? but = null)
    {
        if (Pick(mouse, origin, size, source) is not { } ground)
            return null;
        (double X, double Z)? best = null;
        var nearest = S(FenceSnapPixels);
        var posts = _world.FencePostsNear(source.ToRoute(ground.X, ground.Z), FenceSnapReach).Where(p => but is null || !but(p.Fence)).Select(p => (p.Post.X, p.Post.Z));
        foreach (var post in posts.Concat(own))
            if (Project(Ground(source, post), origin, size) is { } at && Distance(at, mouse) is var d && d < nearest)
                (best, nearest) = (post, d);
        return best;
    }

    /// A fence with every point it has at one place moved to another.
    private static FenceLook FenceMoved(FenceLook look, (double X, double Z) from, (double X, double Z) to) =>
        look with { Points = [.. look.Points.Select(p => FenceGap(p, from) < FenceSame ? to : p)] };

    private static bool FenceFits(FenceLook look) =>
        look.Length >= FenceLine.Shortest && Enumerable.Range(0, look.Points.Length - 1).All(k => FenceGap(look.Points[k], look.Points[k + 1]) >= FenceApart) &&
        look.Gates.All(g => GateLine.Fits(FenceGap(look.Points[g.Stretch], look.Points[g.Stretch + 1]), g.Leaves, look.Height));

    private List<Fence> FencesSharing((double X, double Z) at) => [.. _world.Fences.Items.Values.Where(f => f.Look.Points.Any(p => FenceGap(p, at) < FenceSame))];

    /// A point dragged and let go: every fence that has it moved with it, as one change to undo.
    private void MoveFencePoint((double X, double Z) from, (double X, double Z) to)
    {
        BeginChange();
        foreach (var fence in FencesSharing(from))
            _world.Fences.Set(fence, FenceMoved(fence.Look, from, to));
        ShareFencePost(to);
        EndChange();
    }

    /// A point added half way from the picked one to the next (from the last, to the one before it; with none picked, along the longest
    /// stretch), and picked. Not in a gate.
    private void AddFencePoint(Fence fence)
    {
        var points = fence.Look.Points;
        var free = Enumerable.Range(0, points.Length - 1).Where(k => fence.Look.GateAt(k) is null).ToList();
        var after = _fencePoint is not { } picked ? free.DefaultIfEmpty(-1).MaxBy(k => k < 0 ? 0.0 : FenceGap(points[k], points[k + 1])) :
            free.Contains(picked) ? picked : free.Contains(picked - 1) ? picked - 1 : -1;
        if (after < 0)
            return;
        var look = fence.Look.With(after, ((points[after].X + points[after + 1].X) * 0.5, (points[after].Z + points[after + 1].Z) * 0.5));
        if (!FenceFits(look))
            return;
        BeginChange();
        _world.Fences.Set(fence, look);
        EndChange();
        _fencePoint = after + 1;
    }

    /// A fence without one of its points: one that closes on itself still does, while there are three left to go round. None if it'd be too short.
    private static FenceLook? FenceWithout(FenceLook look, int point)
    {
        return look.Points.Length > 2 && look.Without(point) is var left && FenceFits(left) ? left : null;
    }

    private void DeleteFencePoint(Fence fence, int point)
    {
        if (FenceWithout(fence.Look, point) is not { } look)
            return;
        BeginChange();
        _world.Fences.Set(fence, look);
        EndChange();
        _fencePoint = null;
        Sfx.Back();
    }

    private void SetFence(Fence fence, FenceLook look)
    {
        // (Lower, the posts for its widest gates aren't made.)
        if (look.Gates.Any(g => GateLine.Sized(FenceGap(look.Points[g.Stretch], look.Points[g.Stretch + 1]), g.Leaves, look.Height).Width > GateLine.WidestTwo(look.Height) + 1e-3))
        {
            Say($"A gate in this fence is wider than {Units.Length(GateLine.WidestTwo(look.Height))}", Log.Level.Warn);
            return;
        }

        BeginChange();
        _world.Fences.Set(fence, look);
        EndChange();
    }

    /// Its mesh and its barbed wire's arms to its other side.
    private void FlipFence(Fence fence)
    {
        SetFence(fence, fence.Look.Flipped());
        if (_fencePoint is { } point)
            _fencePoint = fence.Look.Points.Length - 1 - point;
    }

    private static readonly (FenceColor, string)[] FenceColors = [(FenceColor.Galvanized, "Galvanized"), (FenceColor.Black, "Black"), (FenceColor.Green, "Green")];
    private static readonly (bool, string)[] FenceTops = [(false, "None"), (true, "3 strands")];
    private static (int, string)[] FenceHeights => [.. FenceSize.Heights.Select(h => (h, Units.Length(h * FenceLine.Foot)))];

    /// A fence's height, barbed wire and colour, as keys in a panel so wide.
    private static void FenceOptions(float width, FenceLook look, Action<FenceLook> set)
    {
        Row("Height", FenceHeights, look.Height, height => set(look with { Height = height }));
        Row("Barbed wire", FenceTops, look.Barbed, barbed => set(look with { Barbed = barbed }));
        Row("Color", FenceColors, look.Color, color => set(look with { Color = color }));

        void Row<T>(string label, (T Value, string Name)[] options, T now, Action<T> pick)
        {
            ImGui.Text(label);
            // (Each as wide as its name wants, and an even share of what's over.)
            var spare = (width - S(8f) * (options.Length - 1) - options.Sum(o => ImGui.CalcTextSize(o.Name).X)) / options.Length;
            for (var k = 0; k < options.Length; k++)
            {
                if (k > 0)
                    ImGui.SameLine();
                var on = EqualityComparer<T>.Default.Equals(options[k].Value, now);
                if (Segment($"{options[k].Name}##fence{label}", on, new float2(ImGui.CalcTextSize(options[k].Name).X + spare, 0f), Accent) && !on)
                    pick(options[k].Value);
            }
        }
    }

    private void DeleteFence(Fence fence)
    {
        BeginChange();
        _world.Fences.Remove(fence);
        EndChange();
        ClearFence();
        Sfx.Back();
    }

    private void ClearFence() => (_fencePicked, _fencePoint, _fenceDragTo, _gatePicked) = (null, null, null, null);

    private Fence? FencePicked() => _fencePicked is { } id && _world.Fences.Items.TryGetValue(id, out var fence) ? fence : null;

    /// Once a frame with the Fence tool.
    private void FenceInput(bool over)
    {
        _gateGhost = null;
        if (_tool != Tool.Fence || !_world3D || _world.Terrain is not { } terrain)
        {
            _fencePoints.Clear();
            ClearFence();
            return;
        }

        var (io, source) = (ImGui.GetIO(), terrain.Source);
        var (origin, size) = (_viewport.Min, _viewport.Max - _viewport.Min);
        if (_selectMode || _gateLay)
            _fencePoints.Clear();
        var picked = FencePicked();
        if (picked is null)
            ClearFence();
        else if (_fencePoint >= picked.Look.Points.Length)
            (_fencePoint, _fenceDragTo) = (null, null);

        // (A point dragged: only its outline till it's let go.)
        if (_fenceDragTo is { } to && picked is not null && _fencePoint is { } held)
        {
            _structureClicked = true;
            var points = picked.Look.Points;
            var from = points[held];
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                _fenceDragTo = null;
                if (to != from)
                    MoveFencePoint(from, to);
            }
            else if (ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            {
                // (Its other end too, to close it.)
                var sharing = FencesSharing(from);
                (double X, double Z)[] own = points.Length > 3 && points[0] != points[^1] ? held == 0 ? [points[^1]] : held == points.Length - 1 ? [points[0]] : [] : [];
                var at = FencePostUnder(io.MousePos, source, origin, size, own, id => sharing.Any(f => f.Id == id));
                if (at is null && Pick(io.MousePos, origin, size, source) is { } ground)
                    at = source.ToRoute(ground.X, ground.Z);
                if (at is { } free)
                    at = GatePostAt(picked.Look, held, free);
                if (at is { } there && sharing.All(f => FenceMoved(f.Look, from, there) is var moved && FenceFits(moved) && GatesClear(f.Look, moved, there, source)))
                    _fenceDragTo = there;
            }

            return;
        }

        if (!io.WantTextInput)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Backspace, false) && _fencePoints.Count > 0)
                _fencePoints.RemoveAt(_fencePoints.Count - 1);
            if (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false))
                LayFence();
            if (ImGui.IsKeyPressed(ImGuiKey.Delete, false) && _fencePoints.Count == 0 && picked is not null)
            {
                if (_fencePoint is { } point && picked.Look.Points.Length > 2)
                    DeleteFencePoint(picked, point);
                else if (GatePicked() is { } gate)
                    DeleteGate(picked, gate);
                else
                    DeleteFence(picked);
                return;
            }
        }

        if (over && !_fly.Looking && _gateLay && !_selectMode)
        {
            GateInput(source, origin, size);
            return;
        }

        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return;
        if (_selectMode)
        {
            // (The picked fence's points first, then the others'.)
            foreach (var fence in FencesInView(source).OrderBy(f => f.Id != _fencePicked))
                for (var k = 0; k < fence.Look.Points.Length; k++)
                    if (Project(Ground(source, fence.Look.Points[k]), origin, size) is { } ring && Distance(ring, io.MousePos) < S(SpotPixels))
                    {
                        ClearSelection();
                        _gatePicked = (fence.Look.GateAt(k) ?? fence.Look.GateAt(k - 1))?.Number;
                        (_fencePicked, _fencePoint, _fenceDragTo) = (fence.Id, k, PartsMove ? fence.Look.Points[k] : null);
                        _structureClicked = true;
                        return;
                    }

            _fencePoint = null;
            (_fencePicked, _gatePicked) = (null, null);
            if (FenceUnderPointer(io.MousePos, source, origin, size) is not var (under, stretch, _))
                return;
            (_fencePicked, _gatePicked) = (under.Id, under.Look.GateAt(stretch)?.Number);
            ClearSelection();
            _structureClicked = true;
            return;
        }

        _structureClicked = true;
        if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && _fencePoints.Count >= 2)
        {
            LayFence();
            return;
        }

        if (Pick(io.MousePos, origin, size, source) is not { } pressed)
            return;
        var p = FencePostUnder(io.MousePos, source, origin, size, FenceStart()) ?? source.ToRoute(pressed.X, pressed.Z);
        if (_fencePoints.Count == 0)
            ClearFence();
        if (_fencePoints.Count > 0 && FenceGap(_fencePoints[^1], p) < FenceApart)
            return;
        _fencePoints.Add(p);
        if (_fencePoints.Count > 3 && p == _fencePoints[0])
            LayFence();
    }

    /// The first point of the fence being laid, once there are enough for it to close on.
    private (double X, double Z)[] FenceStart() => _fencePoints.Count >= 3 ? [_fencePoints[0]] : [];

    private IEnumerable<Fence> FencesInView(TerrainSource source)
    {
        var (x, z) = source.ToRoute(_camera.X, _camera.Z);
        return _world.Fences.Items.Values.Where(f =>
        {
            var p = f.Look.Points;
            return p.Min(q => q.X) - x < FenceMarkReach && x - p.Max(q => q.X) < FenceMarkReach && p.Min(q => q.Z) - z < FenceMarkReach && z - p.Max(q => q.Z) < FenceMarkReach;
        });
    }

    /// A fence on the screen, a few metres of it at a time near the camera: its foot's two ends and its top's (none
    /// where one's behind it); which stretch that is, and how far along it.
    private IEnumerable<(float2 A, float2 B, float2 TopB, float2 TopA, int Stretch, double From, double To)> FenceOnScreen(IReadOnlyList<(double X, double Z)> points, int feet, TerrainSource source, float2 origin, float2 size)
    {
        var (x, z) = source.ToRoute(_camera.X, _camera.Z);
        for (var k = 0; k + 1 < points.Count; k++)
        {
            var (a, b) = (points[k], points[k + 1]);
            var (dx, dz) = (b.X - a.X, b.Z - a.Z);
            var length = Math.Sqrt(dx * dx + dz * dz);
            if (length < 1e-6)
                continue;
            // (Only what's within reach of the camera of a long stretch.)
            var middle = ((x - a.X) * dx + (z - a.Z) * dz) / length;
            var (from, to) = (Math.Max(0.0, middle - FenceMarkReach), Math.Min(length, middle + FenceMarkReach));
            if (to <= from)
                continue;
            var steps = Math.Clamp((int)Math.Ceiling((to - from) / FenceLine.SpanMost), 1, 400);
            (float2 Foot, float2 Top)? last = null;
            for (var n = 0; n <= steps; n++)
            {
                var s = (from + (to - from) * n / steps) / length;
                var g = Ground(source, (a.X + dx * s, a.Z + dz * s));
                (float2, float2)? now = Project(g, origin, size) is { } foot && Project((g.X, g.Y + FenceLine.Gap + feet * FenceLine.Foot, g.Z), origin, size) is { } top ? (foot, top) : null;
                if (last is var (la, lt) && now is var (na, nt))
                    yield return (la, na, nt, lt, k, from + (to - from) * (n - 1) / steps, from + (to - from) * n / steps);
                last = now;
            }
        }
    }

    /// The fence under the pointer: one it's on the mesh of, or by the foot or top of; the nearest to the camera of those it's on; and where on
    /// it: the stretch, and how far along that.
    private (Fence Fence, int Stretch, double Along)? FenceUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        (Fence, int, double)? best = null;
        var (nearest, tallest) = (S(FencePickPixels), 0f);
        foreach (var fence in FencesInView(source))
            foreach (var (a, b, tb, ta, stretch, from, to) in FenceOnScreen(fence.Look.Points, fence.Look.Height, source, origin, size))
            {
                var off = Inside(mouse, a, b, tb, ta) ? 0f : MathF.Min(DistanceToLine(mouse, a, b), DistanceToLine(mouse, ta, tb));
                var tall = Distance(a, ta);
                if (off < nearest || off == 0f && nearest == 0f && tall > tallest)
                {
                    var (d, m) = (b - a, mouse - a);
                    var share = Math.Clamp((d.X * m.X + d.Y * m.Y) / Math.Max(d.X * d.X + d.Y * d.Y, 1e-3f), 0f, 1f);
                    (best, nearest, tallest) = ((fence, stretch, from + (to - from) * share), off, tall);
                }
            }

        return best;

        static bool Inside(float2 p, float2 a, float2 b, float2 c, float2 d)
        {
            static float Turn(float2 p, float2 q, float2 r) => (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);
            var (t0, t1, t2, t3) = (Turn(a, b, p), Turn(b, c, p), Turn(c, d, p), Turn(d, a, p));
            return t0 > 0f && t1 > 0f && t2 > 0f && t3 > 0f || t0 < 0f && t1 < 0f && t2 < 0f && t3 < 0f;
        }
    }

    /// The foot of each fence near the camera, and its points (the picked one's white; a dragged point where it's got to); and the one being laid, on to the pointer.
    private void DrawFences(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        void Line(IReadOnlyList<(double X, double Z)> points, Rgba color, float thick)
        {
            foreach (var (a, b, _, _, _, _, _) in FenceOnScreen(points, 0, source, origin, size))
                draw.AddLine(a, b, color, thick);
        }

        ((double X, double Z) From, (double X, double Z) To)? dragged =
            _fenceDragTo is { } drag && _fencePoint is { } held && FencePicked() is { } moving && held < moving.Look.Points.Length ? (moving.Look.Points[held], drag) : null;
        foreach (var fence in FencesInView(source))
        {
            var mine = fence.Id == _fencePicked;
            var points = fence.Look.Points;
            if (dragged is var (from, to))
                points = FenceMoved(fence.Look, from, to).Points;
            Line(points, mine ? Rgba.White : Accent.WithAlpha(0.9f), S(mine ? 3f : 2f));
            for (var k = 0; k < points.Length; k++)
                if (Project(Ground(source, points[k]), origin, size) is { } at)
                    RingDot(draw, at, mine && _fencePoint == k, k == 0 || k == points.Length - 1);
        }

        if (GatePicked() is { } gate && FencePicked()?.Look.Points is { } its && _fenceDragTo is null)
            Line(its[gate.Stretch..(gate.Stretch + 2)], Rgba.White, S(6f));
        if (_gateGhost is var (first, second))
        {
            Line([first, second], Rgba.White, S(6f));
            foreach (var post in new[] { first, second })
                if (Project(Ground(source, post), origin, size) is { } at)
                    RingDot(draw, at, false, true, 0.8f);
        }

        if (_fencePoints.Count == 0)
            return;
        var laying = new List<(double X, double Z)>(_fencePoints);
        if (Pick(ImGui.GetIO().MousePos, origin, size, source) is { } pointer)
            laying.Add(FencePostUnder(ImGui.GetIO().MousePos, source, origin, size, FenceStart()) ?? source.ToRoute(pointer.X, pointer.Z));
        Line(laying, Rgba.White.WithAlpha(0.8f), S(3f));
        foreach (var point in _fencePoints)
            if (Project(Ground(source, point), origin, size) is { } at)
                RingDot(draw, at, false, true, 0.8f);
    }

    /// The picked fence in the Inspector: its length; a point added or taken away; the fence taken away.
    private void FenceSection(float width)
    {
        if (FencePicked() is not { } fence)
            return;
        GateSection(width);
        Section("Fence");
        ImGui.TextWrapped(Distance(fence.Look.Length));
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        if (Segment("Add point##fence", false, half, Accent))
            AddFencePoint(fence);
        ImGui.SameLine();
        ImGui.BeginDisabled(_fencePoint is null || fence.Look.Points.Length <= 2);
        if (Segment("Delete point##fence", false, half, Accent) && _fencePoint is { } doomed)
            DeleteFencePoint(fence, doomed);
        ImGui.EndDisabled();
        FenceOptions(width, fence.Look, look => SetFence(fence, look));
        if (Segment("Flip##fence", false, half, Accent))
            FlipFence(fence);
        ImGui.SameLine();
        if (Segment("Delete fence##fence", false, half, Accent))
            DeleteFence(fence);
    }
}
