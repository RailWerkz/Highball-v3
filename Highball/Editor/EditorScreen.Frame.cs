using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Input;
using Highball.Options;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Logging;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The editor's frame round the viewport: the menu bar (every tool also a menu, opening it on the page chosen), the toolbar under it
/// (the tools in groups on the left, the 2D | 3D switch in the middle, the route and Undo and Redo on the right), the strip across the
/// viewport's top (how fast the camera flies, what the view shows), and the Console (the log's last lines).
public sealed partial class EditorScreen
{
    private const string ConsoleWindow = "Console", LayersWindow = "Layers", ObjectWindow = "Object", OperationsWindow = "Operations";

    /// The tool panel's id: one window whatever the tool, so it keeps its place in the dock, its title the tool's.
    private const string ToolWindowId = "###Tool";

    /// The toolbar's buttons as tall as a line of text and a little room, the bar a little taller.
    private static float ToolbarButtonHeight => ImGui.GetTextLineHeight() + S(4f);

    private static float ToolbarHeight => ToolbarButtonHeight + S(8f);

    /// The toolbar's buttons: a grey lighter than the bar with a dark hairline round, lighter still under the mouse.
    private static readonly Rgba ToolbarFill = Rgba.Hex(0x4A4A4A), ToolbarFillHover = Rgba.Hex(0x575757), ToolbarEdge = Rgba.Hex(0x1E1E1E);
    private static readonly Rgba ToolbarBar = Rgba.Hex(0x2B2B2B);
    private float StripHeight => S(30f);

    /// Whether the problems found are marked in the view.
    private bool _problemMarkers = true;

    /// A tool picked from a menu (or by the code): the mouse is that tool's, not Select's (Look is Select's).
    private void SetTool(Tool tool)
    {
        _selectMode = tool == Tool.Look;
        if (_selectMode)
            _selectVerb = Verb.Select;
        if (tool is Tool.Signage or Tool.Lineside or Tool.Buildings)
            _placeTool = tool;
        if (tool == Tool.Board)
            _boardOpen = true;
        if (_tool == tool)
            return;
        _tool = tool;
    }

    // --- The menu bar. ---

    /// ImGui's own menu bar, with room round its items and in its menus; returns its height.
    private float DrawMenuBar()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(7f), S(4f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(5f)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(8f), S(6f)));
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 1f);
        if (!ImGui.BeginMainMenuBar())
        {
            ImGui.PopStyleVar(4);
            return 0f;
        }

        var height = ImGui.GetWindowSize().Y;
        FileMenu();
        EditMenu();
        TrackMenu();
        RouteMenu();
        TerrainMenu();
        SignalsMenu();
        SceneryMenu();
        AssetsMenu();
        ViewMenu();
        WindowMenu();

        if (ImGui.BeginMenu("Developer"))
        {
            DeveloperItems();
            ImGui.EndMenu();
        }

        ImGui.EndMainMenuBar();
        ImGui.PopStyleVar(4);
        return height;
    }

    private void DeveloperItems()
    {
        ImGui.MenuItem("Lighting", "", ref _showLighting);
        ImGui.MenuItem("Segment Audit", "", ref _showAudit);
        ImGui.Separator();
        ImGui.MenuItem("Wireframe", "", ref _showWireframe);
        ImGui.MenuItem("Frame Statistics", "", ref _showFrameStats);
        ImGui.MenuItem("GPU Timings", "", ref _showGpuTimings);
        ImGui.MenuItem("Threads", "", ref _showThreads);
    }

    /// A menu item that sets the mouse to a verb (ticked while it's on), its key beside it.
    private void VerbItem(Verb verb, string label)
    {
        var bind = VerbGroups.SelectMany(g => g).First(v => v.Verb == verb).Bind;
        if (ImGui.MenuItem(label, bind is null ? "" : Bindings.Shortcut(bind), VerbOn(verb)))
            SetVerb(verb);
    }

    /// A menu item that turns a tool to a mode reached only from the menus (ticked while it's on).
    private void ModeItem(string label, bool on, Action pick, bool enabled = true)
    {
        if (ImGui.MenuItem(label, "", on, enabled))
            pick();
    }

    private void FileMenu()
    {
        if (!ImGui.BeginMenu("File"))
            return;
        FileItems();
        ImGui.EndMenu();
    }

    private void FileItems()
    {
        // (EDITOR_V4 has the tiles with the terrain's tools.)
        if (!_v4)
        {
            ModeItem("Download map tiles...", _tool == Tool.Tiles, () =>
            {
                if (_world3D)
                    SetWorld3D(false);
                SetTool(Tool.Tiles);
            });
            ImGui.Separator();
        }

        if (ImGui.BeginMenu("Settings"))
        {
            SettingMenus.Menu(Page.General, Where.Editor);
            SettingMenus.Menu(Page.Display, Where.Editor);
            SettingMenus.Menu(Page.Graphics, Where.Editor);
            SettingMenus.Menu(Page.Audio, Where.Editor);
            ImGui.Separator();
            var keys = _keybinds.Shown;
            if (ImGui.MenuItem("Keybinds", "", ref keys))
                _keybinds.Shown = keys;
            ImGui.EndMenu();
        }

        ImGui.Separator();
        // (Asked first, as Escape asks.)
        if (ImGui.MenuItem("Exit editor", "Esc") && !_confirm.Open)
            _confirm.Toggle();
    }

    private void EditMenu()
    {
        if (!ImGui.BeginMenu("Edit"))
            return;
        EditItems();
        ImGui.EndMenu();
    }

    private void EditItems()
    {
        if (ImGui.MenuItem("Undo", Bindings.Shortcut("Edit.Undo"), false, CanUndo))
            Undo();
        if (ImGui.MenuItem("Redo", Bindings.Shortcut("Edit.Redo"), false, CanRedo))
            Redo();
        ImGui.Separator();
        if (ImGui.MenuItem("Clear selection", "Esc", false, Selected.Kind != SelKind.None))
            ClearSelection();
        if (ImGui.MenuItem("Tools for the selection...", Bindings.Shortcut("Editor.SelectionMenu"), false, Selected.Kind != SelKind.None))
            _openSelectionMenu = true;
        if (ImGui.MenuItem("Focus on the selection", Bindings.Shortcut("Editor.Focus"), false, Selected.Kind != SelKind.None))
            FocusSelection();
        ImGui.Separator();
        if (ImGui.MenuItem("Go to...", Bindings.Shortcut("Editor.GoTo")))
            _goToOpen = true;
    }

    /// Set by a menu (where a popup can't be opened for the view): the selection's right-click menu opened this frame.
    private bool _openSelectionMenu;

    /// Track: laying and editing modes, then what can be done to the selected track, then the track's checks.
    private void TrackMenu()
    {
        if (!ImGui.BeginMenu("Track"))
            return;
        TrackItems();
        ImGui.EndMenu();
    }

    private void TrackItems()
    {
        TrackModeItems();
        ImGui.Separator();
        TrackActionItems();
        ImGui.Separator();
        TrackStructureItems();
    }

    /// Track's modes: laying, junctions, moving and splitting nodes, measuring.
    private void TrackModeItems()
    {
        VerbItem(Verb.LayTrack, "Lay track");
        ImGui.BeginDisabled(Laying);
        ModeItem("Parallel track", _tool == Tool.Track && _trackPage == TrackPage.Lay && _trackMode == TrackMode.Parallel, () =>
        {
            SetVerb(Verb.LayTrack);
            _trackMode = TrackMode.Parallel;
        });
        ImGui.EndDisabled();
        ModeItem("Join ends (Ctrl+click merges runs)", _tool == Tool.Track && _trackPage == TrackPage.Lay && _trackMode == TrackMode.Join, () =>
        {
            var before = _trackMode;
            SetVerb(Verb.LayTrack);
            if (Laying)
                _modeBeforeJoin = before is TrackMode.Straight or TrackMode.Curve ? before : TrackMode.Straight;
            _trackMode = TrackMode.Join;
        }, !(Laying && _trackCount > 1));
        VerbItem(Verb.Junction, "Junction (turnout, crossover...)");
        VerbItem(Verb.MoveNode, "Move node");
        ModeItem("Split track", _tool == Tool.Track && _trackPage == TrackPage.Edit && _editSplit, () =>
        {
            SetVerb(Verb.MoveNode);
            _editSplit = true;
        }, !Laying);
        VerbItem(Verb.Measure, "Measure");
    }

    /// What can be done to the selected track, then the track's checks.
    private void TrackActionItems()
    {
        var run = Selected.Kind == SelKind.Run && _selectedRun is { Count: > 0 } r ? r : null;
        var shapeable = run is not null && ShapeRefused(run) is null;
        if (ImGui.MenuItem("Reverse direction", "", false, shapeable))
            ReverseRun(run!);
        if (ImGui.MenuItem("Straighten track", "", false, shapeable))
            StraightenRun(run!);
        if (ImGui.MenuItem("Smooth", "", false, shapeable))
            SmoothRun(run!);
        var spirals = run is not null ? SpiralsFor(run) : null;
        if (ImGui.MenuItem("Add easement spirals", "", false, spirals is not null))
            AddSpirals(run!, spirals!.Value);
        if (ImGui.MenuItem("Apply gradient...", "", false, run is not null))
            _focusInspector = true;
        var node = Selected.Kind == SelKind.Node && _selected is not null;
        if (ImGui.MenuItem("Raise node", Bindings.Shortcut("Node.Raise"), false, node))
            NudgeSelectedNode(1);
        if (ImGui.MenuItem("Lower node", Bindings.Shortcut("Node.Lower"), false, node))
            NudgeSelectedNode(-1);
        if (ImGui.MenuItem("Release node height", Bindings.Shortcut("Node.Release"), false, node && _selected!.Held))
            NudgeSelectedNode(0);

        ImGui.Separator();
        if (ImGui.MenuItem("Show open ends and near misses"))
            ShowProblems("Ends that nearly meet");
        if (ImGui.MenuItem("Snap open ends", "", false, _problems.Exists(p => p.Check == "Ends that nearly meet")))
            JoinNearEnds();
        ImGui.MenuItem("Elevation profile", "", ref _showProfile);
        ImGui.MenuItem("Fill speeds from OpenStreetMap...", "", ref _showAudit);
    }

    /// Track's structures: bridges, spans, tunnels.
    private void TrackStructureItems()
    {
        ModeItem("Bridge on track", _tool == Tool.Structures && _structuresPage == StructuresPage.Bridges, () =>
        {
            SetTool(Tool.Structures);
            SetStructuresPage(StructuresPage.Bridges);
        });
        ModeItem("Bridge outline", _tool == Tool.Structures && _structuresPage == StructuresPage.Outlines, () =>
        {
            SetTool(Tool.Structures);
            SetStructuresPage(StructuresPage.Outlines);
        });
        ModeItem("Bridge span", _tool == Tool.Structures && _structuresPage == StructuresPage.Spans, () =>
        {
            SetTool(Tool.Structures);
            SetStructuresPage(StructuresPage.Spans);
        });
        ModeItem("Retaining wall", _tool == Tool.Structures && _structuresPage == StructuresPage.Walls, () =>
        {
            SetTool(Tool.Structures);
            SetStructuresPage(StructuresPage.Walls);
        });
        ModeItem("Tunnel on track", _tool == Tool.Structures && _structuresPage == StructuresPage.Tunnels, () =>
        {
            SetTool(Tool.Structures);
            SetStructuresPage(StructuresPage.Tunnels);
        });
    }

    /// The Problems tab shown, filtered to one check (or every check).
    private void ShowProblems(string? check)
    {
        (_showProblems, _problemCheck, _focusProblems) = (true, check, true);
    }

    /// Set when something's asked for the Problems tab: it's brought to the front of its dock once.
    private bool _focusProblems;

    /// Route: the route's own data (lines, the board), its checks, and finding things in it.
    private void RouteMenu()
    {
        if (!ImGui.BeginMenu("Route"))
            return;
        RouteItems();
        ImGui.EndMenu();
    }

    private void RouteItems()
    {
        ImGui.MenuItem("Route databases (speeds, mileposts, locations...)", "", ref _showLines);
        if (ImGui.MenuItem("Edit dispatcher board", "", _boardOpen))
            SetTool(Tool.Board);
        ImGui.Separator();
        RouteProblemItems();
        ImGui.Separator();
        ImGui.MenuItem("Route statistics", "", ref _showStats);
        if (ImGui.MenuItem("Go to milepost, location or id...", Bindings.Shortcut("Editor.GoTo")))
            _goToOpen = true;
    }

    /// The route's problems: which check's shown, checking again, stepping through them, their markers.
    private void RouteProblemItems()
    {
        if (ImGui.BeginMenu("Problems"))
        {
            if (ImGui.MenuItem("Every check", "", _showProblems && _problemCheck is null))
                ShowProblems(null);
            ImGui.Separator();
            foreach (var check in ProblemChecks)
                if (ImGui.MenuItem(check, "", _showProblems && _problemCheck == check))
                    ShowProblems(check);
            ImGui.EndMenu();
        }

        if (ImGui.MenuItem("Check again"))
            CheckAllAgain();
        if (ImGui.MenuItem("Next problem", Bindings.Shortcut("Problems.Next"), false, _problems.Count > 0))
            StepProblem(1);
        if (ImGui.MenuItem("Previous problem", Bindings.Shortcut("Problems.Previous"), false, _problems.Count > 0))
            StepProblem(-1);
        ImGui.MenuItem("Show problem markers", "", ref _problemMarkers);
    }

    /// Terrain: the brushes, and the ground cover.
    private void TerrainMenu()
    {
        if (!ImGui.BeginMenu("Terrain"))
            return;
        TerrainItems();
        ImGui.EndMenu();
    }

    private void TerrainItems()
    {
        VerbItem(Verb.Flatten, "Flatten");
        VerbItem(Verb.Smooth, "Smooth");
        foreach (var (brush, label) in (ReadOnlySpan<(TerrainBrush, string)>)[(TerrainBrush.Slope, "Slope between two points"), (TerrainBrush.Erase, "Erase terrain edits")])
            ModeItem(label, _tool == Tool.Terrain && _terrainBrush == brush, () =>
            {
                SetTool(Tool.Terrain);
                _terrainBrush = brush;
            });
        ImGui.Separator();
        foreach (var (layer, label) in (ReadOnlySpan<(CoverLayer, string)>)[(CoverLayer.Ground, "Paint ground"), (CoverLayer.Vegetation, "Paint vegetation")])
            ModeItem(label, _tool == Tool.Cover && _coverPaint && _coverLayer == layer, () =>
            {
                SetTool(Tool.Cover);
                (_coverPaint, _coverLayer) = (true, layer);
            });
        ModeItem("Erase cover", _tool == Tool.Cover && !_coverPaint, () =>
        {
            SetTool(Tool.Cover);
            _coverPaint = false;
        });
        ImGui.Separator();
        ImGui.TextColored(TextDim.Float4, $"Brush: {Bindings.Shortcut("Brush.Smaller")} {Bindings.Shortcut("Brush.Larger")} size, {Bindings.Shortcut("Brush.Weaker")} {Bindings.Shortcut("Brush.Stronger")} strength, Alt+click samples a height");
    }

    /// Signals: placing joints, signals and signal bridges, editing them, what can be done to the selection, signalling a line, the board.
    private void SignalsMenu()
    {
        if (!ImGui.BeginMenu("Signals"))
            return;
        SignalsItems();
        ImGui.EndMenu();
    }

    private void SignalsItems()
    {
        VerbItem(Verb.Signal, "Place signal");
        VerbItem(Verb.Joint, "Place circuit joint");
        ModeItem("Place signal bridge", _tool == Tool.Signalling && _signallingPlace && _signalPage == SignalPage.Signals && _placeBridges, () =>
        {
            SetTool(Tool.Signalling);
            (_signallingPlace, _signalPage, _placeBridges, _placeHouses) = (true, SignalPage.Signals, true, false);
        });
        ModeItem("Place signal house", _tool == Tool.Signalling && _signallingPlace && _signalPage == SignalPage.Signals && _placeHouses, () =>
        {
            SetTool(Tool.Signalling);
            (_signallingPlace, _signalPage, _placeBridges, _placeHouses) = (true, SignalPage.Signals, false, true);
        });
        ModeItem("Edit signalling", _tool == Tool.Signalling && !_signallingPlace, () =>
        {
            SetTool(Tool.Signalling);
            _signallingPlace = false;
        });
        ImGui.Separator();
        SignalActionItems();
        ImGui.Separator();
        if (ImGui.MenuItem("Dispatcher board", "", _boardOpen))
            SetTool(Tool.Board);
    }

    /// What signalling does to the selection and to a line: a control point at a junction, signalling a line.
    private void SignalActionItems()
    {
        if (ImGui.MenuItem("Make control point at the selected junction", "", false, Selected.Kind == SelKind.Junction && _selectedJunction is not null))
        {
            BeginChange();
            _world.Track.MakeControlPoint(_selectedJunction!, _signalType, _world.Terrain is { } terrain ? HeightAt(terrain.Source) : null);
            EndChange();
        }

        if (ImGui.MenuItem("Signal the line, signal table...", "", _showLines && _linesPage == LinesPage.Signalling))
            (_showLines, _linesPage) = (true, LinesPage.Signalling);
    }

    /// Scenery: placing assets and the lineside, roads, surfaces and crossings, and what the route's data makes.
    private void SceneryMenu()
    {
        if (!ImGui.BeginMenu("Scenery"))
            return;
        SceneryItems();
        ImGui.EndMenu();
    }

    private void SceneryItems()
    {
        VerbItem(Verb.Place, "Place asset");
        foreach (var (tool, label) in (ReadOnlySpan<(Tool, string)>)[(Tool.Signage, "Signs and mileposts"), (Tool.Lineside, "Lights and utility"), (Tool.Buildings, "Structures, props and vehicles")])
            ModeItem(label, _tool == tool && _objectsPlace && (tool != Tool.Lineside || _linesideMode == LinesideMode.Single), () =>
            {
                SetTool(tool);
                _objectsPlace = true;
                if (tool == Tool.Lineside)
                    _linesideMode = LinesideMode.Single;
            });
        foreach (var (mode, label) in (ReadOnlySpan<(LinesideMode, string)>)[(LinesideMode.Fence, "Row of poles"), (LinesideMode.Wire, "Wires between poles")])
            ModeItem(label, _tool == Tool.Lineside && _objectsPlace && _linesideMode == mode, () =>
            {
                SetTool(Tool.Lineside);
                (_objectsPlace, _linesideMode) = (true, mode);
            });
        ModeItem("Fence", _tool == Tool.Fence && !_selectMode && !_gateLay, () => SetFenceMode(false));
        ModeItem("Gate in a fence", _tool == Tool.Fence && !_selectMode && _gateLay, () => SetFenceMode(true));
        ImGui.Separator();
        VerbItem(Verb.Road, "Road");
        ModeItem("Join roads", _tool == Tool.Roads && _roadsPage == RoadsPage.Roads && _roadLay && _roadMode == RoadMode.Join, () =>
        {
            SetVerb(Verb.Road);
            _roadMode = RoadMode.Join;
        });
        ModeItem("Surface (car park, yard)", _tool == Tool.Roads && _roadsPage == RoadsPage.Surfaces && _surfaceLay, () =>
        {
            SetTool(Tool.Roads);
            SetRoadsPage(RoadsPage.Surfaces);
            _surfaceLay = true;
        });
        VerbItem(Verb.Crossing, "Grade crossing");
        ImGui.Separator();
        foreach (var (page, label) in (ReadOnlySpan<(LinesPage, string)>)[(LinesPage.Speeds, "Speed signs from the speeds..."), (LinesPage.Mileposts, "Milepost signs from the anchors..."),
                     (LinesPage.Detectors, "Whistle posts from the crossings...")])
            if (ImGui.MenuItem(label, "", _showLines && _linesPage == page))
                (_showLines, _linesPage) = (true, page);
    }

    /// Assets: the Project's library.
    private void AssetsMenu()
    {
        if (!ImGui.BeginMenu("Assets"))
            return;
        AssetsItems();
        ImGui.EndMenu();
    }

    private void AssetsItems()
    {
        if (ImGui.MenuItem("Project (asset library)", "", _showContent))
            (_showContent, _focusContent) = (true, true);
        VerbItem(Verb.Place, "Place selected asset");
    }

    /// Set when something's asked for the Project tab: it's brought to the front of its dock once.
    private bool _focusContent;

    private void ViewMenu()
    {
        if (!ImGui.BeginMenu("View"))
            return;
        ViewItems();
        ImGui.EndMenu();
    }

    private void ViewItems()
    {
        ViewShowItems();
        ImGui.Separator();
        ViewMapItems();
    }

    /// What's drawn over the view: the track's colouring, the guides, the imagery, the circuits, the legend and the compass.
    private void ViewShowItems()
    {
        if (ImGui.BeginMenu("Colour track by"))
        {
            for (var k = 0; k < ColouringNames.Length; k++)
                if (ImGui.MenuItem(ColouringNames[k], "", (int)_colourBy == k))
                    _colourBy = (TrackColouring)k;
            ImGui.EndMenu();
        }

        if (ImGui.MenuItem("Next colour view", Bindings.Shortcut("Editor.NextColour")))
            _colourBy = (TrackColouring)(((int)_colourBy + 1) % ColouringNames.Length);
        ImGui.Separator();
        ImGui.MenuItem("Track guides", "", ref _trackGuides);
        ImGui.MenuItem("Road guides", "", ref _roadGuides);
        ImGui.MenuItem("Satellite imagery", "", ref _satellite);
        ImGui.MenuItem("Track circuits", "", ref _showCircuits);
        ImGui.MenuItem("Legend", "", ref _showLegend);
        ImGui.MenuItem("Compass", "", ref _showCompass);
    }

    /// The 2D map's layers, as a submenu.
    private void MapLayersMenu()
    {
        if (ImGui.BeginMenu("Map layers"))
        {
            ImGui.MenuItem("OpenStreetMap", "", ref _osmLayer);
            ImGui.MenuItem("OpenRailwayMap", "", ref _railwayLayer);
            ImGui.MenuItem("Regions", "", ref _regionsLayer);
            ImGui.Separator();
            ImGui.MenuItem("Layers (opacity, styles)", "", ref _showLayers);
            ImGui.EndMenu();
        }
    }

    /// The map and the windows View shows.
    private void ViewMapItems()
    {
        if (ImGui.MenuItem("Map (2D)", "", !_world3D))
            SetWorld3D(!_world3D);
        MapLayersMenu();
        var map = _map.Shown;
        if (ImGui.MenuItem("Route map", Bindings.Shortcut("Window.Map"), ref map))
            _map.Shown = map;
        ImGui.Separator();
        ImGui.MenuItem("Elevation profile", "", ref _showProfile);
        ViewWindowItems();
    }

    private void ViewWindowItems()
    {
        var weather = _weather.Shown;
        if (ImGui.MenuItem("Time & Weather", "", ref weather))
            _weather.Shown = weather;
        var keys = _keybinds.Shown;
        if (ImGui.MenuItem("Keyboard shortcuts", "", ref keys))
            _keybinds.Shown = keys;
    }

    private void WindowMenu()
    {
        if (!ImGui.BeginMenu("Window"))
            return;
        WindowItems();
        ImGui.EndMenu();
    }

    private void WindowItems()
    {
        ImGui.MenuItem(OutlinerWindow, "", ref _showOutliner);
        ImGui.MenuItem(LayersWindow, "", ref _showLayers);
        ImGui.MenuItem(InspectorWindow, "", ref _showInspector);
        ImGui.MenuItem(ObjectWindow, "", ref _showObject);
        ImGui.MenuItem(OperationsWindow, "", ref _showOperations);
        ImGui.MenuItem(ContentWindow, "", ref _showContent);
        ImGui.MenuItem(ConsoleWindow, "", ref _showConsole);
        ImGui.MenuItem(ProblemsWindow, "", ref _showProblems);
        ImGui.MenuItem(LinesWindow, "", ref _showLines);
        ImGui.MenuItem(StatsWindow, "", ref _showStats);
        ImGui.MenuItem("Elevation profile", "", ref _showProfile);
        ImGui.Separator();
        if (ImGui.MenuItem("Reset layout"))
            (_resetLayout, _showOutliner, _showInspector, _showObject, _showOperations, _showContent, _showConsole, _showProblems, _showLines) =
                (true, true, true, true, true, true, true, true, true);
    }

    // --- The toolbar. ---

    /// The toolbar under the menu bar, right across: the verbs in their groups (a gap between groups), then Map, Go to and Focus; the
    /// route's name and Undo and Redo on the right. Returns its height.
    private float DrawToolbar(float top, float width)
    {
        var height = ToolbarHeight;
        ImGui.SetNextWindowPos(new float2(0f, top));
        ImGui.SetNextWindowSize(new float2(width, height));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, ToolbarBar.Float4);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(6f), (height - ToolbarButtonHeight) * 0.5f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(2f), 0f));
        PopOut.KeepNextIn();
        ImGui.Begin("##toolbar", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking |
                                 ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        var list = ImGui.GetWindowDrawList();
        var button = ToolbarButtonHeight;
        for (var g = 0; g < VerbGroups.Length; g++)
        {
            if (g > 0)
                ToolbarDivider();
            for (var k = 0; k < VerbGroups[g].Length; k++)
            {
                var (verb, name, bind, tip) = VerbGroups[g][k];
                if (k > 0)
                    ImGui.SameLine();
                if (ToolbarButton($"##verb{name}", name, VerbOn(verb), button))
                    SetVerb(verb);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(bind is not null && Bindings.Shortcut(bind) is { Length: > 0 } key ? $"{tip} ({key})" : tip);
            }
        }

        ToolbarDivider();
        if (ToolbarButton("##verbmap", "Map", !_world3D, button))
            SetWorld3D(!_world3D);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("The 2D map; again for the 3D view");
        ImGui.SameLine();
        if (ToolbarButton("##verbgoto", "Go to...", false, button))
            _goToOpen = true;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Bindings.Shortcut("Editor.GoTo") is { Length: > 0 } goKey ? $"Go to a milepost, location, id or lat, lon ({goKey})" : "Go to a milepost, location, id or lat, lon");
        ImGui.SameLine();
        ImGui.BeginDisabled(Selected.Kind == SelKind.None);
        if (ToolbarButton("##verbfocus", "Focus", false, button))
            FocusSelection();
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(Bindings.Shortcut("Editor.Focus") is { Length: > 0 } focusKey ? $"Fly to the selection ({focusKey})" : "Fly to the selection");
        var leftEnd = ImGui.GetItemRectMax().X;

        // (The route, then Undo and Redo, against the right edge.)
        var route = _routeName ??= TileFiles.RouteName(TileFiles.Route);
        var undoSize = ImGui.CalcTextSize("Undo").X + S(14f);
        var redoSize = ImGui.CalcTextSize("Redo").X + S(14f);
        var right = width - S(6f) - undoSize - redoSize - S(2f);
        var routeWidth = ImGui.CalcTextSize(route).X;
        var routeAt = right - S(12f) - routeWidth;
        if (routeAt > leftEnd + S(16f))
        {
            var y = top + (height - ImGui.GetTextLineHeight()) * 0.5f;
            list.AddText(new float2(routeAt, y), TextDim, route);
        }

        ImGui.SameLine();
        ImGui.SetCursorPosX(MathF.Max(right, leftEnd + S(8f)));
        ImGui.BeginDisabled(!CanUndo);
        if (ToolbarButton("##toolbarundo", "Undo", false, button))
            Undo();
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(Bindings.Shortcut("Edit.Undo") is { Length: > 0 } keysUndo ? $"Undo ({keysUndo})" : "Undo");
        ImGui.SameLine();
        ImGui.BeginDisabled(!CanRedo);
        if (ToolbarButton("##toolbarredo", "Redo", false, button))
            Redo();
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(Bindings.Shortcut("Edit.Redo") is { Length: > 0 } keysRedo ? $"Redo ({keysRedo})" : "Redo");

        list.AddLine(new float2(0f, top + height - 0.5f), new float2(width, top + height - 0.5f), Edge, 1f);
        ImGui.End();
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor();
        return height;
    }

    /// A button on the toolbar: its name in a filled box with a dark hairline round it; while it's on, filled with the accent's tint and
    /// edged in the accent. Drawn dim while disabled.
    private static bool ToolbarButton(string id, string label, bool on, float height)
    {
        var pad = S(7f);
        var textSize = ImGui.CalcTextSize(label);
        var clicked = ImGui.InvisibleButton(id, new float2(pad + textSize.X + pad, height));
        var (min, max) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
        var list = ImGui.GetWindowDrawList();
        var disabled = ImGui.GetStyle().Alpha < 1f;
        var hovered = ImGui.IsItemHovered() && !disabled;
        var held = hovered && ImGui.IsMouseDown(ImGuiMouseButton.Left);
        var fill = on ? Accent.WithAlpha(0.32f) : held ? ToolbarFill : hovered ? ToolbarFillHover : ToolbarFill;
        list.AddRectFilled(min, max, on ? ToolbarBar : fill, S(2f));
        if (on)
            list.AddRectFilled(min, max, fill, S(2f));
        list.AddRect(min, max, on ? Accent : ToolbarEdge, S(2f), ImDrawFlags.None, 1f);
        var color = disabled ? TextFaint : on || hovered ? Text : Text.WithAlpha(0.88f);
        list.AddText(new float2(min.X + pad, min.Y + (height - textSize.Y) * 0.5f), color, label);
        return clicked;
    }

    /// A gap between groups of buttons on the toolbar; the next group's first button goes on after it.
    private static void ToolbarDivider() => ImGui.SameLine(0f, S(12f));

    // --- The viewport's strip. ---

    /// The strip across the viewport's top: in 3D how fast the camera flies and what the view shows, in 2D the map's layers; then the
    /// viewport's room starts under it.
    private void DrawViewportStrip()
    {
        var (min, max) = _viewport;
        var height = StripHeight;
        _bandAt = min;
        if (max.X - min.X < 1f || max.Y - min.Y < height + 1f)
            return;
        ImGui.SetNextWindowPos(min);
        ImGui.SetNextWindowSize(new float2(max.X - min.X, height));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Panel.Float4);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(5f)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(6f), S(3f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(14f), 0f));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemInnerSpacing, new float2(S(6f), 0f));
        PopOut.KeepNextIn();
        ImGui.Begin("##viewportstrip", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking |
                                       ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoFocusOnAppearing);
        var list = ImGui.GetWindowDrawList();
        var middle = min.Y + height * 0.5f;
        ImGui.SetCursorPosY((height - ImGui.GetFrameHeight()) * 0.5f);
        if (_world3D)
        {
            StripLabel("Colour by", middle);
            ColourByCombo();
            ImGui.SameLine();
            StripLabel("Fly speed", middle);
            ImGui.SetNextItemWidth(S(130f));
            var speed = _fly.Speed;
            var shown = Units.Speed(speed).Replace("%", "%%");
            if (ImGui.SliderFloat("##flyspeed", ref speed, FlyCamera.MinSpeed, FlyCamera.MaxSpeed, shown, ImGuiSliderFlags.Logarithmic))
                _fly.SetSpeed(speed);
            ImGui.SameLine();
            ImGui.Checkbox("Track guides", ref _trackGuides);
            ImGui.SameLine();
            ImGui.Checkbox("Road guides", ref _roadGuides);
            ImGui.SameLine();
            ImGui.Checkbox("Satellite", ref _satellite);
            ImGui.SameLine();
            ImGui.Checkbox("Track circuits", ref _showCircuits);
            ImGui.SameLine();
            ImGui.Checkbox("Legend", ref _showLegend);
            ImGui.SameLine();
            ImGui.Checkbox("Compass", ref _showCompass);
        }
        else
        {
            ImGui.Checkbox("OpenStreetMap", ref _osmLayer);
            ImGui.SameLine();
            ImGui.Checkbox("OpenRailwayMap", ref _railwayLayer);
            ImGui.SameLine();
            ImGui.Checkbox("Regions", ref _regionsLayer);
            ImGui.SameLine();
            ImGui.Checkbox("Layers", ref _showLayers);
        }

        list.AddLine(new float2(min.X, min.Y + height - 0.5f), new float2(max.X, min.Y + height - 0.5f), Edge, 1f);
        ImGui.End();
        ImGui.PopStyleVar(5);
        ImGui.PopStyleColor();
        // (The tool's options band under it, over the view: the view keeps its size whichever tool's on.)
        _bandAt = new float2(min.X, min.Y + height);
        _viewport = (new float2(min.X, MathF.Min(min.Y + height, max.Y - 1f)), max);
    }

    /// A dim label on the strip, centred up and down, the next item after it.
    private static void StripLabel(string text, float middle)
    {
        var at = ImGui.GetCursorScreenPos();
        var size = ImGui.CalcTextSize(text);
        ImGui.GetWindowDrawList().AddText(new float2(at.X, middle - size.Y * 0.5f), TextDim, text);
        ImGui.Dummy(new float2(size.X, ImGui.GetFrameHeight()));
        ImGui.SameLine(0f, S(8f));
    }

    // --- The Console. ---

    private bool _showConsole = true;
    private readonly List<Log.Line> _consoleLines = [];
    private readonly List<Log.Line> _consoleNew = [];

    /// The next line's number to read from the log, and whether the list keeps to its last line as lines come.
    private long _consoleFrom;
    private bool _consoleFollow = true;

    private const int ConsoleKept = 1000;

    /// Whether the Console shows the editor's own messages (Say) or the log's lines.
    private bool _consoleLog;

    /// The Console: the editor's messages (what each change did, what was refused and why) or the log's lines as they come; warnings
    /// and errors in their colours; Clear empties the view shown. Only the lines in view are drawn, whatever's kept.
    private void DrawConsole()
    {
        _consoleNew.Clear();
        Log.CopySince(_consoleFrom, _consoleNew);
        if (_consoleNew.Count > 0)
        {
            _consoleFrom = _consoleNew[^1].Number + 1;
            _consoleLines.AddRange(_consoleNew);
            if (_consoleLines.Count > ConsoleKept)
                _consoleLines.RemoveRange(0, _consoleLines.Count - ConsoleKept);
        }

        var count = _consoleLog ? _consoleLines.Count : _messages.Count;
        var grew = _consoleLog ? _consoleNew.Count > 0 : _messages.Count != _messagesSeen || _messages.Count > 0 && _messages[^1].Count != _lastCountSeen;
        (_messagesSeen, _lastCountSeen) = (_messages.Count, _messages.Count > 0 ? _messages[^1].Count : 0);

        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(8f), S(3f)));
        var segment = new float2(S(64f), ImGui.GetFrameHeight());
        if (Segment("Editor##consoleview", !_consoleLog, segment, Accent))
            (_consoleLog, _consoleFollow) = (false, true);
        ImGui.SameLine(0f, S(2f));
        if (Segment("Log##consoleview", _consoleLog, segment, Accent))
            (_consoleLog, _consoleFollow) = (true, true);
        ImGui.SameLine(0f, S(12f));
        if (Press("Clear##console"))
        {
            if (_consoleLog)
                _consoleLines.Clear();
            else
                _messages.Clear();
        }

        ImGui.PopStyleVar();
        // (Counted again: a view switched or cleared above has a different number of lines.)
        count = _consoleLog ? _consoleLines.Count : _messages.Count;
        ImGui.SameLine();
        ImGui.TextColored(TextDim.Float4, string.Create(CultureInfo.InvariantCulture, $"{count:N0} lines"));

        if (!ImGui.BeginChild("##consolelines", new float2(0f, 0f), ImGuiChildFlags.None, ImGuiWindowFlags.HorizontalScrollbar))
        {
            ImGui.EndChild();
            return;
        }

        // (Whether it was at its last line, as last drawn: then it's kept there as lines come.)
        _consoleFollow = _consoleFollow && grew || ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 1f;
        ImGui.PushFont(Mono, S(13f));
        var lineHeight = ImGui.GetTextLineHeightWithSpacing();
        var (scroll, view) = (ImGui.GetScrollY(), ImGui.GetWindowHeight());
        var first = Math.Clamp((int)(scroll / lineHeight), 0, count);
        var last = Math.Clamp((int)((scroll + view) / lineHeight) + 1, first, count);
        if (first > 0)
            ImGui.Dummy(new float2(0f, first * lineHeight - ImGui.GetStyle().ItemSpacing.Y));
        for (var i = first; i < last; i++)
        {
            var (level, text) = _consoleLog
                ? (_consoleLines[i].Level, _consoleLines[i].Text)
                : (_messages[i].Level, ConsoleText(_messages[i]));
            var color = level switch { Log.Level.Warn => Rgba.Hex(0xE8B04A), Log.Level.Error => Stop, _ => Text };
            ImGui.TextColored(color.Float4, text);
        }

        if (last < count)
            ImGui.Dummy(new float2(0f, (count - last) * lineHeight - ImGui.GetStyle().ItemSpacing.Y));
        ImGui.PopFont();

        if (_consoleFollow && grew)
            ImGui.SetScrollHereY(1f);
        ImGui.EndChild();
    }

    /// How many messages there were, and how many times the last was said, when the Console last looked.
    private int _messagesSeen, _lastCountSeen;

    /// A message as the Console shows it: its time, it, and how many times running it was said.
    private static string ConsoleText(Message message) =>
        message.Count > 1
            ? string.Create(CultureInfo.InvariantCulture, $"{message.At:HH:mm:ss}  {message.Text}  (x{message.Count})")
            : string.Create(CultureInfo.InvariantCulture, $"{message.At:HH:mm:ss}  {message.Text}");
}
