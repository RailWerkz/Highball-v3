using System.Globalization;
using Brutal.ImGuiApi;
using Brutal.VulkanApi;
using Highball.App;
using Highball.Editor.Tools;
using Highball.Session;
using Highball.Session.Route;
using RailWerkz.UI;
using RailWerkz.UI.Anim;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The route editor, laid out like an engine's: a menu bar; the tools on the left; the outliner and the details of what's
/// in hand on the right; the content browser along the bottom; the viewport in the middle; the status bar under it all.
/// The panels dock and can be moved, closed (Window menu) and put back (Window > Reset Layout). One player. Underneath, the
/// route is kept and changed exactly as the server and players run it (a local session, edits as commands), so what's
/// built here is what multiplayer gets.
public sealed class EditorScreen : Screen, IWorldScreen
{
    private readonly EditorTool[] _tools = EditorTools.All();
    private EditorTool _tool;
    private EditorContext _context = null!;

    private readonly EditorCamera _camera = new();
    private RouteView? _view;
    private TerrainTiles? _terrain;
    private readonly TrackLines _lines = new();
    private bool _placedCamera;

    /// The viewport: the dockspace's middle, where the world shows (screen pixels).
    private (float2 Min, float2 Max) _viewport = (new float2(0f, 0f), new float2(1f, 1f));
    private float2 ViewportSize => new(MathF.Max(1f, _viewport.Max.X - _viewport.Min.X), MathF.Max(1f, _viewport.Max.Y - _viewport.Min.Y));

    private readonly Outliner _outliner = new();
    private readonly ContentBrowser _content = new();
    private bool _showTools = true, _showOutliner = true, _showDetails = true, _showContent = true, _resetLayout, _showControls;

    private string _notice = string.Empty;
    private double _noticeAt = -10.0;
    private long _pickedWay;

    public EditorScreen() => _tool = _tools[0];

    public override bool EditorTheme => true;

    public SessionClient Session => Game.Instance.Session ?? throw new InvalidOperationException("The editor has no session.");

    public RoutePoint? PointerOnGround { get; private set; }

    /// The pointer is over the viewport and nothing's in front of it.
    public bool PointerFree
    {
        get
        {
            var m = ImGui.GetIO().MousePos;
            return !Keyboard.PointerBlocked && m.X >= _viewport.Min.X && m.Y >= _viewport.Min.Y && m.X < _viewport.Max.X && m.Y < _viewport.Max.Y;
        }
    }

    public bool KeysFree => !Keyboard.KeysBlocked;
    public float MetresPerPixel { get; private set; } = 1f;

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

    public void Notice(string text)
    {
        _notice = text;
        _noticeAt = Tween.Now;
    }

    public override void Enter()
    {
        _context = new EditorContext(this);
        _view = new RouteView();
        _terrain = new TerrainTiles(Routes.World, 2000.0);
        Session.Rejected += OnRejected;
        _tool.Enter(_context);
    }

    public override void Exit()
    {
        _tool.Exit(_context);
        if (Game.Instance.Session is { } session)
            session.Rejected -= OnRejected;
        _lines.Dispose();
        _terrain?.Dispose();
        _view?.Dispose();
        Game.Instance.LeaveSession();
    }

    private void OnRejected(ICommand command, string why) => Notice($"Refused: {why}");

    private float Ground(double x, double z)
    {
        var h = _terrain?.HeightAt(x, -z) ?? float.NaN;
        return float.IsNaN(h) ? _terrain?.Fallback ?? 0f : h;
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

        if (DevArgs.Pick is { } pick && LookTool.Nearest(route, route.Projection.Forward(new GeoPoint(pick.Lat, pick.Lon)), 50f) is { } way)
            PickedWay = way.Id;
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
        if (!_placedCamera)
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
            if (ImGui.IsKeyPressed(ImGuiKey.Escape, false) && !_tool.Cancel(_context))
                Game.Instance.Pop();
        }

        FindPointer(mouse, pointerFree);
        _terrain!.Update(_camera.X, -_camera.Z);
        _lines.Update(route, _terrain, _camera.X, -_camera.Z, _pickedWay);
        _tool.Update(_context);
    }

    private void Use(EditorTool tool)
    {
        if (tool == _tool)
            return;
        _tool.Exit(_context);
        _tool = tool;
        _tool.Enter(_context);
    }

    /// Moves the camera to look at a place (from the outliner), keeping the view it's in.
    private void FlyTo(RoutePoint at)
    {
        var ground = Ground(at.East, -at.North);
        if (_camera.View == EditorCamera.Mode.TwoD)
        {
            (_camera.X, _camera.Z) = (at.East, -at.North);
            _camera.Height2D = Math.Min(_camera.Height2D, 800f);
            return;
        }

        // Back and up from it, looking at it the way the camera already faces.
        var (sy, cy) = MathF.SinCos(_camera.Yaw);
        (_camera.X, _camera.Z, _camera.Y) = (at.East - sy * 300.0, -at.North + cy * 300.0, ground + 220.0);
        _camera.Pitch = -0.6f;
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
        if (_view is null || _terrain is null || Game.Instance.Session is not { Joined: true } session)
            return;
        var size = ViewportSize;
        _view.Render(cmd, new int2((int)size.X, (int)size.Y), _camera, _terrain, _lines, session.View.Route.Info.CellSize);
    }

    // --- The interface. ---

    private const string ToolsWindow = "Tools", OutlinerWindow = "Outliner", DetailsWindow = "Details", ContentWindow = "Content Browser";

    /// The private ImGuiDockNodeFlags_DockSpace, which a node made with DockBuilderAddNode needs to be a dockspace.
    private const ImGuiDockNodeFlags DockSpaceNode = (ImGuiDockNodeFlags)(1 << 10);

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        draw.AddRectFilled(new float2(0f, 0f), size, Background);
        var session = Game.Instance.Session;
        if (session is not { Joined: true })
        {
            var text = session is null || session.State is SessionClient.Phase.Refused or SessionClient.Phase.Disconnected
                ? $"Couldn't open the route: {session?.Reason}"
                : "Opening the route...";
            Canvas.Text(draw, Medium, S(18f), new float2(size.X * 0.5f, size.Y * 0.5f), Text, text, Align.Center);
            return;
        }

        var top = DrawMenuBar();
        var statusHeight = S(30f);
        DrawDockSpace(new float2(0f, top), new float2(size.X, size.Y - top - statusHeight));
        _view?.Show(draw, _viewport.Min, _viewport.Max);

        // Every panel padded the same, whatever pushed what before.
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(12f), S(10f)));
        if (_showTools)
            DrawTools();
        if (_showOutliner)
            DrawOutliner(session);
        if (_showDetails)
            DrawDetails();
        if (_showContent)
            DrawContent();
        ImGui.PopStyleVar();

        DrawViewSwitch(draw);
        DrawStatus(size, statusHeight, session);
        DrawNotice(draw);
        if (_showControls)
            DrawControls();
    }

    /// The menu bar; returns its height.
    private float DrawMenuBar()
    {
        if (!ImGui.BeginMainMenuBar())
            return 0f;
        var height = ImGui.GetWindowSize().Y;

        if (ImGui.BeginMenu("File"))
        {
            ImGui.MenuItem("Save", "Ctrl+S", false, false);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Saving comes with the editing tools.");
            ImGui.Separator();
            if (ImGui.MenuItem("Exit Editor", "Esc"))
                Game.Instance.Pop();
            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("Edit"))
        {
            ImGui.MenuItem("Undo", "Ctrl+Z", false, false);
            ImGui.MenuItem("Redo", "Ctrl+Y", false, false);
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
            ImGui.MenuItem(ToolsWindow, "", ref _showTools);
            ImGui.MenuItem(OutlinerWindow, "", ref _showOutliner);
            ImGui.MenuItem(DetailsWindow, "", ref _showDetails);
            ImGui.MenuItem(ContentWindow, "", ref _showContent);
            ImGui.Separator();
            if (ImGui.MenuItem("Reset Layout"))
                (_resetLayout, _showTools, _showOutliner, _showDetails, _showContent) = (true, true, true, true, true);
            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("Help"))
        {
            ImGui.MenuItem("Controls", "", ref _showControls);
            ImGui.EndMenu();
        }

        // The route's name on the right of the bar.
        var title = Session.View.RouteTitle;
        ImGui.SameLine(ImGui.GetWindowSize().X - ImGui.CalcTextSize(title).X - S(16f));
        ImGui.TextDisabled(title);
        ImGui.EndMainMenuBar();
        return height;
    }

    /// The dockspace between the menu bar and the status bar, its middle kept clear and see-through for the viewport.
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
            ImGui.Internal.DockBuilderSplitNode(dock, ImGuiDir.Left, 0.12f, out var left, out var rest);
            ImGui.Internal.DockBuilderSplitNode(rest, ImGuiDir.Right, 0.22f, out var right, out var middle);
            ImGui.Internal.DockBuilderSplitNode(right, ImGuiDir.Up, 0.5f, out var outliner, out var details);
            ImGui.Internal.DockBuilderSplitNode(middle, ImGuiDir.Down, 0.26f, out var bottom, out _);
            ImGui.Internal.DockBuilderDockWindow(ToolsWindow, left);
            ImGui.Internal.DockBuilderDockWindow(OutlinerWindow, outliner);
            ImGui.Internal.DockBuilderDockWindow(DetailsWindow, details);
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

    private void DrawTools()
    {
        if (!ImGui.Begin(ToolsWindow, ref _showTools))
        {
            ImGui.End();
            return;
        }

        var draw = ImGui.GetWindowDrawList();
        var button = S(44f);
        foreach (var group in _tools.GroupBy(t => t.Group))
        {
            ImGui.SeparatorText(group.Key);
            var perRow = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + S(6f)) / (button + S(6f))));
            var i = 0;
            foreach (var tool in group)
            {
                if (i++ % perRow != 0)
                    ImGui.SameLine();
                var on = tool == _tool;
                ImGui.PushStyleColor(ImGuiCol.Button, on ? Accent.WithAlpha(0.35f).Float4 : Raised.Float4);
                if (ImGui.Button($"##{tool.Name}", new float2(button, button)))
                    Use(tool);
                ImGui.PopStyleColor();
                float2 min = ImGui.GetItemRectMin(), max = ImGui.GetItemRectMax();
                ToolIcons.Draw(draw, tool.Icon, (min + max) * 0.5f, button * 0.28f, on ? Text : TextDim, S(1.6f));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(tool.Key is { } key ? $"{tool.Name} ({KeyName(key)})\n{tool.Hint}" : $"{tool.Name}\n{tool.Hint}");
            }
        }

        ImGui.End();
    }

    private static string KeyName(ImGuiKey key) => key.ToString().TrimStart('_');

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

    private void DrawDetails()
    {
        if (ImGui.Begin(DetailsWindow, ref _showDetails))
        {
            ImGui.TextDisabled(_tool.Group);
            ImGui.Text(_tool.Name);
            ImGui.Separator();
            _tool.Panel(_context);
        }

        ImGui.End();
    }

    private void DrawContent()
    {
        if (ImGui.Begin(ContentWindow, ref _showContent))
            _content.Draw();
        ImGui.End();
    }

    /// 3D / 2D, floating at the top middle of the viewport.
    private void DrawViewSwitch(ImDrawListPtr draw)
    {
        string[] labels = ["3D", "2D"];
        var width = S(56f);
        var height = S(28f);
        var at = new float2((_viewport.Min.X + _viewport.Max.X) * 0.5f - width, _viewport.Min.Y + S(10f));
        draw.AddRectFilled(at - new float2(S(3f), S(3f)), at + new float2(width * 2f + S(3f), height + S(3f)), Surface, S(5f));
        float2 mouse = ImGui.GetIO().MousePos;
        for (var i = 0; i < 2; i++)
        {
            var min = at + new float2(i * width, 0f);
            var max = min + new float2(width, height);
            var on = (i == 0) == (_camera.View == EditorCamera.Mode.ThreeD);
            var hovered = mouse.X >= min.X && mouse.X < max.X && mouse.Y >= min.Y && mouse.Y < max.Y;
            if (on || hovered)
                draw.AddRectFilled(min, max, on ? Accent.WithAlpha(0.45f) : RaisedHover, S(4f));
            Canvas.Text(draw, Bold, S(14f), new float2((min.X + max.X) * 0.5f, min.Y + S(5f)), on ? Text : TextDim, labels[i], Align.Center);
            if (hovered && !on && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                _camera.Toggle(Ground);
        }
    }

    private void DrawStatus(float2 size, float height, SessionClient session)
    {
        ImGui.SetNextWindowPos(new float2(0f, size.Y - height));
        ImGui.SetNextWindowSize(new float2(size.X, height));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(6f)));
        ImGui.Begin("##status", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoFocusOnAppearing);
        ImGui.PopStyleVar();
        var c = CultureInfo.InvariantCulture;
        var parts = new List<string>();
        if (PointerOnGround is { } p)
        {
            var geo = session.View.Route.Projection.Inverse(p);
            var h = _terrain?.HeightAt(p.East, p.North) ?? float.NaN;
            parts.Add(string.Create(c, $"{geo.Lat:0.000000}, {geo.Lon:0.000000}"));
            if (!float.IsNaN(h))
                parts.Add(string.Create(c, $"{h:0.0} m ({h * 3.28084f:0} ft)"));
        }

        parts.Add(_camera.View == EditorCamera.Mode.ThreeD ? string.Create(c, $"3D, {_camera.Speed:0} m/s") : string.Create(c, $"2D, {_camera.Height2D:0} m up"));
        parts.Add($"{_terrain?.Loaded.Count ?? 0} of {_terrain?.BuiltCount ?? 0} tiles loaded");
        parts.Add($"{_lines.CellsDrawn} cells of track drawn");
        ImGui.Text(string.Join("    ", parts));
        var hints = string.Join("    ", _tool.Hints.Concat([("RMB", _camera.View == EditorCamera.Mode.ThreeD ? "Look" : "Pan"), ("WASD", "Move"), ("Tab", "2D / 3D")]).Select(h => $"{h.Item1} {h.Item2}"));
        ImGui.SameLine(size.X - ImGui.CalcTextSize(hints).X - S(14f));
        ImGui.TextDisabled(hints);
        ImGui.End();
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
                ("Wheel (3D)", "Speed"), ("Right or middle drag (2D)", "Pan"), ("Wheel (2D)", "Zoom about the pointer"), ("Tab", "3D / 2D"),
                ("Esc", "Drop what's in hand, then leave"),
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
