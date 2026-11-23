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

/// The route editor: the route in 3D (or 2D) with the tools down the left, the tool's panel on the right and the session
/// along the bottom. It only ever shows the session's route and sends it edits, so editing alone, hosting and joining
/// someone else's are the same editor.
public sealed class EditorScreen : Screen, IWorldScreen
{
    private readonly string _where;
    private readonly bool _ownsSession;
    private readonly EditorTool[] _tools = EditorTools.All();
    private EditorTool _tool;
    private EditorContext _context = null!;

    private readonly EditorCamera _camera = new();
    private RouteView? _view;
    private TerrainTiles? _terrain;
    private readonly TrackLines _lines = new();
    private bool _placedCamera;
    private float2 _screen;

    private string _notice = string.Empty;
    private double _noticeAt = -10.0;
    private long _pickedWay;

    /// where: shown in the session box ("Editing alone", "Hosting on UDP 27960", "server:port"). ownsSession: leaving the
    /// editor ends the session (editing alone, hosting from here), else it goes back to the screen before, still in it.
    public EditorScreen(string where, bool ownsSession)
    {
        _where = where;
        _ownsSession = ownsSession;
        _tool = _tools[0];
    }

    public SessionClient Session => Game.Instance.Session ?? throw new InvalidOperationException("The editor has no session.");

    public RoutePoint? PointerOnGround { get; private set; }
    public bool PointerFree => !Keyboard.PointerBlocked;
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
        // The terrain is the route's own files on this machine (a player joining needs the same route installed).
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
        if (_ownsSession)
            Game.Instance.LeaveSession();
    }

    private void OnRejected(ICommand command, string why) => Notice($"The server refused that: {why}");

    private float Ground(double x, double z)
    {
        var h = _terrain?.HeightAt(x, -z) ?? float.NaN;
        return float.IsNaN(h) ? _terrain?.Fallback ?? 0f : h;
    }

    private int _debugTick;

    /// First time the route's there: over the track laid by hand (the middle of it), else the middle of the terrain.
    private void PlaceCamera(RouteState route)
    {
        var laid = route.AllWays.Where(w => w.Rail && w.Id < 0 && w.Lat.Length > 0).ToList();
        (double East, double North)? at = null;
        var points = laid.Select(w => route.Projection.Forward(new GeoPoint(w.Lat[w.Lat.Length / 2], w.Lon[w.Lon.Length / 2])))
            .Where(p => _terrain?.IsBuilt(p.East, p.North) != false).ToList();
        if (points.Count > 0)
        {
            // The laid point nearest the middle of them all: always on track, never in a gap between lines.
            var (me, mn) = (points.Average(p => p.East), points.Average(p => p.North));
            var best = points.MinBy(p => (p.East - me) * (p.East - me) + (p.North - mn) * (p.North - mn));
            at = (best.East, best.North);
            RailWerkz.Core.Logging.Log.Info($"Editor: camera over laid track at {best.East:0}, {best.North:0} ({points.Count} laid lines on built ground of {laid.Count})");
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
        _screen = io.DisplaySize;
        _camera.Update(dt, _screen, PointerFree, KeysFree, Ground);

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

        FindPointer(io.MousePos);
        if (Environment.GetEnvironmentVariable("HB_EDITORDEBUG") == "1" && (int)(Tween.Now * 2) != _debugTick)
        {
            _debugTick = (int)(Tween.Now * 2);
            var near = _terrain!.Loaded.OrderBy(t => Math.Abs((t.Id.I + 0.5) * 2000 - _camera.X) + Math.Abs((t.Id.J + 0.5) * 2000 + _camera.Z)).Take(3).Select(t => t.Id.ToString());
            RailWerkz.Core.Logging.Log.Info($"Editor debug: camera east {_camera.X:0} north {-_camera.Z:0} up {_camera.Y:0}; ground {Ground(_camera.X, _camera.Z):0.0}; nearest loaded {string.Join(" ", near)}; loaded {_terrain.Loaded.Count}");
        }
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

    /// Where the pointer's ray meets the ground: stepped out until it's under the terrain, then halved down to it.
    private void FindPointer(float2 mouse)
    {
        PointerOnGround = null;
        if (_screen.X <= 0 || !PointerFree)
            return;
        var ray = _camera.RayThrough(mouse, _screen);
        double x = _camera.X, y = _camera.Y, z = _camera.Z;
        var step = 2.0;
        double before = 0, t = 0;
        var found = false;
        for (var i = 0; i < 400 && t < 40000; i++)
        {
            t += step;
            var h = Ground(x + ray.X * t, z + ray.Z * t);
            if (y + ray.Y * t <= h)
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
        MetresPerPixel = (float)(hi * 2.0 * Math.Tan(_camera.FieldOfView * 0.5) / Math.Max(_screen.Y, 1f));
    }

    public void RenderWorld(CommandBuffer cmd, int width, int height)
    {
        if (_view is null || _terrain is null || Game.Instance.Session is not { Joined: true } session)
            return;
        _view.Render(cmd, new int2(width, height), _camera, _terrain, _lines, session.View.Route.Info.CellSize);
    }

    // --- The interface. ---

    private const float RailWidth = 150f;
    private const float InspectorWidth = 340f;
    private const float StatusHeight = 30f;

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        var session = Game.Instance.Session;
        if (session is not { Joined: true })
        {
            draw.AddRectFilled(new float2(0f, 0f), size, Background);
            var text = session is null ? "NO SESSION"
                : session.State is SessionClient.Phase.Refused or SessionClient.Phase.Disconnected ? $"COULDN'T JOIN: {session.Reason?.ToUpperInvariant()}"
                : "JOINING THE SESSION...";
            Canvas.Spaced(draw, Bold, S(16f), new float2(size.X * 0.5f, size.Y * 0.5f), Text, text, 0.2f, Align.Center);
            Canvas.Hints(draw, new float2(S(110f), size.Y - S(40f)), ("ESC", "Back"));
            return;
        }

        _view?.Show(draw, size);
        DrawRail(size);
        DrawInspector(size, session);
        DrawStatus(size, session);
        DrawNotice(draw, size);
    }

    private static void BeginPanel(string id, float2 pos, float2 size)
    {
        ImGui.SetNextWindowPos(pos);
        ImGui.SetNextWindowSize(size);
        ImGui.Begin(id, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing);
    }

    private void DrawRail(float2 size)
    {
        BeginPanel("##rail", new float2(0f, 0f), new float2(S(RailWidth), size.Y - S(StatusHeight)));
        foreach (var group in _tools.GroupBy(t => t.Group))
        {
            ImGui.TextDisabled(group.Key.ToUpperInvariant());
            foreach (var tool in group)
            {
                var label = tool.Key is { } key ? $"{tool.Name}  ({KeyName(key)})" : tool.Name;
                if (ImGui.Selectable(label, tool == _tool))
                    Use(tool);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(tool.Hint);
            }

            ImGui.Spacing();
        }

        ImGui.Separator();
        ImGui.TextDisabled("VIEW");
        if (ImGui.Selectable(_camera.View == EditorCamera.Mode.ThreeD ? "3D  (Tab: 2D)" : "2D  (Tab: 3D)"))
            _camera.Toggle(Ground);
        ImGui.End();
    }

    private static string KeyName(ImGuiKey key) => key.ToString().TrimStart('_');

    private void DrawInspector(float2 size, SessionClient session)
    {
        var height = size.Y - S(StatusHeight);
        BeginPanel("##inspector", new float2(size.X - S(InspectorWidth), 0f), new float2(S(InspectorWidth), height));
        ImGui.TextDisabled(_tool.Group.ToUpperInvariant());
        ImGui.Text(_tool.Name);
        ImGui.Separator();
        _tool.Panel(_context);

        // The session, at the foot of the inspector.
        ImGui.SetCursorPosY(height - S(150f));
        ImGui.Separator();
        ImGui.TextDisabled("SESSION");
        ImGui.Text(_where);
        ImGui.Text(session.View.RouteTitle);
        foreach (var player in session.Confirmed.Players.Values)
            ImGui.BulletText(player.Id == session.PlayerId ? $"{player.Name} (you)" : player.Name);
        ImGui.TextDisabled(session.Desyncs == 0 ? $"In agreement: {session.ChecksumsMatched} checks" : $"{session.Desyncs} desyncs (resynced)");
        if (session.PendingCount > 0)
            ImGui.TextDisabled($"{session.PendingCount} edits on their way");
        ImGui.End();
    }

    private void DrawStatus(float2 size, SessionClient session)
    {
        BeginPanel("##status", new float2(0f, size.Y - S(StatusHeight)), new float2(size.X, S(StatusHeight)));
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
        ImGui.Text(string.Join("   ·   ", parts));
        var hints = string.Join("   ", _tool.Hints.Concat([("RMB", _camera.View == EditorCamera.Mode.ThreeD ? "Look" : "Pan"), ("WASD", "Move"), ("TAB", "2D/3D")]).Select(h => $"{h.Item1} {h.Item2}"));
        ImGui.SameLine(size.X - ImGui.CalcTextSize(hints).X - S(12f));
        ImGui.TextDisabled(hints);
        ImGui.End();
    }

    private void DrawNotice(ImDrawListPtr draw, float2 size)
    {
        var age = (float)(Tween.Now - _noticeAt);
        if (age > 4f || _notice.Length == 0)
            return;
        var alpha = Math.Clamp((4f - age) / 0.4f, 0f, 1f);
        var width = Canvas.TextSize(Medium, S(15f), _notice).X + S(40f);
        var min = new float2((size.X - width) * 0.5f, S(24f));
        Canvas.Plate(draw, min, min + new float2(width, S(40f)), alpha);
        Canvas.Text(draw, Medium, S(15f), min + new float2(S(20f), S(11f)), Text.Fade(alpha), _notice);
    }
}
