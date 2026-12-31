using Brutal.ImGuiApi;
using Highball.Input;
using Highball.World;
using Part = Highball.World.TrackPart;

namespace Highball.Editor;

/// The editor's hold on the route's track (World.TrackNetwork): opened with the editor, and changed a step at a time, each step kept
/// to undo and redo: a change to the track, a line being laid thrown away, or a brush stroke (painting the ground or shaping it).
public sealed partial class EditorScreen
{
    /// A step to undo or redo: a change to the track, a line being laid that was thrown away (where it started, its parts, and the
    /// nodes it started and finished at), or a brush stroke.
    private sealed record EditStep(TrackChange? Change, ((double X, double Z) Start, List<Part> Parts, TrackNode? From, List<TrackNode?> To)? Discarded,
        BrushStroke? Stroke = null, RoadChange? Roads = null, (List<BoardPage> Before, List<BoardPage> After)? Board = null,
        (Dictionary<string, SubdivisionInfo> Before, Dictionary<string, SubdivisionInfo> After)? Subdivisions = null,
        (LineData Before, LineData After)? Lines = null, WallChange? Walls = null, OutlineChange? Outlines = null, FenceChange? Fences = null);

    private const int UndoSteps = 200;
    private readonly List<EditStep> _undo = [], _redo = [];

    private bool CanUndo => Laying || _undo.Count > 0;
    private bool CanRedo => !Laying && _redo.Count > 0;

    /// A change begun, to the track and the roads together.
    private void BeginChange()
    {
        _world.Track.Begin();
        _world.Roads.Begin();
        _world.Walls.Begin();
        _world.Outlines.Begin();
        _world.Fences.Begin();
    }

    /// The change made finished (its tiles saved) and kept to undo as one step, the track's and the roads' together (the roads it laid or
    /// moved graded first); where it reshaped the track or the ground (TrackChange.GroundTiles: not where it only moved a pole, a light
    /// or a sign), the trackbed worked out again and the track graded again.
    private void EndChange()
    {
        // (The roads it laid or moved graded, with those round them, as part of it.)
        if (_world.Terrain is { } terrain && _world.Roads.Touched() is { Count: > 0 } touched)
            _world.Roads.Regrade(touched, terrain.Source.LoadedGroundAtRoute(), _world.CrossingHeightAt(terrain.Source), _world.RoadBridges.RoadLeast());
        var track = _world.Track.End();
        // (The surfaces and the fences of the buildings it put down, moved or took away, with them.)
        if (track is not null && _world.Renderer is { } renderer)
        {
            _world.Roads.FollowBuildings(track, renderer.Buildings.SurfacesOf);
            _world.Fences.FollowBuildings(track, renderer.Buildings.FencesOf);
        }

        var cleared = track is null ? null : ClearUnderBuildings(track);
        var (roads, walls, outlines, fences) = (_world.Roads.End(), _world.Walls.End(), _world.Outlines.End(), _world.Fences.End());
        if (track is null && roads is null && walls is null && outlines is null && fences is null)
            return;
        Keep(new EditStep(track, null, cleared, roads, Walls: walls, Outlines: outlines, Fences: fences));
        GroundReshaped(track);
        if (roads is not null)
        {
            _world.TrackbedDue(roads.Tiles());
            _world.SurfacesChanged(roads);
        }

        if (walls is not null)
            _world.WallsChanged(walls);
        if (outlines is not null)
            _world.OutlinesChanged(outlines);
    }

    /// What grows painted to None under the buildings a change put down or moved (every vegetation cell one stands over), and saved: a
    /// stroke, to undo with it; null where it put none down.
    private BrushStroke? ClearUnderBuildings(TrackChange change)
    {
        if (_world.Terrain?.Source is not { } source || _world.Renderer is not { } renderer)
            return null;
        var stroke = new BrushStroke();
        const int Cells = TileEdits.VegetationCells, Ratio = TileEdits.GroundCells / TileEdits.VegetationCells;
        foreach (var building in change.AddedObjects.Where(o => o.Kind == ObjectKind.Structure))
        {
            // (Changed where it stands: nothing's put down.)
            if (change.RemovedObjects.Any(o => o.Id == building.Id && (o.Whole, o.X, o.Z, o.Heading) == (building.Whole, building.X, building.Z, building.Heading)))
                continue;
            foreach (var tile in renderer.Buildings.StandsOver(building, TileEdits.VegetationCell)
                         .GroupBy(c => new Tile(TerrainSource.FloorDiv(c.X, Cells), -TerrainSource.FloorDiv(c.Z, Cells) - 1)))
            {
                var edits = source.EditsOf(new Tile(tile.Key.I - source.Origin.I, tile.Key.J - source.Origin.J));
                stroke.On(edits);
                var (z0, z1) = (Cells, 0);
                foreach (var (x, z) in tile)
                {
                    var row = z + (tile.Key.J + 1) * Cells;
                    edits.Vegetation.At(x - tile.Key.I * Cells, row, stroke) = new VegetationPaint { Kind = TileEdits.NoVegetation };
                    (z0, z1) = (Math.Min(z0, row), Math.Max(z1, row));
                }

                edits.Painted(z0 * Ratio, z1 * Ratio + Ratio - 1);
            }
        }

        if (stroke.Empty)
            return null;
        stroke.Finish();
        TerrainSource.Edits.PaintChanged();
        foreach (var edits in stroke.Tiles)
            TerrainSource.Edits.Save(edits);
        return stroke;
    }

    /// A change made, undone or redone that reshaped the track or the ground: the grading round the camera due again, and the trackbed
    /// and grading of the tiles it reshaped.
    private void GroundReshaped(TrackChange? change)
    {
        if (change?.GroundTiles() is not { Count: > 0 } tiles)
            return;
        _world.Edited();
        _world.TrackbedDue(tiles);
        _world.GradeDue(tiles);
    }

    /// A step kept to undo; what could be redone gone.
    private void Keep(EditStep step)
    {
        Say(Capital(Summary(step)));
        _undo.Add(step);
        if (_undo.Count > UndoSteps)
            _undo.RemoveAt(0);
        _redo.Clear();
    }

    /// Parts laid as segments (TrackNetwork.LayChain), new nodes at the height of track beside them, or the ground (HeightAt). Track
    /// laid new (osmSpeed) with no speed limit given takes OpenStreetMap's for the railway each segment's over, where it has one, and
    /// with no signal rules given its operator's (RuleSets.ForOperator); track laid again keeps what it had.
    private List<TrackSegment> LayChain(TerrainSource source, List<Part> parts, TrackNode? from, TrackNode? to, string trackType, bool[]? inner = null,
        double? speedLimit = null, string? name = null, bool osmSpeed = true, string? ruleSet = null, SegmentRide? ride = null, string? number = null, Paving paved = Paving.None)
    {
        var laid = _world.Track.LayChain(HeightAt(source), parts, from, to, trackType, inner, speedLimit, name, ruleSet, number);
        // (Track laid again keeps how it was built: its cant, rail, ties and look.)
        if (ride is { } built && built != default)
            foreach (var segment in laid)
                _world.Track.SetRide(segment, built);
        foreach (var segment in laid)
            _world.Track.SetPaved(segment, paved);
        if (!osmSpeed)
            return laid;
        foreach (var segment in laid)
        {
            if (OsmRailNear(segment.Part.At(0.5), OsmRailReach)?.Way.Rail is not { } tags)
                continue;
            if (speedLimit is null && (MphOf(tags.MaxSpeed) ?? Lowest(MphOf(tags.Forward), MphOf(tags.Backward))) is { } mph)
                _world.Track.SetSpeedLimit(segment, mph);
            if (ruleSet is null && RuleSets.ForOperator(tags.Operator) is { } rules)
                _world.Track.SetRuleSet(segment, rules.Id);
            if (number is null && tags.TrackRef is { Length: > 0 } trackRef)
                _world.Track.SetNumber(segment, trackRef);
        }

        FillLaid(laid);
        return laid;
    }

    /// The last step undone (with a line being laid, its last point taken off instead).
    private void Undo()
    {
        using var timed = MainSteps.UndoRedo.Begin();
        if (Laying)
        {
            BackOne();
            return;
        }

        if (_undo.Count == 0)
            return;
        var step = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        if (step.Change is { } change)
        {
            _world.Track.Undo(change);
            GroundReshaped(change);
        }
        if (step.Stroke is { } stroke)
            PutStroke(stroke, false);
        if (step.Board is { } board)
            PutBoard(board.Before);
        if (step.Subdivisions is { } table)
            PutSubdivisions(table.Before);
        if (step.Lines is { } lines)
            PutLines(lines.Before);
        if (step.Roads is { } roads)
        {
            _world.Roads.Undo(roads);
            _world.TrackbedDue(roads.Tiles());
            _world.SurfacesChanged(roads);
        }
        if (step.Walls is { } walls)
        {
            _world.Walls.Undo(walls);
            _world.WallsChanged(walls);
        }
        if (step.Outlines is { } outlines)
        {
            _world.Outlines.Undo(outlines);
            _world.OutlinesChanged(outlines);
        }
        if (step.Fences is { } fences)
            _world.Fences.Undo(fences);
        if (step.Discarded is { } line)
        {
            (_layStart, _layFrom) = (line.Start, line.From);
            _laying.AddRange(line.Parts);
            _layingTo.AddRange(line.To);
        }

        _redo.Add(step);
        Say("Undid: " + Summary(step));
        AfterUndo();
    }

    /// The last step undone made again.
    private void Redo()
    {
        using var timed = MainSteps.UndoRedo.Begin();
        if (Laying || _redo.Count == 0)
            return;
        var step = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        if (step.Change is { } change)
        {
            _world.Track.Redo(change);
            GroundReshaped(change);
        }
        if (step.Stroke is { } stroke)
            PutStroke(stroke, true);
        if (step.Board is { } board)
            PutBoard(board.After);
        if (step.Subdivisions is { } table)
            PutSubdivisions(table.After);
        if (step.Lines is { } lines)
            PutLines(lines.After);
        if (step.Roads is { } roads)
        {
            _world.Roads.Redo(roads);
            _world.TrackbedDue(roads.Tiles());
            _world.SurfacesChanged(roads);
        }
        if (step.Walls is { } walls)
        {
            _world.Walls.Redo(walls);
            _world.WallsChanged(walls);
        }
        if (step.Outlines is { } outlines)
        {
            _world.Outlines.Redo(outlines);
            _world.OutlinesChanged(outlines);
        }
        if (step.Fences is { } fences)
            _world.Fences.Redo(fences);
        if (step.Discarded is not null)
            ClearLine();
        _undo.Add(step);
        Say("Redid: " + Summary(step));
        AfterUndo();
    }

    /// After undoing or redoing: what's selected or picked let go if it's gone.
    private void AfterUndo()
    {
        EndDrag();
        ClearJoin();
        _parallelStart = null;
        if (_selected is { } node && !_world.Track.Nodes.ContainsKey(node.Id))
            _selected = null;
        if (_selectedRun is { } run && run.Any(s => !_world.Track.Segments.ContainsKey(s.Id)))
            _selectedRun = null;
        _sliding = false;
        if (_selectedCircuit is { } circuit && !_world.Track.Segments.ContainsKey(circuit.Id))
            _selectedCircuit = null;
        if (SelectedJoint is null)
            _selectedJoint = null;
        _jointSliding = false;
        if (!SignalKept())
            _selectedSignal = null;
        if (!ObjectKept())
            _selectedObject = null;
        (_gizmoHandle, _gizmoFrom, _gizmoTo) = (GizmoHandle.None, null, null);
        if (!JunctionKept())
            _selectedJunction = null;
    }

    /// Undo's keys undo, Redo's redo (Bindings: Ctrl+Z, and Ctrl+Y or Ctrl+Shift+Z, till they're changed; not while typing).
    private void UndoKeys()
    {
        if (ImGui.GetIO().WantTextInput)
            return;
        if (Bindings.Pressed("Edit.Redo"))
            Redo();
        else if (Bindings.Pressed("Edit.Undo"))
            Undo();
    }
}
