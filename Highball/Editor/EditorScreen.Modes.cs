using Brutal.ImGuiApi;
using Highball.Input;
using Highball.World;
using RailWerkz.UI;
using static Highball.World.TrackNetwork;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// What the mouse does in the view, as the toolbar chooses it: a verb (Select, Move, Rotate, Lay track, ...) rather than a subject.
/// Each verb is one of the tools on one of its pages (the tools' own code does the work, as before); Select, Move and Rotate pick
/// anything in the view, whichever tool it belongs to, and edit it with that tool's own handles. Esc backs out one step at a time:
/// what's half made, then the selection, then back to Select; only with nothing left does it ask to leave the editor.
public sealed partial class EditorScreen
{
    private enum Verb { Select, Move, Rotate, LayTrack, Junction, MoveNode, Measure, Signal, Joint, Road, Crossing, Place, Flatten, Smooth, Paint }

    /// The toolbar's verbs, in their groups: each its verb, its name, its bind (if it has one) and what it does.
    private static readonly (Verb Verb, string Name, string? Bind, string Tip)[][] VerbGroups =
    [
        [
            (Verb.Select, "Select", "Editor.Select", "Click anything in the view to select it"),
            (Verb.Move, "Move", "Editor.Move", "Select, and drag the selected object's arrows"),
            (Verb.Rotate, "Rotate", "Editor.Rotate", "Select, and drag the selected object's ring round"),
        ],
        [
            (Verb.LayTrack, "Lay track", "Editor.LayTrack", "Click to lay track part by part; Enter or Esc ends the line"),
            (Verb.Junction, "Junction", "Editor.Junction", "Place a turnout, wye, crossover, diamond or connection"),
            (Verb.MoveNode, "Move node", "Editor.MoveNode", "Drag a track node; Page Up / Down set its height"),
            (Verb.Measure, "Measure", "Editor.Measure", "Click points to measure length, grade and radius"),
        ],
        [
            (Verb.Signal, "Signal", null, "Place signals at circuit joints"),
            (Verb.Joint, "Joint", null, "Place or slide track circuit joints"),
        ],
        [
            (Verb.Road, "Road", "Editor.Road", "Click points to lay a road; Enter lays it"),
            (Verb.Crossing, "Crossing", null, "Place a grade crossing"),
            (Verb.Place, "Place", null, "Place the asset picked in Project (or drag one into the view)"),
        ],
        [
            (Verb.Flatten, "Flatten", null, "Flatten the ground (Alt+click samples a height)"),
            (Verb.Smooth, "Smooth", null, "Smooth the ground"),
            (Verb.Paint, "Paint", null, "Paint ground cover or vegetation"),
        ],
    ];

    /// Whether the toolbar's on Select, Move or Rotate (the tool then being whichever owns what's selected, editing), and which.
    private bool _selectMode = true;
    private Verb _selectVerb = Verb.Select;

    /// Set where something's selected from outside the view (the Hierarchy, the Problems, the right-click menu): once the selection's
    /// seen, Select turns to the tool that edits it.
    private bool _editSelectedNext;

    /// The last object tool placed with, for Place.
    private Tool _placeTool = Tool.Buildings;

    /// Whether a verb is what the mouse does now.
    private bool VerbOn(Verb verb) => verb switch
    {
        Verb.Select or Verb.Move or Verb.Rotate => _selectMode && _selectVerb == verb,
        _ when _selectMode => false,
        Verb.LayTrack => _tool == Tool.Track && _trackPage == TrackPage.Lay,
        Verb.Junction => _tool == Tool.Track && _trackPage == TrackPage.Junctions,
        Verb.MoveNode => _tool == Tool.Track && _trackPage == TrackPage.Edit && !_editSplit,
        Verb.Measure => _tool == Tool.Measure,
        Verb.Signal => _tool == Tool.Signalling && _signallingPlace && _signalPage == SignalPage.Signals && !_placeBridges && !_placeHouses,
        Verb.Joint => _tool == Tool.Signalling && _signallingPlace && _signalPage == SignalPage.Circuits,
        Verb.Road => _tool == Tool.Roads && _roadsPage == RoadsPage.Roads && _roadLay,
        Verb.Crossing => _tool == Tool.Roads && _roadsPage == RoadsPage.Crossings && _roadsPlace,
        Verb.Place => ObjectTool && _objectsPlace && !(_tool == Tool.Lineside && _linesideMode != LinesideMode.Single),
        Verb.Flatten => _tool == Tool.Terrain && _terrainBrush == TerrainBrush.Flatten,
        Verb.Smooth => _tool == Tool.Terrain && _terrainBrush == TerrainBrush.Smooth,
        Verb.Paint => _tool == Tool.Cover,
        _ => false,
    };

    /// The mouse set to a verb: its tool on its page. Select, Move and Rotate keep the selection, editing it with its own tool.
    private void SetVerb(Verb verb)
    {
        switch (verb)
        {
            case Verb.Select or Verb.Move or Verb.Rotate:
                (_selectMode, _selectVerb) = (true, verb);
                _objectGizmo = verb == Verb.Rotate ? ObjectGizmo.Rotate : ObjectGizmo.Move;
                EditSelected();
                return;
            case Verb.LayTrack:
                SetTool(Tool.Track);
                _trackPage = _trackObject = TrackPage.Lay;
                if (_trackMode is TrackMode.Parallel or TrackMode.Join)
                    _trackMode = TrackMode.Straight;
                break;
            case Verb.Junction:
                SetTool(Tool.Track);
                _trackPage = _trackObject = TrackPage.Junctions;
                break;
            case Verb.MoveNode:
                SetTool(Tool.Track);
                (_trackPage, _editSplit) = (TrackPage.Edit, false);
                break;
            case Verb.Measure:
                SetTool(Tool.Measure);
                break;
            case Verb.Signal or Verb.Joint:
                SetTool(Tool.Signalling);
                (_signallingPlace, _signalPage, _placeBridges, _placeHouses) = (true, verb == Verb.Signal ? SignalPage.Signals : SignalPage.Circuits, false, false);
                break;
            case Verb.Road:
                SetTool(Tool.Roads);
                SetRoadsPage(RoadsPage.Roads);
                if (!_roadLay)
                    (_roadLay, _roadMode) = (true, RoadMode.Straight);
                if (_roadMode == RoadMode.Join)
                    _roadMode = RoadMode.Straight;
                break;
            case Verb.Crossing:
                SetTool(Tool.Roads);
                SetRoadsPage(RoadsPage.Crossings);
                _roadsPlace = true;
                break;
            case Verb.Place:
                SetTool(_placeTool);
                _objectsPlace = true;
                if (_tool == Tool.Lineside)
                    _linesideMode = LinesideMode.Single;
                break;
            case Verb.Flatten or Verb.Smooth:
                SetTool(Tool.Terrain);
                _terrainBrush = verb == Verb.Flatten ? TerrainBrush.Flatten : TerrainBrush.Smooth;
                break;
            case Verb.Paint:
                SetTool(Tool.Cover);
                _coverPaint = true;
                break;
        }
    }

    /// The name of what the mouse does now, where the toolbar has no button lit for it (a mode reached from a menu); null where it has.
    private string? ModeName()
    {
        foreach (var group in VerbGroups)
            foreach (var (verb, _, _, _) in group)
                if (VerbOn(verb))
                    return null;
        return _tool switch
        {
            Tool.Track when _trackPage == TrackPage.Edit => "Split track",
            Tool.Track => _trackMode switch { TrackMode.Parallel => "Parallel track", TrackMode.Join => "Join ends", _ => "Lay track" },
            Tool.Signalling when !_signallingPlace => "Edit signalling",
            Tool.Signalling => "Signal bridge",
            Tool.Roads when _roadsPage == RoadsPage.Surfaces => _surfaceLay ? "Surface" : "Edit surfaces",
            Tool.Roads when _roadsPage == RoadsPage.Crossings => "Edit crossings",
            Tool.Roads => _roadLay ? "Join roads" : "Edit roads",
            Tool.Structures => _structuresPage switch { StructuresPage.Bridges => "Bridges", StructuresPage.Outlines => "Bridge outline", StructuresPage.Spans => "Bridge span", StructuresPage.Walls => "Retaining wall", _ => "Tunnels" },
            Tool.Lineside => _linesideMode switch { LinesideMode.Fence => "Row of poles", LinesideMode.Wire => "Wires", _ => "Edit lights & utility" },
            Tool.Signage or Tool.Buildings => "Edit objects",
            Tool.Terrain => _terrainBrush switch { TerrainBrush.Slope => "Slope", TerrainBrush.Erase => "Erase terrain edits", _ => "Terrain" },
            Tool.Tiles => "Map tiles",
            Tool.Board => "Dispatching",
            Tool.Derail => _derailPlace ? "Derail" : "Edit derails",
            Tool.WorkSign => _workSignPlace ? "Men at work sign" : "Edit men at work signs",
            Tool.Fence => _gateLay ? "Gate" : "Fence",
            _ => null,
        };
    }

    // --- Select: anything in the view. ---

    /// The tool that edits what's selected, on its editing page; Look with nothing selected.
    private void EditSelected()
    {
        _tool = Selected.Kind switch
        {
            SelKind.Node or SelKind.Run or SelKind.Junction => Tool.Track,
            SelKind.Signal or SelKind.Joint or SelKind.Circuit => Tool.Signalling,
            SelKind.Road or SelKind.Area => Tool.Roads,
            SelKind.Object when _selectedObject is { } o => OwnerOf(o),
            _ when _tool == Tool.Structures && (_bridgePicked is not null || _roadBridgePicked is not null || _tunnelPicked is not null || _spanPicked is not null || _wallPicked is not null || _outlinePicked is not null) => Tool.Structures,
            _ when _tool == Tool.Fence && _fencePicked is not null => Tool.Fence,
            _ => Tool.Look,
        };
        EditPage();
    }

    /// The tool that edits an object.
    private static Tool OwnerOf(RouteObject o) => o.Kind switch
    {
        ObjectKind.Sign => Tool.Signage,
        ObjectKind.Structure => Tool.Buildings,
        ObjectKind.SignalBridge or ObjectKind.SignalHouse => Tool.Signalling,
        ObjectKind.Crossing => Tool.Roads,
        ObjectKind.Bridge or ObjectKind.Tunnel => Tool.Structures,
        ObjectKind.Derail => Tool.Derail,
        ObjectKind.WorkSign => Tool.WorkSign,
        _ => Tool.Lineside,
    };

    /// The tool that's on turned to its editing page (what it selects then edited with its own handles).
    private void EditPage()
    {
        switch (_tool)
        {
            case Tool.Track:
                (_trackPage, _editSplit) = (TrackPage.Edit, false);
                break;
            case Tool.Signalling:
                _signallingPlace = false;
                break;
            case Tool.Derail:
                _derailPlace = false;
                break;
            case Tool.WorkSign:
                _workSignPlace = false;
                break;
            case Tool.Roads when _selectedArea is not null:
                SetRoadsPage(RoadsPage.Surfaces);
                _surfaceLay = false;
                break;
            case Tool.Roads when _selectedObject is { Kind: ObjectKind.Crossing }:
                SetRoadsPage(RoadsPage.Crossings);
                _roadsPlace = false;
                break;
            case Tool.Roads:
                SetRoadsPage(RoadsPage.Roads);
                _roadLay = false;
                break;
            case Tool.Structures when _selectedObject is { } span && TrackNetwork.IsSpan(span):
                SetStructuresPage(StructuresPage.Spans);
                ClearSelection();
                _spanPicked = (span.Id, span.Tile, BridgePart.First);
                break;
            case Tool.Structures when _selectedObject is { Kind: ObjectKind.Tunnel }:
                SetStructuresPage(StructuresPage.Tunnels);
                break;
            case Tool.Signage or Tool.Lineside or Tool.Buildings:
                _objectsPlace = false;
                if (_tool == Tool.Lineside)
                    _linesideMode = LinesideMode.Single;
                break;
        }
    }

    /// Whether a tool's in the middle of a drag (a handle taken): then a click isn't Select's.
    private bool ToolDragging => _gizmoHandle != GizmoHandle.None || _sliding || _jointSliding || _areaCorner >= 0 || _dragAxis != Axis.None ||
                                 _roadDragAxis != Axis.None || _bridgeDragAt is not null || _bridgeMaking is not null || _roadBridgeDragTo is not null ||
                                 _tunnelDrag is not null || _tunnelMaking is not null || _crossingDrag is not null || _profileDrag is not null;

    /// Once a frame in 3D, after the tools: with Select, Move or Rotate, a click on something another tool edits selects it and turns
    /// to that tool's editing (the tool that's on had the click first, for its own handles and things).
    private void SelectModeInput(bool over)
    {
        if (!_selectMode || !over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) || ToolDragging || _structureClicked)
            return;
        var hit = HitAt(ImGui.GetIO().MousePos);
        if (hit.Thing is null or RoadSegment or RoadArea && SelectLaid(ImGui.GetIO().MousePos))
            return;
        if (hit.Thing is null)
        {
            if (_tool == Tool.Look)
                ClearSelection();
            return;
        }

        var owner = hit.Thing switch
        {
            TrackSignal => Tool.Signalling,
            RouteObject o => OwnerOf(o),
            RoadSegment or RoadArea => Tool.Roads,
            _ => Tool.Track,
        };
        if (owner == _tool && !(owner == Tool.Roads && (hit.Thing is RoadArea) != (_roadsPage == RoadsPage.Surfaces)))
            return;
        SelectHit(hit);
        _tool = owner;
        EditPage();
    }

    /// A retaining wall, a bridge laid by outline off its tracks, or a fence under the pointer picked, turning to its page or tool. Whether there was one.
    private bool SelectLaid(float2 mouse)
    {
        if (_world.Terrain is not { } terrain)
            return false;
        var (origin, size) = (_viewport.Min, _viewport.Max - _viewport.Min);
        var (deck, wall) = (OutlineUnderPointer(mouse, terrain.Source, origin, size), WallUnderPointer(mouse, terrain.Source, origin, size)?.Id);
        if (deck is null && wall is null)
        {
            if (FenceUnderPointer(mouse, terrain.Source, origin, size) is not var (fence, stretch, _))
                return false;
            ClearSelection();
            (_tool, _fencePicked, _fencePoint, _fenceDragTo, _gatePicked) = (Tool.Fence, fence.Id, null, null, fence.Look.GateAt(stretch)?.Number);
            return true;
        }

        ClearSelection();
        _tool = Tool.Structures;
        SetStructuresPage(deck is not null ? StructuresPage.Outlines : StructuresPage.Walls);
        ClearWall();
        ClearOutline();
        (_outlinePicked, _wallPicked) = (deck, deck is null ? wall : null);
        return true;
    }

    // --- Esc. ---

    /// Esc: what's half made let go (or a line being laid ended), else the selection, else back to Select. Whether it did anything (if
    /// not, it's the exit question's).
    private bool EscapeBacksOut()
    {
        // (A line being laid ended: laid as far as it's drawn, or with nothing drawn, its start let go.)
        if (Laying)
        {
            ClearJoin();
            if (_laying.Count > 0 && _world.Terrain is { } terrain)
                FinishLine(terrain.Source);
            else
                ClearLine();
            if (_trackMode == TrackMode.Join)
                _trackMode = _modeBeforeJoin;
            return true;
        }

        // (These the tools' own Esc handles, this frame.)
        if (_connectionFrom is not null || _toTrackSpot is not null || _toTrackEnd is not null || _linePick != LinePick.None)
            return true;
        if (_joinEnds.Count > 0 || _simplify.Count > 0)
        {
            ClearJoin();
            return true;
        }

        if (_parallelStart is not null || _roadStart is not null || _surfaceCorners.Count > 0 || _bridgeStart is not null || _fenceStart is not null ||
            _wireFrom is not null || _measured.Count > 0 || _bridgeMaking is not null || _tunnelMaking is not null || _spanStart is not null || _wallPoints.Count > 0 || _outlineCorners.Count > 0 || _fencePoints.Count > 0)
        {
            _parallelStart = null;
            ClearRoad();
            _roadParts.Clear();
            _surfaceCorners.Clear();
            _wallPoints.Clear();
            _outlineCorners.Clear();
            _fencePoints.Clear();
            (_bridgeStart, _fenceStart, _wireFrom, _bridgeMaking, _tunnelMaking, _spanStart) = (null, null, null, null, null, null);
            _measured.Clear();
            return true;
        }

        if (Selected.Kind != SelKind.None || _bridgePicked is not null || _roadBridgePicked is not null || _tunnelPicked is not null || _spanPicked is not null ||
            _wallPicked is not null || _outlinePicked is not null || _fencePicked is not null)
        {
            ClearSelection();
            (_bridgePicked, _roadBridgePicked, _spanPicked) = (null, null, null);
            ClearWall();
            ClearOutline();
            ClearTunnel();
            _fencePicked = null;
            return true;
        }

        if (!_selectMode || _tool != Tool.Look || _selectVerb != Verb.Select)
        {
            SetVerb(Verb.Select);
            return true;
        }

        return false;
    }

    // --- Keys. ---

    /// The editor's own keys for the verbs, Focus and the selection's menu.
    private void VerbKeys()
    {
        if (_confirm.Open)
            return;
        foreach (var group in VerbGroups)
            foreach (var (verb, _, bind, _) in group)
                if (bind is not null && Bindings.Pressed(bind))
                    SetVerb(verb);
        if (Bindings.Pressed("Editor.Focus"))
            FocusSelection();
        if (Bindings.Pressed("Editor.SelectionMenu"))
            OpenSelectionMenu();
        if (Bindings.Pressed("Editor.NextColour"))
            _colourBy = (TrackColouring)(((int)_colourBy + 1) % Enum.GetValues<TrackColouring>().Length);
    }

    /// Where what's selected is (the route's metres), if anything is.
    private (double X, double Z)? SelectionAt()
    {
        switch (Selected.Kind)
        {
            case SelKind.Node when _selected is { } node: return (node.X, node.Z);
            case SelKind.Run when _selectedRun is { Count: > 0 } run: return run[run.Count / 2].Part.At(0.5);
            case SelKind.Junction when _selectedJunction is { } junction: return _world.Track.WhereIs(junction);
            case SelKind.Joint when SelectedJoint is { } joint: return (joint.X, joint.Z);
            case SelKind.Circuit when _selectedCircuit is { } circuit: return circuit.Part.At(0.5);
            case SelKind.Signal when _selectedSignal is { } signal && _world.Track.Nodes.TryGetValue(signal.Joint, out var at): return (at.X, at.Z);
            case SelKind.Object when _selectedObject is { } o: return (o.X, o.Z);
            case SelKind.Road when _selectedRoad is { } road: return road.Part.At(0.5);
            case SelKind.Area when _selectedArea is { Corners.Length: > 0 } area:
                return (area.Corners.Average(c => c.X), area.Corners.Average(c => c.Z));
            default: return null;
        }
    }

    /// The selected node raised or lowered a step (held there), or let go back to the height it'd be laid at; one change.
    private void NudgeSelectedNode(int way)
    {
        if (_selected is not { } node || _world.Terrain is not { } terrain || !Holds(SelKind.Node))
            return;
        double height;
        if (way == 0)
        {
            var (x, z) = terrain.Source.FromRoute((node.X, node.Z));
            height = _world.Track.TrackHeightNear((node.X, node.Z), node) ?? terrain.Source.GroundAt(x, z);
        }
        else
            height = node.Y + way * Nudge;
        BeginChange();
        _world.Track.HoldNode(node, way != 0, height);
        EndChange();
    }

    /// The view taken to what's selected.
    private void FocusSelection()
    {
        if (SelectionAt() is { } at)
            GoTo(at);
    }

    /// The right-click menu opened for what's selected (Shift+F10), at the pointer.
    private void OpenSelectionMenu()
    {
        if (Selected.Kind == SelKind.None)
            return;
        _contextHit = new Hit(Selected.Kind, FieldOf(Selected.Kind), Selected.Name);
        ImGui.OpenPopup(ContextMenuId);
    }
}
