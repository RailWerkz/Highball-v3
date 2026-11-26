using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Highball.World;

namespace Highball.Editor;

/// The track's files, a tile at a time: each tile with track has its own file in its region's Track folder, named as the tile is
/// (Tile_+IIII_+JJJJ.xml), holding the segments in that tile and the nodes they run between (a node on a tile's edge in both tiles'
/// files). The next free ids are kept for the whole route in TrackIds.xml, so a tile can be read without the rest.
///
/// Which tiles have a file is found when the editor opens (their names only). In 3D the tiles near the camera (as far as the view
/// reaches, and one more) are read in the background and taken in; tiles left well behind are let go, unless something still holds
/// them (what can be undone or redone, what's selected, what a line being laid starts or ends at). A change saves just the tiles it
/// touched, after reading any of them not read yet, so nothing in a file is ever lost. Reading and writing go one after another.
///
///   <TrackDatabase Region="Midwest" Tile="Tile_+0500_+0217" Version="2">
///     <TrackDatabase.Nodes> <Node Id Position Kind? /> … </TrackDatabase.Nodes>
///     <TrackDatabase.Segments> <Segment Id From To TrackType MidPoint? /> … </TrackDatabase.Segments>
///   </TrackDatabase>
public sealed partial class EditorScreen
{
    private const string TrackFolderName = "Track", TrackIdsFileName = "TrackIds.xml";

    /// What a tile's file holds, read.
    private sealed record TileTrack(List<(int Id, double X, double Y, double Z, NodeKind Kind)> Nodes,
        List<(int Id, int From, int To, (double X, double Z)? Mid, string Type)> Segments);

    /// The segments in each tile taken in; the tiles taken in; every tile with a file (and the file); tiles whose file couldn't be read
    /// (never written, so it isn't lost); tiles being read.
    private readonly Dictionary<Tile, HashSet<TrackSegment>> _tileSegments = [];
    private readonly HashSet<Tile> _loadedTiles = [];
    private readonly Dictionary<Tile, string> _trackFiles = [];
    private readonly HashSet<Tile> _unreadableTiles = [];
    private readonly HashSet<Tile> _loadingTiles = [];
    private readonly ConcurrentQueue<(Tile Tile, TileTrack? Read)> _readTiles = new();
    private readonly Dictionary<Tile, string> _tileRegions = [];

    /// Reading and writing, one after another.
    private Task _trackIo = Task.CompletedTask;

    /// The tile the camera was in, and how many tiles round it were wanted, when the tiles were last chosen.
    private (Tile Tile, int Reach)? _streamedAt;

    /// The segments in tiles on screen this frame, and their nodes: all that's drawn and picked.
    private readonly List<TrackSegment> _visibleSegments = [];
    private readonly HashSet<TrackNode> _visibleNodes = [];

    private static string TrackIdsFile => Path.Combine(TileFiles.RouteFolder, TrackIdsFileName);

    /// The region a tile's track is filed in: the one its middle's in, or the nearest.
    private string RegionOfTile(Tile tile)
    {
        if (_tileRegions.TryGetValue(tile, out var known))
            return known;
        var region = _regions.Of(tile);
        if (region.Length == 0)
            region = _regions.Nearest((tile.I + 0.5) * Tiles.Size, (tile.J + 0.5) * Tiles.Size);
        return _tileRegions[tile] = region;
    }

    private string TileTrackFile(Tile tile) =>
        Path.Combine(TileFiles.RouteFolder, _regions.FolderOf(RegionOfTile(tile)), TrackFolderName, TileFiles.NameOf(tile) + ".xml");

    private static Tile? TileOfName(string name)
    {
        var parts = name.Split('_');
        return parts.Length == 3 && parts[0] == "Tile" &&
               int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i) &&
               int.TryParse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var j)
            ? new Tile(i, j) : null;
    }

    private bool IsLoaded(Tile tile) => _loadedTiles.Contains(tile) || !_trackFiles.ContainsKey(tile);

    /// On opening the editor: every tile with a file found, and the next ids read.
    private void OpenTrack()
    {
        _nodes.Clear();
        _segments.Clear();
        _tileSegments.Clear();
        _loadedTiles.Clear();
        _trackFiles.Clear();
        _unreadableTiles.Clear();
        _loadingTiles.Clear();
        _tileRegions.Clear();
        _streamedAt = null;

        foreach (var region in _regions.Names)
        {
            var folder = Path.Combine(TileFiles.RouteFolder, _regions.FolderOf(region), TrackFolderName);
            if (!Directory.Exists(folder))
                continue;
            foreach (var file in Directory.EnumerateFiles(folder, "Tile_*.xml"))
                if (TileOfName(Path.GetFileNameWithoutExtension(file)) is { } tile)
                    _trackFiles[tile] = file;
        }

        ReadIds();
    }

    /// The next free ids, from TrackIds.xml (none yet: from 1).
    private void ReadIds()
    {
        (_nextNodeId, _nextSegmentId) = (1, 1);
        if (!File.Exists(TrackIdsFile))
            return;
        var root = XDocument.Load(TrackIdsFile).Root!;
        (_nextNodeId, _nextSegmentId) = ((int)root.Attribute("NextNode")!, (int)root.Attribute("NextSegment")!);
    }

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

    private static Part SegmentPart(TrackNode from, TrackNode to, (double X, double Z)? mid) =>
        mid is { } m ? Part.Through((from.X, from.Z), m, (to.X, to.Z)) : Part.Straight((from.X, from.Z), (to.X, to.Z));

    /// A tile's file, read, taken in: its nodes (one node however many tiles' files it's in) and segments.
    private void TakeIn(Tile tile, TileTrack read)
    {
        _loadedTiles.Add(tile);
        foreach (var n in read.Nodes)
            if (!_nodes.ContainsKey(n.Id))
                _nodes[n.Id] = new TrackNode { Id = n.Id, X = n.X, Y = n.Y, Z = n.Z, Kind = n.Kind };
        foreach (var s in read.Segments)
            if (!_segments.ContainsKey(s.Id) && _nodes.TryGetValue(s.From, out var from) && _nodes.TryGetValue(s.To, out var to))
                Attach(new TrackSegment { Id = s.Id, From = from, To = to, Part = SegmentPart(from, to, s.Mid), TrackType = s.Type, Tile = tile });
    }

    /// A tile read now, if it has a file and isn't yet (after what's being read and written before it): before a change saves it.
    private void EnsureLoaded(Tile tile)
    {
        if (IsLoaded(tile) || _unreadableTiles.Contains(tile))
            return;
        WaitTrackIo();
        try
        {
            TakeIn(tile, ReadTile(_trackFiles[tile]));
        }
        catch (Exception)
        {
            _unreadableTiles.Add(tile);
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

    /// The tiles something still holds: what can be undone or redone, what's selected, what a line being laid starts or ends at.
    private HashSet<Tile> HeldTiles()
    {
        var held = new HashSet<Tile>();
        foreach (var change in _undo.Concat(_redo))
            held.UnionWith(change.Tiles());
        void Node(TrackNode? node)
        {
            if (node is not null)
                held.UnionWith(node.Segments.Select(s => s.Tile));
        }

        Node(_selected);
        Node(_layFrom);
        foreach (var node in _layingTo)
            Node(node);
        foreach (var node in _joinEnds)
            Node(node);
        if (_selectedRun is { } run)
            held.UnionWith(run.Select(s => s.Tile));
        return held;
    }

    /// Once a frame in 3D: tiles read in the background taken in; and when the camera's moved into another tile (or the view reaches
    /// further or nearer), the tiles near it with files read, and tiles well behind let go.
    private void StreamTrack(TerrainSource source)
    {
        while (_readTiles.TryDequeue(out var done))
        {
            _loadingTiles.Remove(done.Tile);
            if (done.Read is null)
                _unreadableTiles.Add(done.Tile);
            else if (!_loadedTiles.Contains(done.Tile))
                TakeIn(done.Tile, done.Read);
        }

        var (cx, cz) = ToRoute(source, _camera.X, _camera.Z);
        var (ci, cj) = TileOf((cx, cz));
        var reach = (int)Math.Ceiling(Math.Min(_viewLimit, 200000.0) / Tiles.Size) + 1;
        var at = (new Tile(ci, cj), reach);
        if (_streamedAt == at)
            return;
        _streamedAt = at;

        for (var dj = -reach; dj <= reach; dj++)
            for (var di = -reach; di <= reach; di++)
            {
                var tile = new Tile(ci + di, cj + dj);
                if (!_trackFiles.TryGetValue(tile, out var file) || IsLoaded(tile) || _loadingTiles.Contains(tile) || _unreadableTiles.Contains(tile))
                    continue;
                _loadingTiles.Add(tile);
                _trackIo = _trackIo.ContinueWith(_ =>
                {
                    try
                    {
                        _readTiles.Enqueue((tile, ReadTile(file)));
                    }
                    catch (Exception)
                    {
                        _readTiles.Enqueue((tile, null));
                    }
                }, TaskScheduler.Default);
            }

        var far = _loadedTiles.Where(t => Math.Max(Math.Abs(t.I - ci), Math.Abs(t.J - cj)) > reach + 2).ToList();
        if (far.Count == 0)
            return;
        var held = HeldTiles();
        foreach (var tile in far)
            if (!held.Contains(tile))
                LetGo(tile);
    }

    /// The segments and nodes in tiles on screen this frame (in front of the camera, inside the view, within the view's reach).
    private void CollectVisible(TerrainSource source, float2 size)
    {
        _visibleSegments.Clear();
        _visibleNodes.Clear();
        foreach (var (tile, segments) in _tileSegments)
        {
            if (segments.Count == 0 || !TileInView(tile, source, size))
                continue;
            foreach (var segment in segments)
            {
                _visibleSegments.Add(segment);
                _visibleNodes.Add(segment.From);
                _visibleNodes.Add(segment.To);
            }
        }
    }

    /// Whether any of a tile could be on screen: near enough, and not wholly behind the camera or off one side of the view (its
    /// corners from 300 m under the ground at its middle to 300 m over).
    private bool TileInView(Tile tile, TerrainSource source, float2 size)
    {
        var (x0, z0) = FromRoute(source, (tile.I * Tiles.Size, -(tile.J + 1) * Tiles.Size));
        var (x1, z1) = (x0 + Tiles.Size, z0 + Tiles.Size);
        var dx = Math.Max(0.0, Math.Max(x0 - _camera.X, _camera.X - x1));
        var dz = Math.Max(0.0, Math.Max(z0 - _camera.Z, _camera.Z - z1));
        if (dx * dx + dz * dz > _viewLimit * _viewLimit)
            return false;
        var h = source.HeightAt((x0 + x1) * 0.5, (z0 + z1) * 0.5);
        var (f, r, u) = (_camera.Forward, _camera.Right, _camera.Up);
        var tanY = MathF.Tan(_camera.FieldOfView * 0.5f) * 1.1f;
        var tanX = tanY * size.X / size.Y;
        int behind = 0, left = 0, right = 0, below = 0, above = 0;
        foreach (var x in (ReadOnlySpan<double>)[x0, x1])
            foreach (var z in (ReadOnlySpan<double>)[z0, z1])
                foreach (var y in (ReadOnlySpan<double>)[h - 300.0, h + 300.0])
                {
                    var (rx, ry, rz) = ((float)(x - _camera.X), (float)(y - _camera.Y), (float)(z - _camera.Z));
                    var along = rx * f.X + ry * f.Y + rz * f.Z;
                    if (along <= 0.01f)
                    {
                        behind++;
                        continue;
                    }

                    var side = rx * r.X + ry * r.Y + rz * r.Z;
                    var up = rx * u.X + ry * u.Y + rz * u.Z;
                    if (side > along * tanX) right++;
                    if (side < -along * tanX) left++;
                    if (up > along * tanY) above++;
                    if (up < -along * tanY) below++;
                }

        return behind < 8 && left < 8 && right < 8 && above < 8 && below < 8;
    }

    /// A tile's file written again with the segments in it and their nodes, in the background (after what's read and written before
    /// it): to a file beside it, then put in its place.
    private void SaveTile(Tile tile)
    {
        if (_unreadableTiles.Contains(tile))
            return;
        var c = CultureInfo.InvariantCulture;
        var segments = (_tileSegments.TryGetValue(tile, out var set) ? set : []).OrderBy(s => s.Id).ToList();
        var nodes = segments.SelectMany(s => (TrackNode[])[s.From, s.To]).Distinct().OrderBy(n => n.Id).ToList();
        var region = RegionOfTile(tile);
        var text = new StringBuilder();
        text.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n");
        text.Append(c, $"<TrackDatabase Region=\"{System.Security.SecurityElement.Escape(region)}\" Tile=\"{TileFiles.NameOf(tile)}\" Version=\"2\">\r\n\r\n");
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

        var (file, content) = (TileTrackFile(tile), text.ToString());
        _trackFiles[tile] = file;
        _loadedTiles.Add(tile);
        Write(file, content);
    }

    /// What's being read and written finished (one that failed doesn't stop it).
    private void WaitTrackIo()
    {
        try
        {
            _trackIo.Wait();
        }
        catch (AggregateException)
        {
        }
    }

    /// The next free ids written.
    private void SaveIds() =>
        Write(TrackIdsFile, string.Create(CultureInfo.InvariantCulture,
            $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<TrackIds NextNode=\"{_nextNodeId}\" NextSegment=\"{_nextSegmentId}\" />\r\n"));

    private void Write(string file, string content) =>
        _trackIo = _trackIo.ContinueWith(_ =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temporary = file + ".part";
            File.WriteAllText(temporary, content, new UTF8Encoding(false));
            File.Move(temporary, file, true);
        }, TaskScheduler.Default);

    /// The tiles a change touched read if they weren't, then saved, and the next ids with them.
    private void SaveTiles(IEnumerable<Tile> tiles)
    {
        var list = tiles.ToList();
        foreach (var tile in list)
            EnsureLoaded(tile);
        foreach (var tile in list)
            SaveTile(tile);
        SaveIds();
    }
}
