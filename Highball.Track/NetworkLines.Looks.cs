namespace Highball.Track;

/// How a stretch of track looks, as chosen by hand (TrackTags.Ballast, RailSide, RailTop, Mat): null where it's left as all track is.
public readonly record struct TrackLook(string? Ballast, string? RailSide, string? RailTop, bool Mat)
{
    public bool IsDefault => Ballast is null && RailSide is null && RailTop is null && !Mat;
}

/// Each line's look along it, from the ways it was built from: the stretch between two of its nodes takes the look of the way both
/// are on. Worked out from the ways after the build, so a look never changes the lines themselves (it's no part of what joins ways
/// into one line: different looks along one line would cut it, and move it).
public sealed partial class NetworkLines
{
    private Dictionary<long, List<Way>>? _lookWays;
    private readonly Dictionary<NetworkLine, TrackLook[]?> _looks = [];
    private readonly object _looksGate = new();

    /// The look of each segment of a line (point i to i + 1); null if all of it is as all track is.
    public TrackLook[]? LooksOf(NetworkLine line)
    {
        if (!line.Rail || line.Count < 2)
            return null;
        lock (_looksGate)
        {
            if (_looks.TryGetValue(line, out var known))
                return known;
            _lookWays ??= LookWays();
            var looks = _lookWays.Count == 0 ? null : Looks(line);
            _looks[line] = looks;
            return looks;
        }
    }

    /// The look at a segment of a line.
    public TrackLook LookAt(NetworkLine line, int segment) =>
        LooksOf(line) is { } looks ? looks[Math.Clamp(segment, 0, looks.Length - 1)] : default;

    private static TrackLook LookOf(Way way)
    {
        string? Tag(string name) => way.Tags.TryGetValue(name, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
        return new TrackLook(Tag(TrackTags.Ballast), Tag(TrackTags.RailSide), Tag(TrackTags.RailTop), way.Tags.TryGetValue(TrackTags.Mat, out var mat) && mat == "yes");
    }

    /// The rail ways with a look of their own, by each of their nodes.
    private Dictionary<long, List<Way>> LookWays()
    {
        var byNode = new Dictionary<long, List<Way>>();
        foreach (var way in _input.Ways)
        {
            if (!way.Rail || LookOf(way).IsDefault)
                continue;
            foreach (var node in way.Nodes)
            {
                if (!byNode.TryGetValue(node, out var list))
                    byNode[node] = list = [];
                list.Add(way);
            }
        }

        return byNode;
    }

    private TrackLook[]? Looks(NetworkLine line)
    {
        var looks = new TrackLook[line.Count - 1];
        var nodes = line.Nodes.OrderBy(n => n.Point).ToList();
        var any = false;
        for (var i = 0; i + 1 < nodes.Count; i++)
        {
            var (a, b) = (nodes[i], nodes[i + 1]);
            if (b.Point <= a.Point || !_lookWays!.TryGetValue(a.Node, out var ways))
                continue;
            if (ways.FirstOrDefault(w => w.Nodes.Contains(b.Node)) is not { } way)
                continue;
            var look = LookOf(way);
            for (var p = a.Point; p < b.Point && p < looks.Length; p++)
                looks[p] = look;
            // (Past the line's first and last nodes, it runs on as the stretch next to them does.)
            if (i == 0)
                for (var p = 0; p < a.Point; p++)
                    looks[p] = look;
            if (i + 2 == nodes.Count)
                for (var p = b.Point; p < looks.Length; p++)
                    looks[p] = look;
            any = true;
        }

        return any ? looks : null;
    }
}
