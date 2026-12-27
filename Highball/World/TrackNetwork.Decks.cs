namespace Highball.World;

/// The bridges laid by outline (OutlineDeck), as the track knows them: a track over one is carried by it, in place of any bridge found
/// there or set by hand.
public sealed partial class TrackNetwork
{
    /// The decks round the track held (set by the world it's in), and how many times they've been set.
    public IReadOnlyList<OutlineDeck> Decks { get; private set; } = [];
    private int _decksSet;

    public void SetDecks(IReadOnlyList<OutlineDeck> decks)
    {
        Decks = decks;
        _decksSet++;
    }

    /// How far above or below a deck a track can be and be on it (metres).
    private const double DeckLevel = 3.0;

    private bool OnDeck(OutlineDeck deck, (double X, double Z) p, double height) => deck.Contains(p) && Math.Abs(deck.Height(p.X, p.Z) - height) <= DeckLevel;

    /// The tracks over an outline near its deck's height, each the places along it there, a metre or so apart, and one past each side.
    /// (Not a crossover's own: it's on its tracks' deck.)
    public (double X, double Z, double Height)[][] TracksOver(DeckLook look) => TracksOver(look.Corners, look.Heights.Average());

    /// (At any height, with no level given.)
    private (double X, double Z, double Height)[][] TracksOver((double X, double Z)[] corners, double? level)
    {
        (double X, double Y, double Z)[] ring = [.. corners.Select(p => (p.X, 0.0, p.Z))];
        var middle = (X: ring.Average(p => p.X), Z: ring.Average(p => p.Z));
        var round = ring.Max(p => Math.Sqrt((p.X - middle.X) * (p.X - middle.X) + (p.Z - middle.Z) * (p.Z - middle.Z)));
        var on = new List<(double X, double Z, double Height)[]>();
        foreach (var segment in SegmentsNear(middle, round + 1.0).OrderBy(s => s.Id))
        {
            if (IsCrossoverLeg(segment))
                continue;
            var (part, profile) = (segment.Part, ProfileOf(segment));
            var steps = Math.Max(1, (int)Math.Ceiling(part.Length));
            (double X, double Z, double Height) At(int k)
            {
                var t = (double)k / steps;
                var p = part.At(t);
                return (p.X, p.Z, profile.HeightAt(t));
            }

            int? from = null;
            for (var k = 0; k <= steps + 1; k++)
            {
                var over = k <= steps && At(k) is var p && (level is not { } l || Math.Abs(p.Height - l) <= SpanLevel) && Outline.Contains(ring, (p.X, p.Z));
                if (over)
                    from ??= k;
                else if (from is { } f)
                {
                    var places = Enumerable.Range(Math.Max(f - 1, 0), Math.Min(k, steps) - Math.Max(f - 1, 0) + 1).Select(At).ToArray();
                    if (places.Length >= 2)
                        on.Add(places);
                    from = null;
                }
            }
        }

        return [.. on];
    }

    /// How an outline with these corners is laid, the ground at each so high: its deck at its tracks' height (of those over it, the highest
    /// no more than SpanLevel over the ground at its corners; the lowest, where they're all more), at the ground's with none; its ends the
    /// edges they cross, or, none crossing, its shortest edge and the one furthest from that.
    public DeckLook OutlineLook((double X, double Z)[] corners, double[] ground)
    {
        var n = corners.Length;
        var (tracks, heights) = (TracksOver(corners, null), ground);
        if (tracks.Length > 0)
        {
            var levels = tracks.Select(t => t.Average(p => p.Height)).ToArray();
            var near = levels.Where(h => h <= ground.Average() + SpanLevel).ToArray();
            var level = near.Length > 0 ? near.Max() : levels.Min();
            tracks = TracksOver(corners, level);
            heights = [.. corners.Select(c => tracks.SelectMany(t => t).MinBy(p => (p.X - c.X) * (p.X - c.X) + (p.Z - c.Z) * (p.Z - c.Z)).Height)];
        }

        (double X, double Y, double Z)[] ring = [.. corners.Select(p => (p.X, 0.0, p.Z))];
        var ends = new bool[n];
        foreach (var track in tracks)
            foreach (var (a, b) in (ReadOnlySpan<((double X, double Z, double) A, (double X, double Z, double) B)>)[(track[0], track[1]), (track[^1], track[^2])])
                if (!Outline.Contains(ring, (a.X, a.Z)))
                {
                    // (Where it crosses, between its place outside and the next in.)
                    var (o, i) = ((a.X, a.Z), (b.X, b.Z));
                    for (var k = 0; k < 16; k++)
                    {
                        var m = ((o.X + i.X) * 0.5, (o.Z + i.Z) * 0.5);
                        if (Outline.Contains(ring, m))
                            i = m;
                        else
                            o = m;
                    }

                    ends[Outline.Nearest(ring, i).Edge] = true;
                }

        if (!ends.Contains(true))
        {
            double Long(int k) => Math.Pow(corners[(k + 1) % n].X - corners[k].X, 2) + Math.Pow(corners[(k + 1) % n].Z - corners[k].Z, 2);
            (double X, double Z) Middle(int k) => ((corners[k].X + corners[(k + 1) % n].X) * 0.5, (corners[k].Z + corners[(k + 1) % n].Z) * 0.5);
            var first = Enumerable.Range(0, n).MinBy(Long);
            ends[first] = true;
            ends[Enumerable.Range(0, n).MaxBy(k => Math.Pow(Middle(k).X - Middle(first).X, 2) + Math.Pow(Middle(k).Z - Middle(first).Z, 2))] = true;
        }

        return new DeckLook(corners, ends, heights);
    }

    /// The stretches of a segment on decks (shares of the way along it), of those bridges carry: its ballast lies on them as on the ground.
    public (double From, double To)[]? DeckedOf(TrackSegment segment, (double From, double To)[]? bridged) =>
        bridged is null || Decks.Count == 0 ? null
            : [.. bridged.Where(b => (b.From + b.To) * 0.5 is var t && segment.Part.At(t) is var p && ProfileOf(segment).HeightAt(t) is var height && Decks.Any(d => OnDeck(d, p, height)))];

    /// How far from an outline the track and roads that count for its deck can be, and so are gathered (RoundDeck), and how near a place a
    /// road's looked for under it (metres).
    private const double DeckRound = 80.0, RoadRound = 30.0;

    /// The tiles the track and roads round an outline are filed in.
    public static HashSet<Tile> TilesRound((double X, double Z)[] corners)
    {
        var from = Tiles.Under((corners.Min(p => p.X) - DeckRound, corners.Max(p => p.Z) + DeckRound));
        var to = Tiles.Under((corners.Max(p => p.X) + DeckRound, corners.Min(p => p.Z) - DeckRound));
        var tiles = new HashSet<Tile>();
        for (var j = Math.Min(from.J, to.J) - 1; j <= Math.Max(from.J, to.J) + 1; j++)
            for (var i = Math.Min(from.I, to.I) - 1; i <= Math.Max(from.I, to.I) + 1; i++)
                tiles.Add(new Tile(i, j));
        return tiles;
    }

    /// The track and roads near enough an outline to count for its deck, as they are now.
    public DeckSurroundings RoundDeck((double X, double Z)[] corners)
    {
        var (x0, z0, x1, z1) = (corners.Min(p => p.X), corners.Min(p => p.Z), corners.Max(p => p.X), corners.Max(p => p.Z));
        var middle = ((x0 + x1) * 0.5, (z0 + z1) * 0.5);
        var reach = Math.Sqrt((x1 - x0) * (x1 - x0) + (z1 - z0) * (z1 - z0)) * 0.5 + DeckRound;
        var (track, roads) = (new List<DeckSurroundings.Track>(), new List<DeckSurroundings.Road>());
        foreach (var tile in TilesRound(corners))
        {
            if (_tileSegments.TryGetValue(tile, out var filed))
                foreach (var s in filed)
                    if (s.Part.AtLeast(middle) <= reach)
                        track.Add(new DeckSurroundings.Track(s, s.Part, ProfileOf(s), IsCrossoverLeg(s)));
            foreach (var r in RoadsUnder?.SegmentsIn(tile) ?? [])
                if (r.Part.AtLeast(middle) <= reach)
                    roads.Add(new DeckSurroundings.Road(r, r.Part, r.Section));
        }

        track.Sort((a, b) => a.Segment.Id.CompareTo(b.Segment.Id));
        roads.Sort((a, b) => a.Segment.Id.CompareTo(b.Segment.Id));
        return new DeckSurroundings(track, roads);
    }

    /// The track and roads round an outline (RoundDeck): what its deck's height and its piers are worked out from.
    public sealed class DeckSurroundings(List<DeckSurroundings.Track> track, List<DeckSurroundings.Road> roads)
    {
        public readonly record struct Track(TrackSegment Segment, TrackPart Part, SegmentProfile Profile, bool Crossover);
        public readonly record struct Road(RoadSegment Segment, TrackPart Part, RoadSection Section);

        /// Whether nothing that counts is other than it was: the same track on the same lines at the same heights, the same roads as wide.
        public bool Same(DeckSurroundings other) => track.Count == other.Tracks.Count && roads.Count == other.Roads.Count &&
            track.Zip(other.Tracks).All(p => p.First.Segment == p.Second.Segment && ReferenceEquals(p.First.Part, p.Second.Part) && p.First.Crossover == p.Second.Crossover &&
                                             p.First.Profile.Heights.AsSpan().SequenceEqual(p.Second.Profile.Heights)) &&
            roads.Zip(other.Roads).All(p => p.First.Segment == p.Second.Segment && ReferenceEquals(p.First.Part, p.Second.Part) && p.First.Section == p.Second.Section);

        private List<Track> Tracks => track;
        private List<Road> Roads => roads;

        /// Whether a road (not the middle of a divided one), or a track well below, runs under a place on the deck, or within so far of it.
        public bool Beneath((double X, double Z) p, double height, double clear)
        {
            foreach (var (_, part, section) in roads)
                if (part.AtLeast(p) < RoadRound && part.DistanceTo(p) is var d && d < RoadRound && d < section.Outer + clear && d > section.Inner - clear)
                    return true;
            foreach (var (_, part, profile, _) in track)
                if (part.AtLeast(p) < Trackbed.Formation + clear && part.DistanceTo(p) < Trackbed.Formation + clear && profile.HeightAt(part.NearestShare(p)) < height - DeckLevel)
                    return true;
            return false;
        }
    }

    /// The stretches of a run on decks.
    private List<(OutlineDeck Deck, (double From, double To) Stretch)> DecksOn(TrackBridge run)
    {
        var on = new List<(OutlineDeck, (double, double))>();
        if (Decks.Count == 0)
            return on;
        var length = run.Run.Max(r => Math.Max(r.S0, r.S1));
        foreach (var deck in Decks)
        {
            // (Only where the run comes near it.)
            var middle = ((deck.Bounds.X0 + deck.Bounds.X1) * 0.5, (deck.Bounds.Z0 + deck.Bounds.Z1) * 0.5);
            var round = Math.Sqrt(Math.Pow(deck.Bounds.X1 - deck.Bounds.X0, 2) + Math.Pow(deck.Bounds.Z1 - deck.Bounds.Z0, 2)) * 0.5 + 1.0;
            foreach (var (segment, s0, s1) in run.Run)
            {
                if (segment.Part.DistanceTo(middle) > round)
                    continue;
                bool Over(double s) => run.Point(this, s) is var p && OnDeck(deck, p.At, p.Height);
                double Edge(double inside, double outside)
                {
                    for (var k = 0; k < 12; k++)
                    {
                        var s = (inside + outside) * 0.5;
                        if (Over(s))
                            inside = s;
                        else
                            outside = s;
                    }

                    return inside;
                }

                var (low, high) = (Math.Min(s0, s1), Math.Max(s0, s1));
                var steps = Math.Max(1, (int)Math.Ceiling((high - low) / 0.5));
                double? start = null;
                for (var k = 0; k <= steps; k++)
                {
                    var (s, was) = (low + (high - low) * k / steps, low + (high - low) * (k - 1) / steps);
                    var over = Over(s);
                    if (over && start is null)
                        start = k == 0 ? s : Edge(s, was);
                    if (start is { } from && (!over || k == steps))
                    {
                        on.Add((deck, (from, over ? s : Edge(was, s))));
                        start = null;
                    }
                }
            }
        }

        // (Those of one deck that meet at a node, one stretch.)
        var joined = new List<(OutlineDeck Deck, (double From, double To) Stretch)>();
        foreach (var (deck, stretch) in on.OrderBy(o => o.Item1.Id).ThenBy(o => o.Item2.Item1))
            if (joined.Count > 0 && joined[^1].Deck == deck && stretch.Item1 - joined[^1].Stretch.To < 0.6)
                joined[^1] = (deck, (joined[^1].Stretch.From, Math.Max(joined[^1].Stretch.To, stretch.Item2)));
            else
                joined.Add((deck, stretch));
        return [.. joined.Where(j => j.Stretch.To - j.Stretch.From > 0.1).Select(j => (j.Deck, (Math.Clamp(j.Stretch.From, 0.0, length), Math.Clamp(j.Stretch.To, 0.0, length))))];
    }
}
