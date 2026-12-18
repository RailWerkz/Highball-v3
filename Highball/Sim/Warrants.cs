using Highball.World;

namespace Highball.Sim;

/// What a warrant lets its train do in its limits: go from the one to the other (Proceed), or work in them either way (WorkBetween).
public enum WarrantWork : byte { Proceed, WorkBetween }

/// A piece of a segment's track: from so far along it to so far (metres from its From node).
public readonly record struct TrackSpan(int Segment, double Lo, double Hi);

/// A track warrant: authority for a train on the main track of a line between two of its locations (each a LineLocation's id and its
/// name as it's written), on a track (its number; empty, the line's only main), to go from the one to the other or work between them,
/// joint with another train (its id; -1, none) holding a warrant over the same track; when it was issued, the track it covers, and
/// whether the train's been in its limits yet.
public sealed record TrackWarrant(int Id, int Train, int From, int To, string FromName, string ToName, string Line, string Track, WarrantWork Work, int Joint,
    string Issued, TrackSpan[] Spans, bool Entered = false);

/// The main track between places on a line, as a crew reads its limits: found by following it (its tiles read in as it goes), never
/// through a switch the way a train can't go, and only on the line's main track (of one number, where it's given).
public static class TrackSpans
{
    /// How far from a place the main track may be and still be its (metres: a siding's location, on the siding beside the main).
    private const double OnTrack = 15.0;

    /// The furthest it follows the track (metres), and the most places it stops at on the way.
    private const double Furthest = 500_000.0;
    private const int MostSteps = 200_000;

    private static bool Fits(TrackSegment segment, string line, string? track) =>
        segment.TrackType == "Main" && (line.Length == 0 || string.Equals(segment.Name, line, StringComparison.OrdinalIgnoreCase))
                                    && (track is null || (segment.Number ?? "") == track);

    /// The main track nearest a place (its tiles read in), and how far along it the place is; none within OnTrack.
    public static (TrackSegment Segment, double Along)? Place(TrackNetwork network, (double X, double Z) at, string line, string? track)
    {
        TrackSegment? best = null;
        var nearest = OnTrack;
        foreach (var segment in network.SegmentsNear(Tiles.Under(at)))
            if (Fits(segment, line, track) && segment.Part.DistanceTo(at) is var d && d < nearest)
                (best, nearest) = (segment, d);
        return best is null ? null : (best, best.Part.NearestShare(at) * best.Part.Length);
    }

    /// The track numbers of the main near some places (empty: a main with none).
    public static List<string> Tracks(TrackNetwork network, IEnumerable<(double X, double Z)> places, string line)
    {
        var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var at in places)
            foreach (var segment in network.SegmentsNear(Tiles.Under(at)))
                if (Fits(segment, line, null) && segment.Part.DistanceTo(at) < OnTrack)
                    found.Add(segment.Number ?? "");
        return [.. found];
    }

    /// The way a train leaves a node along a segment (unit), and the way it comes to one along it.
    private static (double X, double Z) Leaving(TrackSegment segment, TrackNode node)
    {
        if (node == segment.From)
            return segment.Part.DirectionAt(0.0);
        var (x, z) = segment.Part.DirectionAt(1.0);
        return (-x, -z);
    }

    private static (double X, double Z) Coming(TrackSegment segment, TrackNode node)
    {
        var (x, z) = Leaving(segment, node);
        return (-x, -z);
    }

    /// The shortest way along the line's main from one place on it to another: how long, and the track it covers.
    public static (double Length, List<TrackSpan> Spans)? Between(TrackNetwork network, (TrackSegment Segment, double Along) from,
        (TrackSegment Segment, double Along) to, string line, string? track)
    {
        if (from.Segment == to.Segment)
            return (Math.Abs(to.Along - from.Along),
                [new TrackSpan(from.Segment.Id, Math.Min(from.Along, to.Along), Math.Max(from.Along, to.Along))]);

        // (Each state: a node come to along a segment. Its tiles read in as it's come to.)
        var best = new Dictionary<(int Node, int Via), double>();
        var back = new Dictionary<(int Node, int Via), (int Node, int Via)>();
        var nodes = new Dictionary<int, TrackNode>();
        var read = new HashSet<Tile>();
        var queue = new PriorityQueue<(TrackNode Node, TrackSegment Via), double>();
        var start = from.Segment;
        void Push(TrackNode node, TrackSegment via, double d, (int, int)? before)
        {
            var key = (node.Id, via.Id);
            if (best.TryGetValue(key, out var had) && had <= d)
                return;
            best[key] = d;
            nodes[node.Id] = node;
            if (before is { } b)
                back[key] = b;
            else
                back.Remove(key);
            queue.Enqueue((node, via), d);
        }

        Push(start.To, start, start.Part.Length - from.Along, null);
        Push(start.From, start, from.Along, null);
        (double Length, (int Node, int Via) At, TrackNode Node)? done = null;
        for (var steps = 0; queue.TryDequeue(out var state, out var d) && steps < MostSteps; steps++)
        {
            if (done is { } finished && d >= finished.Length || d > Furthest)
                break;
            var (node, via) = state;
            if (best[(node.Id, via.Id)] < d)
                continue;
            var tile = Tiles.Under((node.X, node.Z));
            if (read.Add(tile))
                network.SegmentsNear(tile);
            var coming = Coming(via, node);
            foreach (var next in node.Segments)
            {
                if (next == via || !Fits(next, line, track))
                    continue;
                var leaving = Leaving(next, node);
                if (coming.X * leaving.X + coming.Z * leaving.Z < 0.5)
                    continue;
                if (next == to.Segment)
                {
                    var length = d + (node == next.From ? to.Along : next.Part.Length - to.Along);
                    if (done is not { } so || length < so.Length)
                        done = (length, (node.Id, via.Id), node);
                    continue;
                }

                Push(next.From == node ? next.To : next.From, next, d + next.Part.Length, (node.Id, via.Id));
            }
        }

        if (done is not { } way)
            return null;
        var spans = new List<TrackSpan>
        {
            way.Node == to.Segment.From ? new TrackSpan(to.Segment.Id, 0.0, to.Along) : new TrackSpan(to.Segment.Id, to.Along, to.Segment.Part.Length),
        };
        var at = way.At;
        while (true)
        {
            if (back.TryGetValue(at, out var before))
            {
                if (network.Segments.TryGetValue(at.Via, out var whole))
                    spans.Add(new TrackSpan(whole.Id, 0.0, whole.Part.Length));
                at = before;
                continue;
            }

            // (The first: from the place to the node it left by.)
            spans.Add(at.Node == start.To.Id ? new TrackSpan(start.Id, from.Along, start.Part.Length) : new TrackSpan(start.Id, 0.0, from.Along));
            break;
        }

        return (way.Length, spans);
    }

    /// A warrant's limits: the main between two locations' points; none if there's no such track.
    public static TrackSpan[]? Limits(TrackNetwork network, LineLocation from, LineLocation to, string line, string? track)
    {
        (double Length, List<TrackSpan> Spans)? longest = null;
        if (Place(network, from.At, line, track) is { } p && Place(network, to.At, line, track) is { } q && Between(network, p, q, line, track) is { } way)
            longest = way;
        return longest?.Spans.ToArray();
    }

    /// A stretch of dark territory: the main from one place to another, on the track nearest the first.
    public static TrackSpan[] Stretch(TrackNetwork network, DarkStretch stretch)
    {
        if (Place(network, stretch.From, stretch.Line, null) is not { } p)
            return [];
        var track = p.Segment.Number ?? "";
        return Place(network, stretch.To, stretch.Line, track) is { } q && Between(network, p, q, stretch.Line, track) is { } way ? [.. way.Spans] : [];
    }

    /// Spans kept by segment: each segment's pieces.
    public static Dictionary<int, List<(double Lo, double Hi)>> BySegment(IEnumerable<TrackSpan> spans)
    {
        var by = new Dictionary<int, List<(double Lo, double Hi)>>();
        foreach (var s in spans)
            if (by.TryGetValue(s.Segment, out var on))
                on.Add((s.Lo, s.Hi));
            else
                by[s.Segment] = [(s.Lo, s.Hi)];
        return by;
    }
}

/// Track warrants (the host's; a joined player's copy has the host's, Protocol.WriteWarrants), and the dark territory they're needed in
/// (the line data's stretches: World.DarkStretch). In dark territory a train needs a warrant over the main track it runs on: its PTC
/// stops it, and its AI crew stops, where the track it holds a warrant over (or the signalled track) ends.
public sealed partial class Interlocking
{
    private readonly Dictionary<int, TrackWarrant> _warrants = [];

    /// The warrants over each segment with any: each, and the piece of the segment.
    private readonly Dictionary<int, List<(TrackWarrant Warrant, double Lo, double Hi)>> _warrantOn = [];
    private int _nextWarrant = 1;

    public IReadOnlyDictionary<int, TrackWarrant> Warrants => _warrants;

    /// Changes whenever the warrants do.
    public int WarrantsVersion { get; private set; }

    /// The dark territory, by segment, as the line data it was worked out from has it.
    private Dictionary<int, List<(double Lo, double Hi)>> _dark = [];
    private LineData? _darkOf;

    /// The dark territory: worked out (its track read in) the first time it's asked for, and again when the line data's read again.
    private Dictionary<int, List<(double Lo, double Hi)>> Dark
    {
        get
        {
            var lines = railway.Lines;
            if (!ReferenceEquals(lines, _darkOf))
            {
                _darkOf = lines;
                _dark = TrackSpans.BySegment(lines.Dark.SelectMany(d => TrackSpans.Stretch(railway.Network, d)));
            }

            return _dark;
        }
    }

    /// Whether some of a segment's track is dark territory, and whether a piece of it is.
    private bool DarkOver(int segment, double lo, double hi) =>
        Dark.TryGetValue(segment, out var spans) && spans.Exists(s => Math.Min(hi, s.Hi) - Math.Max(lo, s.Lo) > 1e-6);

    /// Where a train going along a path (its pieces: each a segment, the way it's gone, how far along it the piece starts, and where
    /// along the path it starts and ends) runs on dark territory it holds no warrant over: from and to, along the path, in order.
    public List<(double Start, double End)> Unwarranted(IReadOnlyList<(TrackSegment Segment, bool Forward, double From, double Start, double End)> pieces, int train)
    {
        var found = new List<(double Start, double End)>();
        var dark = Dark;
        if (dark.Count == 0)
            return found;
        var outs = new List<(double Lo, double Hi)>();
        foreach (var (segment, forward, from, start, end) in pieces)
        {
            if (!dark.TryGetValue(segment.Id, out var spans))
                continue;
            var length = segment.Part.Length;
            double OnSegment(double walked) => forward ? from + walked - start : length - (from + walked - start);
            double Walked(double along) => start + (forward ? along : length - along) - from;
            var (a, b) = (OnSegment(start), OnSegment(end));
            var (lo, hi) = (Math.Min(a, b), Math.Max(a, b));
            outs.Clear();
            foreach (var (dlo, dhi) in spans)
                if (Math.Min(hi, dhi) - Math.Max(lo, dlo) > 1e-6)
                    outs.Add((Math.Max(lo, dlo), Math.Min(hi, dhi)));
            if (_warrantOn.TryGetValue(segment.Id, out var held))
                foreach (var (warrant, wlo, whi) in held)
                    if (warrant.Train == train)
                        for (var k = outs.Count - 1; k >= 0; k--)
                        {
                            var (olo, ohi) = outs[k];
                            if (whi <= olo || wlo >= ohi)
                                continue;
                            outs.RemoveAt(k);
                            if (olo < wlo - 1e-6)
                                outs.Add((olo, wlo));
                            if (whi < ohi - 1e-6)
                                outs.Add((whi, ohi));
                        }

            foreach (var (olo, ohi) in outs)
            {
                var (wa, wb) = (Walked(olo), Walked(ohi));
                found.Add((Math.Min(wa, wb), Math.Max(wa, wb)));
            }
        }

        found.Sort((x, y) => x.Start.CompareTo(y.Start));
        for (var k = found.Count - 1; k > 0; k--)
            if (found[k].Start - found[k - 1].End < 0.5)
            {
                found[k - 1] = (found[k - 1].Start, Math.Max(found[k - 1].End, found[k].End));
                found.RemoveAt(k);
            }

        return found;
    }

    /// The track a train's on: each segment and the piece of it (metres from its From node).
    private static IEnumerable<(int Segment, double Lo, double Hi)> Under(Train train)
    {
        var path = train.Path;
        var legs = path.Legs;
        for (var k = 0; k < legs.Count; k++)
        {
            var leg = legs[k];
            var (a, b) = (k == 0 ? path.Rear : 0.0, k == legs.Count - 1 ? path.Front : leg.Length);
            var (x, y) = leg.Forward ? (a, b) : (leg.Length - b, leg.Length - a);
            yield return (leg.Segment.Id, Math.Min(x, y), Math.Max(x, y));
        }
    }

    /// Whether any of a train's on the track of a warrant.
    public bool Within(Train train, TrackWarrant warrant)
    {
        foreach (var (segment, lo, hi) in Under(train))
            foreach (var span in warrant.Spans)
                if (span.Segment == segment && Math.Min(hi, span.Hi) - Math.Max(lo, span.Lo) > 0.01)
                    return true;
        return false;
    }

    /// A warrant issued to a train (the host's): WarrantCommand. Its limits, two of the line data's locations on one line (the same
    /// one twice: that location's track), on a track (its number; empty, the main's own). Why not, if it can't be: no such train or
    /// places, no main between them, none of it dark territory, another train's warrant over any of it (unless it's joint with that
    /// train), or another train in it (unless it's that one).
    public string? GiveWarrant(int train, int from, int to, string track, WarrantWork work, int joint, IReadOnlyList<Train> trains)
    {
        if (!trains.Any(t => t.Id == train))
            return "That train's gone";
        if (joint == train || joint >= 0 && !trains.Any(t => t.Id == joint))
            return "The train it's joint with isn't there";
        var locations = railway.Lines.Locations;
        if (locations.Find(l => l.Id == from) is not { } a || locations.Find(l => l.Id == to) is not { } b)
            return "Those places aren't on the route";
        if (!string.Equals(a.Line, b.Line, StringComparison.OrdinalIgnoreCase))
            return "Those places aren't on one line";
        if (TrackSpans.Limits(railway.Network, a, b, a.Line, track) is not { Length: > 0 } spans)
            return track.Length > 0 ? $"There's no main track {track} between those places" : "There's no main track between those places";
        if (!spans.Any(s => DarkOver(s.Segment, s.Lo, s.Hi)))
            return "Those limits aren't track warrant territory";
        foreach (var other in _warrants.Values)
            if (other.Train != train && other.Train != joint && Overlaps(other.Spans, spans))
                return $"Warrant {other.Id} is out over that track";
        var given = new TrackWarrant(0, train, from, to, Label(a), Label(b), a.Line, track, work, joint, Clock(), spans);
        foreach (var t in trains)
            if (t.Id != train && t.Id != joint && Within(t, given))
                return "Another train's in those limits";
        var id = _nextWarrant++;
        _warrants[id] = given with { Id = id };
        WarrantsChanged();
        return null;
    }

    private static string Label(LineLocation location) => location.Code.Length > 0 ? $"{location.Name.ToUpperInvariant()} ({location.Code})" : location.Name.ToUpperInvariant();

    private static bool Overlaps(TrackSpan[] a, TrackSpan[] b)
    {
        foreach (var x in a)
            foreach (var y in b)
                if (x.Segment == y.Segment && Math.Min(x.Hi, y.Hi) - Math.Max(x.Lo, y.Lo) > 1e-6)
                    return true;
        return false;
    }

    /// A warrant reported clear (the host's). Why not, if it can't be: its train still in its limits.
    public string? ClearWarrant(int id, IReadOnlyList<Train> trains)
    {
        if (!_warrants.TryGetValue(id, out var warrant))
            return null;
        if (trains.FirstOrDefault(t => t.Id == warrant.Train) is { } train && Within(train, warrant))
            return "The train's still in its limits";
        _warrants.Remove(id);
        WarrantsChanged();
        return null;
    }

    /// The warrants looked after each step (the host's): one whose train's gone, ended; the train come into its limits, noted; an AI
    /// crew's train come out of its limits again, reported clear (one to work between them, once the crew's done).
    public void KeepWarrants(IReadOnlyList<Train> trains, Func<Train, bool> crewDone)
    {
        if (_warrants.Count == 0)
            return;
        var changed = false;
        foreach (var warrant in _warrants.Values.ToList())
        {
            if (trains.FirstOrDefault(t => t.Id == warrant.Train) is not { } train)
            {
                _warrants.Remove(warrant.Id);
                changed = true;
                continue;
            }

            var within = Within(train, warrant);
            if (within && !warrant.Entered)
            {
                _warrants[warrant.Id] = warrant with { Entered = true };
                changed = true;
            }
            else if (!within && warrant.Entered && train.Ai && (warrant.Work == WarrantWork.Proceed || crewDone(train)))
            {
                _warrants.Remove(warrant.Id);
                changed = true;
            }
        }

        if (changed)
            WarrantsChanged();
    }

    /// The host's warrants taken in (a joined player's copy, or a save put back).
    public void TakeWarrants(IEnumerable<TrackWarrant> warrants)
    {
        _warrants.Clear();
        foreach (var warrant in warrants)
            _warrants[warrant.Id] = warrant;
        _nextWarrant = Math.Max(_nextWarrant, _warrants.Keys.DefaultIfEmpty(0).Max() + 1);
        WarrantsChanged();
    }

    private void WarrantsChanged()
    {
        _warrantOn.Clear();
        foreach (var warrant in _warrants.Values)
            foreach (var span in warrant.Spans)
                if (_warrantOn.TryGetValue(span.Segment, out var on))
                    on.Add((warrant, span.Lo, span.Hi));
                else
                    _warrantOn[span.Segment] = [(warrant, span.Lo, span.Hi)];
        WarrantsVersion++;
    }
}
