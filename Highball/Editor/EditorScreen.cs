using System.Globalization;
using Brutal.ImGuiApi;
using Brutal.VulkanApi;
using Highball.App;
using Highball.Editor.Tools;
using Highball.Session;
using Highball.Session.Route;
using Highball.World;
using RailWerkz.Vulkan;
using RailWerkz.UI;
using RailWerkz.UI.Anim;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The route editor: a menu bar; the tools down the left edge; the viewport; the outliner and inspector on the right and the content
/// browser along the bottom (docked: movable, closable, put back by Window > Reset Layout); the status bar. One player. Underneath, the
/// route is kept and changed exactly as the server and players run it (a local session, edits as commands), so what's
/// built here is what multiplayer gets.
public sealed class EditorScreen : Screen, IWorldScreen
{
    private readonly ToolGroup[] _rail = EditorTools.Rail();
    private readonly EditorTool[] _tools;

    /// The group whose tools are open beside the rail, if any.
    private ToolGroup? _open;

    /// What tools ask drawn over the world this frame.
    private readonly List<(RoutePoint From, RoutePoint To)> _previews = [];
    private readonly List<(RoutePoint At, string Text)> _labels = [];

    public void AddPreview(RoutePoint from, RoutePoint to) => _previews.Add((from, to));

    private readonly List<IReadOnlyList<RoutePoint>> _paths = [];
    private readonly List<(RoutePoint From, RoutePoint To)> _guides = [];

    public void AddPath(IReadOnlyList<RoutePoint> points) => _paths.Add(points);

    public void AddGuide(RoutePoint from, RoutePoint to) => _guides.Add((from, to));

    private RouteState? _endsFor;
    private List<TrackEnd> _ends = [];
    private (bool Show, TrackEnd? Marked, TrackEnd? Also) _showEnds;

    public IReadOnlyList<TrackEnd> Ends
    {
        get
        {
            var route = Session.View.Route;
            if (!ReferenceEquals(route, _endsFor))
                (_endsFor, _ends) = (route, TrackEnds.Find(route));
            return _ends;
        }
    }

    /// How near the pointer has to come to a track's end to take it (pixels).
    private float SnapReach => S(16f);

    public TrackEnd? EndUnderPointer()
    {
        float2 mouse = ImGui.GetIO().MousePos;
        TrackEnd? best = null;
        var reach = SnapReach * SnapReach;
        foreach (var end in Ends)
        {
            if (ToScreen(end.At) is not { } at)
                continue;
            var (dx, dy) = (at.X - mouse.X, at.Y - mouse.Y);
            if (dx * dx + dy * dy < reach)
                (best, reach) = (end, dx * dx + dy * dy);
        }

        return best;
    }

    public void ShowEnds(TrackEnd? marked, TrackEnd? also) => _showEnds = (true, marked, also);

    public void AddLabel(RoutePoint at, string text) => _labels.Add((at, text));
    private EditorTool _tool;
    private EditorContext _context = null!;

    private readonly EditorCamera _camera = new();
    private RouteView? _view;
    private SkyLight? _sky;
    private GroundSource? _terrain;
    private GroundPatches? _ground;
    private TrackWork? _track;
    /// The store shown (TrackWork's, till the route's built whole again).
    private TrackStore? _shown;
    private TrackChunks? _chunks;
    /// Rebuilds round edits taken in and not all drawn yet, with when they were taken in.
    private readonly List<(TrackWork.Change Change, long TakenAt)> _showing = [];
    private readonly TrackLines _lines = new();
    private bool _placedCamera;

    /// The viewport: the dockspace's middle, where the world shows (screen pixels).
    private (float2 Min, float2 Max) _viewport = (new float2(0f, 0f), new float2(1f, 1f));
    private float2 ViewportSize => new(MathF.Max(1f, _viewport.Max.X - _viewport.Min.X), MathF.Max(1f, _viewport.Max.Y - _viewport.Min.Y));

    private readonly Outliner _outliner = new();
    private readonly ContentBrowser _content = new();
    private bool _showOutliner = true, _showInspector = true, _showContent = true, _resetLayout, _showControls;

    /// The picked line's tint, and what it was made for.
    private SelectionMesh? _selection;
    private (long Way, TrackStore? Store) _selectionFor;

    private string _notice = string.Empty;
    private double _noticeAt = -10.0;
    private long _pickedWay;

    public EditorScreen()
    {
        _tools = [.. _rail.SelectMany(g => g.Tools)];
        _tool = _tools[0];
    }

    public override bool EditorTheme => true;

    public override bool CapturesMouse => _camera.Grabbing;

    public SessionClient Session => Game.Instance.Session ?? throw new InvalidOperationException("The editor has no session.");

    public RoutePoint? PointerOnGround { get; private set; }

    /// The pointer is over the viewport and nothing's in front of it.
    public bool PointerFree
    {
        get
        {
            var m = ImGui.GetIO().MousePos;
            var onSwitch = m.X >= _switch.Min.X && m.Y >= _switch.Min.Y && m.X < _switch.Max.X && m.Y < _switch.Max.Y;
            return !Keyboard.PointerBlocked && !onSwitch && m.X >= _viewport.Min.X && m.Y >= _viewport.Min.Y && m.X < _viewport.Max.X && m.Y < _viewport.Max.Y;
        }
    }

    public bool KeysFree => !Keyboard.KeysBlocked;

    /// Where the 2D / 3D switch is on the screen (clicks there aren't the world's).
    private (float2 Min, float2 Max) _switch;
    public float MetresPerPixel { get; private set; } = 1f;

    /// Whether a line's there to pick: track laid by hand, or what finished track was built from. Map data (mapped track, roads) isn't
    /// shown, so it isn't picked.
    public bool Shown(Way way) =>
        TrackLines.IsLaid(way) || (_track?.Built is { } built && _shown is { } store && built.FindWay(way.Id) is not null && store.LinesOf(way.Id).Length > 0);

    public long PickedWay
    {
        get => _pickedWay;
        set
        {
            if (_pickedWay == value)
                return;
            _pickedWay = value;
            _lines.Repaint();
        }
    }

    /// What undoes each edit made here, newest last.
    private readonly List<ICommand> _undo = [];

    /// Sends an edit (shown at once, taken back with a notice if the server refuses it) and remembers what undoes it.
    public bool Submit(ICommand command)
    {
        var undo = command switch
        {
            AddWay add => new RemoveWay(add.Way.Id),
            RestoreWay restore => new RemoveWay(restore.Way.Id),
            RemoveWay remove when Session.View.Route.FindWay(remove.WayId) is { } way => new RestoreWay(way),
            SetTrack set => set.Undo(Session.View.Route),
            _ => (ICommand?)null,
        };
        if (!Session.Submit(command, out var why))
        {
            Notice(why ?? "Refused");
            return false;
        }

        if (undo is not null)
            _undo.Add(undo);
        return true;
    }

    /// Ctrl+Z: the last edit made here taken back.
    private void Undo()
    {
        if (_undo.Count == 0)
            return;
        var undo = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        if (!Session.Submit(undo, out var why))
            Notice($"Can't undo: {why}");
    }

    public void Notice(string text)
    {
        RailWerkz.Core.Logging.Log.Info($"Editor: {text}");
        _notice = text;
        _noticeAt = Tween.Now;
    }

    public override void Enter()
    {
        _context = new EditorContext(this);
        Session.Rejected += OnRejected;
        _tool.Enter(_context);
        if (DevArgs.Tool is { } wanted && _tools.FirstOrDefault(t => t.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) is { } tool)
            Use(tool);
    }

    public override void Exit()
    {
        _tool.Exit(_context);
        if (Game.Instance.Session is { } session)
            session.Rejected -= OnRejected;
        _lines.Dispose();
        _content.Dispose();
        _selection?.Mesh?.Dispose();
        _chunks?.Dispose();
        _ground?.Dispose();
        _view?.Dispose();
        _sky?.Dispose();
        Game.Instance.LeaveSession();
    }

    private void OnRejected(ICommand command, string why) => Notice($"Refused: {why}");

    private float Ground(double x, double z)
    {
        var h = _terrain?.HeightAt(x, z) ?? float.NaN;
        return float.IsNaN(h) ? _terrain?.Fallback ?? 0f : h;
    }

    /// The first time the route's there: its ground, the sky over it, and its finished track started (built in the background, or
    /// read from its cache).
    private void OpenWorld(RouteState route)
    {
        _terrain = new GroundSource(Routes.World, route.AllTerrainEdits);
        _ground = new GroundPatches(_terrain);
        var middle = _terrain.Middle() ?? (0.0, 0.0);
        var geo = route.Projection.Inverse(new RoutePoint(middle.East, middle.North));
        _sky = new SkyLight(geo.Lat, geo.Lon, route.Projection.GridNorth(geo));
        _view = new RouteView(_sky);
        PlaceCamera(route);
        _track = new TrackWork(Routes.World, route, (_camera.X, _camera.Z));
    }

    /// First time the route's there: over the track laid by hand (the laid point nearest the middle of it all), else the
    /// middle of the terrain.
    private void PlaceCamera(RouteState route)
    {
        var laid = route.AllWays.Where(w => w.Rail && w.Id < 0 && w.Lat.Length > 0).ToList();
        (double East, double North)? at = null;
        var points = laid.Select(w => route.Projection.Forward(new GeoPoint(w.Lat[w.Lat.Length / 2], w.Lon[w.Lon.Length / 2])))
            .Where(p => _terrain?.IsBuilt(p.East, p.North) != false).ToList();
        if (points.Count > 0)
        {
            var (me, mn) = (points.Average(p => p.East), points.Average(p => p.North));
            var best = points.MinBy(p => (p.East - me) * (p.East - me) + (p.North - mn) * (p.North - mn));
            at = (best.East, best.North);
        }

        if (DevArgs.Pick is { } wanted)
        {
            var p = route.Projection.Forward(new GeoPoint(wanted.Lat, wanted.Lon));
            at = (p.East, p.North);
        }

        at ??= _terrain?.Middle();
        if (at is not { } p0)
            return;
        (_camera.X, _camera.Z) = (p0.East, -p0.North + 250.0);
        _camera.Yaw = 0f;
        _camera.Y = 400.0;
        if (DevArgs.Camera is { } c)
        {
            (_camera.X, _camera.Z, _camera.Y) = (c.East, -c.North, c.Height);
            (_camera.Yaw, _camera.Pitch) = (c.Yaw * MathF.PI / 180f, c.Pitch * MathF.PI / 180f);
        }

        if (DevArgs.View2D)
        {
            _camera.View = EditorCamera.Mode.TwoD;
            if (DevArgs.Camera is null)
                _camera.Z -= 250.0;
            _camera.Height2D = (float)Math.Max(_camera.Y, 200.0);
        }

        if (DevArgs.Pick is { } pick && LookTool.Nearest(route, route.Projection.Forward(new GeoPoint(pick.Lat, pick.Lon)), 50f, Shown) is { } way)
        {
            PickedWay = way.Id;
            // (A test look on it, in this session only: Inspector's choices, as --look gives them, "-" for none.)
            if (DevArgs.Look is { } look)
            {
                var tags = new SortedDictionary<string, string>(way.Tags, StringComparer.Ordinal);
                foreach (var (key, value) in (ReadOnlySpan<(string, string)>)[(Highball.Track.TrackTags.Ballast, look.Ballast), (Highball.Track.TrackTags.RailSide, look.RailSide), (Highball.Track.TrackTags.RailTop, look.RailTop), (Highball.Track.TrackTags.Mat, look.Mat)])
                    if (value == "-")
                        tags.Remove(key);
                    else
                        tags[key] = value;
                Submit(new SetTrack([way with { Tags = tags }], [], []));
            }

            // A test pick with no camera given: low and close over it.
            if (DevArgs.Camera is null && !DevArgs.View2D && at is { } p1)
            {
                (_camera.X, _camera.Z, _camera.Y, _camera.Pitch) = (p1.East, -p1.North + 45.0, Ground(p1.East, -p1.North + 45.0) + 22.0, -0.45f);
            }
        }
        _placedCamera = true;
    }

    public override void Update(float dt)
    {
        var session = Game.Instance.Session;
        if (session is null || session.State is SessionClient.Phase.Refused or SessionClient.Phase.Disconnected)
        {
            if (Keyboard.Pressed(ImGuiKey.Escape) || Keyboard.Pressed(ImGuiKey.Enter))
                Game.Instance.Pop();
            return;
        }

        if (!session.Joined)
            return;

        var route = session.View.Route;
        if (_view is null)
            OpenWorld(route);
        else if (!_placedCamera)
            PlaceCamera(route);

        var io = ImGui.GetIO();
        var pointerFree = PointerFree;
        var mouse = (float2)io.MousePos - _viewport.Min;
        _camera.Update(dt, ViewportSize, pointerFree, KeysFree, Ground, mouse);

        // Keys every tool shares.
        if (KeysFree)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Tab) || ImGui.IsKeyPressed(ImGuiKey.F2))
                _camera.Toggle(Ground);
            foreach (var tool in _tools)
                if (tool.Key is { } key && ImGui.IsKeyPressed(key, false))
                    Use(tool);
            if (ImGui.IsKeyPressed(ImGuiKey.Backspace, false))
                _tool.Cancel(_context);
            if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
                Game.Instance.Pop();
            if (io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.Z))
                Undo();
            if (ImGui.IsKeyPressed(ImGuiKey.Delete, false) && _pickedWay != 0 && Submit(new RemoveWay(_pickedWay)))
                PickedWay = 0;
        }

        FindPointer(mouse, pointerFree);
        UpdateWorld(route);
        _previews.Clear();
        _paths.Clear();
        _guides.Clear();
        _labels.Clear();
        _showEnds = default;
        _tool.Update(_context);
    }

    /// The ground, the track and the sky brought up to date round the camera.
    private void UpdateWorld(RouteState route)
    {
        _track!.Focus = (_camera.X, _camera.Z);
        _track.Want(route);
        if (_track.Store is { } store && store != _shown)
        {
            _shown = store;
            _terrain!.Use(store);
            _chunks?.Dispose();
            _chunks = new TrackChunks(store);
            _lines.PickedOnly = true;
            _lines.Repaint();
        }

        // What's been rebuilt round an edit, taken in.
        while (_track.TakeChange() is { } change)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            _terrain!.Refresh(change.Tiles, change.Details);
            _chunks?.Refresh(change.Chunks);
            _lines.Repaint();
            _selectionFor = default;
            _showing.Add((change, System.Diagnostics.Stopwatch.GetTimestamp()));
            RailWerkz.Core.Logging.Log.Info($"Track: rebuilt round an edit, taken in on the main thread in {clock.Elapsed.TotalMilliseconds:0.00} ms");
        }

        if (_track.DetailsDone)
            _terrain!.DetailsArrived();
        _ground!.Update(_camera.X, _camera.Y, _camera.Z);
        _chunks?.Update(_camera.X, _camera.Z);
        foreach (var (change, takenAt) in _showing.Where(s => s.Change.Chunks.All(k => _chunks?.Current(k, _camera.X, _camera.Z) != false)).ToList())
        {
            _showing.Remove((change, takenAt));
            RailWerkz.Core.Logging.Log.Info($"Track: the edit's finished track on screen {System.Diagnostics.Stopwatch.GetElapsedTime(change.Since).TotalMilliseconds:0} ms after it was made " +
                                            $"({System.Diagnostics.Stopwatch.GetElapsedTime(takenAt).TotalMilliseconds:0} ms after it was taken in)");
        }

        // Laid since the finished track was built: what it's not built from.
        var from = _track.Built;
        _lines.Update(route, _terrain!, _camera.X, -_camera.Z, _pickedWay, from is not null ? id => from.FindWay(id) is not null : null);

        // The picked line's tint, once the finished track's there to lay it over.
        var built = _track.Store;
        if (_selectionFor != (_pickedWay, built))
        {
            _selectionFor = (_pickedWay, built);
            if (_selection?.Mesh is { } old)
                Gpu.Defer(old.Dispose);
            _selection = built is not null && _pickedWay != 0 && route.FindWay(_pickedWay) is { } way ? Selection.Build(built, way.Id, way.Rail) : null;
            _view!.Selection = _selection;
        }

        // The land round the camera, for the light it sends back up.
        var spacing = _terrain!.Spacing;
        var (cover, _) = _terrain.Ground((int)Math.Round(_camera.X / spacing), (int)Math.Round(_camera.Z / spacing), 150f);
        if (cover.X + cover.Y + cover.Z > 0f)
            _sky!.SetGround(new float3(cover.X, cover.Y, cover.Z));
        _sky!.Update(_camera.View == EditorCamera.Mode.TwoD ? 0f : (float)_ground.ViewLimit);
    }

    private void Use(EditorTool tool)
    {
        _open = _rail.First(g => g.Tools.Contains(tool)) is { Tools.Length: > 1 } or { Name: "Track" } ? _rail.First(g => g.Tools.Contains(tool)) : null;
        if (tool == _tool)
            return;
        if (!Laying.Lays(tool))
            Laying.Current.Clear();
        _tool.Exit(_context);
        _tool = tool;
        _tool.Enter(_context);
    }

    /// Where the pointer's ray meets the ground: stepped out until it's under the terrain, then halved down to it.
    /// mouse: in viewport pixels.
    private void FindPointer(float2 mouse, bool pointerFree)
    {
        PointerOnGround = null;
        if (!pointerFree)
            return;
        var size = ViewportSize;
        var ray = _camera.RayThrough(mouse, size);
        double x = _camera.X, y = _camera.Y, z = _camera.Z;
        var step = 2.0;
        double before = 0, t = 0;
        var found = false;
        for (var i = 0; i < 400 && t < 40000; i++)
        {
            t += step;
            if (y + ray.Y * t <= Ground(x + ray.X * t, z + ray.Z * t))
            {
                found = true;
                break;
            }

            before = t;
            step *= 1.08;
        }

        if (!found)
            return;
        var (lo, hi) = (before, t);
        for (var i = 0; i < 24; i++)
        {
            var mid = (lo + hi) * 0.5;
            if (y + ray.Y * mid <= Ground(x + ray.X * mid, z + ray.Z * mid))
                hi = mid;
            else
                lo = mid;
        }

        PointerOnGround = new RoutePoint(x + ray.X * hi, -(z + ray.Z * hi));
        MetresPerPixel = (float)(hi * 2.0 * Math.Tan(_camera.FieldOfView * 0.5) / Math.Max(size.Y, 1f));
    }

    public void RenderWorld(CommandBuffer cmd, int width, int height)
    {
        if (_view is null || _ground is null || Game.Instance.Session is not { Joined: true } session)
            return;
        var size = ViewportSize;
        _view.Render(cmd, new int2((int)size.X, (int)size.Y), _camera, _ground, _chunks, _lines, session.View.Route.Info.CellSize);
    }

    // --- The interface. ---

    private const string OutlinerWindow = "Outliner", InspectorWindow = "Inspector", ContentWindow = "Content Browser";

    /// The private ImGuiDockNodeFlags_DockSpace, which a node made with DockBuilderAddNode needs to be a dockspace.
    private const ImGuiDockNodeFlags DockSpaceNode = (ImGuiDockNodeFlags)(1 << 10);

    private float RailWidth => S(48f);

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        draw.AddRectFilled(new float2(0f, 0f), size, Background);
        var session = Game.Instance.Session;
        if (session is not { Joined: true })
            return;

        var top = DrawMenuBar();
        var statusHeight = S(28f);
        DrawRail(top, size.Y - top - statusHeight);
        DrawDockSpace(new float2(RailWidth, top), new float2(size.X - RailWidth, size.Y - top - statusHeight));
        _view?.Show(draw, _viewport.Min, _viewport.Max);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(8f)));
        if (_showOutliner)
            DrawOutliner(session);
        if (_showInspector)
            DrawInspector(session);
        if (_showContent)
            DrawContent();
        ImGui.PopStyleVar();

        DrawPreviews(draw);
        DrawViewSwitch(draw);
        DrawStatus(size, statusHeight, session);
        DrawNotice(draw);
        if (_showControls)
            DrawControls();
    }

    /// The menu bar, plain, with room round its items; returns its height.
    private float DrawMenuBar()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(7f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(10f), S(6f)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(8f)));
        if (!ImGui.BeginMainMenuBar())
        {
            ImGui.PopStyleVar(3);
            return 0f;
        }

        var height = ImGui.GetWindowSize().Y;
        if (ImGui.BeginMenu("File"))
        {
            if (ImGui.MenuItem("Exit Editor", "Esc"))
                Game.Instance.Pop();
            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("View"))
        {
            if (ImGui.MenuItem("3D", "Tab", _camera.View == EditorCamera.Mode.ThreeD) && _camera.View != EditorCamera.Mode.ThreeD)
                _camera.Toggle(Ground);
            if (ImGui.MenuItem("2D", "Tab", _camera.View == EditorCamera.Mode.TwoD) && _camera.View != EditorCamera.Mode.TwoD)
                _camera.Toggle(Ground);
            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("Window"))
        {
            ImGui.MenuItem(OutlinerWindow, "", ref _showOutliner);
            ImGui.MenuItem(InspectorWindow, "", ref _showInspector);
            ImGui.MenuItem(ContentWindow, "", ref _showContent);
            ImGui.Separator();
            if (ImGui.MenuItem("Reset Layout"))
                (_resetLayout, _showOutliner, _showInspector, _showContent) = (true, true, true, true);
            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("Help"))
        {
            ImGui.MenuItem("Controls", "", ref _showControls);
            ImGui.EndMenu();
        }

        if (Activity() is { Length: > 0 } activity)
        {
            ImGui.SameLine(ImGui.GetWindowSize().X - ImGui.CalcTextSize(activity).X - S(14f));
            ImGui.TextDisabled(activity);
        }

        ImGui.EndMainMenuBar();
        ImGui.PopStyleVar(3);
        return height;
    }

    /// What's being worked on, if anything.
    private string Activity() =>
        _track?.Status is { Length: > 0 } status ? status
        : _track is { DetailsDone: false } ? "Shaping the ground round the bridges"
        : _chunks?.Loading == true ? "Loading meshes"
        : "";

    /// The tools, a column of small buttons down the left edge; a group's tools open in a column beside it.
    private void DrawRail(float top, float height)
    {
        ImGui.SetNextWindowPos(new float2(0f, top));
        ImGui.SetNextWindowSize(new float2(RailWidth, height));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Chrome.Float4);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(6f), S(6f)));
        ImGui.Begin("##rail", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking);
        ImGui.PopStyleVar();
        float? openAt = null;
        foreach (var group in _rail)
        {
            var on = group.Tools.Contains(_tool);
            if (IconButton(group.Name, group.Icon, on || _open == group, group.Tools.Length == 1 && group.Tools[0].Key is { } key ? $"{group.Name} ({KeyName(key)})" : group.Name))
            {
                if (group.Tools.Length == 1 && group.Name != "Track")
                    Use(group.Tools[0]);
                else
                    _open = _open == group ? null : group;
            }

            if (_open == group)
                openAt = ImGui.GetItemRectMin().Y;
        }

        ImGui.End();
        ImGui.PopStyleColor();

        // A group's tools in a small window beside the rail.
        if (_open is { } open && openAt is { } y)
        {
            ImGui.SetNextWindowPos(new float2(RailWidth + S(6f), y), ImGuiCond.Appearing);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(6f), S(6f)));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, S(6f));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(0f, S(2f)));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(8f), S(6f)));
            var stay = true;
            if (ImGui.Begin(open.Name, ref stay, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking))
            {
                foreach (var tool in open.Tools)
                    if (ToolRow(tool))
                        Use(tool);
                if (_tool is PrefabsTool prefabs && open.Tools.Contains(_tool))
                    PrefabsPanel(prefabs);
                if (_tool is SidingTool siding && open.Tools.Contains(_tool))
                    SidingPanel(siding);
            }

            ImGui.End();
            ImGui.PopStyleVar(4);
            if (!stay)
                _open = null;
        }
    }

    /// Under the tools, what prefab's laid: the kind, then which of it (a switch's size, and its side).
    private void PrefabsPanel(PrefabsTool prefabs)
    {
        var width = S(176f);
        ImGui.Dummy(new float2(width, S(4f)));
        float2 line = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddLine(line, line + new float2(width, 0f), Stroke, S(1f));
        ImGui.Dummy(new float2(width, S(6f)));

        var kind = (width - S(4f)) / 2f;
        if (Chip("Switch", !prefabs.Crossover, kind))
            prefabs.Crossover = false;
        ImGui.SameLine(0f, S(4f));
        if (Chip("Crossover", prefabs.Crossover, kind))
            prefabs.Crossover = true;
        ImGui.Dummy(new float2(width, S(2f)));
        var perRow = 3;
        var chip = (width - S(4f) * (perRow - 1)) / perRow;
        for (var i = 0; i < PrefabsTool.Sizes.Length; i++)
        {
            if (i % perRow != 0)
                ImGui.SameLine(0f, S(4f));
            if (Chip($"No. {PrefabsTool.Sizes[i]}", prefabs.Size == PrefabsTool.Sizes[i], chip))
                prefabs.Size = PrefabsTool.Sizes[i];
        }

        ImGui.Dummy(new float2(width, S(2f)));
        var half = (width - S(4f)) / 2f;
        if (Chip("Left", !prefabs.Right, half))
            prefabs.Right = false;
        ImGui.SameLine(0f, S(4f));
        if (Chip("Right", prefabs.Right, half))
            prefabs.Right = true;
    }

    /// Under the tools, what siding's laid: passing or stub, its switches' size, and its side.
    private void SidingPanel(SidingTool siding)
    {
        var width = S(176f);
        ImGui.Dummy(new float2(width, S(4f)));
        float2 line = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddLine(line, line + new float2(width, 0f), Stroke, S(1f));
        ImGui.Dummy(new float2(width, S(6f)));

        var half = (width - S(4f)) / 2f;
        if (Chip("Passing", !siding.Stub, half))
            siding.Stub = false;
        ImGui.SameLine(0f, S(4f));
        if (Chip("Stub", siding.Stub, half))
            siding.Stub = true;
        ImGui.Dummy(new float2(width, S(2f)));
        var chip = (width - S(4f) * 2) / 3;
        for (var i = 0; i < PrefabsTool.Sizes.Length; i++)
        {
            if (i % 3 != 0)
                ImGui.SameLine(0f, S(4f));
            if (Chip($"No. {PrefabsTool.Sizes[i]}##siding", siding.Size == PrefabsTool.Sizes[i], chip))
                siding.Size = PrefabsTool.Sizes[i];
        }

        ImGui.Dummy(new float2(width, S(2f)));
        if (Chip("Left##siding", !siding.Right, half))
            siding.Right = false;
        ImGui.SameLine(0f, S(4f));
        if (Chip("Right##siding", siding.Right, half))
            siding.Right = true;

        // How far off the track, in tenths of a metre.
        ImGui.Dummy(new float2(width, S(2f)));
        ImGui.SetNextItemWidth(width);
        var spacing = siding.Spacing;
        if (ImGui.SliderFloat("##sidingspacing", ref spacing, SidingTool.MinSpacing, SidingTool.MaxSpacing, "%.1f m apart", ImGuiSliderFlags.AlwaysClamp))
            siding.Spacing = MathF.Round(spacing * 10f) / 10f;
    }

    /// A small choice button, lit when it's the one chosen.
    private bool Chip(string label, bool on, float width)
    {
        var pressed = ImGui.InvisibleButton($"##chip{label}", new float2(width, S(26f)), ImGuiButtonFlags.None);
        var hovered = ImGui.IsItemHovered();
        float2 min = ImGui.GetItemRectMin(), max = ImGui.GetItemRectMax();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(min, max, on ? Accent.WithAlpha(0.28f) : hovered ? RaisedHover : Raised, S(4f));
        if (on)
            draw.AddRect(min, max, Accent.WithAlpha(0.7f), S(4f), ImDrawFlags.None, S(1f));
        Canvas.Text(draw, Medium, S(13f), new float2((min.X + max.X) * 0.5f, min.Y + S(6f)), on || hovered ? Text : TextDim, label.Split("##")[0], Align.Center);
        return pressed;
    }

    /// A tool in a group's window: its icon, its name, and its key on the right; the one in hand marked with a bar.
    private bool ToolRow(EditorTool tool)
    {
        var on = tool == _tool;
        var (width, height) = (S(176f), S(30f));
        var pressed = ImGui.InvisibleButton($"##{tool.Name}", new float2(width, height), ImGuiButtonFlags.None);
        var hovered = ImGui.IsItemHovered();
        float2 min = ImGui.GetItemRectMin(), max = ImGui.GetItemRectMax();
        var draw = ImGui.GetWindowDrawList();
        if (on || hovered)
            draw.AddRectFilled(min, max, on ? Accent.WithAlpha(0.22f) : RaisedHover, S(4f));
        if (on)
            draw.AddRectFilled(min + new float2(0f, S(6f)), new float2(min.X + S(3f), max.Y - S(6f)), Accent, S(2f));
        ToolIcons.Draw(draw, tool.Icon, new float2(min.X + S(20f), (min.Y + max.Y) * 0.5f), S(8f), on ? Text : TextDim, S(1.5f));
        Canvas.Text(draw, Medium, S(14f), new float2(min.X + S(38f), min.Y + S(7f)), on || hovered ? Text : TextDim, tool.Name);
        if (tool.Key is { } key)
            Canvas.Text(draw, Medium, S(12f), new float2(max.X - S(10f), min.Y + S(8f)), TextFaint, KeyName(key), Align.Right);
        return pressed;
    }

    private bool IconButton(string id, ToolIcon icon, bool on, string tip)
    {
        var size = RailWidth - S(12f);
        ImGui.PushStyleColor(ImGuiCol.Button, on ? Accent.WithAlpha(0.35f).Float4 : new float4(0f, 0f, 0f, 0f));
        var pressed = ImGui.Button($"##{id}", new float2(size, size));
        ImGui.PopStyleColor();
        float2 min = ImGui.GetItemRectMin(), max = ImGui.GetItemRectMax();
        ToolIcons.Draw(ImGui.GetWindowDrawList(), icon, (min + max) * 0.5f, size * 0.3f, on ? Text : TextDim, S(1.5f));
        if (ImGui.IsItemHovered())
        {
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(6f)));
            ImGui.BeginTooltip();
            ImGui.Text(tip);
            ImGui.EndTooltip();
            ImGui.PopStyleVar();
        }

        return pressed;
    }

    /// The dockspace right of the tools, between the menu bar and the status bar, its middle kept clear for the viewport.
    private void DrawDockSpace(float2 min, float2 size)
    {
        ImGui.SetNextWindowPos(min, ImGuiCond.Always);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0f, 0f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.Begin("##dockhost"u8, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking |
                                    ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoNavFocus | ImGuiWindowFlags.NoBackground |
                                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PopStyleVar(3);

        var dock = ImGui.GetID("EditorDock");
        if (_resetLayout || ImGui.Internal.DockBuilderGetNode(dock).IsNull())
        {
            ImGui.Internal.DockBuilderRemoveNode(dock);
            ImGui.Internal.DockBuilderAddNode(dock, DockSpaceNode);
            ImGui.Internal.DockBuilderSetNodeSize(dock, size);
            ImGui.Internal.DockBuilderSplitNode(dock, ImGuiDir.Right, 0.2f, out var right, out var middle);
            ImGui.Internal.DockBuilderSplitNode(right, ImGuiDir.Up, 0.55f, out var outliner, out var inspector);
            ImGui.Internal.DockBuilderSplitNode(middle, ImGuiDir.Down, 0.24f, out var bottom, out _);
            ImGui.Internal.DockBuilderDockWindow(OutlinerWindow, outliner);
            ImGui.Internal.DockBuilderDockWindow(InspectorWindow, inspector);
            ImGui.Internal.DockBuilderDockWindow(ContentWindow, bottom);
            ImGui.Internal.DockBuilderFinish(dock);
            _resetLayout = false;
        }

        float2? dockSize = size;
        ImGui.DockSpace(dock, ref dockSize, ImGuiDockNodeFlags.PassthruCentralNode, default);
        var central = ImGui.Internal.DockBuilderGetCentralNode(dock);
        if (central.IsNull())
            _viewport = (min, min + size);
        else
        {
            float2 at = central.Pos, extent = central.Size;
            _viewport = (at, at + extent);
        }

        ImGui.End();
    }

    private void DrawOutliner(SessionClient session)
    {
        if (ImGui.Begin(OutlinerWindow, ref _showOutliner) && _outliner.Draw(session.View.Route, _pickedWay) is { } entry)
        {
            FlyTo(entry.At);
            if (entry.Way != 0)
                PickedWay = entry.Way;
        }

        ImGui.End();
    }

    private void DrawInspector(SessionClient session)
    {
        if (ImGui.Begin(InspectorWindow, ref _showInspector))
            Inspector.Draw(session.View.Route, _pickedWay, Submit);
        ImGui.End();
    }

    private void DrawContent()
    {
        if (ImGui.Begin(ContentWindow, ref _showContent))
            _content.Draw();
        ImGui.End();
    }

    /// Moves the camera to look at a place, keeping the view it's in.
    private void FlyTo(RoutePoint at)
    {
        var ground = Ground(at.East, -at.North);
        if (_camera.View == EditorCamera.Mode.TwoD)
        {
            (_camera.X, _camera.Z) = (at.East, -at.North);
            _camera.Height2D = Math.Min(_camera.Height2D, 800f);
            return;
        }

        var (sy, cy) = MathF.SinCos(_camera.Yaw);
        (_camera.X, _camera.Z, _camera.Y) = (at.East - sy * 300.0, -at.North + cy * 300.0, ground + 220.0);
        _camera.Pitch = -0.6f;
    }

    private static string KeyName(ImGuiKey key) => key.ToString().TrimStart('_');

    /// Where a place on the world (metres: x east, y up, z south) lands on the screen, or null behind the camera.
    private float2? ToScreen(double x, double y, double z)
    {
        var size = ViewportSize;
        var m = _camera.ViewProjection(size.X / size.Y);
        var (rx, ry, rz) = ((float)(x - _camera.X), (float)(y - _camera.Y), (float)(z - _camera.Z));
        var cx = rx * m.M11 + ry * m.M21 + rz * m.M31 + m.M41;
        var cy = rx * m.M12 + ry * m.M22 + rz * m.M32 + m.M42;
        var cw = rx * m.M14 + ry * m.M24 + rz * m.M34 + m.M44;
        if (cw <= 0.01f)
            return null;
        return new float2(_viewport.Min.X + (cx / cw * 0.5f + 0.5f) * size.X, _viewport.Min.Y + (0.5f - cy / cw * 0.5f) * size.Y);
    }

    private float2? ToScreen(RoutePoint p) => ToScreen(p.East, Ground(p.East, -p.North) + 0.6, -p.North);

    /// What the tool in hand is about to lay: lines on the ground, followed over its rises and falls, and their labels.
    private void DrawPreviews(ImDrawListPtr draw)
    {
        draw.PushClipRect(_viewport.Min, _viewport.Max, false);
        if (_tool.Group == "Track" && _track?.Centres is { } centres)
        {
            // The finished track's centre lines within a mile, to see what a tool will snap onto.
            const double reach = 1609.344;
            var color = Rgba.Hex(0x3DDC84, 0.8f);
            foreach (var run in centres.Near(_camera.X, _camera.Z, reach))
            {
                float2? last = null;
                foreach (var (x, y, z) in run)
                {
                    var (dx, dz) = (x - _camera.X, z - _camera.Z);
                    var here = dx * dx + dz * dz <= reach * reach ? ToScreen(x, y + 0.3, z) : null;
                    if (last is { } a && here is { } b)
                        draw.AddLine(a, b, color, S(2f));
                    last = here;
                }
            }
        }

        if (_showEnds.Show)
        {
            // Loose ends near the camera: a ring each, the one taken filled.
            var reach = _camera.View == EditorCamera.Mode.TwoD ? _camera.Height2D * 3.0 : 4000.0;
            foreach (var end in Ends)
            {
                var (dx, dz) = (end.At.East - _camera.X, -end.At.North - _camera.Z);
                if (dx * dx + dz * dz > reach * reach || ToScreen(end.At) is not { } at)
                    continue;
                if (_showEnds.Marked == end || _showEnds.Also == end)
                    draw.AddCircleFilled(at, S(7f), Accent);
                else
                    draw.AddCircle(at, S(6f), Rgba.White.WithAlpha(0.85f), 0, S(2f));
            }
        }

        foreach (var (from, to) in _previews)
        {
            var (dx, dy) = (to.East - from.East, to.North - from.North);
            var steps = Math.Clamp((int)(Math.Sqrt(dx * dx + dy * dy) / 10.0), 1, 200);
            float2? last = null;
            for (var i = 0; i <= steps; i++)
            {
                var t = i / (double)steps;
                var here = ToScreen(new RoutePoint(from.East + dx * t, from.North + dy * t));
                if (last is { } a && here is { } b)
                    draw.AddLine(a, b, Accent, S(3f));
                last = here;
            }

            foreach (var end in new[] { from, to })
                if (ToScreen(end) is { } at)
                    draw.AddCircleFilled(at, S(5f), Accent);
        }

        // A tool's path: one line through its points, followed over the ground, dotted at its ends.
        foreach (var path in _paths)
        {
            float2? last = null;
            foreach (var point in path)
            {
                var here = ToScreen(point);
                if (last is { } a && here is { } b)
                    draw.AddLine(a, b, Accent, S(3f));
                last = here;
            }

            foreach (var end in (ReadOnlySpan<RoutePoint>)[path[0], path[^1]])
                if (ToScreen(end) is { } at)
                    draw.AddCircleFilled(at, S(5f), Accent);
        }

        // Guides: which way laid track will run on.
        foreach (var (from, to) in _guides)
        {
            var (dx, dy) = (to.East - from.East, to.North - from.North);
            var steps = Math.Clamp((int)(Math.Sqrt(dx * dx + dy * dy) / 10.0), 1, 200);
            float2? last = null;
            for (var i = 0; i <= steps; i++)
            {
                var t = i / (double)steps;
                var here = ToScreen(new RoutePoint(from.East + dx * t, from.North + dy * t));
                if (last is { } a && here is { } b)
                    draw.AddLine(a, b, Rgba.Hex(0x4D8DFF), S(2f));
                last = here;
            }
        }

        foreach (var (at, text) in _labels)
            if (ToScreen(at) is { } p)
            {
                var size = ImGui.CalcTextSize(text);
                var min = p + new float2(S(14f), -size.Y - S(10f));
                draw.AddRectFilled(min - new float2(S(6f), S(3f)), min + size + new float2(S(6f), S(3f)), Chrome.WithAlpha(0.9f), S(3f));
                draw.AddText(min, Text, text);
            }

        draw.PopClipRect();
    }

    ///  2D / 3D , floating at the top middle of the viewport.
    private void DrawViewSwitch(ImDrawListPtr draw)
    {
        string[] labels = ["2D", "3D"];
        var width = S(48f);
        var height = S(26f);
        var at = new float2((_viewport.Min.X + _viewport.Max.X) * 0.5f - width, _viewport.Min.Y + S(10f));
        _switch = (at - new float2(S(3f), S(3f)), at + new float2(width * 2f + S(3f), height + S(3f)));
        draw.AddRectFilled(_switch.Min, _switch.Max, Surface, S(5f));
        float2 mouse = ImGui.GetIO().MousePos;
        for (var i = 0; i < 2; i++)
        {
            var min = at + new float2(i * width, 0f);
            var max = min + new float2(width, height);
            var on = (i != 0) == (_camera.View == EditorCamera.Mode.ThreeD);
            var hovered = mouse.X >= min.X && mouse.X < max.X && mouse.Y >= min.Y && mouse.Y < max.Y;
            if (on || hovered)
                draw.AddRectFilled(min, max, on ? Accent.WithAlpha(0.45f) : RaisedHover, S(4f));
            Canvas.Text(draw, Bold, S(13f), new float2((min.X + max.X) * 0.5f, min.Y + S(5f)), on ? Text : TextDim, labels[i], Align.Center);
            if (hovered && !on && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                _camera.Toggle(Ground);
        }
    }

    /// The pointer's place and height on the left; what a frame costs the CPU and the GPU on the right.
    private void DrawStatus(float2 size, float height, SessionClient session)
    {
        ImGui.SetNextWindowPos(new float2(0f, size.Y - height));
        ImGui.SetNextWindowSize(new float2(size.X, height));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Chrome.Float4);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(5f)));
        ImGui.Begin("##status", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoFocusOnAppearing);
        ImGui.PopStyleVar();
        var c = CultureInfo.InvariantCulture;
        var left = new List<string>();
        if (PointerOnGround is { } p)
        {
            var geo = session.View.Route.Projection.Inverse(p);
            var h = _terrain?.HeightAt(p.East, -p.North) ?? float.NaN;
            left.Add(string.Create(c, $"{geo.Lat:0.000000}, {geo.Lon:0.000000}"));
            if (!float.IsNaN(h))
                left.Add(string.Create(c, $"{h:0.0} m"));
        }

        // How fast WASD moves it: set by the wheel in 3D, by how high it hangs in 2D.
        var speed = _camera.View == EditorCamera.Mode.ThreeD ? _camera.Speed : _camera.Height2D;
        left.Add(string.Create(c, $"{speed:0} m/s"));
        ImGui.Text(string.Join("    ", left));

        var cost = string.Create(c, $"CPU {Game.Instance.CpuMs:0.0} ms    GPU {Game.Instance.GpuMs:0.0} ms");
        ImGui.SameLine(size.X - ImGui.CalcTextSize(cost).X - S(12f));
        ImGui.Text(cost);
        ImGui.End();
        ImGui.PopStyleColor();
    }

    private void DrawNotice(ImDrawListPtr draw)
    {
        var age = (float)(Tween.Now - _noticeAt);
        if (age > 4f || _notice.Length == 0)
            return;
        var alpha = Math.Clamp((4f - age) / 0.4f, 0f, 1f);
        var width = Canvas.TextSize(Medium, S(15f), _notice).X + S(40f);
        var min = new float2((_viewport.Min.X + _viewport.Max.X - width) * 0.5f, _viewport.Max.Y - S(70f));
        Canvas.Plate(draw, min, min + new float2(width, S(40f)), alpha);
        Canvas.Text(draw, Medium, S(15f), min + new float2(S(20f), S(11f)), Text.Fade(alpha), _notice);
    }

    private void DrawControls()
    {
        ImGui.SetNextWindowSize(new float2(S(440f), 0f), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Controls", ref _showControls, ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoCollapse))
        {
            var rows = new List<(string, string)>
            {
                ("Right mouse (3D)", "Look around"), ("W A S D", "Move"), ("Q / E", "Down / up"), ("Shift", "Four times as fast"),
                ("Wheel (3D)", "Speed"), ("Alt + wheel (3D)", "Zoom the lens"), ("Right or middle drag (2D)", "Pan"),
                ("Wheel (2D)", "Zoom about the pointer"), ("Tab", "3D / 2D"), ("Esc", "Let go, then leave"),
            };
            rows.AddRange(_tools.Where(t => t.Key is not null).Select(t => (KeyName(t.Key!.Value), t.Name)));
            if (ImGui.BeginTable("##controls", 2))
            {
                foreach (var (key, action) in rows)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextDisabled(key);
                    ImGui.TableNextColumn();
                    ImGui.Text(action);
                }

                ImGui.EndTable();
            }
        }

        ImGui.End();
    }
}
