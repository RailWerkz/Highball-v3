using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Input;
using Highball.Screens;
using Highball.World;
using RailWerkz.Core.Logging;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using RailWerkz.UI.Anim;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// EDITOR_V4's frame, a machine's bench round the view:
/// - Along the top, the menus, the route, undo and redo, and the search (EditorScreen.V4Search); under them the subjects (Track, Signals,
///   Roads, Scenery, Terrain, Route), a plate each; then the subject's tools, a key each, Select and Move always first; then one line
///   with every setting of the tool that's on (EditorScreen.V4Settings).
/// - Down the left the Hierarchy, down the right the Properties of what's selected, along the bottom the problems, the console and the
///   picked tool's pictures or table (EditorScreen.V4Panels); a status bar under it all.
/// Every colour's the theme's, read as it's drawn: a theme changed shows at once. The tools are the editor's own (the same verbs and
/// modes as the old editor's menus pick), each in one place only.
public sealed partial class EditorScreen
{
    private enum Workspace { Track, Signals, Roads, Scenery, Terrain, Route }

    private static readonly string[] WorkspaceNames = ["Track", "Signals", "Roads", "Scenery", "Terrain", "Route"];

    private Workspace _workspace;

    /// A tool's key: its name, its picture (EditorScreen.V4Icons), whether it's on, what picking it does, what it does (its tip) and its
    /// bind; a mode (what the mouse does, which picks the subject when it's turned on elsewhere) or not (a window or a table shown or
    /// hidden).
    private sealed record WorkTool(string Name, string Picture, Func<bool> On, Action Pick, string Tip, string? Bind = null, Func<bool>? Enabled = null, bool Mode = true);

    /// Each subject's tools in their groups, made once.
    private WorkTool[][][]? _workTools;

    private WorkTool[][][] Tools => _workTools ??= MakeWorkTools();

    /// How lit each button is under the pointer, faded in and out (about a tenth of a second).
    private readonly Dictionary<string, float> _lit = [];

    /// The tool that was on last frame, to turn to its subject when it's changed from a key or a menu.
    private (Tool, bool, int) _toolSeen;

    /// Each subject's mode as it was left, picked again when the subject is; none, Select.
    private readonly WorkTool?[] _lastMode = new WorkTool?[WorkspaceNames.Length];

    // --- The tools. ---

    /// A mode of a tool's (off while the mouse is Select's: the same tool then edits what's selected).
    private WorkTool M(string name, string picture, Func<bool> on, Action pick, string tip, string? bind = null, Func<bool>? enabled = null) =>
        new(name, picture, () => !_selectMode && on(), pick, tip, bind, enabled);

    /// A window, a view or a table shown or hidden.
    private static WorkTool T(string name, string picture, Func<bool> on, Action<bool> set, string tip) => new(name, picture, on, () => set(!on()), tip, Mode: false);

    private WorkTool[][][] MakeWorkTools()
    {
        WorkTool Turnout(string name, string picture, JunctionKind kind, bool connection, string tip) =>
            M(name, picture, () => VerbOn(Verb.Junction) && _junction == kind && _connection == connection, () =>
            {
                SetVerb(Verb.Junction);
                (_junction, _connection) = (kind, connection);
            }, tip, kind == JunctionKind.Turnout && !connection ? "Editor.Junction" : null);
        WorkTool Structure(string name, string picture, StructuresPage page, string tip) =>
            M(name, picture, () => _tool == Tool.Structures && _structuresPage == page, () =>
            {
                SetTool(Tool.Structures);
                SetStructuresPage(page);
            }, tip);
        WorkTool Head(string name, string picture, SignalType type, Func<SignalType, bool> same, string tip) =>
            M(name, picture, () => VerbOn(Verb.Signal) && !_placeBridges && !_placeHouses && same(_signalType), () =>
            {
                SetVerb(Verb.Signal);
                if (!same(_signalType))
                    _signalType = type;
            }, tip);
        WorkTool Signalling(string name, string picture, bool bridges, bool houses, string tip) =>
            M(name, picture, () => _tool == Tool.Signalling && _signallingPlace && _signalPage == SignalPage.Signals && _placeBridges == bridges && _placeHouses == houses, () =>
            {
                SetTool(Tool.Signalling);
                (_signallingPlace, _signalPage, _placeBridges, _placeHouses) = (true, SignalPage.Signals, bridges, houses);
            }, tip);
        WorkTool Placed(string name, string picture, PlacedGroup group, string tip) =>
            M(name, picture, () => _tool == Tool.Buildings && _objectsPlace && _placedGroup == group, () =>
            {
                SetTool(Tool.Buildings);
                _objectsPlace = true;
                ShowPlacedGroup(group);
                ShowBottom(PicturesTab);
            }, tip);
        WorkTool Lamps(string name, string picture, string prefix, string tip) =>
            M(name, picture, () => _tool == Tool.Lineside && _objectsPlace && _linesideMode == LinesideMode.Single && LinesidePrefix == prefix, () =>
            {
                SetTool(Tool.Lineside);
                (_objectsPlace, _linesideMode) = (true, LinesideMode.Single);
                SetLinesidePrefix(prefix);
                ShowBottom(PicturesTab);
            }, tip);
        WorkTool Lineside(string name, string picture, LinesideMode mode, string tip) =>
            M(name, picture, () => _tool == Tool.Lineside && _objectsPlace && _linesideMode == mode, () =>
            {
                SetTool(Tool.Lineside);
                (_objectsPlace, _linesideMode) = (true, mode);
                // (A row follows the track or a road.)
                if (mode == LinesideMode.Fence && _linesideAt == LinesideAt.Free)
                    _linesideAt = LinesideAt.Trackside;
                if (mode != LinesideMode.Wire)
                    ShowBottom(PicturesTab);
            }, tip);
        WorkTool Sign(string name, string picture, bool mileposts, string tip) =>
            M(name, picture, () => _tool == Tool.Signage && _objectsPlace && _signModel == SignMeshes.Milepost == mileposts, () =>
            {
                SetTool(Tool.Signage);
                _objectsPlace = true;
                if (mileposts)
                    (_signModel, _signAt) = (SignMeshes.Milepost, SignAt.Trackside);
                else
                {
                    if (_signModel is null || _signModel == SignMeshes.Milepost)
                        _signModel = SignMeshes.Names.FirstOrDefault(n => n != SignMeshes.Milepost);
                }

                ShowBottom(PicturesTab);
            }, tip);
        WorkTool Brush(string name, string picture, TerrainBrush brush, string tip) =>
            M(name, picture, () => _tool == Tool.Terrain && _terrainBrush == brush, () =>
            {
                SetTool(Tool.Terrain);
                _terrainBrush = brush;
            }, tip);
        WorkTool Cover(string name, string picture, bool paint, CoverLayer layer, string tip) =>
            M(name, picture, () => _tool == Tool.Cover && _coverPaint == paint && (!paint || _coverLayer == layer), () =>
            {
                SetTool(Tool.Cover);
                (_coverPaint, _coverLayer) = (paint, paint ? layer : _coverLayer);
            }, tip);
        WorkTool Table(string name, string picture, LinesPage page, string tip) =>
            T(name, picture, () => _showLines && _linesPage == page, on =>
            {
                if (on)
                    ShowLinesPage(page);
                else
                    _showLines = false;
            }, tip);

        return
        [
            // Track
            [
                [
                    // (Not while laying's alongside another: that's Parallel's.)
                    M("Lay track", "track", () => VerbOn(Verb.LayTrack) && _trackMode != TrackMode.Parallel, () => SetVerb(Verb.LayTrack),
                        "Click to lay track part by part; Enter or Esc ends the line", "Editor.LayTrack"),
                    M("Parallel track", "parallel", () => VerbOn(Verb.LayTrack) && _trackMode == TrackMode.Parallel, () =>
                    {
                        SetVerb(Verb.LayTrack);
                        _trackMode = TrackMode.Parallel;
                    }, "Lay a track alongside another", null, () => !Laying),
                ],
                [
                    Turnout("Turnout", "turnout", JunctionKind.Turnout, false, "Place a turnout"),
                    Turnout("Crossover", "crossover", JunctionKind.Crossover, false, "Place a crossover between two tracks"),
                    Turnout("Wye", "wye", JunctionKind.Wye, false, "Place a wye"),
                    Turnout("Diamond", "diamond", JunctionKind.Diamond, false, "Place a diamond where two tracks cross"),
                    Turnout("Connection", "connect", JunctionKind.Turnout, true, "Join two tracks with a turnout at each end"),
                    M("Derail", "derail", () => _tool == Tool.Derail && _derailPlace, () =>
                    {
                        SetTool(Tool.Derail);
                        _derailPlace = true;
                    }, "Put a derail on a rail"),
                    M("Men at work sign", "worksign", () => _tool == Tool.WorkSign && _workSignPlace, () =>
                    {
                        SetTool(Tool.WorkSign);
                        _workSignPlace = true;
                    }, "Put a men at work sign on a tie"),
                ],
                [
                    M("Move track", "move", () => VerbOn(Verb.MoveNode), () => SetVerb(Verb.MoveNode), "Drag a track node; Page Up / Down set its height", "Editor.MoveNode"),
                    M("Split track", "split", () => _tool == Tool.Track && _trackPage == TrackPage.Edit && _editSplit, () =>
                    {
                        SetVerb(Verb.MoveNode);
                        _editSplit = true;
                    }, "Split a track in two where it's clicked", null, () => !Laying),
                    M("Measure", "measure", () => VerbOn(Verb.Measure), () => SetVerb(Verb.Measure), "Click points to measure length, grade and radius", "Editor.Measure"),
                ],
                [
                    Structure("Bridge", "bridge", StructuresPage.Bridges, "Put a bridge on the track"),
                    Structure("Bridge outline", "outline", StructuresPage.Outlines, "Click a bridge's corners; Enter or a double click lays it"),
                    Structure("Bridge spans", "spans", StructuresPage.Spans, "Lay a bridge span, or change one's spans"),
                    Structure("Retaining wall", "wall", StructuresPage.Walls, "Click along a wall's face; Enter or a double click lays it"),
                    Structure("Tunnel", "tunnel", StructuresPage.Tunnels, "Put a tunnel on the track"),
                ],
            ],
            // Signals
            [
                [
                    Head("Color light", "color", SignalType.ColorLight, t => t is SignalType.ColorLight or SignalType.ColorLightTwo or SignalType.ColorLightFour,
                        "Place color light signals at circuit joints"),
                    Head("Searchlight", "searchlight", SignalType.Searchlight, t => t == SignalType.Searchlight, "Place searchlight signals at circuit joints"),
                    Head("Position light", "position", SignalType.PositionLight, t => t == SignalType.PositionLight, "Place position light signals at circuit joints"),
                    Head("Color position", "colorposition", SignalType.ColorPositionLight, t => t == SignalType.ColorPositionLight,
                        "Place color position light signals at circuit joints"),
                    Head("Dwarf", "dwarf", SignalType.Dwarf, TrackSignal.IsDwarf, "Place dwarf signals at circuit joints"),
                ],
                [
                    M("Insulated joint", "joint", () => VerbOn(Verb.Joint), () => SetVerb(Verb.Joint), "Place or slide track circuit joints"),
                    Signalling("Signal bridge", "signalbridge", true, false, "Place a signal bridge over the tracks"),
                    Signalling("Signal house", "house", false, true, "Place a signal house"),
                ],
                [
                    T("Test signals", "test", () => _previewing, on =>
                    {
                        if (!on)
                            ClearPreview();
                        _previewing = on;
                    }, "Click track circuits and turnouts to see what the signals show"),
                    T("Dispatcher board", "board", () => _boardOpen, on =>
                    {
                        if (on)
                        {
                            SetTool(Tool.Board);
                            return;
                        }

                        _boardOpen = false;
                        if (_tool == Tool.Board)
                            SetTool(Tool.Look);
                    }, "Edit the dispatcher board"),
                ],
            ],
            // Roads
            [
                [
                    M("Road", "road", () => VerbOn(Verb.Road), () => SetVerb(Verb.Road), "Click points to lay a road; Enter lays it", "Editor.Road"),
                    M("Grade crossing", "crossing", () => VerbOn(Verb.Crossing), () => SetVerb(Verb.Crossing), "Place a grade crossing"),
                    M("Parking lot", "lot", () => _tool == Tool.Roads && _roadsPage == RoadsPage.Surfaces && _surfaceLay, () =>
                    {
                        SetTool(Tool.Roads);
                        SetRoadsPage(RoadsPage.Surfaces);
                        _surfaceLay = true;
                    }, "Lay a paved area corner by corner: a parking lot, a yard"),
                ],
            ],
            // Scenery
            [
                [
                    Placed("Structures", "building", PlacedGroup.Structures, "Pick a building below, then click to place it, or drag it into the view"),
                    Placed("Props", "prop", PlacedGroup.Props, "Pick a prop below, then click to place it, or drag it into the view"),
                    Placed("Vehicles", "truck", PlacedGroup.Vehicles, "Pick a vehicle below, then click to park it, or drag it into the view"),
                ],
                [
                    Sign("Signs", "sign", false, "Pick a sign below, then click to place it, or drag it into the view"),
                    Sign("Mileposts", "milepost", true, "Pick a milepost below, then click to place it along the track"),
                ],
                [
                    Lamps("Lights", "light", "light_", "Pick a light below, then click to place it, or drag it into the view"),
                    Lamps("Utility poles", "pole", "pole_", "Pick a pole below, then click to place it, or drag it into the view"),
                    Lineside("Row of poles", "row", LinesideMode.Fence, "Lights or poles in a row along a track or a road"),
                    Lineside("Wires", "wire", LinesideMode.Wire, "String wires between poles"),
                    M("Fence", "fence", () => _tool == Tool.Fence && !_gateLay, () => SetFenceMode(false), "Click along a chain link fence; Enter or a double click lays it"),
                    M("Gate", "gate", () => _tool == Tool.Fence && _gateLay, () => SetFenceMode(true), "Click a stretch of fence to put a gate in it"),
                ],
            ],
            // Terrain
            [
                [
                    Brush("Flatten", "flatten", TerrainBrush.Flatten, "Flatten the ground (Alt+click samples a height)"),
                    Brush("Smooth", "smooth", TerrainBrush.Smooth, "Smooth the ground"),
                    Brush("Slope", "slope", TerrainBrush.Slope, "A slope between two points"),
                    Brush("Undo shaping", "unshape", TerrainBrush.Erase, "Brush the ground back to how it was downloaded"),
                ],
                [
                    Cover("Paint ground", "paint", true, CoverLayer.Ground, "Paint the ground's material"),
                    Cover("Plant trees", "tree", true, CoverLayer.Vegetation, "Paint trees and brush"),
                    Cover("Clear paint", "erase", false, CoverLayer.Ground, "Take painted ground or vegetation away"),
                ],
                [
                    M("Download map", "download", () => _tool == Tool.Tiles, () =>
                    {
                        // (On already: the map closed again.)
                        if (_tool == Tool.Tiles && !_selectMode && !_world3D)
                        {
                            SetVerb(Verb.Select);
                            SetWorld3D(true);
                            return;
                        }

                        if (_world3D)
                            SetWorld3D(false);
                        SetTool(Tool.Tiles);
                    }, "Download map tiles, on the 2D map; again closes the map"),
                ],
            ],
            // Route
            [
                [
                    Table("Speed limits", "speed", LinesPage.Speeds, "Each line's speed limits"),
                    Table("Mileposts", "milepost", LinesPage.Mileposts, "What each line's mileposts are measured from"),
                    Table("Locations", "pin", LinesPage.Locations, "Named places along the lines"),
                    Table("Industries", "industry", LinesPage.Industries, "Industries and their doors"),
                    Table("Yards", "yard", LinesPage.Yards, "Yards and their tracks"),
                    Table("Detectors", "detector", LinesPage.Detectors, "Defect detectors"),
                    Table("Signal table", "table", LinesPage.Signalling, "Signal a whole line, and see its signals"),
                    Table("Train symbols", "train", LinesPage.Symbols, "The trains that run"),
                    Table("Schedule", "clock", LinesPage.Schedule, "When they run"),
                ],
                [
                    T("Grade profile", "grade", () => _showProfile, on => _showProfile = on, "The grade profile along the track"),
                    T("Route map", "map", () => _map.Shown, on => _map.Shown = on, "The whole route's map"),
                    T("Statistics", "statistics", () => _showStats, on =>
                    {
                        _showStats = on;
                        if (on)
                            ShowBottom(BottomTab.Statistics);
                    }, "The route's statistics"),
                ],
            ],
        ];
    }

    /// Select and Move, before every subject's own.
    private WorkTool[] SelectTools => _selectTools ??=
    [
        new WorkTool("Select", "select", () => VerbOn(Verb.Select), () => SetVerb(Verb.Select), "Click anything in the view to select it", "Editor.Select"),
        new WorkTool("Move", "move", () => VerbOn(Verb.Move) || VerbOn(Verb.Rotate), () => SetVerb(Verb.Move),
            "Select, and drag the arrows to move it or the ring to turn it", "Editor.Move"),
    ];

    private WorkTool[]? _selectTools;

    /// The subject's mode that's on, if one is.
    private WorkTool? ModeOn(Workspace workspace)
    {
        foreach (var group in Tools[(int)workspace])
            foreach (var tool in group)
                if (tool.Mode && tool.On())
                    return tool;
        return null;
    }

    /// A subject picked: the mouse turned to the mode it was left in (Select, the first time); the route's tables put away with Route.
    private void PickWorkspace(Workspace workspace)
    {
        if (_workspace == workspace)
            return;
        // (EDITOR_V5 has every tool up at once: nothing to turn to.)
        if (_v5)
        {
            _workspace = workspace;
            return;
        }

        _lastMode[(int)_workspace] = ModeOn(_workspace) is { } was && _tool != Tool.Tiles ? was : null;
        if (_workspace == Workspace.Route)
            (_showLines, _showStats) = (false, false);
        _workspace = workspace;
        if (_lastMode[(int)workspace] is { } mode && (mode.Enabled?.Invoke() ?? true))
            mode.Pick();
        else if (!_selectMode)
            SetVerb(Verb.Select);
    }

    /// When the tool's changed from a key or a menu, the subject of the mode now on (if the one shown hasn't it).
    private void FollowTool()
    {
        var seen = (_tool, _selectMode, (int)_trackPage);
        if (seen == _toolSeen)
            return;
        _toolSeen = seen;
        if (_selectMode || ModeOn(_workspace) is not null)
            return;
        for (var w = 0; w < Tools.Length; w++)
            if (ModeOn((Workspace)w) is not null)
            {
                _workspace = (Workspace)w;
                return;
            }
    }

    // --- Where everything goes. ---

    private static float MenuHeight => S(Flat ? 28f : 29f);
    private static float PlatesHeight => S(29f);
    private static float KeysHeight => S(58f);
    private static float BarHeight => S(26f);

    /// The room round what's laid over the view, and between them; its fill, its edge and its corners.
    private static float Margin => S(12f);
    private static float CardGap => S(10f);
    private static Rgba CardFill => Surface.WithAlpha(0.96f);
    private static Rgba CardEdge => BevelLight;
    private static float CardRound => 0f;

    /// The bench's foot, this frame: past one row, the tool's settings come down over the panels and the view (which keeps its size, so
    /// picking a tool never makes the picture again).
    private float _benchFoot;

    /// What's laid over the view's top starts here.
    private float UnderTop => MathF.Max(_viewport.Min.Y, _benchFoot) + Margin;

    /// How wide the two sides are and how tall the bottom is, as last dragged (at a scale of 1).
    /// Whether a menu was up when the editor was last drawn.
    private bool _menuUp;

    private float _leftWidth = 250f, _rightWidth = 300f, _bottomHeight = 208f;

    /// The panels on screen this frame: none (as wide or as tall as nothing) where they're put away.
    private (float2 Min, float2 Max) _leftBox, _rightBox, _bottomBox;

    private const ImGuiWindowFlags DockFlags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoMove |
                                               ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoFocusOnAppearing |
                                               ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;

    /// Before the view's drawn: the panels' places, and the view's between them.
    private void LayOutV4(float2 size)
    {
        var top = MenuHeight + PlatesHeight + KeysHeight + LineHeight;
        var foot = size.Y - BarHeight;
        _benchFoot = MathF.Round(top + (_lineRows - 1) * LineStep);
        top = MathF.Round(top);
        var most = MathF.Max(size.X - S(320f), 0f) * 0.5f;
        var left = _showOutliner ? MathF.Round(MathF.Min(S(_leftWidth), most)) : 0f;
        var right = _showInspector ? MathF.Round(MathF.Min(S(_rightWidth), most)) : 0f;
        var bottom = _bottomShown ? MathF.Round(Math.Clamp(S(_bottomHeight), S(80f), MathF.Max(foot - top - S(140f), S(80f)))) : 0f;
        _leftBox = (new float2(0f, _benchFoot), new float2(left, foot));
        _rightBox = (new float2(size.X - right, _benchFoot), new float2(size.X, foot));
        _bottomBox = (new float2(left, foot - bottom), new float2(size.X - right, foot));
        var frame = new float2(MathF.Round(S(6f)));
        _viewport = (new float2(left, top) + frame, new float2(size.X - right, foot - bottom) - frame);
    }

    /// EDITOR_V4's look for everything in it, its windows too: square, its fields let in, ImGui's own text the size of the rest and
    /// scaled with it (else it's as big in a small window as on a big screen, and its buttons' names are cut off).
    private static void PushSoftStyle()
    {
        ImGui.PushFont(Regular, Flat ? S(16f) : S(13.5f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.TabRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new float2(S(8f), S(Flat ? 1.5f : 4f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, Flat ? new float2(S(7f), S(2f)) : ImGui.GetStyle().FramePadding);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Flat ? new float2(S(8f), S(4f)) : ImGui.GetStyle().ItemSpacing);
        ImGui.PushStyleColor(ImGuiCol.Button, Raised.Float4);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, RaisedHover.Float4);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Well.Float4);
        // (Seen through: a slider's figure is under its knob at some settings.)
        ImGui.PushStyleColor(ImGuiCol.SliderGrab, (Flat ? TextDim : Accent).WithAlpha(0.45f).Float4);
    }

    private static void PopSoftStyle()
    {
        ImGui.PopStyleColor(4);
        ImGui.PopStyleVar(10);
        ImGui.PopFont();
    }

    /// The frame, drawn after the view and what's written on it, under the tools' own windows.
    private void DrawFrameV4(ImDrawListPtr deck, float2 size)
    {
        FollowTool();
        // (The view's frame: let in, so it's under every panel's edge.)
        var (min, max) = _viewport;
        var frame = MathF.Round(S(6f));
        var (outer, foot) = (min - new float2(frame), max + new float2(frame));
        deck.AddRectFilled(outer, new float2(foot.X, min.Y), Well);
        deck.AddRectFilled(new float2(outer.X, max.Y), foot, Well);
        deck.AddRectFilled(new float2(outer.X, min.Y), new float2(min.X, max.Y), Well);
        deck.AddRectFilled(new float2(max.X, min.Y), new float2(foot.X, max.Y), Well);

        DrawMenusV4();
        DrawTop(size);
        DrawPlates(size);
        DrawBench(size);
        DrawHierarchy();
        DrawProperties();
        DrawBottom();
        DrawBar(size);
        DrawToast(deck);
    }

    /// A panel of the frame begun (always end it with ImGui.End): its fill, and its edge standing up round it.
    private static void BeginDock(string id, float2 min, float2 max, Rgba fill, float2 pad, ImGuiWindowFlags flags = ImGuiWindowFlags.None, bool band = false)
    {
        ImGui.SetNextWindowPos(min, ImGuiCond.Always);
        ImGui.SetNextWindowSize(max - min, ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(MathF.Round(pad.X), MathF.Round(pad.Y)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, new float2(1f, 1f));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, fill.Float4);
        PopOut.KeepNextIn();
        ImGui.Begin(id, DockFlags | flags);
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(3);
        // (A band across the top: its own shade, and a line of shade along its foot; no edges at its ends, where the next goes on from it.)
        if (band || Flat)
            ImGui.GetWindowDrawList().AddRectFilled(new float2(min.X, max.Y - MathF.Max(1f, MathF.Floor(Scale))), max, BevelDark);
        else
            Bevel(ImGui.GetWindowDrawList(), min, max, null, false);
    }

    /// The top's bands, each a shade lighter than the one over it: the menus, the subjects, the subject's tools. The settings of the
    /// tool that's on are the panels' own shade.
    private static Rgba MenuBand => Flat ? Chrome : Rgba.Lerp(Background, Well, 0.6f);
    private static Rgba PlatesBand => Surface.WithAlpha(1f);
    private static Rgba KeysBand => Rgba.Lerp(Surface.WithAlpha(1f), Raised, 0.55f);

    // --- The menus' row. ---

    /// How wide the menus came out, last frame.
    private float _menusWidth = 400f;

    private void DrawMenusV4()
    {
        var pad = new float2(S(10f), (MenuHeight - ImGui.GetFontSize()) * 0.5f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, pad);
        ImGui.PushStyleColor(ImGuiCol.MenuBarBg, MenuBand.Float4);
        BeginDock("##v4menus", new float2(0f, 0f), new float2(_menusWidth, MenuHeight), MenuBand, new float2(0f, 0f), ImGuiWindowFlags.MenuBar, band: true);
        if (ImGui.BeginMenuBar())
        {
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(20f), S(7f)));
            if (_v5)
                EditorNameV5();
            Menu("File", FileItems);
            Menu("Edit", EditMenuV4);
            Menu("View", ViewMenuV4);
            Menu("Window", WindowMenuV4);
            Menu("Developer", DeveloperItems);
            _menusWidth = MathF.Ceiling(ImGui.GetCursorScreenPos().X);
            ImGui.PopStyleVar();
            ImGui.EndMenuBar();
        }

        ImGui.PopStyleColor();
        ImGui.End();
        ImGui.PopStyleVar();

        void Menu(string name, Action items)
        {
            if (!ImGui.BeginMenu(name))
                return;
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(8f), S(4f)));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(7f)));
            items();
            ImGui.PopStyleVar(2);
            ImGui.EndMenu();
        }
    }

    /// Edit: undo, the selection; what's done to the track or the junction selected; the problems' checks and fixes.
    private void EditMenuV4()
    {
        EditItems();
        ImGui.Separator();
        if (ImGui.BeginMenu("Selected track"))
        {
            TrackActionItems();
            ImGui.EndMenu();
        }
    }

    /// View: the theme, what's drawn over the view, the 2D map, how fast the camera flies.
    private void ViewMenuV4()
    {
        if (ImGui.BeginMenu("Theme"))
        {
            foreach (var name in Theme.Names())
                if (ImGui.MenuItem(name, "", string.Equals(name, _v5 ? Settings.Current.EditorTheme : Settings.Current.Theme, StringComparison.OrdinalIgnoreCase)))
                    _themePicked = name;
            ImGui.EndMenu();
        }

        ImGui.Separator();
        ViewShowItems();
        ImGui.MenuItem("Problem markers", "", ref _problemMarkers);
        ImGui.Separator();
        // (The route map and the grade profile are the route's tools.)
        if (ImGui.MenuItem("Map (2D)", "", !_world3D))
            SetWorld3D(!_world3D);
        MapLayersMenu();
        ImGui.Separator();
        ViewWindowItems();
        if (!_world3D)
            return;
        ImGui.Separator();
        ImGui.TextColored(TextDim.Float4, "Fly speed");
        ImGui.SetNextItemWidth(S(220f));
        var speed = _fly.Speed;
        if (ImGui.SliderFloat("##v4flyspeed", ref speed, FlyCamera.MinSpeed, FlyCamera.MaxSpeed, Units.Speed(speed).Replace("%", "%%"), ImGuiSliderFlags.Logarithmic))
            _fly.SetSpeed(speed);
    }

    /// The theme picked from View: put on before the next frame's drawn (not with this one's colours still pushed), and kept.
    private string? _themePicked;

    private void PutThemeOn()
    {
        if (_themePicked is not { } name)
            return;
        _themePicked = null;
        if (_v5)
        {
            Settings.Current.EditorTheme = name;
            Theme.Use(name);
        }
        else
        {
            Settings.Current.Theme = name;
            Game.Instance.ApplyTheme();
        }

        Settings.Save();
    }

    private void WindowMenuV4()
    {
        ImGui.MenuItem("Hierarchy", Bindings.Shortcut("Editor.Hierarchy"), ref _showOutliner);
        ImGui.MenuItem("Properties", "", ref _showInspector);
        if (ImGui.MenuItem("Problems", Bindings.Shortcut("Editor.Problems"), _bottomShown && _bottomTab == BottomTab.Problems))
            ToggleBottom(BottomTab.Problems);
        if (ImGui.MenuItem("Console", "", _bottomShown && _bottomTab == BottomTab.Console))
            ToggleBottom(BottomTab.Console);
        ImGui.Separator();
        if (ImGui.MenuItem("Reset layout"))
        {
            (_showOutliner, _showInspector, _bottomShown) = (true, true, true);
            (_leftWidth, _rightWidth, _bottomHeight) = _v5 ? SizesV5 : (250f, 300f, 208f);
        }
    }

    /// The rest of the menus' row: the route's name; undo, redo and the search at its right end.
    private void DrawTop(float2 size)
    {
        BeginDock("##v4top", new float2(_menusWidth, 0f), new float2(size.X, MenuHeight), MenuBand, default, band: true);
        var list = ImGui.GetWindowDrawList();
        var route = _routeName ??= TileFiles.RouteName(TileFiles.Route);
        var font = HeadSize(16f);
        var name = Canvas.TextSize(PlateFont, font, route);
        var well = new float2(S(240f), S(Flat ? 20f : 22f));
        var wellAt = new float2(size.X - S(14f) - well.X, MathF.Round((MenuHeight - well.Y) * 0.5f));
        var button = new float2(S(Flat ? 24f : 28f), S(Flat ? 21f : 23f));
        var at = new float2(wellAt.X - S(16f) - button.X, MathF.Round((MenuHeight - button.Y) * 0.5f));
        if (PictureButton("##v4redo", "redo", at, button, Keyed("Redo", "Edit.Redo"), CanRedo))
            Redo();
        at.X -= button.X + S(8f);
        if (PictureButton("##v4undo", "undo", at, button, Keyed("Undo", "Edit.Undo"), CanUndo))
            Undo();
        list.PushClipRect(new float2(_menusWidth, 0f), new float2(at.X - S(8f), MenuHeight), true);
        Canvas.Text(list, PlateFont, font, new float2(MathF.Max(MathF.Round((size.X - name.X) * 0.5f), _menusWidth + S(14f)), MathF.Round((MenuHeight - name.Y) * 0.5f)), TextDim, route);
        list.PopClipRect();
        DrawSearchBox(wellAt, well);
        ImGui.End();
        DrawSearchFound(new float2(wellAt.X, wellAt.Y + well.Y + S(2f)), well.X);
    }

    // --- The bench. ---

    /// The subjects, a plate each; the one that's up in the accent.
    private void DrawPlates(float2 size)
    {
        var (top, foot) = (MenuHeight, MenuHeight + PlatesHeight);
        BeginDock("##v4plates", new float2(0f, top), new float2(size.X, foot), PlatesBand, default, band: true);
        var list = ImGui.GetWindowDrawList();
        var (x, height, font) = (S(10f), S(25f), HeadSize(15.5f));
        for (var w = 0; w < WorkspaceNames.Length; w++)
        {
            var width = MathF.Round(Canvas.TextSize(PlateFont, font, WorkspaceNames[w]).X + S(26f));
            var (at, box) = (new float2(x, foot - height), new float2(width, height));
            ImGui.SetCursorScreenPos(at);
            if (ImGui.InvisibleButton($"##v4subject{w}", box))
                PickWorkspace((Workspace)w);
            var on = (int)_workspace == w;
            var lit = Lit($"subject{w}", !on && ImGui.IsItemHovered());
            list.AddRectFilled(at, at + box, on ? Accent : Rgba.Lerp(Raised, RaisedHover, lit));
            var line = MathF.Max(1f, S(1f));
            list.AddRectFilled(at, new float2(at.X + width, at.Y + line), on ? Rgba.Lerp(Accent, Rgba.White, 0.35f) : BevelLight);
            Centred(list, PlateFont, font, at, box, on ? OnAccent : Rgba.Lerp(TextDim, Text, lit), WorkspaceNames[w]);
            x += width + S(3f);
        }

        ImGui.End();
    }

    /// The subject's tools, a key each, and the settings of the one that's on.
    private void DrawBench(float2 size)
    {
        var top = MenuHeight + PlatesHeight;
        BeginDock("##v4bench", new float2(0f, top), new float2(size.X, _benchFoot), Surface, default, band: true);
        ImGui.GetWindowDrawList().AddRectFilled(new float2(0f, top), new float2(size.X, top + KeysHeight), KeysBand);
        var groups = Tools[(int)_workspace];

        // (All of them on the one row: narrower keys and smaller names where the window's too narrow for them.)
        var (gap, split) = (S(3f), S(10f));
        float WidthOf(WorkTool tool) => MathF.Max(S(52f), Canvas.TextSize(Regular, S(11.5f), tool.Name).X + S(12f));
        var full = SelectTools.Sum(t => WidthOf(t) + gap) + groups.Sum(g => g.Sum(t => WidthOf(t) + gap) + split);
        var fit = MathF.Min(1f, (size.X - S(20f)) / full);
        var at = new float2(S(10f), top + S(5f));
        foreach (var tool in SelectTools)
            Key(tool);
        foreach (var group in groups)
        {
            at.X += split * fit;
            foreach (var tool in group)
                Key(tool);
        }

        DrawSettingsLine(size, top + KeysHeight);
        ImGui.End();

        void Key(WorkTool tool)
        {
            var width = MathF.Floor(WidthOf(tool) * fit);
            if (ToolKey(tool, new float2(MathF.Round(at.X), at.Y), new float2(width, S(48f)), fit))
                tool.Pick();
            at.X += width + gap * fit;
        }
    }

    /// A tool's key: its picture over its name, and a lamp in its corner, lit while it's on; the key let in then.
    private bool ToolKey(WorkTool tool, float2 at, float2 size, float fit)
    {
        var (on, enabled, id) = (tool.On(), tool.Enabled?.Invoke() ?? true, $"##v4key{tool.Name}");
        ImGui.SetCursorScreenPos(at);
        ImGui.BeginDisabled(!enabled);
        var clicked = ImGui.InvisibleButton(id, size);
        ImGui.EndDisabled();
        var held = enabled && ImGui.IsItemActive();
        var lit = Lit(id, enabled && !on && ImGui.IsItemHovered());
        var list = ImGui.GetWindowDrawList();
        var alpha = enabled ? 1f : 0.4f;
        Bevel(list, at, at + size, on ? Style.Field : Rgba.Lerp(Raised, RaisedHover, lit), on || held);
        var press = held ? new float2(0f, S(1f)) : new float2(0f, 0f);
        var picture = S(19f) * MathF.Max(fit, 0.8f);
        DrawGlyph(list, tool.Picture, new float2(MathF.Round(at.X + (size.X - picture) * 0.5f), MathF.Round(at.Y + S(8f))) + press, picture, Text, Accent, alpha);
        Centred(list, Regular, S(11.5f) * fit, at + new float2(0f, S(29f)) + press, new float2(size.X, S(15f)), (on ? Accent : Text).Fade(alpha), tool.Name);
        var lamp = new float2(at.X + size.X - S(10f), at.Y + S(4f));
        list.AddRectFilled(lamp, lamp + new float2(S(6f), S(3f)), on ? Approach : BevelDark.Fade(alpha));
        Tip(Keyed(tool.Tip, tool.Bind));
        return clicked && enabled;
    }

    // --- The status bar, and the latest message. ---

    /// Where the pointer is and what's there on the left; frames a second on the right.
    private void DrawBar(float2 size)
    {
        var top = size.Y - BarHeight;
        BeginDock("##v4bar", new float2(0f, top), size, Chrome, default);
        var list = ImGui.GetWindowDrawList();
        var font = S(12f);
        var y = MathF.Round(top + (BarHeight - Canvas.TextSize(Mono, font, "0").Y) * 0.5f);
        var frames = string.Create(CultureInfo.InvariantCulture, $"{ImGui.GetIO().Framerate:0} fps");
        var right = size.X - S(14f) - Canvas.TextSize(Mono, font, frames).X;
        Canvas.Text(list, Mono, font, new float2(right, y), TextDim, frames);
        ImGui.SetCursorScreenPos(new float2(right - S(6f), top));
        ImGui.InvisibleButton("##v4frames", new float2(size.X - right + S(6f), BarHeight));
        Tip(string.Create(CultureInfo.InvariantCulture, $"CPU {Game.Instance.CpuMs:0.0} ms, GPU {Game.Instance.GpuMs:0.0} ms"));
        list.PushClipRect(new float2(0f, top), new float2(right - S(14f), size.Y), true);
        var (place, rest) = StatusLeft();
        var x = S(14f);
        foreach (var part in place.Concat(rest))
        {
            Canvas.Text(list, Mono, font, new float2(x, y), TextDim, part.Replace(": ", " "));
            x += Canvas.TextSize(Mono, font, part.Replace(": ", " ")).X + S(22f);
        }

        list.PopClipRect();
        ImGui.End();
    }

    /// The editor's latest message, on the view under the compass, for as long as it's new; faded out at its end.
    private void DrawToast(ImDrawListPtr deck)
    {
        if (StatusMessage is not { } message)
            return;
        var left = (float)(StatusMessageSeconds - (DateTime.Now - message.At).TotalSeconds);
        var alpha = Tween.ReduceMotion ? 1f : Math.Clamp(left * 2f, 0f, 1f);
        var colour = message.Level switch { Log.Level.Warn => Approach, Log.Level.Error => Stop, _ => Text };
        var text = message.Count > 1 ? string.Create(CultureInfo.InvariantCulture, $"{message.Text}  (x{message.Count})") : message.Text;
        var font = WordSize(13f);
        var (min, max) = _viewport;
        var words = Canvas.TextSize(Regular, font, text);
        var box = new float2(MathF.Round(words.X + S(28f)), S(32f));
        var at = new float2(MathF.Round((min.X + max.X - box.X) * 0.5f), MathF.Round(UnderTop + (_showCompass ? S(52f) : 0f)));
        deck.PushClipRect(min, max, true);
        Bevel(deck, at, at + box, Surface.WithAlpha(1f), false, alpha);
        Centred(deck, Regular, font, at, box, colour.Fade(alpha), text);
        deck.PopClipRect();
    }

    // --- The buttons. ---

    /// A heading's size, for the face it's in (Style.HeadingScale).
    private static float HeadSize(float size) => S(size) * HeadingScale;

    /// A picture that's a button, with nothing round it till the pointer's on it.
    private bool PictureButton(string id, string picture, float2 at, float2 size, string tip, bool enabled = true)
    {
        ImGui.SetCursorScreenPos(at);
        ImGui.BeginDisabled(!enabled);
        var clicked = ImGui.InvisibleButton(id, size);
        ImGui.EndDisabled();
        var held = enabled && ImGui.IsItemActive();
        var lit = Lit(id, enabled && ImGui.IsItemHovered());
        var list = ImGui.GetWindowDrawList();
        if (lit > 0f)
            Bevel(list, at, at + size, Raised, held, lit);
        var side = Flat ? size.Y - S(6f) : MathF.Min(size.Y - S(10f), S(18f));
        DrawGlyph(list, picture, at + (size - new float2(side, side)) * 0.5f, side, enabled ? Rgba.Lerp(TextDim, Text, lit) : TextFaint, Accent, enabled ? 1f : 0.7f);
        Tip(tip);
        return clicked && enabled;
    }

    /// A key at a place: its name on it, let in with its name in the accent while it's on.
    private bool KeyAt(string id, string name, float2 at, float2 size, bool on, bool enabled = true, string? tip = null)
    {
        ImGui.SetCursorScreenPos(at);
        ImGui.BeginDisabled(!enabled);
        var clicked = ImGui.InvisibleButton(id, size);
        ImGui.EndDisabled();
        var held = enabled && ImGui.IsItemActive();
        var lit = Lit(id, enabled && !on && ImGui.IsItemHovered());
        var list = ImGui.GetWindowDrawList();
        var alpha = ImGui.GetStyle().Alpha;
        Bevel(list, at, at + size, on ? Flat ? Style.Selection : Well : Rgba.Lerp(Flat ? Well : Raised, RaisedHover, lit), on || held, alpha);
        list.PushClipRect(at, at + size, true);
        Centred(list, Regular, WordSize(13f), at, size, (!enabled ? TextFaint : Flat ? Rgba.Lerp(TextDim, Text, on ? 1f : lit) : on ? Accent : Text).Fade(alpha), name);
        list.PopClipRect();
        if (tip is not null)
            Tip(tip);
        return clicked && enabled;
    }

    /// A button, as this editor draws them.
    private static bool Press(string label) => Press(label, new float2(0f, 0f));

    private static bool Press(string label, float2 size) => Flat ? ActionButton(label, size) : Keys ? KeyButton(label, false, size) : ImGui.Button(label, size);

    /// A table's header: EDITOR_V4's in the accent on the bars' colour.
    private static void HeadersRow()
    {
        if (Keys)
        {
            ImGui.PushStyleColor(ImGuiCol.TableHeaderBg, Chrome.Float4);
            ImGui.PushStyleColor(ImGuiCol.Text, (Flat ? TextDim : Accent).Float4);
        }

        ImGui.TableHeadersRow();
        if (Keys)
            ImGui.PopStyleColor(2);
    }

    /// Words in the middle of a box.
    private static void Centred(ImDrawListPtr list, ImFontPtr font, float size, float2 at, float2 box, Rgba colour, string text)
    {
        var words = Canvas.TextSize(font, size, text);
        Canvas.Text(list, font, size, new float2(MathF.Round(at.X + (box.X - words.X) * 0.5f), MathF.Round(at.Y + (box.Y - words.Y) * 0.5f)), colour, text);
    }

    /// How lit something is under the pointer, eased towards 1 while it's hovered and back to 0 after (about a tenth of a second).
    private float Lit(string id, bool hovered)
    {
        _lit.TryGetValue(id, out var now);
        var step = Tween.ReduceMotion ? 1f : Math.Clamp(ImGui.GetIO().DeltaTime, 0f, 0.1f) * 9f;
        now = hovered ? MathF.Min(1f, now + step) : MathF.Max(0f, now - step);
        _lit[id] = now;
        return now;
    }

    private static void Tip(string tip)
    {
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled | ImGuiHoveredFlags.DelayNormal))
            ImGui.SetTooltip(tip);
    }

    /// A tip with the key that does the same after it, where there's one.
    private static string Keyed(string tip, string? bind) => bind is not null && Bindings.Shortcut(bind) is { Length: > 0 } key ? $"{tip} ({key})" : tip;
}
