using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Input;
using Highball.Options;
using Highball.Screens;
using Highball.Sim;
using RailWerkz.UI;
using static RailWerkz.UI.Style;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Editor;

/// The route editor (the route chosen last: TileFiles.Route): the menu bar across the top, the tools down the left, the panels docked round the
/// viewport (rearranged by dragging their tabs), and the status bar along the bottom. The viewport shows the 2D map (the layers that
/// are on, the tiles, opening on the contiguous United States with all of it in view) or the 3D world (EditorScreen.World).
public sealed partial class EditorScreen : Screen
{
    private const string OutlinerWindow = "Outliner", InspectorWindow = "Inspector", ContentWindow = "Content Browser";

    /// The private ImGuiDockNodeFlags_DockSpace, which a node made with DockBuilderAddNode needs to be a dockspace.
    private const ImGuiDockNodeFlags DockSpaceNode = (ImGuiDockNodeFlags)(1 << 10);

    /// The geographic centre of the contiguous United States (near Lebanon, Kansas), and how far it reaches either way.
    private const double CentreLat = 39.8283, CentreLon = -98.5795;
    private const double WestLon = -125.0, EastLon = -66.9, SouthLat = 24.4, NorthLat = 49.4;
    private const double MinZoom = 2.0;

    private readonly MapTiles _osm = MapTiles.OpenStreetMap();

    /// OpenRailwayMap's styles, laid over OpenStreetMap's map: each its own tiles, the one chosen drawn.
    private static readonly (string Style, string Name)[] RailwayStyles = [("standard", "Infrastructure"), ("maxspeed", "Max speeds"), ("signals", "Signalling")];
    private readonly MapTiles[] _railway = [.. RailwayStyles.Select(r => MapTiles.OpenRailwayMap(r.Style))];
    private bool _railwayLayer;
    private float _railwayOpacity = 1f;
    private int _railwayStyle;
    private readonly ContentBrowser _content = new();
    private readonly TimeWeatherWindow _weather = new();
    private readonly Screens.RouteMap _map = new();
    private readonly KeybindsWindow _keybinds = new(Context.Editor, Context.Camera);

    private bool _showOutliner = true, _showInspector = true, _showContent = true, _resetLayout;
    private bool _osmLayer = true, _showLayers;

    /// The tool the viewport's in: looking round (nothing picked or laid), laying track, or picking tiles; each but Look has its window.
    private enum Tool { Look, Track, Signalling, Board, Roads, Structures, Signage, Lineside, Buildings, Cover, Terrain, Tiles }
    private Tool _tool = Tool.Look;

    /// The View menu's choices: the downloaded tiles' OpenStreetMap track drawn on the ground in 3D, to lay track along.
    private bool _trackGuides = true, _roadGuides = true;

    /// Whether the 3D view shows the tiles' aerial photos as their ground (the View menu's Satellite imagery), and whether a download
    /// brings them (the Tiles window's Imagery).
    private bool _satellite, _imagery;
    private bool _regionsLayer;
    private float _regionsOpacity = 1f;

    /// The Tiles window's choices: which of OpenStreetMap's roads and track to bring in with a tile.

    private static readonly string[] RoadKinds = ["Highways", "Major roads", "Collectors", "Local streets", "Service roads"];
    private static readonly string[] TrackKinds = ["Main lines", "Branch lines", "Industrial", "Yards", "Sidings", "Disused"];
    private readonly bool[] _roads = [true, true, true, true, true];
    private readonly bool[] _track = [true, true, true, true, true, false];

    /// How OpenStreetMap's own map (OpenStreetMap Carto) draws each kind, for the legend beside its checkbox: a road's fill (two, where
    /// the kind covers two classes drawn differently) and how wide; track as main line (dark, dashed white), as service track (lighter
    /// and thinner), or disused (faint, dashed).
    private enum TrackLook { Main, Branch, Service, Disused }
    private static readonly (Rgba[] Fills, float Width)[] RoadLooks =
    [
        ([Rgba.Hex(0xE892A2), Rgba.Hex(0xF9B29C)], 8f),
        ([Rgba.Hex(0xFCD6A4)], 7f),
        ([Rgba.Hex(0xF7FABF), Rgba.Hex(0xFFFFFF)], 6f),
        ([Rgba.Hex(0xFFFFFF)], 5f),
        ([Rgba.Hex(0xFFFFFF)], 3.5f),
    ];
    private static readonly TrackLook[] TrackLooks = [TrackLook.Main, TrackLook.Branch, TrackLook.Service, TrackLook.Service, TrackLook.Service, TrackLook.Disused];
    private float _osmOpacity = 1f;
    private (float2 Min, float2 Max) _viewport;

    /// Where the view's middle is, in the map's own units at zoom 0 (the whole world 256 across, Web Mercator), and how far it's
    /// zoomed in (a fraction between OpenStreetMap's whole-number zooms).
    private double _x, _y, _zoom;
    private bool _fitted;

    /// The frame in two tones, so its parts don't run together: the chrome (menu bar, tools, status bar) darkest, the toolbar and the
    /// panels a step lighter; a hairline along every edge between them, and a gap of the background between docked panels.
    private static readonly Rgba Panel = Rgba.Hex(0x1C1E23);
    private static readonly Rgba Edge = Rgba.Hex(0x2E3138);

    private float RailWidth => S(48f);
    private float StatusHeight => S(28f);

    public override void Enter()
    {
        UseEditor(true);
        _world = new RouteWorld(TileFiles.RouteFolder, editing: true);
        _interlocking = new Interlocking(new Railway(_world.Track)) { Unset = SignalControl.Fleet };
        (_world.ShowOf, _world.ShowsVersion) = (_interlocking.Show, () => _interlocking.Version);
        _fly = new FlyCamera(_camera);
        _downloaded = TileFiles.Downloaded();
        _drawOrder = null;
        (_x, _y) = (MapX(CentreLon), MapY(CentreLat));
        if (LoadView())
            SetWorld3D(true);
    }

    public override void Exit()
    {
        UseEditor(false);
        SaveView(wait: true);
        _download?.Cancel();
        _world.Dispose();
        try
        {
            _world.Track.Flush();
            TerrainSource.Edits.Flush();
        }
        catch (AggregateException)
        {
        }

        _osm.Dispose();
        foreach (var map in _railway)
            map.Dispose();
        _content.Dispose();
        _weather.Dispose();
    }

    public override void Update(float dt)
    {
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false) && !ImGui.GetIO().WantTextInput && !_keybinds.Capturing)
            _confirm.Toggle();
        _confirm.Update();
    }

    /// Over the editor till its world's ready (in 3D; in 2D, a moment), and asked before it's left (Escape).
    private readonly Screens.LoadingScreen _loading = new();
    private readonly Screens.ExitConfirm _confirm = new();
    private string? _routeName;

    /// Where the editor's looking (the route's metres): its camera, or in 2D the middle of its map.
    private (double X, double Z) MapCentre()
    {
        if (_world3D && _world.Terrain is { } terrain)
            return terrain.Source.ToRoute(_camera.X, _camera.Z);
        var (x, y) = World.Tiles.Forward(Lat(_y), Lon(_x));
        return (x, -y);
    }

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        // (The keys read for Keybinds before they're held: the key waited for, or one pressed to find its binds.)
        _keybinds.Listen();
        if (_confirm.Open || _loading.Holding || _keybinds.Capturing)
            Keyboard.Hold();
        else if (_keybinds.WantsKeys)
            Keyboard.KeysBlocked = true;
        DrawBackground(draw, size);
        var top = DrawMenuBar();
        DrawRail(top, size.Y - top - StatusHeight);
        DrawDockSpace(new float2(RailWidth, top), new float2(size.X - RailWidth, size.Y - top - StatusHeight));
        DrawViewport(draw);
        DrawViewSwitch();
        DrawGizmoCard();
        DrawOverlays(draw);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Panel.Float4);
        ImGui.PushStyleColor(ImGuiCol.Border, Edge.Float4);
        if (_showOutliner)
        {
            if (ImGui.Begin(OutlinerWindow, ref _showOutliner))
                DrawOutliner();
            ImGui.End();
        }

        if (_showInspector)
        {
            if (ImGui.Begin(InspectorWindow, ref _showInspector))
                DrawInspector();
            ImGui.End();
        }

        if (_showContent)
        {
            if (ImGui.Begin(ContentWindow, ref _showContent))
                _content.Draw();
            ImGui.End();
        }

        if (_showLayers)
            DrawLayers();
        if (_showWireframe)
            DrawWireframeWindow();
        RecordFrameTime();
        if (_showFrameStats)
            DrawFrameStatsWindow();
        if (_showGpuTimings)
            DrawGpuTimingsWindow();
        if (_showThreads)
            DrawThreadsWindow();
        if (_showAudit)
            DrawAuditWindow();
        if (_showProfile)
            DrawProfileWindow();
        if (_showLighting)
            DrawLightingWindow();
        var (latitude, longitude) = _world.Lighting is { } lighting ? (lighting.Latitude, lighting.Longitude) : (Lat(_y), Lon(_x));
        _weather.Draw(latitude, longitude, false, Where.Editor);
        _keybinds.Draw();
        _map.Update();
        _map.Draw(size, _world, MapCentre());
        SettingMenus.Update();
        SaveSettingsOnceLetGo();
        PollDownload();
        if (_tool == Tool.Tiles)
            DrawTilesWindow();
        UndoKeys();
        if (_tool == Tool.Track)
            DrawTrackWindow();
        if (_tool == Tool.Signalling)
            DrawSignallingWindow();
        if (_tool == Tool.Board)
            DrawBoardWindow();
        switch (_tool)
        {
            case Tool.Roads: DrawRoadsWindow(); break;
            case Tool.Structures: DrawStructuresWindow(); break;
            case Tool.Lineside: DrawLinesideWindow(); break;
            case Tool.Buildings: DrawBuildingsWindow(); break;
            case Tool.Signage: DrawSignageWindow(); break;
            case Tool.Cover: DrawCoverWindow(); break;
            case Tool.Terrain: DrawTerrainWindow(); break;
        }

        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(2);
        DrawStatus(size);
        _loading.Draw(size, _routeName ??= TileFiles.RouteName(TileFiles.Route), null, _world3D ? _world : null, wanted: _world3D);
        _confirm.Draw(size, () => Game.Instance.Pop());
    }

    // --- The frame. ---

    /// ImGui's own menu bar, with room round its items and in its menus; returns its height.
    private float DrawMenuBar()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(6f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(12f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 1f);
        if (!ImGui.BeginMainMenuBar())
        {
            ImGui.PopStyleVar(4);
            return 0f;
        }

        var height = ImGui.GetWindowSize().Y;
        if (ImGui.BeginMenu("File"))
        {
            // (Asked first, as Escape asks.)
            if (ImGui.MenuItem("Exit editor", "Esc") && !_confirm.Open)
                _confirm.Toggle();
            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("Edit"))
        {
            if (ImGui.MenuItem("Undo", Bindings.Shortcut("Edit.Undo"), false, CanUndo))
                Undo();
            if (ImGui.MenuItem("Redo", Bindings.Shortcut("Edit.Redo"), false, CanRedo))
                Redo();
            ImGui.EndMenu();
        }

        SettingMenus.Menu(Page.General, Where.Editor);
        SettingMenus.Menu(Page.Display, Where.Editor);
        SettingMenus.Menu(Page.Graphics, Where.Editor);
        SettingMenus.Menu(Page.Audio, Where.Editor);

        if (ImGui.BeginMenu("Weather"))
        {
            var shown = _weather.Shown;
            if (ImGui.MenuItem("Time & Weather", "", ref shown))
                _weather.Shown = shown;
            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("View"))
        {
            ImGui.MenuItem("Track guides", "", ref _trackGuides);
            ImGui.MenuItem("Road guides", "", ref _roadGuides);
            ImGui.MenuItem("Satellite imagery", "", ref _satellite);
            ImGui.MenuItem("Track circuits", "", ref _showCircuits);
            ImGui.MenuItem("Legend", "", ref _showLegend);
            ImGui.MenuItem("Compass", "", ref _showCompass);
            ImGui.MenuItem("Grade Profile", "", ref _showProfile);
            var map = _map.Shown;
            if (ImGui.MenuItem("Map", Bindings.Shortcut("Window.Map"), ref map))
                _map.Shown = map;
            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("Window"))
        {
            ImGui.MenuItem(OutlinerWindow, "", ref _showOutliner);
            ImGui.MenuItem(InspectorWindow, "", ref _showInspector);
            ImGui.MenuItem(ContentWindow, "", ref _showContent);
            ImGui.Separator();
            if (ImGui.MenuItem("Reset layout"))
                (_resetLayout, _showOutliner, _showInspector, _showContent) = (true, true, true, true);
            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("Controls"))
        {
            var keys = _keybinds.Shown;
            if (ImGui.MenuItem("Keybinds", "", ref keys))
                _keybinds.Shown = keys;
            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("Developer"))
        {
            ImGui.MenuItem("Lighting", "", ref _showLighting);
            ImGui.MenuItem("Segment Audit", "", ref _showAudit);
            ImGui.Separator();
            ImGui.MenuItem("Wireframe", "", ref _showWireframe);
            ImGui.MenuItem("Frame Statistics", "", ref _showFrameStats);
            ImGui.MenuItem("GPU Timings", "", ref _showGpuTimings);
            ImGui.MenuItem("Threads", "", ref _showThreads);
            ImGui.EndMenu();
        }

        // (A hairline along its bottom, so it doesn't run into the tools and panels under it.)
        var list = ImGui.GetWindowDrawList();
        list.PushClipRect(new float2(0f, 0f), ImGui.GetIO().DisplaySize, false);
        list.AddLine(new float2(0f, height - 0.5f), new float2(ImGui.GetIO().DisplaySize.X, height - 0.5f), Edge, 1f);
        list.PopClipRect();
        ImGui.EndMainMenuBar();
        ImGui.PopStyleVar(4);
        return height;
    }

    /// The tools, down the left edge.
    private void DrawRail(float top, float height)
    {
        ImGui.SetNextWindowPos(new float2(0f, top));
        ImGui.SetNextWindowSize(new float2(RailWidth, height));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Chrome.Float4);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(6f), S(6f)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        PopOut.KeepNextIn();
        ImGui.Begin("##rail", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking |
                              ImGuiWindowFlags.NoBringToFrontOnFocus);
        ImGui.GetWindowDrawList().AddLine(new float2(RailWidth - 1f, top), new float2(RailWidth - 1f, top + height), Edge, 1f);
        if (RailButton("##look", _tool == Tool.Look, LookIcon))
            _tool = Tool.Look;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Look");
        RailSeparator();
        if (RailButton("##track", _tool == Tool.Track, TrackIcon))
            _tool = _tool == Tool.Track ? Tool.Look : Tool.Track;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Track");
        if (RailButton("##signalling", _tool == Tool.Signalling, SignalIcon))
            _tool = _tool == Tool.Signalling ? Tool.Look : Tool.Signalling;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Signalling");
        if (RailButton("##board", _tool == Tool.Board, BoardIcon))
            _tool = _tool == Tool.Board ? Tool.Look : Tool.Board;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Dispatching");
        if (RailButton("##roads", _tool == Tool.Roads, RoadsIcon))
            _tool = _tool == Tool.Roads ? Tool.Look : Tool.Roads;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Roads");
        if (RailButton("##structures", _tool == Tool.Structures, StructuresIcon))
            _tool = _tool == Tool.Structures ? Tool.Look : Tool.Structures;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Bridges & Tunnels");
        foreach (var (tool, name, icon) in (ReadOnlySpan<(Tool, string, Action<ImDrawListPtr, float2, float2, Rgba>)>)
                 [(Tool.Signage, "Signage", SignageIcon), (Tool.Lineside, "Lights & Utility", LinesideIcon), (Tool.Buildings, "Buildings", BuildingsIcon), (Tool.Cover, "Cover", CoverIcon),
                  (Tool.Terrain, "Terrain", TerrainIcon)])
        {
            if (RailButton($"##{name}", _tool == tool, icon))
                _tool = _tool == tool ? Tool.Look : tool;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(name);
        }

        // (Layers and Tiles at the foot of the rail, apart from the tools.)
        var (side, spacing) = (RailWidth - S(12f), ImGui.GetStyle().ItemSpacing.Y);
        var foot = height - S(6f) - side * 2f - spacing * 3f - S(5f);
        if (foot > ImGui.GetCursorPosY())
            ImGui.SetCursorPosY(foot);
        RailSeparator();
        if (RailButton("##layers", _showLayers, LayersIcon))
            _showLayers = !_showLayers;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Layers");
        if (RailButton("##tiles", _tool == Tool.Tiles, TilesIcon))
            _tool = _tool == Tool.Tiles ? Tool.Look : Tool.Tiles;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Tiles");
        ImGui.End();
        ImGui.PopStyleVar();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
    }

    /// A square button on the rail, lit while what it opens is open; icon draws its picture in the box given.
    private bool RailButton(string id, bool on, Action<ImDrawListPtr, float2, float2, Rgba> icon)
    {
        var side = RailWidth - S(12f);
        var clicked = ImGui.InvisibleButton(id, new float2(side, side));
        var (min, max) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
        var list = ImGui.GetWindowDrawList();
        var hovered = ImGui.IsItemHovered();
        if (on || hovered)
            list.AddRectFilled(min, max, on ? Accent.WithAlpha(0.22f) : RaisedHover, S(4f));
        var inset = S(9f);
        icon(list, min + new float2(inset, inset), max - new float2(inset, inset), on ? Accent : hovered ? Text : TextDim);
        return clicked;
    }

    /// A hairline across the rail between groups of tools, with room either side.
    private void RailSeparator()
    {
        ImGui.Dummy(new float2(0f, S(2f)));
        var at = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddLine(new float2(at.X + S(4f), at.Y), new float2(at.X + RailWidth - S(16f), at.Y), Edge, 1f);
        ImGui.Dummy(new float2(0f, S(3f)));
    }

    /// Look: a mouse, its buttons split from its body, and its wheel.
    private static void LookIcon(ImDrawListPtr list, float2 min, float2 max, Rgba color)
    {
        var (w, h) = (max.X - min.X, max.Y - min.Y);
        var (bodyMin, bodyMax) = (new float2(min.X + w * 0.2f, min.Y), new float2(max.X - w * 0.2f, max.Y));
        list.AddRect(bodyMin, bodyMax, color, w * 0.3f, ImDrawFlags.None, S(1.5f));
        var split = min.Y + h * 0.42f;
        list.AddLine(new float2(bodyMin.X, split), new float2(bodyMax.X, split), color, S(1.5f));
        var middle = min.X + w * 0.5f;
        list.AddLine(new float2(middle, min.Y), new float2(middle, split), color, S(1.5f));
        list.AddLine(new float2(middle, min.Y + h * 0.16f), new float2(middle, min.Y + h * 0.3f), color, S(2.5f));
    }

    /// Track: two rails up the box, three ties across them.
    private static void TrackIcon(ImDrawListPtr list, float2 min, float2 max, Rgba color)
    {
        var (w, h) = (max.X - min.X, max.Y - min.Y);
        var (left, right) = (min.X + w * 0.25f, max.X - w * 0.25f);
        list.AddLine(new float2(left, min.Y), new float2(left, max.Y), color, S(1.5f));
        list.AddLine(new float2(right, min.Y), new float2(right, max.Y), color, S(1.5f));
        for (var k = 0; k < 3; k++)
        {
            var y = min.Y + h * (0.2f + 0.3f * k);
            list.AddLine(new float2(min.X, y), new float2(max.X, y), color, S(1.5f));
        }
    }

    /// Signalling: a signal's mast, and its head with two lamps.
    private static void SignalIcon(ImDrawListPtr list, float2 min, float2 max, Rgba color)
    {
        var (w, h) = (max.X - min.X, max.Y - min.Y);
        var x = min.X + w * 0.5f;
        list.AddLine(new float2(x, min.Y + h * 0.55f), new float2(x, max.Y), color, S(1.5f));
        list.AddLine(new float2(x - w * 0.3f, max.Y), new float2(x + w * 0.3f, max.Y), color, S(1.5f));
        list.AddRect(new float2(x - w * 0.22f, min.Y), new float2(x + w * 0.22f, min.Y + h * 0.55f), color, S(2f), ImDrawFlags.None, S(1.5f));
        list.AddCircleFilled(new float2(x, min.Y + h * 0.15f), w * 0.09f, color);
        list.AddCircleFilled(new float2(x, min.Y + h * 0.38f), w * 0.09f, color);
    }

    /// Board: a panel's track, a main with a siding off it up at 45°, and a signal's dot.
    private static void BoardIcon(ImDrawListPtr list, float2 min, float2 max, Rgba color)
    {
        var (w, h) = (max.X - min.X, max.Y - min.Y);
        list.AddRect(min, max, color, S(2f), ImDrawFlags.None, S(1.5f));
        var y = min.Y + h * 0.68f;
        list.AddLine(new float2(min.X + w * 0.12f, y), new float2(max.X - w * 0.12f, y), color, S(2f));
        list.AddLine(new float2(min.X + w * 0.3f, y), new float2(min.X + w * 0.52f, min.Y + h * 0.4f), color, S(2f));
        list.AddLine(new float2(min.X + w * 0.52f, min.Y + h * 0.4f), new float2(max.X - w * 0.12f, min.Y + h * 0.4f), color, S(2f));
        list.AddCircleFilled(new float2(min.X + w * 0.22f, min.Y + h * 0.3f), w * 0.08f, color);
    }

    /// Lights & Utility: a utility pole, its crossarm near the top with an insulator at each end and one either side of the pole, and a
    /// wire running off each end.
    private static void LinesideIcon(ImDrawListPtr list, float2 min, float2 max, Rgba color)
    {
        var (w, h) = (max.X - min.X, max.Y - min.Y);
        var cx = min.X + w * 0.5f;
        var line = S(1.5f);
        var arm = min.Y + h * 0.24f;
        list.AddLine(new float2(cx, min.Y + h * 0.04f), new float2(cx, max.Y), color, line);
        list.AddLine(new float2(min.X + w * 0.12f, arm), new float2(max.X - w * 0.12f, arm), color, line);
        foreach (var x in (ReadOnlySpan<float>)[min.X + w * 0.17f, cx - w * 0.16f, cx + w * 0.16f, max.X - w * 0.17f])
            list.AddCircleFilled(new float2(x, arm - h * 0.06f), w * 0.055f, color);
        list.AddLine(new float2(cx - w * 0.1f, max.Y), new float2(cx + w * 0.1f, max.Y), color, line);
    }

    /// Signage: a road sign, a diamond on a post.
    private static void SignageIcon(ImDrawListPtr list, float2 min, float2 max, Rgba color)
    {
        var (w, h) = (max.X - min.X, max.Y - min.Y);
        var cx = min.X + w * 0.5f;
        var line = S(1.5f);
        var (top, middle, low) = (min.Y + h * 0.04f, min.Y + h * 0.3f, min.Y + h * 0.56f);
        var half = w * 0.3f;
        list.AddQuad(new float2(cx, top), new float2(cx + half, middle), new float2(cx, low), new float2(cx - half, middle), color, line);
        list.AddLine(new float2(cx, low), new float2(cx, max.Y), color, line);
        list.AddLine(new float2(cx - w * 0.12f, max.Y), new float2(cx + w * 0.12f, max.Y), color, line);
    }

    /// Buildings: a house front, its roof a gable over its walls, a door in the middle.
    private static void BuildingsIcon(ImDrawListPtr list, float2 min, float2 max, Rgba color)
    {
        var (w, h) = (max.X - min.X, max.Y - min.Y);
        var (left, right, cx) = (min.X + w * 0.14f, max.X - w * 0.14f, min.X + w * 0.5f);
        var (peak, eaves, bottom) = (min.Y + h * 0.06f, min.Y + h * 0.42f, max.Y - h * 0.04f);
        var line = S(1.5f);
        var (p, l, r) = (new float2(cx, peak), new float2(min.X + w * 0.04f, eaves + h * 0.04f), new float2(max.X - w * 0.04f, eaves + h * 0.04f));
        list.AddLine(l, p, color, line);
        list.AddLine(p, r, color, line);
        list.AddCircleFilled(p, S(0.75f), color);
        list.AddRect(new float2(left, eaves), new float2(right, bottom), color, 0f, ImDrawFlags.None, line);
        list.AddRect(new float2(cx - w * 0.11f, bottom - h * 0.3f), new float2(cx + w * 0.11f, bottom), color, 0f, ImDrawFlags.None, line);
    }

    /// Cover: a flat paintbrush, upright, drawn in outline as the other icons are: its head (rounded at the top, two lines of bristle in
    /// it), its ferrule, narrowing into a straight handle with a rounded end.
    private static void CoverIcon(ImDrawListPtr list, float2 min, float2 max, Rgba color)
    {
        var (w, h) = (max.X - min.X, max.Y - min.Y);
        var cx = min.X + w * 0.5f;
        var (head, handle) = (w * 0.27f, w * 0.1f);
        var (top, ferrule, neck, collar, bottom) = (min.Y + h * 0.04f, min.Y + h * 0.42f, min.Y + h * 0.54f, min.Y + h * 0.64f, max.Y - h * 0.02f);
        var line = S(1.5f);
        list.AddRect(new float2(cx - head, top), new float2(cx + head, ferrule), color, w * 0.14f, ImDrawFlags.RoundCornersTop, line);
        foreach (var x in (ReadOnlySpan<float>)[cx - w * 0.09f, cx + w * 0.09f])
            list.AddLine(new float2(x, top + h * 0.13f), new float2(x, ferrule), color, line);
        list.AddRect(new float2(cx - head, ferrule), new float2(cx + head, neck), color, 0f, ImDrawFlags.None, line);
        list.AddLine(new float2(cx - head, neck), new float2(cx - handle, collar), color, line);
        list.AddLine(new float2(cx + head, neck), new float2(cx + handle, collar), color, line);
        list.AddRect(new float2(cx - handle, collar), new float2(cx + handle, bottom), color, handle, ImDrawFlags.RoundCornersBottom, line);
    }

    /// Terrain: two hills, the nearer one in front.
    private static void TerrainIcon(ImDrawListPtr list, float2 min, float2 max, Rgba color)
    {
        var (w, h) = (max.X - min.X, max.Y - min.Y);
        list.AddLine(new float2(min.X, max.Y), new float2(min.X + w * 0.38f, min.Y + h * 0.2f), color, S(1.5f));
        list.AddLine(new float2(min.X + w * 0.38f, min.Y + h * 0.2f), new float2(min.X + w * 0.62f, min.Y + h * 0.55f), color, S(1.5f));
        list.AddLine(new float2(min.X + w * 0.5f, min.Y + h * 0.72f), new float2(min.X + w * 0.75f, min.Y + h * 0.42f), color, S(1.5f));
        list.AddLine(new float2(min.X + w * 0.75f, min.Y + h * 0.42f), new float2(max.X, max.Y), color, S(1.5f));
        list.AddLine(new float2(min.X, max.Y), new float2(max.X, max.Y), color, S(1.5f));
    }

    /// Layers: three sheets stacked, seen edge on.
    private static void LayersIcon(ImDrawListPtr list, float2 min, float2 max, Rgba color)
    {
        var (w, h) = (max.X - min.X, max.Y - min.Y);
        for (var k = 0; k < 3; k++)
        {
            var y = min.Y + h * (0.25f + 0.25f * k);
            var (left, middle, right) = (new float2(min.X, y), new float2(min.X + w * 0.5f, y), new float2(max.X, y));
            list.AddQuad(left, middle - new float2(0f, h * 0.22f), right, middle + new float2(0f, h * 0.22f), color, S(1.5f));
        }
    }

    /// Tiles: a grid of three by three.
    private static void TilesIcon(ImDrawListPtr list, float2 min, float2 max, Rgba color)
    {
        var (w, h) = ((max.X - min.X) / 3f, (max.Y - min.Y) / 3f);
        for (var i = 0; i <= 3; i++)
        {
            list.AddLine(new float2(min.X + w * i, min.Y), new float2(min.X + w * i, max.Y), color, S(1.5f));
            list.AddLine(new float2(min.X, min.Y + h * i), new float2(max.X, min.Y + h * i), color, S(1.5f));
        }
    }

    /// The Tiles window: selecting tiles or deselecting them (a left click takes one, a left drag a block; deselecting waits for Delete),
    /// which of OpenStreetMap's roads and track come in with them, how many are selected, and downloading or deleting what's selected.
    private void DrawTilesWindow()
    {
        var width = S(340f);
        if (!BeginToolWindow("Tiles", width))
            return;

        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(6f)));
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        ImGui.BeginDisabled(_download is not null);
        if (Segment("Select", !_removeMode, half, FineEdge))
            SetRemoveMode(false);
        ImGui.SameLine();
        // (Deselect again, with tiles marked: they're deselected, as Delete does.)
        if (Segment("Deselect", _removeMode, half, RemoveEdge))
        {
            if (_removeMode)
                DeselectMarked();
            SetRemoveMode(true);
        }

        // Auto works out each tile's resolution from its track; 1 m or 8 m makes what's selected that.
        Section("Resolution");
        var third = new float2((width - S(16f)) / 3f, 0f);
        if (Segment("Auto", !_customDetail, third, AutoEdge))
            _customDetail = false;
        ImGui.SameLine();
        if (Segment("1 m", _customDetail && _customAs == Detail.Fine, third, FineEdge))
            (_customDetail, _customAs) = (true, Detail.Fine);
        ImGui.SameLine();
        if (Segment("8 m", _customDetail && _customAs == Detail.Coarse, third, CoarseEdge))
            (_customDetail, _customAs) = (true, Detail.Coarse);

        Section("Roads");
        Checkboxes("##roads", RoadKinds, _roads, (list, min, max, i) => RoadSample(list, min, max, RoadLooks[i]));
        Section("Track");
        Checkboxes("##track", TrackKinds, _track, (list, min, max, i) => TrackSample(list, min, max, TrackLooks[i]));
        // (Each tile's aerial photo, USDA NAIP: tiles downloaded already get only that.)
        Section("Imagery");
        Toggle("##imagery", "Aerial photos", ref _imagery, width);
        ImGui.EndDisabled();

        ImGui.Dummy(new float2(0f, S(6f)));
        ImGui.Separator();
        ImGui.Dummy(new float2(0f, S(2f)));
        ImGui.TextColored(TextDim.Float4, SelectedText());

        var full = new float2(width, 0f);
        if (_download is { } download)
        {
            DownloadProgress(download, width);
            ImGui.BeginDisabled(download.Cancelled);
            if (ImGui.Button(download.Cancelled ? "Cancelling" : "Cancel", full))
                download.Cancel();
            ImGui.EndDisabled();
        }
        else
        {
            if (_downloadNote is { } note)
                ImGui.TextColored(RemoveEdge.Float4, note);
            ImGui.BeginDisabled(_picked.Count == 0);
            ImGui.PushStyleColor(ImGuiCol.Button, Accent.WithAlpha(0.85f).Float4);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Accent.Float4);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, Accent.WithAlpha(0.7f).Float4);
            ImGui.PushStyleColor(ImGuiCol.Text, OnAccent.Float4);
            if (ImGui.Button(_picked.Count == 0 ? "Download selected" : $"Download selected  ·  {SizeText(EstimatedBytes())}", full))
                StartDownload();
            ImGui.PopStyleColor(4);
            ImGui.EndDisabled();
        }

        // (Sends the downloaded data of the tiles selected to the Recycle Bin.)
        ImGui.BeginDisabled(_download is not null || !_picked.Keys.Any(_downloaded.ContainsKey));
        if (ImGui.Button("Delete selected", full))
            DeleteSelected();
        ImGui.EndDisabled();

        ImGui.PopStyleVar(2);
        ImGui.End();
    }

    /// A rough guess at what a tile takes to download, for the size on Download selected: its terrain (32-bit heights; at 8 m, 257 samples
    /// a side; at 1 m, 2049 a side; compressed to about 60%) and OpenStreetMap's ways of each kind ticked (averages for tiles along rail
    /// corridors: a city's local streets weigh far more, open country less).
    private const double TerrainBytes = 257.0 * 257.0 * 4.0 * 0.6;
    private const double FineBytes = 2049.0 * 2049.0 * 4.0 * 0.6;

    /// A tile's aerial photo, about (four 1024-pixel JPEGs).
    private const double PhotoBytes = 1.6e6;
    private static readonly (double Osm, double Fine)[] RoadWeights = [(6e3, 0.04), (8e3, 0.05), (15e3, 0.08), (60e3, 0.25), (30e3, 0.10)];
    private static readonly (double Osm, double Fine)[] TrackWeights = [(4e3, 0.12), (3e3, 0.08), (3e3, 0.05), (8e3, 0.06), (5e3, 0.04), (2e3, 0.03)];

    /// What's selected would take: a 1 m tile its whole 1 m terrain and its roads and track; a 8 m tile its 8 m terrain and its track
    /// (roads come only with 1 m tiles); a tile Auto hasn't worked out yet, as a 1 m one (the most it can take); with imagery, each
    /// 1 m tile's photo too (a 1 m tile downloaded already, only that).
    private double EstimatedBytes()
    {
        var (roads, track) = (0.0, 0.0);
        for (var i = 0; i < _roads.Length; i++)
            if (_roads[i])
                roads += RoadWeights[i].Osm;
        for (var i = 0; i < _track.Length; i++)
            if (_track[i])
                track += TrackWeights[i].Osm;
        var total = 0.0;
        foreach (var (tile, detail) in _picked)
        {
            if (_imagery && _downloaded.TryGetValue(tile, out var had) && had == TileDetail.Fine)
            {
                total += PhotoBytes;
                continue;
            }

            total += (detail == Detail.Coarse ? TerrainBytes + track : FineBytes + roads + track) + (_imagery && detail != Detail.Coarse ? PhotoBytes : 0.0);
        }

        return total;
    }

    /// How many tiles are selected, and how many at each detail.
    private string SelectedText()
    {
        if (_picked.Count == 0)
            return $"0 / {MostSelected} tiles";
        var (fine, coarse, auto) = (0, 0, 0);
        foreach (var detail in _picked.Values)
            _ = detail switch { Detail.Fine => fine++, Detail.Coarse => coarse++, _ => auto++ };
        var parts = new List<string> { $"{_picked.Count} / {MostSelected} tiles" };
        if (fine > 0)
            parts.Add($"{fine:N0} at 1 m");
        if (coarse > 0)
            parts.Add($"{coarse:N0} at 8 m");
        if (auto > 0)
            parts.Add($"{auto:N0} auto");
        return string.Join("  ·  ", parts);
    }

    /// A number of bytes as KB, MB or GB.
    private static string SizeText(double bytes) => bytes switch
    {
        < 1024.0 * 1024.0 => $"{bytes / 1024.0:0} KB",
        < 1024.0 * 1024.0 * 1024.0 => $"{bytes / (1024.0 * 1024.0):0.0} MB",
        _ => $"{bytes / (1024.0 * 1024.0 * 1024.0):0.00} GB",
    };

    /// A section's heading, with room above it.
    private static void Section(string title)
    {
        ImGui.Dummy(new float2(0f, S(4f)));
        ImGui.SeparatorText(title);
    }

    /// Checkboxes in two columns, each with its kind's look on the map (Toggle).
    private static void Checkboxes(string id, string[] labels, bool[] values, Action<ImDrawListPtr, float2, float2, int> sample)
    {
        if (!ImGui.BeginTable(id, 2, ImGuiTableFlags.SizingStretchSame))
            return;
        for (var i = 0; i < labels.Length; i++)
        {
            ImGui.TableNextColumn();
            var index = i;
            Toggle($"##{id}{i}", labels[i], ref values[i], ImGui.GetContentRegionAvail().X, S(36f), (list, from, to) => sample(list, from, to, index));
        }

        ImGui.EndTable();
    }

    /// A checkbox, the editor's own: a row of a small box (filled in the accent, with a check, when it's on), a sample drawn after it if
    /// one's given (so they line up), and the label (bright when on, dim when off); the whole row toggles it.
    private static void Toggle(string id, string label, ref bool value, float width, float sampleLength = 0f, Action<ImDrawListPtr, float2, float2>? sample = null)
    {
        var (box, gap, height) = (S(14f), S(10f), S(24f));
        var list = ImGui.GetWindowDrawList();
        var min = ImGui.GetCursorScreenPos();
        if (ImGui.InvisibleButton(id, new float2(width, height)))
            value = !value;
        var hovered = ImGui.IsItemHovered();
        var middle = min.Y + height * 0.5f;

        var boxMin = new float2(min.X, middle - box * 0.5f);
        var boxMax = boxMin + new float2(box, box);
        if (value)
        {
            list.AddRectFilled(boxMin, boxMax, hovered ? Accent : Accent.WithAlpha(0.9f), S(3f));
            var (a, b, c) = (boxMin + new float2(box * 0.24f, box * 0.52f), boxMin + new float2(box * 0.43f, box * 0.72f), boxMin + new float2(box * 0.78f, box * 0.3f));
            list.AddLine(a, b, OnAccent, S(1.6f));
            list.AddLine(b, c, OnAccent, S(1.6f));
        }
        else
            list.AddRect(boxMin, boxMax, hovered ? TextDim : Rgba.Hex(0x5A5F69), S(3f), ImDrawFlags.None, S(1f));

        var x = boxMax.X + gap;
        if (sample is not null)
        {
            sample(list, new float2(x, middle), new float2(x + sampleLength, middle));
            x += sampleLength + gap;
        }

        list.AddText(new float2(x, middle - ImGui.CalcTextSize(label).Y * 0.5f), value ? Text : TextDim, label);
    }

    /// A road as OpenStreetMap draws it, from one point to another: a dark casing, then its fill (the two halves in two colours, where the
    /// kind has two).
    private static void RoadSample(ImDrawListPtr list, float2 from, float2 to, (Rgba[] Fills, float Width) look)
    {
        var width = S(look.Width);
        list.AddLine(from, to, Rgba.Hex(0x3A3D44), width + S(3f));
        if (look.Fills.Length == 1)
        {
            list.AddLine(from, to, look.Fills[0], width);
            return;
        }

        var middle = (from + to) * 0.5f;
        list.AddLine(from, middle, look.Fills[0], width);
        list.AddLine(middle, to, look.Fills[1], width);
    }

    /// Track as OpenStreetMap draws it, dashed with white: main line near black, branch line grey; service track a lighter, thinner grey,
    /// disused a faint dash.
    private static void TrackSample(ImDrawListPtr list, float2 from, float2 to, TrackLook look)
    {
        var dash = S(6f);
        switch (look)
        {
            case TrackLook.Main or TrackLook.Branch:
                list.AddLine(from, to, look == TrackLook.Main ? Rgba.Hex(0x2E2E2E) : Rgba.Hex(0x707070), S(6f));
                for (var x = from.X + dash * 0.5f; x < to.X - dash * 0.5f; x += dash * 2f)
                    list.AddLine(new float2(x, from.Y), new float2(x + dash, from.Y), Rgba.Hex(0xFFFFFF), S(2f));
                break;
            case TrackLook.Service:
                list.AddLine(from, to, Rgba.Hex(0xAAAAAA), S(4f));
                break;
            default:
                for (var x = from.X; x < to.X; x += dash * 2f)
                    list.AddLine(new float2(x, from.Y), new float2(Math.Min(x + dash, to.X), from.Y), Rgba.Hex(0x9A9A9A, 0.75f), S(3f));
                break;
        }
    }

    /// Selecting or deselecting; back to selecting, nothing stays marked.
    private void SetRemoveMode(bool on)
    {
        _removeMode = on;
        if (!on)
            _removing.Clear();
    }

    /// A floating panel over the viewport's top-left, a width wide (its height fitting what's in it), closable; whether it's open
    /// (End it either way).
    private bool BeginPanel(string name, float width, ref bool shown, ImGuiWindowFlags flags = ImGuiWindowFlags.None)
    {
        ImGui.SetNextWindowPos(_viewport.Min + new float2(S(12f), S(56f)), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(width + S(28f), 0f), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(14f), S(12f)));
        var open = ImGui.Begin(name, ref shown, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoResize | flags);
        ImGui.PopStyleVar();
        return open;
    }

    /// A tool's panel (BeginPanel): closing it goes back to Look. True if it's open, to be drawn into and Ended; false if it's
    /// collapsed (already Ended).
    private bool BeginToolWindow(string name, float width)
    {
        var shown = true;
        var open = BeginPanel(name, width, ref shown);
        if (!shown)
            _tool = Tool.Look;
        if (!open)
            ImGui.End();
        return open;
    }

    /// The Layers window: what the viewport shows, and how.
    private void DrawLayers()
    {
        var width = S(350f);
        var open = BeginPanel("Layers", width, ref _showLayers);
        if (open)
        {
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
            Toggle("##osm", "OpenStreetMap", ref _osmLayer, width);
            Slider("##osmopacity", "Opacity", ref _osmOpacity, 0f, 1f, width, "0%", _osmLayer);

            ImGui.Dummy(new float2(0f, S(6f)));
            ImGui.Separator();
            ImGui.Dummy(new float2(0f, S(2f)));
            Toggle("##orm", "OpenRailwayMap", ref _railwayLayer, width);
            Slider("##ormopacity", "Opacity", ref _railwayOpacity, 0f, 1f, width, "0%", _railwayLayer);
            ImGui.BeginDisabled(!_railwayLayer);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(6f), S(6f)));
            var third = new float2((width - S(16f)) / 3f, 0f);
            for (var k = 0; k < RailwayStyles.Length; k++)
            {
                if (k > 0)
                    ImGui.SameLine(0f, S(8f));
                if (Segment(RailwayStyles[k].Name, _railwayStyle == k, third, Accent))
                    _railwayStyle = k;
            }

            ImGui.PopStyleVar();
            ImGui.EndDisabled();
            if (_railwayLayer && _railwayStyle == 0)
                RailwayLegend();

            ImGui.Dummy(new float2(0f, S(6f)));
            ImGui.Separator();
            ImGui.Dummy(new float2(0f, S(2f)));
            Toggle("##regions", "Regions", ref _regionsLayer, width);
            Slider("##regionsopacity", "Opacity", ref _regionsOpacity, 0f, 1f, width, "0%", _regionsLayer);
            if (_regionsLayer)
                RegionLegend();
            ImGui.PopStyleVar();
        }

        ImGui.End();
    }

    /// Each region's colour on the Regions layer, after the railroad that runs most of it: the West in Union Pacific's yellow, the Midwest
    /// in BNSF's orange, the South in CSX's blue, the Northeast in purple (Norfolk Southern's own black wouldn't show).
    private static readonly Dictionary<string, Rgba> RegionColors = new()
    {
        ["West"] = Rgba.Hex(0xFFC72C),
        ["Midwest"] = Rgba.Hex(0xF26722),
        ["South"] = Rgba.Hex(0x2C6BD6),
        ["Northeast"] = Rgba.Hex(0xA66BE8),
    };

    private static Rgba RegionColor(string name) => RegionColors.TryGetValue(name, out var color) ? color : Rgba.Hex(0x9AA0A6);

    /// The Regions layer's key: each region's colour and its name, in two columns.
    private void RegionLegend()
    {
        ImGui.Dummy(new float2(0f, S(2f)));
        if (!ImGui.BeginTable("##regionlegend", 2, ImGuiTableFlags.SizingStretchSame))
            return;
        var list = ImGui.GetWindowDrawList();
        var (chip, height) = (S(14f), S(22f));
        foreach (var (name, _) in _world.Regions.Outlines)
        {
            ImGui.TableNextColumn();
            var at = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new float2(ImGui.GetContentRegionAvail().X, height));
            var middle = at.Y + height * 0.5f;
            var color = RegionColor(name);
            list.AddRectFilled(new float2(at.X, middle - chip * 0.5f), new float2(at.X + chip, middle + chip * 0.5f), color.WithAlpha(0.45f), S(3f));
            list.AddRect(new float2(at.X, middle - chip * 0.5f), new float2(at.X + chip, middle + chip * 0.5f), color, S(3f), ImDrawFlags.None, S(1.5f));
            list.AddText(new float2(at.X + chip + S(10f), middle - ImGui.CalcTextSize(name).Y * 0.5f), TextDim, name);
        }

        ImGui.EndTable();
    }

    /// The regions' outlines in the map's own units at zoom 0 (worked out once), each ring with its colour and the box round it.
    private List<(Rgba Color, double[] Points, double X0, double Y0, double X1, double Y1)>? _regionRings;

    /// The regions' outlines on the map, each filled faintly in its colour with a solid edge. Rings off screen or smaller than a couple of
    /// pixels are skipped; the rest are cut to the view (with a little margin, so the cut edges aren't seen) and points closer than a
    /// couple of pixels to the last one kept are left out, so what's drawn stays a few thousand points however far in or out.
    private void DrawRegions(ImDrawListPtr draw)
    {
        _regionRings ??= [.. _world.Regions.Outlines.SelectMany(o => o.Rings.Select(ring =>
        {
            var points = new double[ring.Length * 2];
            for (var k = 0; k < ring.Length; k++)
                (points[2 * k], points[2 * k + 1]) = (MapX(ring[k].Lon), MapY(ring[k].Lat));
            var (x0, y0, x1, y1) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
            for (var k = 0; k < points.Length; k += 2)
                (x0, y0, x1, y1) = (Math.Min(x0, points[k]), Math.Min(y0, points[k + 1]), Math.Max(x1, points[k]), Math.Max(y1, points[k + 1]));
            return (RegionColor(o.Name), points, x0, y0, x1, y1);
        }))];

        var (min, max) = _viewport;
        var scale = MapScale;
        var origin = MapToScreen(0.0, 0.0);
        var (cx, cy) = ((double)origin.X, (double)origin.Y);
        var margin = S(8f);
        var (lo, hi) = (min - new float2(margin, margin), max + new float2(margin, margin));
        var step = S(2f);
        var (kept, cut) = (new List<float2>(), new List<float2>());
        foreach (var (color, points, x0, y0, x1, y1) in _regionRings)
        {
            var (sx0, sy0, sx1, sy1) = (cx + x0 * scale, cy + y0 * scale, cx + x1 * scale, cy + y1 * scale);
            if (sx1 < lo.X || sx0 > hi.X || sy1 < lo.Y || sy0 > hi.Y || (sx1 - sx0 < step && sy1 - sy0 < step))
                continue;
            kept.Clear();
            for (var k = 0; k < points.Length; k += 2)
            {
                var at = new float2((float)(cx + points[k] * scale), (float)(cy + points[k + 1] * scale));
                if (kept.Count > 0)
                {
                    var d = at - kept[^1];
                    if (d.X * d.X + d.Y * d.Y < step * step)
                        continue;
                }

                kept.Add(at);
            }

            var inside = sx0 >= lo.X && sx1 <= hi.X && sy0 >= lo.Y && sy1 <= hi.Y;
            var shape = inside ? kept : CutTo(kept, cut, lo, hi);
            if (shape.Count < 3)
                continue;
            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(shape);
            draw.AddConcavePolyFilled(span, color.WithAlpha(0.18f * _regionsOpacity));
            draw.AddPolyline(span, color.WithAlpha(0.9f * _regionsOpacity), ImDrawFlags.Closed, S(1.5f));
        }
    }

    /// A ring cut to a box (Sutherland–Hodgman, a side at a time), into a list given.
    private static List<float2> CutTo(List<float2> ring, List<float2> into, float2 lo, float2 hi)
    {
        var (from, to) = (new List<float2>(ring), into);
        for (var side = 0; side < 4 && from.Count > 0; side++)
        {
            to.Clear();
            bool In(float2 p) => side switch { 0 => p.X >= lo.X, 1 => p.X <= hi.X, 2 => p.Y >= lo.Y, _ => p.Y <= hi.Y };
            float2 Cross(float2 a, float2 b)
            {
                var t = side switch
                {
                    0 => (lo.X - a.X) / (b.X - a.X),
                    1 => (hi.X - a.X) / (b.X - a.X),
                    2 => (lo.Y - a.Y) / (b.Y - a.Y),
                    _ => (hi.Y - a.Y) / (b.Y - a.Y),
                };
                return a + (b - a) * t;
            }

            for (var k = 0; k < from.Count; k++)
            {
                var (a, b) = (from[k == 0 ? from.Count - 1 : k - 1], from[k]);
                if (In(b))
                {
                    if (!In(a))
                        to.Add(Cross(a, b));
                    to.Add(b);
                }
                else if (In(a))
                    to.Add(Cross(a, b));
            }

            (from, to) = (to, from);
        }

        if (!ReferenceEquals(from, into))
        {
            into.Clear();
            into.AddRange(from);
        }

        return into;
    }

    /// How OpenRailwayMap's Infrastructure style draws the track kept in the route: its colour, how wide, and whether it's dashed.
    private static readonly (string Name, Rgba Color, float Width, bool Dashed)[] RailwayKinds =
    [
        ("High speed", Rgba.Hex(0xFF0C00), 6f, false),
        ("Main line", Rgba.Hex(0xFF8100), 5f, false),
        ("Branch line", Rgba.Hex(0xDACA00), 4.5f, false),
        ("Industrial", Rgba.Hex(0x87491D), 4f, false),
        ("Industrial service", Rgba.Hex(0x87491D), 2.5f, false),
        ("Spur", Rgba.Hex(0x111111), 2.5f, false),
        ("Yard", Rgba.Hex(0x111111), 2.5f, false),
        ("Siding", Rgba.Hex(0x111111), 2.5f, false),
        ("Crossover", Rgba.Hex(0x111111), 2.5f, false),
        ("Abandoned", Rgba.Hex(0x8A8A8A), 3f, true),
    ];

    /// The Infrastructure style's key, for the track kept in the route: a sample of each kind (on a light chip, as the style's drawn over a
    /// light map) and its name, in two columns.
    private static void RailwayLegend()
    {
        ImGui.Dummy(new float2(0f, S(2f)));
        if (!ImGui.BeginTable("##railwaylegend", 2, ImGuiTableFlags.SizingStretchSame))
            return;
        var list = ImGui.GetWindowDrawList();
        var (length, height) = (S(32f), S(22f));
        foreach (var (name, color, lineWidth, dashed) in RailwayKinds)
        {
            ImGui.TableNextColumn();
            var at = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new float2(ImGui.GetContentRegionAvail().X, height));
            var middle = at.Y + height * 0.5f;
            list.AddRectFilled(new float2(at.X, middle - S(7f)), new float2(at.X + length, middle + S(7f)), Rgba.Hex(0xE8E6E1), S(3f));
            var (from, to) = (new float2(at.X + S(4f), middle), new float2(at.X + length - S(4f), middle));
            if (dashed)
                for (var x = from.X; x < to.X; x += S(8f))
                    list.AddLine(new float2(x, middle), new float2(Math.Min(x + S(4f), to.X), middle), color, S(lineWidth));
            else
                list.AddLine(from, to, color, S(lineWidth));
            list.AddText(new float2(at.X + length + S(8f), middle - ImGui.CalcTextSize(name).Y * 0.5f), TextDim, name);
        }

        ImGui.EndTable();
    }

    /// The dockspace right of the tools, between the menu bar and the status bar, its middle kept clear for the viewport.
    private void DrawDockSpace(float2 min, float2 size)
    {
        ImGui.SetNextWindowPos(min, ImGuiCond.Always);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0f, 0f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        PopOut.KeepNextIn();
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
            ImGui.Internal.DockBuilderSplitNode(right, ImGuiDir.Up, 0.45f, out var outliner, out var inspector);
            ImGui.Internal.DockBuilderSplitNode(middle, ImGuiDir.Down, 0.25f, out var bottom, out _);
            ImGui.Internal.DockBuilderDockWindow(OutlinerWindow, outliner);
            ImGui.Internal.DockBuilderDockWindow(InspectorWindow, inspector);
            ImGui.Internal.DockBuilderDockWindow(ContentWindow, bottom);
            ImGui.Internal.DockBuilderFinish(dock);
            _resetLayout = false;
        }

        float2? dockSize = size;
        ImGui.PushStyleVar(ImGuiStyleVar.DockingSeparatorSize, S(4f));
        ImGui.PushStyleColor(ImGuiCol.Separator, Background.Float4);
        ImGui.PushStyleColor(ImGuiCol.SeparatorHovered, Accent.WithAlpha(0.6f).Float4);
        ImGui.PushStyleColor(ImGuiCol.SeparatorActive, Accent.Float4);
        ImGui.DockSpace(dock, ref dockSize, ImGuiDockNodeFlags.PassthruCentralNode, default);
        ImGui.PopStyleColor(3);
        ImGui.PopStyleVar();
        var central = ImGui.Internal.DockBuilderGetCentralNode(dock);
        _viewport = central.IsNull() ? (min, min + size) : (central.Pos, central.Pos + central.Size);
        ImGui.End();
    }

    /// The status bar: where the pointer is (or was last) on the map or the ground, and how high the ground is there where that's known,
    /// then (in 3D) the speed the camera flies at and the lens's zoom, or (in 2D) the map's zoom, on the left, in the Units setting's
    /// units; frames a second, and what a frame costs the CPU and the GPU, on the right; each its own
    /// segment, a divider between, the text centred up and down.
    private void DrawStatus(float2 size)
    {
        var top = size.Y - StatusHeight;
        ImGui.SetNextWindowPos(new float2(0f, top));
        ImGui.SetNextWindowSize(new float2(size.X, StatusHeight));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Chrome.Float4);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        PopOut.KeepNextIn();
        ImGui.Begin("##status", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking |
                                ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoInputs);
        var list = ImGui.GetWindowDrawList();
        HorizontalEdge(top);

        var c = CultureInfo.InvariantCulture;
        var fontSize = S(12f);
        var textY = top + (StatusHeight - Canvas.TextSize(Mono, fontSize, "0").Y) * 0.5f;
        var (pad, gap) = (S(12f), S(12f));
        void Divider(float x) => list.AddLine(new float2(x, top + StatusHeight * 0.22f), new float2(x, top + StatusHeight * 0.78f), Edge, 1f);

        var leftParts = new List<string>();
        if (_lastPointer is { } at)
        {
            leftParts.Add(string.Create(c, $"Lat: {at.Lat:0.00000}"));
            leftParts.Add(string.Create(c, $"Lon: {at.Lon:0.00000}"));
            if (at.Alt is { } alt)
                leftParts.Add($"Alt: {Units.Altitude(alt)}");

            // (The region and tile under the pointer: the region looked up again only when it's moved ten metres or more.)
            var (px, py) = Tiles.Forward(at.Lat, at.Lon);
            var key = ((long)Math.Floor(px / 10.0), (long)Math.Floor(py / 10.0));
            if (_pointerRegion.Key != key)
                _pointerRegion = (key, _world.Regions.At(px, py));
            if (_pointerRegion.Name.Length > 0)
                leftParts.Add($"Region: {_pointerRegion.Name}");
            leftParts.Add($"Tile: {TileFiles.NameOf(Tiles.At(at.Lat, at.Lon))}");
        }

        if (_world3D)
        {
            // (The speed set to fly at, as the Units setting has it, and the lens's zoom.)
            leftParts.Add($"Speed {Units.Speed(_fly.Speed)}");
            leftParts.Add(string.Create(c, $"Zoom {_camera.Zoom:0.0}x"));
        }
        else
            leftParts.Add(string.Create(c, $"Zoom {_zoom:0.0}"));
        var left = pad;
        foreach (var part in leftParts)
        {
            Canvas.Text(list, Mono, fontSize, new float2(left, textY), TextDim, part);
            left += Canvas.TextSize(Mono, fontSize, part).X + gap;
            Divider(left);
            left += gap;
        }

        string[] right = [string.Create(c, $"FPS {ImGui.GetIO().Framerate:0}"), string.Create(c, $"CPU {Game.Instance.CpuMs:0.0} ms"), string.Create(c, $"GPU {Game.Instance.GpuMs:0.0} ms")];
        var x = size.X - pad;
        for (var k = right.Length - 1; k >= 0; k--)
        {
            var w = Canvas.TextSize(Mono, fontSize, right[k]).X;
            x -= w;
            Canvas.Text(list, Mono, fontSize, new float2(x, textY), TextDim, right[k]);
            x -= gap;
            Divider(x);
            x -= gap;
        }

        ImGui.End();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
    }

    /// A hairline right across the window at a height.
    private static void HorizontalEdge(float y) =>
        ImGui.GetWindowDrawList().AddLine(new float2(0f, y), new float2(ImGui.GetIO().DisplaySize.X, y), Edge, 1f);

    // --- The viewport. ---

    /// The 2D map in the viewport: the layers that are on (OpenStreetMap, OpenRailwayMap, the regions), the tiles, the scale.
    private void DrawViewport(ImDrawListPtr draw)
    {
        var (min, max) = _viewport;
        var size = max - min;
        if (size.X < 1f || size.Y < 1f)
            return;
        if (!_fitted)
        {
            // (All of the contiguous states in view, with a little room round them.)
            var across = Math.Log2(size.X * 0.9 / (MapX(EastLon) - MapX(WestLon)));
            var down = Math.Log2(size.Y * 0.9 / (MapY(SouthLat) - MapY(NorthLat)));
            _zoom = Math.Clamp(Math.Min(across, down), MinZoom, MapTiles.MaxZoom);
            _fitted = true;
        }

        if (_world3D)
        {
            UpdateWorld(min, size);
            return;
        }

        ViewportInput(min, size);
        (_metresPerPixel, _heading, _snapAt) = (MetresPerPixel, 0.0, null);
        // (Only the maps drawn: one that's hidden keeps what it has and does nothing.)
        if (_osmLayer)
            _osm.BeginFrame();
        if (_railwayLayer)
            _railway[_railwayStyle].BeginFrame();
        draw.PushClipRect(min, max, true);
        if (_osmLayer)
            DrawMap(draw, _osm, _osmOpacity, size);
        if (_railwayLayer)
            DrawMap(draw, _railway[_railwayStyle], _railwayOpacity, size);
        if (_regionsLayer)
            DrawRegions(draw);
        draw.PopClipRect();
        DrawTiles(draw);
        // (Whose the maps shown are, as their licences ask.)
        var credit = (_osmLayer || _railwayLayer ? "© OpenStreetMap contributors" : "") + (_railwayLayer ? "  ·  Style: OpenRailwayMap (CC-BY-SA)" : "");
        if (credit.Length > 0)
            Canvas.Text(draw, Mono, S(12f), new float2(max.X - S(10f), max.Y - S(22f)), TextFaint, credit, Align.Right);
    }

    /// A map's tiles of the whole-number zoom just under the view's, drawn as big as the fraction over it makes them, at an opacity; one
    /// not in yet stands in for by the part of the closest bigger tile that's in.
    private void DrawMap(ImDrawListPtr draw, MapTiles map, float opacity, float2 size)
    {
        var z = Math.Clamp((int)Math.Floor(_zoom), 0, MapTiles.MaxZoom);
        var scale = MapScale;
        var count = 1 << z;
        var span = MapTiles.TileSize / (double)count;
        var (x0, x1) = ((int)Math.Floor((_x - size.X * 0.5 / scale) / span), (int)Math.Floor((_x + size.X * 0.5 / scale) / span));
        var (y0, y1) = (Math.Max(0, (int)Math.Floor((_y - size.Y * 0.5 / scale) / span)), Math.Min(count - 1, (int)Math.Floor((_y + size.Y * 0.5 / scale) / span)));
        var (middleX, middleY) = (_x / span, _y / span);
        for (var ty = y0; ty <= y1; ty++)
            for (var tx = x0; tx <= x1; tx++)
            {
                // (East and west wrap round the world.)
                var wrapped = ((tx % count) + count) % count;
                var (min, max) = (MapToScreen(tx * span, ty * span), MapToScreen((tx + 1) * span, (ty + 1) * span));
                (min, max) = (new float2(MathF.Floor(min.X), MathF.Floor(min.Y)), new float2(MathF.Floor(max.X), MathF.Floor(max.Y)));
                // (Asked for nearest the middle of the view first.)
                var priority = (tx + 0.5 - middleX) * (tx + 0.5 - middleX) + (ty + 0.5 - middleY) * (ty + 0.5 - middleY);
                if (map.Get(z, wrapped, ty, priority) is { } texture)
                {
                    draw.AddImage(texture, min, max, null, null, Rgba.White.WithAlpha(opacity));
                    continue;
                }

                for (var up = 1; up <= z; up++)
                {
                    if (map.Peek(z - up, wrapped >> up, ty >> up) is not { } parent)
                        continue;
                    var part = 1.0 / (1 << up);
                    var uv = new float2((float)((wrapped - ((wrapped >> up) << up)) * part), (float)((ty - ((ty >> up) << up)) * part));
                    draw.AddImage(parent, min, max, uv, uv + new float2((float)part, (float)part), Rgba.White.WithAlpha(opacity));
                    break;
                }
            }

        map.EndFrame();
    }

    /// With the pointer over the viewport (not a panel): dragging with the right button pans, the wheel zooms about the pointer.
    private void ViewportInput(float2 origin, float2 size)
    {
        var io = ImGui.GetIO();
        var mouse = io.MousePos;
        var over = !Keyboard.PointerBlocked && mouse.X >= origin.X && mouse.Y >= origin.Y && mouse.X < origin.X + size.X && mouse.Y < origin.Y + size.Y;
        var scale = MapScale;
        if (over && ImGui.IsMouseDown(ImGuiMouseButton.Right))
        {
            _x -= io.MouseDelta.X / scale;
            _y -= io.MouseDelta.Y / scale;
        }

        if (over && io.MouseWheel != 0f)
        {
            var (px, py) = (mouse.X - origin.X - size.X * 0.5, mouse.Y - origin.Y - size.Y * 0.5);
            var (ux, uy) = (_x + px / scale, _y + py / scale);
            _zoom = Math.Clamp(_zoom + io.MouseWheel * 0.25, MinZoom, MapTiles.MaxZoom);
            var after = Math.Pow(2.0, _zoom);
            (_x, _y) = (ux - px / after, uy - py / after);
        }

        _y = Math.Clamp(_y, 0.0, MapTiles.TileSize);
        TileInput(over);
        _pointer = over ? ScreenToMap(mouse) : null;
        if (PointerOnMap is { } place)
        {
            // (Its height too, where the ground's been read for 3D.)
            float? alt = null;
            if (_world.Terrain is { } terrain)
            {
                var (wx, wz) = ToWorld(terrain.Source, place.Lat, place.Lon);
                if (terrain.Source.TryHeightAt(wx, wz, out var h))
                    alt = h;
            }

            _lastPointer = (place.Lat, place.Lon, alt);
        }
    }

    private (double X, double Y)? _pointer;

    /// Where the pointer was last over the map.
    private (double Lat, double Lon, float? Alt)? _lastPointer;
    private ((long, long) Key, string Name) _pointerRegion = ((long.MinValue, long.MinValue), "");

    /// Where the pointer is on the map, if it's over the viewport.
    private (double Lat, double Lon)? PointerOnMap => _pointer is { } p ? (Lat(p.Y), Lon(p.X)) : null;

    /// A longitude's and a latitude's place on the map at zoom 0 (Web Mercator, as OpenStreetMap's tiles are), and back.
    private static double MapX(double lon) => (lon + 180.0) / 360.0 * MapTiles.TileSize;

    private static double MapY(double lat)
    {
        var phi = lat * Math.PI / 180.0;
        return (1.0 - Math.Log(Math.Tan(phi) + 1.0 / Math.Cos(phi)) / Math.PI) / 2.0 * MapTiles.TileSize;
    }

    private static double Lon(double x) => x / MapTiles.TileSize * 360.0 - 180.0;

    private static double Lat(double y) => Math.Atan(Math.Sinh(Math.PI * (1.0 - 2.0 * y / MapTiles.TileSize))) * 180.0 / Math.PI;
}
