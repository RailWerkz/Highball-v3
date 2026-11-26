using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Brutal.ImGuiApi;
using Highball.World;

namespace Highball.Editor;

/// The track laid, as nodes and the segments between them, and its files: a TrackDatabase.xml in each region's folder, holding the
/// segments in that region (by where their middle is) and the nodes they run between (a node on a region's border in both). Ids are
/// the route's own, never used twice anywhere in it. Read when the editor opens; a region's file written again (in the background)
/// whenever track's laid in it.
///
///   <TrackDatabase Region="Northeast" Version="1">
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

    /// A segment: a straight or a curve from one node to another, in one tile, saved in its region's file.
    private sealed class TrackSegment
    {
        public int Id;
        public TrackNode From = null!, To = null!;
        public Part Part = null!;
        public string TrackType = "Main";
        public string Region = "";
    }

    private const string TrackFileName = "TrackDatabase.xml";

    private readonly Dictionary<int, TrackNode> _nodes = [];
    private readonly Dictionary<int, TrackSegment> _segments = [];
    private int _nextNodeId = 1, _nextSegmentId = 1;

    /// Regions whose file couldn't be read: never written, so what's in it isn't lost.
    private readonly HashSet<string> _unreadableTrack = [];

    /// The files being written, one after another.
    private Task _trackSaving = Task.CompletedTask;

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
            var middle = part.At(0.5);
            AddSegment(new TrackSegment { Id = _nextSegmentId++, From = at, To = next, Part = part, TrackType = trackType, Region = _regions.Nearest(middle.X, -middle.Z) });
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

        /// The regions whose files it touches: where its segments are, and where the segments of the nodes it moved are.
        public HashSet<string> Regions()
        {
            var regions = new HashSet<string>(Added.Concat(Removed).Select(s => s.Region));
            foreach (var node in Moved.Keys)
                regions.UnionWith(node.Segments.Select(s => s.Region));
            return regions;
        }
    }

    private const int UndoSteps = 200;
    private TrackChange? _change;
    private readonly List<TrackChange> _undo = [], _redo = [];

    private bool CanUndo => Laying || _undo.Count > 0;
    private bool CanRedo => !Laying && _redo.Count > 0;

    private void BeginChange() => _change = new TrackChange();

    /// The change made kept to undo (what could be redone gone), and the regions it touched saved.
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
        foreach (var region in change.Regions())
            SaveTrack(region);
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
        segment.From.Segments.Add(segment);
        segment.To.Segments.Add(segment);
    }

    private void Detach(TrackSegment segment)
    {
        _segments.Remove(segment.Id);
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
        foreach (var region in change.Regions())
            SaveTrack(region);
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

    private static string TrackFile(Regions regions, string region) => Path.Combine(TileFiles.RouteFolder, regions.FolderOf(region), TrackFileName);

    /// Every region's file read: its nodes (one node however many files it's in) and segments.
    private void LoadTrack()
    {
        _nodes.Clear();
        _segments.Clear();
        _unreadableTrack.Clear();
        var c = CultureInfo.InvariantCulture;
        foreach (var region in _regions.Names)
        {
            var file = TrackFile(_regions, region);
            if (!File.Exists(file))
                continue;
            try
            {
                var root = XDocument.Load(file).Root!;
                var nodes = new Dictionary<int, TrackNode>();
                foreach (var e in root.Element("TrackDatabase.Nodes")?.Elements("Node") ?? [])
                {
                    var id = (int)e.Attribute("Id")!;
                    var p = ((string)e.Attribute("Position")!).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, c)).ToArray();
                    nodes[id] = _nodes.TryGetValue(id, out var known) ? known : new TrackNode { Id = id, X = p[0], Y = p[1], Z = -p[2],
                        Kind = Enum.TryParse<NodeKind>((string?)e.Attribute("Kind"), out var kind) ? kind : (bool?)e.Attribute("Split") == true ? NodeKind.Joint : NodeKind.Placed };
                }

                var segments = new List<TrackSegment>();
                foreach (var e in root.Element("TrackDatabase.Segments")?.Elements("Segment") ?? [])
                {
                    var (from, to) = (nodes[(int)e.Attribute("From")!], nodes[(int)e.Attribute("To")!]);
                    var part = Part.Straight((from.X, from.Z), (to.X, to.Z));
                    if ((string?)e.Attribute("MidPoint") is { } mid)
                    {
                        var m = mid.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, c)).ToArray();
                        part = Part.Through((from.X, from.Z), (m[0], -m[1]), (to.X, to.Z));
                    }

                    segments.Add(new TrackSegment
                    {
                        Id = (int)e.Attribute("Id")!, From = from, To = to, Part = part,
                        TrackType = (string?)e.Attribute("TrackType") ?? "Main", Region = region,
                    });
                }

                foreach (var node in nodes.Values)
                    _nodes[node.Id] = node;
                foreach (var segment in segments)
                {
                    _segments[segment.Id] = segment;
                    segment.From.Segments.Add(segment);
                    segment.To.Segments.Add(segment);
                }
            }
            catch (Exception)
            {
                _unreadableTrack.Add(region);
            }
        }

        // (Track laid before tile-edge nodes were marked: a node on a tile's edge between two segments is one.)
        static bool OnEdge(double v) => Math.Abs(v - Math.Round(v / Tiles.Size) * Tiles.Size) < 0.002;
        foreach (var node in _nodes.Values)
            if (node.Kind != NodeKind.TileEdge && node.Segments.Count == 2 && (OnEdge(node.X) || OnEdge(node.Z)))
                node.Kind = NodeKind.TileEdge;

        _nextNodeId = _nodes.Count > 0 ? _nodes.Keys.Max() + 1 : 1;
        _nextSegmentId = _segments.Count > 0 ? _segments.Keys.Max() + 1 : 1;
    }

    /// A region's file written again with the segments in it and their nodes, in the background (after any being written before it):
    /// to a file beside it, then put in its place.
    private void SaveTrack(string region)
    {
        if (region.Length == 0 || _unreadableTrack.Contains(region))
            return;
        var c = CultureInfo.InvariantCulture;
        var segments = _segments.Values.Where(s => s.Region == region).OrderBy(s => s.Id).ToList();
        var nodes = segments.SelectMany(s => (TrackNode[])[s.From, s.To]).Distinct().OrderBy(n => n.Id).ToList();
        var text = new StringBuilder();
        text.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n");
        text.Append(c, $"<TrackDatabase Region=\"{System.Security.SecurityElement.Escape(region)}\" Version=\"1\">\r\n\r\n");
        text.Append("  <TrackDatabase.Nodes>\r\n");
        foreach (var n in nodes)
            text.Append(c, $"    <Node Id=\"{n.Id}\" Position=\"{n.X:0.000} {n.Y:0.000} {-n.Z:0.000}\"{(n.Made ? $" Kind=\"{n.Kind}\"" : "")} />\r\n");
        text.Append("  </TrackDatabase.Nodes>\r\n\r\n");
        text.Append("  <TrackDatabase.Segments>\r\n");
        foreach (var s in segments)
        {
            text.Append(c, $"    <Segment Id=\"{s.Id}\" From=\"{s.From.Id}\" To=\"{s.To.Id}\" TrackType=\"{s.TrackType}\"");
            if (s.Part.Curve)
            {
                var m = s.Part.At(0.5);
                text.Append(c, $" MidPoint=\"{m.X:0.000} {-m.Z:0.000}\"");
            }

            text.Append(" />\r\n");
        }

        text.Append("  </TrackDatabase.Segments>\r\n\r\n");
        text.Append("</TrackDatabase>\r\n");

        var (file, content) = (TrackFile(_regions, region), text.ToString());
        _trackSaving = _trackSaving.ContinueWith(_ =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temporary = file + ".part";
            File.WriteAllText(temporary, content, new UTF8Encoding(false));
            File.Move(temporary, file, true);
        }, TaskScheduler.Default);
    }
}
