using System.Globalization;

namespace Highball.World;

/// The milepost signs by the track (SignMeshes.Milepost, standing by it: RouteObject.ByTrack), each the mark of its number at its place
/// on the track it stands beside, as a railroad's mileposts are: found on a segment by how far along it its sign stands (its number the
/// last line of its text), and on every track of its line running beside that one (one sign for them all). Worked out a tile at a time, the first time a segment there's asked for (with its eight neighbours': a sign
/// beside a segment may stand over a tile's edge), and again only once the track or its objects change.
public sealed class Mileposts(TrackNetwork network)
{
    /// A milepost on a segment: how far along it (a share of it, as its part has it), its number, and the letters over it (the line
    /// it's numbered along).
    public readonly record struct Post(double T, double Number, string Line);

    /// How far beside the track a sign stands by another can be for the sign to be its too (metres), and how near a sign of its own with
    /// the same number has to be to be the one it goes by instead.
    private const double BesideReach = 30.0, OwnReach = 100.0;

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
            Add(beside.Segment, new Post(beside.T, number, LineOf(o.Text)));

            // (The tracks running the same way abreast of it there, of the same line.)
            var foot = beside.Segment.Part.At(beside.T);
            foreach (var segment in network.SegmentsNear(foot, BesideReach))
            {
                if (segment == beside.Segment || segment.Name is not null && beside.Segment.Name is not null && segment.Name != beside.Segment.Name)
                    continue;
                var t = segment.Part.NearestShare(foot);
                var (p, way) = (segment.Part.At(t), segment.Part.DirectionAt(t));
                var abreast = Math.Abs((foot.X - p.X) * way.X + (foot.Z - p.Z) * way.Z) < 0.5;
                if (abreast && Math.Abs(way.X * beside.Way.X + way.Z * beside.Way.Z) > 0.95 && !HasOwn(segment, o, number))
                    Add(segment, new Post(t, number, LineOf(o.Text)));
            }
        }
    }

    private void Add(TrackSegment segment, Post post)
    {
        if (!_posts.TryGetValue(segment, out var posts))
            _posts[segment] = posts = [];
        posts.Add(post);
    }

    /// Whether a sign with the same number as another, near it, stands by a segment (or one it leads on to) itself.
    private bool HasOwn(TrackSegment segment, RouteObject sign, double number)
    {
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
                if (network.TileObjects.TryGetValue(new Tile(sign.Tile.I + di, sign.Tile.J + dj), out var objects))
                    foreach (var o in objects.Values)
                        if (o.Id != sign.Id && o.Kind == ObjectKind.Sign && o.Model == SignMeshes.Milepost && NumberOf(o.Text) == number
                            && Math.Abs(o.X - sign.X) + Math.Abs(o.Z - sign.Z) < OwnReach && network.TrackBeside(o)?.Segment is { } own
                            && (own == segment || segment.From.Segments.Contains(own) || segment.To.Segments.Contains(own)))
                            return true;
        return false;
    }

    /// A milepost sign's letters: its text over its number.
    public static string LineOf(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(' ', lines[..^1]);
    }

    /// A milepost sign's number: the last line of its text, as a number; none where it isn't one.
    public static double? NumberOf(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length > 0 && double.TryParse(lines[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
    }
}
