using Brutal.ImGuiApi;
using Highball.World;
using Part = Highball.World.TrackPart;

namespace Highball.Editor;

/// The editor's hold on the route's track (World.TrackNetwork): opened with the editor, and changed a step at a time, each step kept
/// to undo and redo: a change to the track, a line being laid thrown away, or a brush stroke (painting the ground or shaping it).
public sealed partial class EditorScreen
{
    private TrackNetwork _network = null!;

    /// A step to undo or redo: a change to the track, a line being laid that was thrown away (where it started, its parts, and the
    /// nodes it started and finished at), or a brush stroke.
    private sealed record EditStep(TrackChange? Change, ((double X, double Z) Start, List<Part> Parts, TrackNode? From, List<TrackNode?> To)? Discarded,
        BrushStroke? Stroke = null);

    private const int UndoSteps = 200;
    private readonly List<EditStep> _undo = [], _redo = [];

    private bool CanUndo => Laying || _undo.Count > 0;
    private bool CanRedo => !Laying && _redo.Count > 0;

    /// On opening the editor: the route's track, with which tiles have track found.
    private void OpenTrack()
    {
        _network = new TrackNetwork(TileFiles.RouteFolder, _regions);
        _network.Open();
        _undo.Clear();
        _redo.Clear();
    }

    private void BeginChange() => _network.Begin();

    /// The change made finished (its tiles saved) and kept to undo.
    private void EndChange()
    {
        if (_network.End() is { } change)
        {
            Keep(new EditStep(change, null));
            TrackbedDue(change.Tiles());
            GradeDue(change.Tiles());
        }
    }

    /// A step kept to undo; what could be redone gone.
    private void Keep(EditStep step)
    {
        _undo.Add(step);
        if (_undo.Count > UndoSteps)
            _undo.RemoveAt(0);
        _redo.Clear();
    }

    /// Parts laid as segments (TrackNetwork.LayChain), new nodes at the height of track beside them, or the ground (HeightAt).
    private void LayChain(TerrainSource source, List<Part> parts, TrackNode? from, TrackNode? to, string trackType, bool[]? inner = null) =>
        _network.LayChain(HeightAt(source), parts, from, to, trackType, inner);

    /// The last step undone (with a line being laid, its last point taken off instead).
    private void Undo()
    {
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
            _network.Undo(change);
            TrackbedDue(change.Tiles());
            GradeDue(change.Tiles());
        }
        if (step.Stroke is { } stroke)
            PutStroke(stroke, false);
        if (step.Discarded is { } line)
        {
            (_layStart, _layFrom) = (line.Start, line.From);
            _laying.AddRange(line.Parts);
            _layingTo.AddRange(line.To);
        }

        _redo.Add(step);
        AfterUndo();
    }

    /// The last step undone made again.
    private void Redo()
    {
        if (Laying || _redo.Count == 0)
            return;
        var step = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        if (step.Change is { } change)
        {
            _network.Redo(change);
            TrackbedDue(change.Tiles());
            GradeDue(change.Tiles());
        }
        if (step.Stroke is { } stroke)
            PutStroke(stroke, true);
        if (step.Discarded is not null)
            ClearLine();
        _undo.Add(step);
        AfterUndo();
    }

    /// After undoing or redoing: what's selected or picked let go if it's gone.
    private void AfterUndo()
    {
        EndDrag();
        _joinEnds.Clear();
        _parallelStart = null;
        if (_selected is { } node && !_network.Nodes.ContainsKey(node.Id))
            _selected = null;
        if (_selectedRun is { } run && run.Any(s => !_network.Segments.ContainsKey(s.Id)))
            _selectedRun = null;
        _sliding = false;
        if (_selectedCircuit is { } circuit && !_network.Segments.ContainsKey(circuit.Id))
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

    /// Ctrl+Z undoes, Ctrl+Y or Ctrl+Shift+Z redoes (not while typing).
    private void UndoKeys()
    {
        var io = ImGui.GetIO();
        if (io.WantTextInput || !io.KeyCtrl)
            return;
        if (ImGui.IsKeyPressed(ImGuiKey.Z, false))
        {
            if (io.KeyShift)
                Redo();
            else
                Undo();
        }
        else if (ImGui.IsKeyPressed(ImGuiKey.Y, false))
            Redo();
    }
}
