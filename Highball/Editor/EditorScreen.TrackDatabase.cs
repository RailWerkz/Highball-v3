using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Brutal.ImGuiApi;
using Highball.World;

namespace Highball.Editor;

/// The track laid, as nodes and the segments between them, every segment in one tile; changes to it, and undoing them. Ids are the
/// route's own, never used twice anywhere in it. Its files, a tile at a time, are EditorScreen.TrackFiles.
///
///   <TrackDatabase Region="Northeast" Tile="Tile_+0500_+0217" Version="2">
///     <TrackDatabase.Nodes>
///       <Node Id="1" Position="1834512.204 31.250 512334.870" />        (east, height, north: the projection's metres)
///       <Node Id="5" Position="…" Kind="TileEdge" />                    (made by the editor: TileEdge, or Joint between two parts)
///     </TrackDatabase.Nodes>
///     <TrackDatabase.Segments>
///       <Segment Id="1" From="1" To="2" TrackType="Main" />            (a straight)
///       <Segment Id="2" From="2" To="3" TrackType="Main" MidPoint="1834931.604 512244.770" />   (a curve: through its middle)
///     </TrackDatabase.Segments>
///   </TrackDatabase>
public sealed partial class EditorScreen
{
    /// A node: where segments start, end or meet. The route's metres: x east, z south (minus north); y the height of the ground.
    private sealed class TrackNode
    {
        public int Id;
        public double X, Y, Z;
        public readonly List<TrackSegment> Segments = [];

        /// Placed (clicked, or an end), or made by the editor: where a part laid crosses a tile's edge, or a joint between two parts
        /// it worked out (a join's two arcs, the track either side of a node moved). One it made isn't to be edited; it goes with its
        /// track.
        public NodeKind Kind;

        public bool Made => Kind != NodeKind.Placed;
    }

    private enum NodeKind { Placed, TileEdge, Joint }

    /// A segment: a straight or a curve from one node to another, in one tile (the one its middle's in), saved in that tile's file.
    private sealed class TrackSegment
    {
        public int Id;
        public TrackNode From = null!, To = null!;
        public Part Part = null!;
        public string TrackType = "Main";
        public Tile Tile;
    }

    private readonly Dictionary<int, TrackNode> _nodes = [];
    private readonly Dictionary<int, TrackSegment> _segments = [];
    private int _nextNodeId = 1, _nextSegmentId = 1;

    private static bool IsFreeEnd(TrackNode node) => node.Segments.Count == 1;

    /// The segments joined to a node's, all the way along.
    private static HashSet<TrackSegment> Connected(TrackNode node)
    {
        var found = new HashSet<TrackSegment>();
        var next = new Stack<TrackNode>([node]);
        var seen = new HashSet<TrackNode> { node };
        while (next.TryPop(out var at))
            foreach (var segment in at.Segments)
            {
                if (!found.Add(segment))
                    continue;
                foreach (var other in (ReadOnlySpan<TrackNode>)[segment.From, segment.To])
                    if (seen.Add(other))
                        next.Push(other);
            }
        return found;
    }

    /// Parts one after another laid as segments of a kind of track: each split where it crosses a tile's edge (a split node there),
    /// from a node (or a new one where the first starts), through a new node between each, to a node (or a new one where the last ends).
    /// Part of the change being made. Where a part's marked inner, the node after it is too (as a split node: not placed, not to be
    /// edited), as between the two arcs of a join.
    private void LayChain(TerrainSource source, List<Part> parts, TrackNode? from, TrackNode? to, string trackType, bool[]? inner = null)
    {
        var pieces = new List<(Part Part, NodeKind After)>();
        for (var i = 0; i < parts.Count; i++)
        {
            var split = SplitAtTiles(parts[i]);
            for (var k = 0; k < split.Count; k++)
                pieces.Add((split[k], k < split.Count - 1 ? NodeKind.TileEdge
                    : inner is not null && i < inner.Length && inner[i] ? NodeKind.Joint : NodeKind.Placed));
        }

        if (pieces.Count == 0)
            return;
        var at = from ?? NewNode(source, pieces[0].Part.From);
        for (var k = 0; k < pieces.Count; k++)
        {
            var part = pieces[k].Part;
            var next = k == pieces.Count - 1 && to is not null ? to : NewNode(source, part.To);
            if (next.Kind == NodeKind.Placed && next != to)
                next.Kind = pieces[k].After;
            // (The ends exactly on the nodes.)
            part = part.Curve ? part with { From = (at.X, at.Z), To = (next.X, next.Z) } : Part.Straight((at.X, at.Z), (next.X, next.Z));
            var (i, j) = TileOf(part.At(0.5));
            AddSegment(new TrackSegment { Id = _nextSegmentId++, From = at, To = next, Part = part, TrackType = trackType, Tile = new Tile(i, j) });
            at = next;
        }
    }

    // --- Changes, and undoing them. ---

    /// A change made to the track, as one step to undo or redo: the segments and nodes it added and took away, the nodes it moved
    /// (from where, to where), and a line being laid it threw away.
    private sealed class TrackChange
    {
        public readonly List<TrackSegment> Added = [], Removed = [];
        public readonly List<TrackNode> AddedNodes = [], RemovedNodes = [];
        public readonly Dictionary<TrackNode, ((double X, double Y, double Z) Before, (double X, double Y, double Z) After)> Moved = [];
        public ((double X, double Z) Start, List<Part> Parts, TrackNode? From, List<TrackNode?> To)? Discarded;

        public bool Empty => Added.Count == 0 && Removed.Count == 0 && AddedNodes.Count == 0 && RemovedNodes.Count == 0 && Moved.Count == 0 && Discarded is null;

        /// The tiles whose files it touches: where its segments are, and where the segments of the nodes it moved are.
        public HashSet<Tile> Tiles()
        {
            var tiles = new HashSet<Tile>(Added.Concat(Removed).Select(s => s.Tile));
            foreach (var node in Moved.Keys)
                tiles.UnionWith(node.Segments.Select(s => s.Tile));
            return tiles;
        }
    }

    private const int UndoSteps = 200;
    private TrackChange? _change;
    private readonly List<TrackChange> _undo = [], _redo = [];

    private bool CanUndo => Laying || _undo.Count > 0;
    private bool CanRedo => !Laying && _redo.Count > 0;

    private void BeginChange() => _change = new TrackChange();

    /// The change made kept to undo (what could be redone gone), and the tiles it touched saved.
    private void EndChange()
    {
        var change = _change;
        _change = null;
        if (change is null || change.Empty)
            return;
        _undo.Add(change);
        if (_undo.Count > UndoSteps)
            _undo.RemoveAt(0);
        _redo.Clear();
        SaveTiles(change.Tiles());
    }

    private TrackNode NewNodeAt(double x, double y, double z)
    {
        var node = new TrackNode { Id = _nextNodeId++, X = x, Y = y, Z = z };
        _nodes[node.Id] = node;
        _change?.AddedNodes.Add(node);
        return node;
    }

    private void AddSegment(TrackSegment segment)
    {
        Attach(segment);
        _change?.Added.Add(segment);
    }

    private void RemoveSegment(TrackSegment segment)
    {
        Detach(segment);
        if (_change is { } change && !change.Added.Remove(segment))
            change.Removed.Add(segment);
    }

    private void RemoveNode(TrackNode node)
    {
        _nodes.Remove(node.Id);
        if (_change is { } change && !change.AddedNodes.Remove(node))
            change.RemovedNodes.Add(node);
    }

    private void MoveNode(TrackNode node, double x, double y, double z)
    {
        if (_change is { } change)
            change.Moved[node] = (change.Moved.TryGetValue(node, out var known) ? known.Before : (node.X, node.Y, node.Z), (x, y, z));
        (node.X, node.Y, node.Z) = (x, y, z);
    }

    private void Attach(TrackSegment segment)
    {
        _segments[segment.Id] = segment;
        if (!_tileSegments.TryGetValue(segment.Tile, out var inTile))
            _tileSegments[segment.Tile] = inTile = [];
        inTile.Add(segment);
        segment.From.Segments.Add(segment);
        segment.To.Segments.Add(segment);
    }

    private void Detach(TrackSegment segment)
    {
        _segments.Remove(segment.Id);
        if (_tileSegments.TryGetValue(segment.Tile, out var inTile))
            inTile.Remove(segment);
        segment.From.Segments.Remove(segment);
        segment.To.Segments.Remove(segment);
    }

    /// The last change undone (with a line being laid, its last point taken off instead), and the regions it touched saved.
    private void Undo()
    {
        if (Laying)
        {
            BackOne();
            return;
        }

        if (_undo.Count == 0)
            return;
        var change = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        foreach (var (node, (before, _)) in change.Moved)
            (node.X, node.Y, node.Z) = before;
        foreach (var segment in change.Added)
            Detach(segment);
        foreach (var node in change.AddedNodes)
            _nodes.Remove(node.Id);
        foreach (var node in change.RemovedNodes)
            _nodes[node.Id] = node;
        foreach (var segment in change.Removed)
            Attach(segment);
        if (change.Discarded is { } line)
        {
            (_layStart, _layFrom) = (line.Start, line.From);
            _laying.AddRange(line.Parts);
            _layingTo.AddRange(line.To);
        }

        _redo.Add(change);
        AfterUndo(change);
    }

    /// The last change undone made again, and the regions it touched saved.
    private void Redo()
    {
        if (Laying || _redo.Count == 0)
            return;
        var change = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        foreach (var segment in change.Removed)
            Detach(segment);
        foreach (var node in change.RemovedNodes)
            _nodes.Remove(node.Id);
        foreach (var node in change.AddedNodes)
            _nodes[node.Id] = node;
        foreach (var segment in change.Added)
            Attach(segment);
        foreach (var (node, (_, after)) in change.Moved)
            (node.X, node.Y, node.Z) = after;
        if (change.Discarded is not null)
            ClearLine();
        _undo.Add(change);
        AfterUndo(change);
    }

    /// After undoing or redoing: what's selected or picked let go if it's gone, and the regions touched saved.
    private void AfterUndo(TrackChange change)
    {
        EndDrag();
        _joinEnds.Clear();
        if (_selected is { } node && !_nodes.ContainsKey(node.Id))
            _selected = null;
        if (_selectedRun is { } run && run.Any(s => !_segments.ContainsKey(s.Id)))
            _selectedRun = null;
        SaveTiles(change.Tiles());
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

    private TrackNode NewNode(TerrainSource source, (double X, double Z) p)
    {
        var (x, z) = FromRoute(source, p);
        return NewNodeAt(p.X, source.HeightAt(x, z), p.Z);
    }
}
