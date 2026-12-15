using Highball.World;

namespace Highball.Editor;

/// What's selected, as one thing: whatever kind was picked last (by any tool, the Hierarchy or a click in the view), so the Inspector,
/// the right-click menu, the status line and the Problems all show the same thing, never one left over from another tool. Each tool still
/// keeps what it picked in its own field (they work as they did); this reads them. Once a frame anything whose thing has gone (deleted,
/// undone) is let go, of every kind, so nothing gone is ever shown or edited.
public sealed partial class EditorScreen
{
    /// The kinds of thing that can be selected.
    private enum SelKind { None, Node, Run, Junction, Joint, Circuit, Signal, Object, Road, Area }

    /// What's selected: its kind, its id (a run's lowest segment's, a circuit's segment's) and its name.
    private readonly record struct Selection(SelKind Kind, int Id, string Name)
    {
        public static readonly Selection None = new(SelKind.None, 0, "");
    }

    /// The kind picked last, and each field's thing as it was last frame (so a newly picked one is seen whichever tool picked it).
    private SelKind _lastPicked;
    private readonly object?[] _pickedBefore = new object?[10];

    /// Set when something's picked in the Hierarchy: the Inspector's brought to the front of its dock once.
    private bool _focusInspector;

    /// What's selected now.
    private Selection Selected { get; set; } = Selection.None;

    /// Once a frame: what's gone let go; then whichever kind was picked anew since last frame is the selection (by the Inspector's
    /// order, if two were picked together: a signal picked with its joint is the signal).
    private void TrackSelection()
    {
        DropGone();
        Span<SelKind> order = [SelKind.Road, SelKind.Area, SelKind.Object, SelKind.Signal, SelKind.Junction, SelKind.Joint, SelKind.Circuit, SelKind.Run, SelKind.Node];
        var picked = SelKind.None;
        foreach (var kind in order)
        {
            var now = FieldOf(kind);
            var slot = (int)kind;
            if (now is not null && !ReferenceEquals(now, _pickedBefore[slot]) && picked == SelKind.None)
                picked = kind;
            _pickedBefore[slot] = now;
        }

        if (picked != SelKind.None)
            _lastPicked = picked;
        if (_lastPicked == SelKind.None || !Holds(_lastPicked))
        {
            // (What was picked last has gone or been let go: whatever else is still selected, by the Inspector's order.)
            _lastPicked = SelKind.None;
            foreach (var kind in order)
                if (Holds(kind))
                {
                    _lastPicked = kind;
                    break;
                }
        }

        Selected = Describe(_lastPicked);
    }

    /// A kind's own field (for seeing it change): what the tool holds.
    private object? FieldOf(SelKind kind) => kind switch
    {
        SelKind.Node => _selected,
        SelKind.Run => _selectedRun,
        SelKind.Junction => _selectedJunction,
        SelKind.Joint => _selectedJoint,
        SelKind.Circuit => _selectedCircuit,
        SelKind.Signal => _selectedSignal,
        SelKind.Object => _selectedObject,
        SelKind.Road => _selectedRoad,
        SelKind.Area => _selectedArea,
        _ => null,
    };

    /// Whether a kind's field holds a thing that's still there.
    private bool Holds(SelKind kind) => kind switch
    {
        SelKind.Node => _selected is { } n && _world.Track.Nodes.ContainsKey(n.Id),
        SelKind.Run => _selectedRun is { Count: > 0 } run && run.All(s => _world.Track.Segments.ContainsKey(s.Id)),
        SelKind.Junction => JunctionKept(),
        SelKind.Joint => SelectedJoint is not null,
        SelKind.Circuit => SelectedCircuit is not null,
        SelKind.Signal => SignalKept(),
        SelKind.Object => ObjectKept(),
        SelKind.Road => _selectedRoad is { } r && _world.Roads.Segments.ContainsKey(r.Id),
        SelKind.Area => _selectedArea is { } a && _world.Roads.Areas.TryGetValue(a.Id, out var known) && ReferenceEquals(known, a),
        _ => false,
    };

    /// Every field whose thing has gone let go (what a tool was dragging or editing on it with it, as after an undo).
    private void DropGone()
    {
        var track = false;
        if (_selected is not null && !Holds(SelKind.Node))
            (_selected, track) = (null, true);
        if (_selectedRun is not null && !Holds(SelKind.Run))
            (_selectedRun, track) = (null, true);
        // (A junction, signal, object or surface changed is kept as a new record of the same id: the selection follows it to that, unless
        // it's being dragged; it's let go only when no record of its id is left.)
        if (_selectedJunction is { } junction && !Holds(SelKind.Junction))
        {
            if (!_sliding && _world.Track.Junctions.TryGetValue(junction.Id, out var nowJunction))
                _selectedJunction = Followed(SelKind.Junction, junction, nowJunction);
            else
                (_selectedJunction, track) = (null, true);
        }
        if (track)
            _sliding = false;
        // (A joint's let go when its node's gone, or when it's no longer a joint and isn't being slid.)
        if (_selectedJoint is { } joint && (!_world.Track.Nodes.ContainsKey(joint.Id) || !_jointSliding && !Holds(SelKind.Joint)))
            (_selectedJoint, _jointSliding) = (null, false);
        if (_selectedCircuit is not null && !_world.Track.Segments.ContainsKey(_selectedCircuit.Id))
            _selectedCircuit = null;
        if (_selectedSignal is { } signal && !Holds(SelKind.Signal))
            _selectedSignal = _world.Track.Signals.TryGetValue(signal.Id, out var nowSignal) ? Followed(SelKind.Signal, signal, nowSignal) : null;
        if (_selectedObject is { } routeObject && !Holds(SelKind.Object))
        {
            if (_gizmoHandle == GizmoHandle.None && _world.Track.Objects.TryGetValue(routeObject.Id, out var nowObject))
                _selectedObject = Followed(SelKind.Object, routeObject, nowObject);
            else
            {
                _selectedObject = null;
                (_gizmoHandle, _gizmoFrom, _gizmoTo) = (GizmoHandle.None, null, null);
            }
        }

        if (_selectedRoad is not null && !Holds(SelKind.Road))
            _selectedRoad = null;
        if (_selectedRoadNode is { } roadNode && !_world.Roads.Nodes.ContainsKey(roadNode.Id))
            _selectedRoadNode = null;
        if (_selectedArea is { } area && !Holds(SelKind.Area))
        {
            if (_areaCorner < 0 && _world.Roads.Areas.TryGetValue(area.Id, out var nowArea))
                _selectedArea = Followed(SelKind.Area, area, nowArea);
            else
                (_selectedArea, _areaCorner) = (null, -1);
        }
    }

    /// A selection followed from its old record to its new one: not a new pick (the kind picked last stays as it was).
    private T Followed<T>(SelKind kind, T before, T now) where T : class
    {
        if (ReferenceEquals(_pickedBefore[(int)kind], before))
            _pickedBefore[(int)kind] = now;
        return now;
    }

    /// The selection of a kind, named as the Inspector titles it.
    private Selection Describe(SelKind kind)
    {
        switch (kind)
        {
            case SelKind.Node when _selected is { } node:
                return new(kind, node.Id, NameOf(node));
            case SelKind.Run when _selectedRun is { Count: > 0 } run:
                return new(kind, NumberOf(run), RunLabel(run));
            case SelKind.Junction when _selectedJunction is { } junction:
                return new(kind, junction.Id, NameOf(junction));
            case SelKind.Joint when SelectedJoint is { } joint:
                return new(kind, joint.Id, $"Joint {joint.Id}");
            case SelKind.Circuit when _selectedCircuit is { } circuit:
                return new(kind, circuit.Id, $"Circuit at segment {circuit.Id}");
            case SelKind.Signal when _selectedSignal is { } signal:
                return new(kind, signal.Id, $"Signal {signal.Id}");
            case SelKind.Object when _selectedObject is { } routeObject:
                return new(kind, routeObject.Id, $"{ObjectName(routeObject)} {routeObject.Id}");
            case SelKind.Road when _selectedRoad is { } road:
                return new(kind, road.Id, $"Road {road.Id}");
            case SelKind.Area when _selectedArea is { } area:
                return new(kind, area.Id, $"Surface {area.Id}");
            default:
                return Selection.None;
        }
    }
}
