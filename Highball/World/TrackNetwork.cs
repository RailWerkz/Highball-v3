using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Highball.World;

/// A node: where segments start, end or meet. The route's metres: x east, z south (minus north); y the height of the ground.
public sealed class TrackNode
{
    public int Id;
    public double X, Y, Z;
    public readonly List<TrackSegment> Segments = [];

    /// Placed (clicked, or an end), or made: where a part laid crosses a tile's edge, or a joint between two parts worked out (a
    /// join's two arcs, the track either side of a node moved). One that's made isn't to be edited; it goes with its track.
    public NodeKind Kind;

    public bool Made => Kind != NodeKind.Placed;
}

public enum NodeKind { Placed, TileEdge, Joint }

/// A segment: a straight or a curve from one node to another, in one tile (the one its middle's in), saved in that tile's file.
public sealed class TrackSegment
{
    public int Id;
    public TrackNode From = null!, To = null!;
    public TrackPart Part = null!;
    public string TrackType = "Main";
    public Tile Tile;
}

/// A change made to the track, as one step to undo or redo: the segments and nodes it added and took away, and the nodes it moved
/// (from where, to where).
public sealed class TrackChange
{
    public readonly List<TrackSegment> Added = [], Removed = [];
    public readonly List<TrackNode> AddedNodes = [], RemovedNodes = [];
    public readonly Dictionary<TrackNode, ((double X, double Y, double Z) Before, (double X, double Y, double Z) After)> Moved = [];

    public bool Empty => Added.Count == 0 && Removed.Count == 0 && AddedNodes.Count == 0 && RemovedNodes.Count == 0 && Moved.Count == 0;

    /// The tiles whose files it touches: where its segments are, and where the segments of the nodes it moved are.
    public HashSet<Tile> Tiles()
    {
        var tiles = new HashSet<Tile>(Added.Concat(Removed).Select(s => s.Tile));
        foreach (var node in Moved.Keys)
            tiles.UnionWith(node.Segments.Select(s => s.Tile));
        return tiles;
    }
}

/// The route's track: nodes and the segments between them, every segment in one tile; what the editor lays and edits, and what the
/// game runs on. Ids are the route's own, never used twice anywhere in it.
///
/// Its files go a tile at a time: each tile with track has its own file in its region's Track folder, named as the tile is
/// (Tile_+IIII_+JJJJ.xml), holding the segments in that tile and the nodes they run between (a node on a tile's edge in both tiles'
/// files); the next free ids are kept for the whole route in TrackIds.xml, so a tile can be read without the rest. Open finds which
/// tiles have a file (their names only); Stream reads the tiles near a place in the background (on the world's tile streamer, ordered
/// with the terrain, once it's given one; until then one after another) and lets go of tiles well behind it, unless something still
/// holds them or they're still being written; a change saves just the tiles it touched, after reading any of them not read yet, so
/// nothing in a file is ever lost. Writing goes one file after another.
///
///   <TrackDatabase Region="Midwest" Tile="Tile_+0500_+0217" Version="2">
///     <TrackDatabase.Nodes>
///       <Node Id="1" Position="1834512.204 31.250 512334.870" />       (east, height, north: the projection's metres)
///       <Node Id="5" Position="…" Kind="TileEdge" />                   (made: TileEdge, or Joint between two parts)
///     </TrackDatabase.Nodes>
///     <TrackDatabase.Segments>
///       <Segment Id="1" From="1" To="2" TrackType="Main" />           (a straight)
///       <Segment Id="2" From="2" To="3" TrackType="Main" MidPoint="1834931.604 512244.770" />   (a curve: through its middle)
///     </TrackDatabase.Segments>
///   </TrackDatabase>
public sealed class TrackNetwork(string routeFolder, Regions regions)
{
    private const string TrackFolderName = "Track", TrackIdsFileName = "TrackIds.xml";

    /// The tile streamer's band for track: with the guides, after the terrain's coarse heights.
    public const int Band = 2;

    /// What a tile's file holds, read.
    private sealed record TileTrack(List<(int Id, double X, double Y, double Z, NodeKind Kind)> Nodes,
        List<(int Id, int From, int To, (double X, double Z)? Mid, string Type)> Segments);

    private readonly Dictionary<int, TrackNode> _nodes = [];
    private readonly Dictionary<int, TrackSegment> _segments = [];
    private readonly Dictionary<Tile, HashSet<TrackSegment>> _tileSegments = [];
    private int _nextNodeId = 1, _nextSegmentId = 1;

    /// The tiles taken in; every tile with a file (and the file); tiles whose file couldn't be read (never written, so it isn't lost);
    /// tiles being read, and those read.
    private readonly HashSet<Tile> _loadedTiles = [];
    private readonly Dictionary<Tile, string> _files = [];
    private readonly HashSet<Tile> _unreadable = [];
    private readonly HashSet<Tile> _loading = [];
    private readonly ConcurrentQueue<(Tile Tile, TileTrack? Read)> _read = new();
    private readonly Dictionary<Tile, string> _tileRegions = [];

    /// Writing (and, without a streamer, reading), one after another; the tiles with writes not finished yet, and how many; the
    /// streamer reading tiles, once there is one.
    private Task _io = Task.CompletedTask;
    private readonly ConcurrentDictionary<Tile, int> _writing = [];
    private TileStreamer? _streamer;

    /// The tile streamed round, and how many tiles round it, when the tiles were last chosen.
    private (Tile Tile, int Reach)? _streamedAt;

    /// The change being made, if one is.
    private TrackChange? _change;

    public IReadOnlyDictionary<int, TrackNode> Nodes => _nodes;
    public IReadOnlyDictionary<int, TrackSegment> Segments => _segments;

    /// The segments in each tile taken in.
    public IReadOnlyDictionary<Tile, HashSet<TrackSegment>> TileSegments => _tileSegments;

    private string IdsFile => Path.Combine(routeFolder, TrackIdsFileName);

    public static bool IsFreeEnd(TrackNode node) => node.Segments.Count == 1;

    public static TrackNode Other(TrackSegment segment, TrackNode node) => segment.From == node ? segment.To : segment.From;

    /// The segments joined to a node's, all the way along.
    public static HashSet<TrackSegment> Connected(TrackNode node)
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

    // --- Opening and streaming. ---

    /// Every tile with a file found, and the next ids read.
    public void Open()
    {
        foreach (var region in regions.Names)
        {
            var folder = Path.Combine(routeFolder, regions.FolderOf(region), TrackFolderName);
            if (!Directory.Exists(folder))
                continue;
            foreach (var file in Directory.EnumerateFiles(folder, "Tile_*.xml"))
                if (TileOfName(Path.GetFileNameWithoutExtension(file)) is { } tile)
                    _files[tile] = file;
        }

        if (File.Exists(IdsFile))
        {
            var root = XDocument.Load(IdsFile).Root!;
            (_nextNodeId, _nextSegmentId) = ((int)root.Attribute("NextNode")!, (int)root.Attribute("NextSegment")!);
        }
    }

    /// Tiles read on the world's tile streamer from now on (null: one after another, alone). Reads asked for on the one before are
    /// asked for again.
    public void UseStreamer(TileStreamer? streamer)
    {
        _streamer = streamer;
        _loading.Clear();
        _streamedAt = null;
    }

    /// Once a frame: tiles read in the background taken in; and when the place streamed round has moved into another tile (or the
    /// reach has changed), the tiles within reach of it with files read, and tiles well behind let go unless held.
    public void Stream(Tile centre, int reach, Func<HashSet<Tile>> held)
    {
        while (_read.TryDequeue(out var done))
        {
            _loading.Remove(done.Tile);
            if (done.Read is null)
                _unreadable.Add(done.Tile);
            else if (!_loadedTiles.Contains(done.Tile))
                TakeIn(done.Tile, done.Read);
        }

        if (_streamedAt == (centre, reach))
            return;
        _streamedAt = (centre, reach);

        for (var dj = -reach; dj <= reach; dj++)
            for (var di = -reach; di <= reach; di++)
            {
                var tile = new Tile(centre.I + di, centre.J + dj);
                if (!_files.TryGetValue(tile, out var file) || IsLoaded(tile) || _loading.Contains(tile) || _unreadable.Contains(tile))
                    continue;
                _loading.Add(tile);
                void Read()
                {
                    try
                    {
                        _read.Enqueue((tile, ReadTile(file)));
                    }
                    catch (Exception)
                    {
                        _read.Enqueue((tile, null));
                    }
                }

                if (_streamer is { } streamer)
                    streamer.Enqueue(tile, Band, Read);
                else
                    _io = _io.ContinueWith(_ => Read(), TaskScheduler.Default);
            }

        var far = _loadedTiles.Where(t => Math.Max(Math.Abs(t.I - centre.I), Math.Abs(t.J - centre.J)) > reach + 2).ToList();
        if (far.Count == 0)
            return;
        // (A tile still being written isn't let go: read again before it's written, it'd come back as it was.)
        var keep = held();
        foreach (var tile in far)
            if (!keep.Contains(tile) && !_writing.ContainsKey(tile))
                LetGo(tile);
    }

    /// What's being read and written finished (one that failed doesn't stop it).
    public void Flush()
    {
        try
        {
            _io.Wait();
        }
        catch (AggregateException)
        {
        }
    }

    private bool IsLoaded(Tile tile) => _loadedTiles.Contains(tile) || !_files.ContainsKey(tile);

    private static Tile? TileOfName(string name)
    {
        var parts = name.Split('_');
        return parts.Length == 3 && parts[0] == "Tile" &&
               int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i) &&
               int.TryParse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var j)
            ? new Tile(i, j) : null;
    }

    /// The region a tile's track is filed in: the one its middle's in, or the nearest.
    private string RegionOf(Tile tile)
    {
        if (_tileRegions.TryGetValue(tile, out var known))
            return known;
        var region = regions.Of(tile);
        if (region.Length == 0)
            region = regions.Nearest((tile.I + 0.5) * Tiles.Size, (tile.J + 0.5) * Tiles.Size);
        return _tileRegions[tile] = region;
    }

    private string FileOf(Tile tile) =>
        Path.Combine(routeFolder, regions.FolderOf(RegionOf(tile)), TrackFolderName, TileFiles.NameOf(tile) + ".xml");

    /// A tile's file read. Positions to the route's metres (x east, z south).
    private static TileTrack ReadTile(string file)
    {
        var c = CultureInfo.InvariantCulture;
        var root = XDocument.Load(file).Root!;
        var nodes = new List<(int, double, double, double, NodeKind)>();
        foreach (var e in root.Element("TrackDatabase.Nodes")?.Elements("Node") ?? [])
        {
            var p = ((string)e.Attribute("Position")!).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, c)).ToArray();
            var kind = Enum.TryParse<NodeKind>((string?)e.Attribute("Kind"), out var k) ? k : NodeKind.Placed;
            nodes.Add(((int)e.Attribute("Id")!, p[0], p[1], -p[2], kind));
        }

        var segments = new List<(int, int, int, (double, double)?, string)>();
        foreach (var e in root.Element("TrackDatabase.Segments")?.Elements("Segment") ?? [])
        {
            (double, double)? mid = null;
            if ((string?)e.Attribute("MidPoint") is { } text)
            {
                var m = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, c)).ToArray();
                mid = (m[0], -m[1]);
            }

            segments.Add(((int)e.Attribute("Id")!, (int)e.Attribute("From")!, (int)e.Attribute("To")!, mid, (string?)e.Attribute("TrackType") ?? "Main"));
        }

        return new TileTrack(nodes, segments);
    }

    /// A tile's file, read, taken in: its nodes (one node however many tiles' files it's in) and segments.
    private void TakeIn(Tile tile, TileTrack read)
    {
        _loadedTiles.Add(tile);
        foreach (var n in read.Nodes)
            if (!_nodes.ContainsKey(n.Id))
                _nodes[n.Id] = new TrackNode { Id = n.Id, X = n.X, Y = n.Y, Z = n.Z, Kind = n.Kind };
        foreach (var s in read.Segments)
            if (!_segments.ContainsKey(s.Id) && _nodes.TryGetValue(s.From, out var from) && _nodes.TryGetValue(s.To, out var to))
            {
                var part = s.Mid is { } m ? TrackPart.Through((from.X, from.Z), m, (to.X, to.Z)) : TrackPart.Straight((from.X, from.Z), (to.X, to.Z));
                Attach(new TrackSegment { Id = s.Id, From = from, To = to, Part = part, TrackType = s.Type, Tile = tile });
            }
    }

    /// A tile read now, if it has a file and isn't yet (after what's being read and written before it): before a change saves it.
    private void EnsureLoaded(Tile tile)
    {
        if (IsLoaded(tile) || _unreadable.Contains(tile))
            return;
        Flush();
        try
        {
            TakeIn(tile, ReadTile(_files[tile]));
        }
        catch (Exception)
        {
            _unreadable.Add(tile);
        }
    }

    /// A tile let go: its segments, and any node left with none.
    private void LetGo(Tile tile)
    {
        if (_tileSegments.TryGetValue(tile, out var segments))
            foreach (var segment in segments.ToList())
            {
                Detach(segment);
                foreach (var end in (ReadOnlySpan<TrackNode>)[segment.From, segment.To])
                    if (end.Segments.Count == 0)
                        _nodes.Remove(end.Id);
            }

        _tileSegments.Remove(tile);
        _loadedTiles.Remove(tile);
    }

    // --- Saving. ---

    /// The tiles given read if they weren't, then saved, and the next ids with them.
    private void SaveTiles(IEnumerable<Tile> tiles)
    {
        var list = tiles.ToList();
        foreach (var tile in list)
            EnsureLoaded(tile);
        foreach (var tile in list)
            SaveTile(tile);
        Write(IdsFile, string.Create(CultureInfo.InvariantCulture,
            $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<TrackIds NextNode=\"{_nextNodeId}\" NextSegment=\"{_nextSegmentId}\" />\r\n"));
    }

    /// A tile's file written again with the segments in it and their nodes, in the background.
    private void SaveTile(Tile tile)
    {
        if (_unreadable.Contains(tile))
            return;
        var c = CultureInfo.InvariantCulture;
        var segments = (_tileSegments.TryGetValue(tile, out var set) ? set : []).OrderBy(s => s.Id).ToList();
        var nodes = segments.SelectMany(s => (TrackNode[])[s.From, s.To]).Distinct().OrderBy(n => n.Id).ToList();
        var text = new StringBuilder();
        text.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n");
        text.Append(c, $"<TrackDatabase Region=\"{System.Security.SecurityElement.Escape(RegionOf(tile))}\" Tile=\"{TileFiles.NameOf(tile)}\" Version=\"2\">\r\n\r\n");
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

        var file = FileOf(tile);
        _files[tile] = file;
        _loadedTiles.Add(tile);
        _writing.AddOrUpdate(tile, 1, (_, n) => n + 1);
        Write(file, text.ToString(), tile);
    }

    /// A file written in the background (after what's written before it): to a file beside it, then put in its place; the tile it's
    /// for, if it's one, marked written when it's done.
    private void Write(string file, string content, Tile? tile = null) =>
        _io = _io.ContinueWith(previous =>
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var temporary = file + ".part";
                File.WriteAllText(temporary, content, new UTF8Encoding(false));
                File.Move(temporary, file, true);
            }
            finally
            {
                if (tile is { } t && _writing.AddOrUpdate(t, 0, (_, n) => n - 1) <= 0)
                    _writing.TryRemove(t, out _);
            }
        }, TaskScheduler.Default);

    // --- Changing the track. ---

    /// A change begun: what's added, taken away and moved from now on is kept in it.
    public void Begin() => _change = new TrackChange();

    /// The change finished and the tiles it touched saved; the change, or null if it changed nothing.
    public TrackChange? End()
    {
        var change = _change;
        _change = null;
        if (change is null || change.Empty)
            return null;
        SaveTiles(change.Tiles());
        return change;
    }

    public TrackNode NewNode(double x, double y, double z)
    {
        var node = new TrackNode { Id = _nextNodeId++, X = x, Y = y, Z = z };
        _nodes[node.Id] = node;
        _change?.AddedNodes.Add(node);
        return node;
    }

    public void AddSegment(TrackSegment segment)
    {
        Attach(segment);
        _change?.Added.Add(segment);
    }

    public void RemoveSegment(TrackSegment segment)
    {
        Detach(segment);
        if (_change is { } change && !change.Added.Remove(segment))
            change.Removed.Add(segment);
    }

    public void RemoveNode(TrackNode node)
    {
        _nodes.Remove(node.Id);
        if (_change is { } change && !change.AddedNodes.Remove(node))
            change.RemovedNodes.Add(node);
    }

    public void MoveNode(TrackNode node, double x, double y, double z)
    {
        if (_change is { } change)
            change.Moved[node] = (change.Moved.TryGetValue(node, out var known) ? known.Before : (node.X, node.Y, node.Z), (x, y, z));
        (node.X, node.Y, node.Z) = (x, y, z);
    }

    /// Parts one after another laid as segments of a kind of track: each split where it crosses a tile's edge (a tile-edge node
    /// there), from a node (or a new one where the first starts), through a new node between each, to a node (or a new one where the
    /// last ends), new nodes at the height given. Where a part's marked inner, the node after it is a joint.
    public void LayChain(Func<double, double, double> heightAt, List<TrackPart> parts, TrackNode? from, TrackNode? to, string trackType, bool[]? inner = null)
    {
        var pieces = new List<(TrackPart Part, NodeKind After)>();
        for (var i = 0; i < parts.Count; i++)
        {
            var split = TrackGeometry.SplitAtTiles(parts[i]);
            for (var k = 0; k < split.Count; k++)
                pieces.Add((split[k], k < split.Count - 1 ? NodeKind.TileEdge
                    : inner is not null && i < inner.Length && inner[i] ? NodeKind.Joint : NodeKind.Placed));
        }

        if (pieces.Count == 0)
            return;
        TrackNode Make((double X, double Z) p) => NewNode(p.X, heightAt(p.X, p.Z), p.Z);
        var at = from ?? Make(pieces[0].Part.From);
        for (var k = 0; k < pieces.Count; k++)
        {
            var part = pieces[k].Part;
            var next = k == pieces.Count - 1 && to is not null ? to : Make(part.To);
            if (next.Kind == NodeKind.Placed && next != to)
                next.Kind = pieces[k].After;
            // (The ends exactly on the nodes.)
            part = part.Curve ? part with { From = (at.X, at.Z), To = (next.X, next.Z) } : TrackPart.Straight((at.X, at.Z), (next.X, next.Z));
            var (i, j) = TrackGeometry.TileOf(part.At(0.5));
            AddSegment(new TrackSegment { Id = _nextSegmentId++, From = at, To = next, Part = part, TrackType = trackType, Tile = new Tile(i, j) });
            at = next;
        }
    }

    /// A change undone, and the tiles it touched saved.
    public void Undo(TrackChange change)
    {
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
        SaveTiles(change.Tiles());
    }

    /// A change undone made again, and the tiles it touched saved.
    public void Redo(TrackChange change)
    {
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
        SaveTiles(change.Tiles());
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
}
