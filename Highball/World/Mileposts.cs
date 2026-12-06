using System.Globalization;

namespace Highball.World;

/// The milepost signs by the track (SignMeshes.Milepost, standing by it: RouteObject.ByTrack), each the mark of its number at its place
/// on the track it stands beside, as a railroad's mileposts are: found on a segment by how far along it its sign stands (its number the
/// last line of its text). Worked out a tile at a time, the first time a segment there's asked for (with its eight neighbours': a sign
/// beside a segment may stand over a tile's edge), and again only once the track or its objects change.
public sealed class Mileposts(TrackNetwork network)
{
    /// A milepost on a segment: how far along it (a share of it, as its part has it) and its number.
    public readonly record struct Post(double T, double Number);

    private readonly Dictionary<TrackSegment, List<Post>> _posts = [];
    private readonly HashSet<Tile> _done = [];
    private (int Track, int Objects) _version = (-1, -1);

    /// The mileposts on a segment, in no order.
    public IReadOnlyList<Post> On(TrackSegment segment)
    {
        if (_version != (network.Version, network.ObjectsVersion))
        {
            _posts.Clear();
            _done.Clear();
            _version = (network.Version, network.ObjectsVersion);
        }

        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
                Index(new Tile(segment.Tile.I + di, segment.Tile.J + dj));
        return _posts.TryGetValue(segment, out var posts) ? posts : [];
    }

    private void Index(Tile tile)
    {
        if (!_done.Add(tile) || !network.TileObjects.TryGetValue(tile, out var objects))
            return;
        foreach (var o in objects.Values)
        {
            if (o.Kind != ObjectKind.Sign || o.Model != SignMeshes.Milepost || NumberOf(o.Text) is not { } number
                || network.TrackBeside(o) is not { } beside)
                continue;
            if (!_posts.TryGetValue(beside.Segment, out var posts))
                _posts[beside.Segment] = posts = [];
            posts.Add(new Post(beside.T, number));
        }
    }

    /// A milepost sign's number: the last line of its text, as a number; none where it isn't one.
    public static double? NumberOf(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length > 0 && double.TryParse(lines[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
    }
}
