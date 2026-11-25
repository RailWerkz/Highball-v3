using System.Globalization;
using System.Text;
using System.Xml.Linq;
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
    }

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

    /// Parts one after another laid as segments: from a node (or a new one where the first starts), through a new node between each,
    /// to a node (or a new one where the last ends); then the regions they're in saved.
    private void LayChain(TerrainSource source, List<Part> parts, TrackNode? from, TrackNode? to)
    {
        if (parts.Count == 0)
            return;
        var regions = new HashSet<string>();
        var at = from ?? NewNode(source, parts[0].From);
        for (var k = 0; k < parts.Count; k++)
        {
            var part = parts[k];
            var next = k == parts.Count - 1 && to is not null ? to : NewNode(source, part.To);
            // (The ends exactly on the nodes.)
            part = part.Curve ? part with { From = (at.X, at.Z), To = (next.X, next.Z) } : Part.Straight((at.X, at.Z), (next.X, next.Z));
            var middle = part.At(0.5);
            var segment = new TrackSegment { Id = _nextSegmentId++, From = at, To = next, Part = part, TrackType = _trackType, Region = _regions.Nearest(middle.X, -middle.Z) };
            _segments[segment.Id] = segment;
            at.Segments.Add(segment);
            next.Segments.Add(segment);
            regions.Add(segment.Region);
            at = next;
        }

        foreach (var region in regions)
            SaveTrack(region);
    }

    private TrackNode NewNode(TerrainSource source, (double X, double Z) p)
    {
        var (x, z) = FromRoute(source, p);
        var node = new TrackNode { Id = _nextNodeId++, X = p.X, Y = source.HeightAt(x, z), Z = p.Z };
        _nodes[node.Id] = node;
        return node;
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
                    nodes[id] = _nodes.TryGetValue(id, out var known) ? known : new TrackNode { Id = id, X = p[0], Y = p[1], Z = -p[2] };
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
            text.Append(c, $"    <Node Id=\"{n.Id}\" Position=\"{n.X:0.000} {n.Y:0.000} {-n.Z:0.000}\" />\r\n");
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
