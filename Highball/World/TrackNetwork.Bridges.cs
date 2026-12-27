namespace Highball.World;

/// A bridge carrying the track over a gap: the run it's on (its segments in order, each where along the run its part starts and ends:
/// S0 at its part's From, S1 at its To), how far along the run it starts and ends (metres), and its piers as set by hand (shares of the
/// way from From to To; null where they're set evenly); whether it's set by hand; what under its run its piers keep clear of (a road or
/// a track: metres along the run); what it's built as (set by hand; found, a girder bridge); and the way what it crosses runs (a road's
/// or a track's, where it crosses one: a truss's ends are skewed to it; none, square); and the bridge span it's on, where it's on one
/// (TrackNetwork.IsSpan: the span's built, not it). Or, a span built as a plate girder or a truss (BridgeMeshes.Span), no run but a
/// straight line (Line). Or, on a bridge laid by outline, that (Deck: it's built, not this).
public sealed record TrackBridge(List<(TrackSegment Segment, double S0, double S1)> Run, double From, double To, double[]? Piers = null, bool Set = false,
    (double From, double To)[]? Clear = null, BridgeType Type = BridgeType.Girder, (double X, double Z)? Across = null,
    (string? Deck, string? Piers, string? Steel) Materials = default, RouteObject? Span = null, SpanLine? Line = null, OutlineDeck? Deck = null)
{
    /// A place on it, so far along its run: where its middle is, the way the run goes there, and the track's height.
    public ((double X, double Z) At, (double X, double Z) Way, double Height) Point(TrackNetwork network, double s)
    {
        if (Line is { } line)
            return line.Point(s);
        foreach (var (segment, s0, s1) in Run)
        {
            if (s < Math.Min(s0, s1) - 1e-6 || s > Math.Max(s0, s1) + 1e-6)
                continue;
            var t = Math.Clamp((s - s0) / (s1 - s0), 0.0, 1.0);
            var way = segment.Part.DirectionAt(t);
            if (s1 < s0)
                way = (-way.X, -way.Z);
            return (segment.Part.At(t), way, network.ProfileOf(segment).HeightAt(t));
        }

        var (last, l0, l1) = Run[^1];
        return (last.Part.At(l1 > l0 ? 1.0 : 0.0), last.Part.DirectionAt(l1 > l0 ? 1.0 : 0.0), network.ProfileOf(last).HeightAt(l1 > l0 ? 1.0 : 0.0));
    }

    /// Its middle, where it's filed (the tile it's built in).
    public Tile Tile(TrackNetwork network) => Tiles.Under(Point(network, (From + To) * 0.5).At);

    /// The same bridge whichever tile it's looked at from: its run's first segment, and where along it it starts.
    public (TrackSegment, double) Key => (Run[0].Segment, From);

    /// The place on its run nearest a place: how far along the run, how far from it, and how far to its left.
    public (double S, double Distance, double Left) Nearest((double X, double Z) p)
    {
        if (Line is { } line)
        {
            var (px, pz) = (p.X - line.X, p.Z - line.Z);
            var side = JunctionGeometry.LeftOf(line.Way);
            var (along, left) = (px * line.Way.X + pz * line.Way.Z, px * side.X + pz * side.Z);
            var s = Math.Clamp(along, 0.0, line.Length);
            return (s, Math.Sqrt((along - s) * (along - s) + left * left), left);
        }

        var best = (S: 0.0, Distance: double.MaxValue, Left: 0.0);
        foreach (var (segment, s0, s1) in Run)
        {
            if (segment.Part.AtLeast(p) >= best.Distance)
                continue;
            var t = segment.Part.NearestShare(p);
            var foot = segment.Part.At(t);
            var (dx, dz) = (p.X - foot.X, p.Z - foot.Z);
            var distance = Math.Sqrt(dx * dx + dz * dz);
            if (distance >= best.Distance)
                continue;
            var way = segment.Part.DirectionAt(t);
            if (s1 < s0)
                way = (-way.X, -way.Z);
            var left = JunctionGeometry.LeftOf(way);
            best = (s0 + (s1 - s0) * t, distance, dx * left.X + dz * left.Z);
        }

        return best;
    }
}

/// A bridge span's line: its first end, the way it runs, how long it is, and the track's height at evenly spaced places from end to end
/// (Tops: the first at its first end, the last at its far one).
public sealed record SpanLine(double X, double Z, (double X, double Z) Way, double Length, double[] Tops)
{
    public ((double X, double Z) At, (double X, double Z) Way, double Height) Point(double s)
    {
        var t = Math.Clamp(s / Length, 0.0, 1.0) * (Tops.Length - 1);
        var k = Math.Min((int)t, Tops.Length - 2);
        var height = Tops.Length == 1 ? Tops[0] : Tops[k] + (Tops[k + 1] - Tops[k]) * (t - k);
        return ((X + Way.X * s, Z + Way.Z * s), Way, height);
    }
}

/// A bridge carrying tracks side by side (TrackNetwork.Groups): the bridges of its tracks (Members), one of them it's built along (Along:
/// the same one whichever tile it's gathered in), the stretch along Along's run they span together, each member's offset to Along's left
/// (Offsets, in Members' order), and its piers (shares of the way from From to To): Along's as set by hand, else evenly, no more than
/// TrackNetwork.BridgeSpanMost apart (a through plate girder's, PlateSpanMost), but none in a road or track beneath it (Clear, along
/// Along's run). A truss's piers stand at its panel points (Panels of them: TrussPanel long, evened out), each span no more than
/// TrussSpans panels.
public sealed record BridgeGroup(TrackBridge Along, double From, double To, double[] Offsets, List<TrackBridge> Members,
    (double From, double To)[] Clear)
{
    /// How near each other, or a bridge's end, two piers can stand (metres).
    private const double PierNear = 3.0;

    /// A truss's panel: Southern Avenue's (Dearborn, 1930: 233 ft in 9 panels), metres; the most panels a span between piers takes (its
    /// longest), and the fewest panels a truss has (an end post each end and a panel of top chord between).
    public const double TrussPanel = 71.02 / 9.0;
    public const int TrussSpans = 5, TrussFewest = 3;

    /// A through plate girder's longest span: the reference kit's longer girder's (JR 1 Span Plate Girder, 85 ft, 25.96 m), and a
    /// metre over for a gap found a little longer, metres.
    public const double PlateSpanMost = 27.0;

    /// What it's built as: a truss where any of its tracks' is set so, else a through plate girder where any's set so.
    public BridgeType Type => Members.Exists(m => m.Type == BridgeType.ThroughTruss) ? BridgeType.ThroughTruss
        : Members.Exists(m => m.Type == BridgeType.PlateGirder) ? BridgeType.PlateGirder : BridgeType.Girder;

    /// What it's made of (deck, piers, steel; each none for its use's own): the first of its tracks' where any's set.
    public (string? Deck, string? Piers, string? Steel) Materials => Members.FirstOrDefault(m => m.Materials != default)?.Materials ?? default;

    /// The way what it crosses runs (the first of its tracks' that crosses something), if it crosses a road or track.
    public (double X, double Z)? Across => Members.Select(m => m.Across).FirstOrDefault(a => a is not null);

    /// A truss's panels, end to end.
    public int Panels => Math.Max(TrussFewest, (int)Math.Round((To - From) / TrussPanel));

    public double[] Piers => Type == BridgeType.ThroughTruss ? AtPanels(Along.Piers ?? Spaced()) : Along.Piers ?? Spaced();

    /// Piers moved to their nearest panel points (none at an end, none twice).
    private double[] AtPanels(double[] piers) =>
        [.. piers.Select(p => (int)Math.Round(p * Panels)).Where(k => k > 0 && k < Panels).Distinct().Order().Select(k => (double)k / Panels)];

    /// Piers set evenly, each in the way of what's beneath moved to its nearer side (left out where neither side has room); a truss's
    /// at panel points, moved to the nearest one clear.
    private double[] Spaced()
    {
        var piers = new List<double>();
        bool Beneath(double s) => Clear.Any(c => s > c.From && s < c.To);
        bool Free(double s) => s > From + PierNear && s < To - PierNear && !Beneath(s) && !piers.Exists(p => Math.Abs(p - s) < PierNear);
        if (Type == BridgeType.ThroughTruss)
        {
            var (n, spans) = (Panels, (int)Math.Ceiling((double)Panels / TrussSpans));
            for (var i = 1; i < spans; i++)
            {
                var k = (int)Math.Round((double)i * n / spans);
                var place = Enumerable.Range(1, n - 1).OrderBy(j => Math.Abs(j - k)).Select(j => From + (To - From) * j / n).Where(Free).Select(s => (double?)s).FirstOrDefault();
                if (place is { } s)
                    piers.Add(s);
            }

            return [.. piers.Order().Select(s => (s - From) / (To - From))];
        }

        foreach (var share in Even(To - From, Type == BridgeType.PlateGirder ? PlateSpanMost : TrackNetwork.BridgeSpanMost))
        {
            var s = From + (To - From) * share;
            var places = Beneath(s) ? Clear.SelectMany(c => new[] { c.From - 0.1, c.To + 0.1 }).OrderBy(x => Math.Abs(x - s)).ToArray() : [s];
            if (places.Where(Free).Select(x => (double?)x).FirstOrDefault() is { } place)
                piers.Add(place);
        }

        return [.. piers.Order().Select(s => (s - From) / (To - From))];
    }

    /// Piers set evenly across a length, no more than so far apart (a girder bridge's, TrackNetwork.BridgeSpanMost, unless said).
    public static double[] Even(double length, double most = TrackNetwork.BridgeSpanMost)
    {
        var spans = Math.Max(1, (int)Math.Ceiling(length / most));
        return [.. Enumerable.Range(1, spans - 1).Select(i => (double)i / spans)];
    }

    /// Its middle's offset to Along's left (between its outer tracks).
    public double Middle => (Offsets.Max() + Offsets.Min()) * 0.5;

    /// Where a place laid out so far to Along's left (as its tracks lie at its middle: Offsets) goes at a place along Along's run, its
    /// tracks as they really lie there: each track's offset its own there, a place between two tracks kept the same share of the way
    /// between them, one past an outer track kept as far past it. So its deck's edges, girders and piers follow tracks that draw apart
    /// or together along it. (A track's kept within 4 m of where it lies at the middle, and tracks that'd cross kept apart: no jumps.)
    public Func<double, double, double> Lateral(TrackNetwork network)
    {
        if (Members.Count < 2)
            return (_, l) => l;
        var order = Enumerable.Range(0, Offsets.Length).OrderBy(i => Offsets[i]).ToArray();
        var laid = order.Select(i => Offsets[i]).ToArray();
        var known = new Dictionary<double, double[]>();

        double[] There(double s)
        {
            if (known.TryGetValue(s, out var found))
                return found;
            var (at, way, _) = Along.Point(network, s);
            var left = JunctionGeometry.LeftOf(way);
            var real = new double[order.Length];
            for (var k = 0; k < order.Length; k++)
            {
                var member = Members[order[k]];
                if (member == Along)
                {
                    real[k] = 0.0;
                    continue;
                }

                // (Square across from here on its track's line: carried straight on past its run's end, where its run ends short of here.)
                var (foot, on, _) = member.Point(network, member.Nearest(at).S);
                var t = (at.X - foot.X) * on.X + (at.Z - foot.Z) * on.Z;
                var (dx, dz) = (foot.X + on.X * t - at.X, foot.Z + on.Z * t - at.Z);
                var aside = dx * left.X + dz * left.Z;
                real[k] = Math.Clamp(aside, laid[k] - 4.0, laid[k] + 4.0);
            }

            for (var k = 1; k < real.Length; k++)
                real[k] = Math.Max(real[k], real[k - 1] + Math.Min(0.5, laid[k] - laid[k - 1]));

            return known[s] = real;
        }

        return (s, l) =>
        {
            var real = There(s);
            if (l <= laid[0])
                return real[0] + (l - laid[0]);
            for (var k = 1; k < laid.Length; k++)
                if (l <= laid[k])
                {
                    var span = laid[k] - laid[k - 1];
                    var t = span > 1e-9 ? (l - laid[k - 1]) / span : 0.0;
                    return real[k - 1] + (real[k] - real[k - 1]) * t;
                }

            return real[^1] + (l - laid[^1]);
        };
    }
}

/// Where the track's carried over gaps. Each segment's gaps are found from the ground under it (GapsOf), each run's bridges from its
/// segments' gaps together (BridgesOf), and the bridges of tracks side by side made one (BridgesRound): what's drawn, and what the
/// trackbed builds nothing under (BridgedOf).
///
/// A gap's wherever the track as graded stands more than BridgeAbove over the ground under its middle (or BridgeWater over water), as
/// far as it's so under its formation's sides too (a gap that runs under it aslant; not a hillside, falling away beside it only). Gaps within BridgeGap of each other are one. One no longer than BridgeWhole is bridged from end to end; on a longer one
/// only what's deep is (more than BridgeDeep, over water, or falling away sharply: a creek or a road cut through low ground), and
/// BridgeRunOn past it each way: the rest's a bank. (How long it is, on past the run's ends too: GapBeyond.) Whatever the ground, a bridge is also made over any laid road the track crosses
/// UnderRoad or more above, and any track UnderTrack or more above. And where a bridge's ends are set by hand (a Bridge object, both its
/// ends on the run), that stretch, in place of those it overlaps. And where the track's over a bridge span (a Bridge object laid across a
/// gap from abutment to abutment, IsSpan), the stretch between its ends, in place of any other there: the span's built to fit what's
/// on it.
///
/// Gaps are only final from the ground at its full detail (GroundWhole): its 8 m stand-in, all that's in far from the camera, smooths a
/// narrow underpass away. Found so, they're kept till the segment's heights or its tile's ground change, and saved with its grades; till
/// then they're the last ones saved, or (none saved) a rough look at the stand-in, looked at again as the ground comes in (RecheckGaps).
public sealed partial class TrackNetwork
{
    /// How high over the ground the track has to stand to be over a gap, and how high for it to be deep; the longest gap bridged from end
    /// to end; how far past what's deep a longer one's bridged; how short a stretch between two is bridged with them; how far apart along
    /// it the track's looked at; the shortest a bridge is (metres).
    public const double BridgeAbove = 3.0, BridgeDeep = 6.0, BridgeWhole = 200.0, BridgeRunOn = 15.0, BridgeGap = 10.0, BridgeStep = 2.0, BridgeLeast = 8.0;

    /// How high over water's bridged; how far the ground has to fall, and within how far on both sides, to fall away sharply; how high over
    /// a road, and over a track, the track has to be to be carried over it; how far past a road's edge, and a track's middle, it's kept
    /// clear, and how far past that a bridge's ends stand (metres).
    private const double BridgeWater = 2.0, SharpDrop = 2.0, SharpReach = 24.0, UnderRoad = 3.0, UnderTrack = 4.5, RoadClear = 0.6, TrackClear = 3.0, EndsPast = 2.5;

    /// How far to the track's sides the ground's looked at for a gap aslant, and how far along that can be from where it's under the
    /// middle (metres).
    private const double GapSide = Trackbed.Formation + 1.0, GapAslant = 12.0;

    /// How near its run a bridge's end set by hand has to be to be on it (metres); the most a span between piers reaches when they're set
    /// evenly (metres); how near each other two tracks' bridges have to be to be one, and how near level (metres).
    private const double BridgeOnRun = 3.0, BridgeTogether = 7.0, BridgeLevel = 1.5;

    /// How near each other two tracks' bridges have to be to be one where either's a truss: as far apart as Southern Avenue's tracks in its
    /// two trusses side by side are (11 m), and a little (metres).
    private const double TrussTogether = 12.0;

    /// How near each other two bridges have to be to be one.
    private static double Together(BridgeType a, BridgeType b) => a == BridgeType.ThroughTruss || b == BridgeType.ThroughTruss ? TrussTogether : BridgeTogether;
    public const double BridgeSpanMost = 22.0;

    /// A gap under a segment: from how far along its part to how far (metres), and whether it's deep. Or (Bore) where it's through a
    /// hill (TrackNetwork.FoundTunnels): the ground a bored tunnel's portal's height over it (Deep), or OpenStreetMap's railway in a
    /// tunnel there.
    public readonly record struct Gap(double From, double To, bool Deep, bool Bore = false)
    {
        /// As it's saved: from-to, a ! where it's deep, and a ^ where it's through a hill.
        public string Text => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{From:0.0}-{To:0.0}{(Deep ? "!" : "")}{(Bore ? "^" : "")}");

        public static Gap Of(string text)
        {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            var bore = text.EndsWith('^');
            var bare = text.TrimEnd('^');
            var ends = bare.TrimEnd('!').Split('-');
            return ends.Length == 2 ? new Gap(double.Parse(ends[0], c), double.Parse(ends[1], c), bare.EndsWith('!'), bore) : throw new FormatException(text);
        }
    }

    /// A segment's gaps as found: what from (Stamp), whether from the ground at its full detail (Whole);
    /// whether they've ever been (Saved: worth saving); and a number of their own.
    private sealed record FoundGaps(Gap[] Gaps, int Stamp, bool Whole, bool Saved, int Number);

    private readonly Dictionary<int, FoundGaps> _gaps = [];
    private int _gapsCount;

    /// The segments whose gaps aren't final yet; the tiles whose grades are to be saved with gaps newly found.
    private readonly HashSet<int> _gapsWaiting = [];
    private readonly HashSet<Tile> _gapsUnsaved = [];

    /// How many times each tile's ground has been shaped by hand.
    private readonly Dictionary<Tile, int> _groundEdits = [];
    private int _groundEdited;

    /// Whether the ground at a place is in at its full detail, and whether it's water there (the route's metres); what state the ground's
    /// in (any number that changes as more of it comes in); the roads the track may pass over. Set by the world it's in.
    public Func<double, double, bool>? GroundWhole { get; set; }
    public Func<double, double, bool>? WaterAt { get; set; }

    /// Whether OpenStreetMap has a railway in a tunnel at a place (the route's metres). Set by the world it's in.
    public Func<double, double, bool>? OsmTunnelAt { get; set; }
    public int GroundState { get; set; }
    public RoadNetwork? RoadsUnder { get; set; }

    /// Each run's bridges (by its lowest segment's id), and what they're worked out from.
    private readonly Dictionary<int, (List<TrackBridge> Bridges, int Stamp)> _bridges = [];

    /// Goes up when a run's bridges, looked for again, aren't what they were (what lists them is told by it, not by every grading).
    public int BridgesVersion { get; private set; }

    /// The tiles where bridges have changed since they were last taken (TakeBridgesChanged).
    private readonly HashSet<Tile> _bridgesChanged = [];

    /// The runs checked against their stamps, and the bridges round each tile, since anything they're worked out from last changed (and
    /// what that was); the ground as last asked with.
    private readonly HashSet<int> _bridgesChecked = [];
    private readonly Dictionary<Tile, List<TrackBridge>> _bridgesRound = [];

    /// The bridges last worked out round each tile, and what from: each run there, its own bridges (the same list while they're as they
    /// were) and its heights. Given again while that's the same, however much else has changed.
    private readonly Dictionary<Tile, (List<(int Run, List<TrackBridge> Own, int Heights)> From, List<TrackBridge> Bridges)> _bridgesMade = [];
    private (int, int, int, int, int, int, int) _bridgesOf;

    /// Each run as BridgesRound has it (its own bridges, its pieces, its length, its heights as one number), since anything bridges are
    /// worked out from last changed: the same for every tile round it.
    private readonly Dictionary<int, (List<TrackBridge> Own, List<(TrackSegment Segment, double S0, double S1)> Pieces, double Length, int Heights)> _runsRound = [];

    /// The stretches of runs found beside each group's bridge (BesideOf; null: none), by the tile they were last wanted for: a group's
    /// the same list for every tile. Each stands till the group's bridge or that run is other than it was, so a change to one track has
    /// only that track compared again.
    private readonly Dictionary<Tile, Dictionary<BesideKey, Dictionary<int, (int Heights, (double From, double To)? Stretch)>>> _besideFound = [];

    /// A group's bridge as BesideOf knows it: the run it's along, at the heights it had, where on it, what it's built as and its tracks'
    /// offsets.
    private readonly struct BesideKey(int run, int heights, BridgeGroup group) : IEquatable<BesideKey>
    {
        private readonly (int, int, double, double, BridgeType) _at = (run, heights, group.From, group.To, group.Type);
        private readonly double[] _offsets = group.Offsets;

        public bool Equals(BesideKey other) => _at == other._at && _offsets.AsSpan().SequenceEqual(other._offsets);
        public override bool Equals(object? other) => other is BesideKey key && Equals(key);
        public override int GetHashCode() => _at.GetHashCode();
    }

    /// What's been found beside a group for a tile, or for one of those round it; a new list where nothing has.
    private Dictionary<int, (int Heights, (double From, double To)? Stretch)> BesideFound(Tile tile, BesideKey key)
    {
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
                if (_besideFound.TryGetValue(new Tile(tile.I + di, tile.J + dj), out var there) && there.TryGetValue(key, out var found))
                    return found;
        return [];
    }
    private Func<double, double, double>? _bridgeGround;

    /// A tile's ground shaped by hand: the gaps under its track looked for again.
    public void GroundShaped(Tile tile)
    {
        _groundEdits[tile] = _groundEdits.GetValueOrDefault(tile) + 1;
        _groundEdited++;
    }

    /// The tiles where bridges have changed since last asked: to be built again, and the ground under them.
    public HashSet<Tile> TakeBridgesChanged()
    {
        var taken = new HashSet<Tile>(_bridgesChanged);
        _bridgesChanged.Clear();
        return taken;
    }

    /// The segments whose gaps weren't final looked at again (the ground's state has changed): the tiles of those that have changed.
    public HashSet<Tile> RecheckGaps(Func<double, double, double> groundAt)
    {
        var changed = new HashSet<Tile>();
        foreach (var id in _gapsWaiting.ToList())
        {
            if (!_segments.TryGetValue(id, out var segment))
            {
                _gapsWaiting.Remove(id);
                continue;
            }

            var was = _gaps.GetValueOrDefault(id)?.Number;
            if (GapsOf(segment, groundAt).Number != was)
                changed.Add(segment.Tile);
        }

        return changed;
    }

    /// The tiles of the segments whose gaps have never been found from the ground at its full detail, so many at most: to be read so.
    public List<Tile> GapTilesWaiting(int most) =>
        [.. _gapsWaiting.Where(id => _segments.ContainsKey(id) && _gaps.GetValueOrDefault(id) is not { Saved: true }).Select(id => _segments[id].Tile).Distinct().Take(most)];

    /// The tiles whose gaps have been found since they were last saved, saved with their grades.
    public void SaveGaps()
    {
        foreach (var tile in _gapsUnsaved)
            SaveGrades(tile);
        _gapsUnsaved.Clear();
    }

    /// A segment let go: its gaps with it.
    private void ForgetGaps(TrackSegment segment)
    {
        _gaps.Remove(segment.Id);
        _gapsWaiting.Remove(segment.Id);
    }

    private static readonly FoundGaps NoGaps = new([], 0, false, false, 0);

    /// The gaps under a segment (groundAt: the ground under the trackbed, the route's metres; NaN where it's not in yet).
    private FoundGaps GapsOf(TrackSegment segment, Func<double, double, double> groundAt)
    {
        // (A building's own track is on its floor.)
        if (segment.Building != 0)
            return NoGaps;
        var stamp = HashCode.Combine(ProfileStamp(segment), _groundEdits.GetValueOrDefault(segment.Tile));
        var known = _gaps.GetValueOrDefault(segment.Id);
        if (known is not null && known.Stamp == stamp && known.Whole)
            return known;
        var part = segment.Part;
        var (a, m, b) = (part.At(0.0), part.At(0.5), part.At(1.0));
        var whole = GroundWhole is not { } at || at(a.X, a.Z) && at(m.X, m.Z) && at(b.X, b.Z);
        // (Not in at its full detail: what was saved, or the rough look already had, does till it is.)
        if (known is not null && !whole && (known.Saved || known.Stamp == stamp))
        {
            _gapsWaiting.Add(segment.Id);
            return known;
        }

        var profile = ProfileOf(segment);
        var length = part.Length;
        var n = Math.Max(1, (int)Math.Ceiling(length / BridgeStep));
        var step = length / n;
        var (drops, low, wet, osm) = (new double[n + 1], new double[n + 1], new bool[n + 1], new bool[n + 1]);
        for (var k = 0; k <= n; k++)
        {
            var t = (double)k / n;
            var p = part.At(t);
            var height = profile.HeightAt(t);
            var ground = groundAt(p.X, p.Z);
            if (double.IsNaN(ground))
            {
                _gapsWaiting.Add(segment.Id);
                return known ?? NoGaps;
            }

            wet[k] = height - ground > BridgeWater && WaterAt is { } water && water(p.X, p.Z);
            osm[k] = OsmTunnelAt is { } tunnelAt && tunnelAt(p.X, p.Z);

            (low[k], drops[k]) = (ground, height - ground);
        }

        var gaps = new List<Gap>();
        var reach = (int)Math.Ceiling(SharpReach / step);
        var aslant = (int)Math.Ceiling(GapAslant / step);
        // (Whether it's over a gap past its end, the track there taken to run straight on.)
        bool Past(int end, int by)
        {
            var t = (double)end / n;
            var (p, way) = (part.At(t), part.DirectionAt(t));
            return profile.HeightAt(t) - groundAt(p.X + way.X * by * step, p.Z + way.Z * by * step) > BridgeAbove;
        }

        bool Aslant(int k)
        {
            var near = false;
            for (var j = k - aslant; j <= k + aslant && !near; j++)
                near = j < 0 ? Past(0, j) : j > n ? Past(n, j - n) : drops[j] > BridgeAbove;
            if (!near)
                return false;
            var t = (double)k / n;
            var (p, way, height) = (part.At(t), part.DirectionAt(t), profile.HeightAt(t));
            return height - groundAt(p.X + way.Z * GapSide, p.Z - way.X * GapSide) > BridgeAbove ||
                   height - groundAt(p.X - way.Z * GapSide, p.Z + way.X * GapSide) > BridgeAbove;
        }

        for (var k = 0; k <= n; k++)
        {
            if (drops[k] <= BridgeAbove && !wet[k] && !Aslant(k))
                continue;
            var deep = wet[k] || drops[k] > BridgeDeep;
            if (!deep)
            {
                var (before, after) = (double.NegativeInfinity, double.NegativeInfinity);
                for (var j = Math.Max(0, k - reach); j < k; j++)
                    before = Math.Max(before, low[j]);
                for (var j = k + 1; j <= Math.Min(n, k + reach); j++)
                    after = Math.Max(after, low[j]);
                deep = drops[k] > BridgeAbove && Math.Min(before, after) - low[k] >= SharpDrop;
            }

            var (from, to) = (Math.Max((k - 0.5) * step, 0.0), Math.Min((k + 0.5) * step, length));
            if (gaps.Count > 0 && gaps[^1].Deep == deep && from - gaps[^1].To < 1e-6)
                gaps[^1] = gaps[^1] with { To = to };
            else
                gaps.Add(new Gap(from, to, deep));
        }

        // (Then where it's through a hill: deep enough for a bored tunnel's portal, or in OpenStreetMap's tunnel.)
        var bores = new List<Gap>();
        for (var k = 0; k <= n; k++)
        {
            var deep = -drops[k] >= PortalCover;
            if (!deep && !osm[k])
                continue;
            var (from, to) = (Math.Max((k - 0.5) * step, 0.0), Math.Min((k + 0.5) * step, length));
            if (bores.Count > 0 && bores[^1].Deep == deep && from - bores[^1].To < 1e-6)
                bores[^1] = bores[^1] with { To = to };
            else
                bores.Add(new Gap(from, to, deep, true));
        }

        gaps.AddRange(bores);
        var bored = known is not null && known.Gaps.Where(g => g.Bore).SequenceEqual(bores);
        var same = known is not null && known.Gaps.Length == gaps.Count &&
                   known.Gaps.Zip(gaps).All(g => Math.Abs(g.First.From - g.Second.From) < 0.1 && Math.Abs(g.First.To - g.Second.To) < 0.1 &&
                                                 g.First.Deep == g.Second.Deep && g.First.Bore == g.Second.Bore);
        // (Where it's through a hill otherwise than it was, the tunnels found round it changed: its trackbed and theirs built again.)
        if (!bored && (known is not null || bores.Count > 0))
        {
            _tunnelsFound?.Drop(segment.Tile);
            _tunnelsNear?.Drop(segment.Tile);
            TunnelsVersion++;
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                    _bridgesChanged.Add(new Tile(segment.Tile.I + di, segment.Tile.J + dj));
        }
        var found = new FoundGaps(same ? known!.Gaps : [.. gaps], stamp, whole, whole, same ? known!.Number : ++_gapsCount);
        _gaps[segment.Id] = found;
        if (whole)
        {
            _gapsWaiting.Remove(segment.Id);
            if (!same || !known!.Saved)
                _gapsUnsaved.Add(segment.Tile);
        }
        else
            _gapsWaiting.Add(segment.Id);
        return found;
    }

    /// A road or a track a segment's part crosses: a share of the way along it, how square to it (the sine and cosine of the angle), and
    /// how far either side of its own middle it's to be kept clear; the road or the track, and how far along that (a share).
    private readonly record struct PassedOver(double T, double Sin, double Cos, double Clear, RoadSegment? Road, TrackSegment? Track, double There)
    {
        /// How far along the segment, either side, a bridge over it has to keep clear of it, its whole formation wide.
        public double Half => (Clear + Trackbed.Formation * Cos) / Math.Max(Sin, 0.3);
    }

    /// Each tile's segments' crossings of roads and of other track, by the segment's id; what from, and when that was last looked at.
    private readonly Dictionary<Tile, (int Stamp, (int, int) Looked, Dictionary<int, List<PassedOver>> Found)> _crossed = [];

    /// What a segment crosses, its tile's looked for again where its track or the roads round it have changed.
    private List<PassedOver> CrossedBy(TrackSegment segment)
    {
        var tile = segment.Tile;
        var versions = (Version, RoadsUnder?.Version ?? 0);
        if (!_crossed.TryGetValue(tile, out var known) || known.Looked != versions)
        {
            var tracks = _tileSegments.TryGetValue(tile, out var filed) ? filed.ToList() : [];
            var roads = new List<RoadSegment>();
            if (RoadsUnder is { } network)
                for (var dj = -1; dj <= 1; dj++)
                    for (var di = -1; di <= 1; di++)
                        if (network.TileSegments.TryGetValue(new Tile(tile.I + di, tile.J + dj), out var near))
                            roads.AddRange(near);
            var stamp = 0;
            foreach (var s in tracks)
                stamp += HashCode.Combine(s.Id, System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s.Part));
            foreach (var r in roads)
                stamp += HashCode.Combine(r.Id, System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(r.Part), r.Type, r.Width, 1);
            known = (stamp, versions, known.Found is { } had && known.Stamp == stamp ? had : CrossingsAmong(tracks, roads));
            _crossed[tile] = known;
        }

        return known.Found.GetValueOrDefault(segment.Id) ?? [];
    }

    /// Where tracks cross roads and one another (but at a node they share), each in pieces of 20 m or less, found through a grid.
    private static Dictionary<int, List<PassedOver>> CrossingsAmong(List<TrackSegment> tracks, List<RoadSegment> roads)
    {
        const double Cell = 64.0, Piece = 20.0;
        static int CellOf(double v) => (int)Math.Floor(v / Cell);
        static (double X, double Z)[] Points(TrackPart part)
        {
            var n = Math.Max(1, (int)Math.Ceiling(part.Length / Piece));
            return [.. Enumerable.Range(0, n + 1).Select(k => part.At((double)k / n))];
        }

        static IEnumerable<(int, int)> Cells((double X, double Z) a, (double X, double Z) b)
        {
            for (var i = CellOf(Math.Min(a.X, b.X)); i <= CellOf(Math.Max(a.X, b.X)); i++)
                for (var j = CellOf(Math.Min(a.Z, b.Z)); j <= CellOf(Math.Max(a.Z, b.Z)); j++)
                    yield return (i, j);
        }

        var found = new Dictionary<int, List<PassedOver>>();
        var points = tracks.Select(t => Points(t.Part)).ToArray();
        var cells = new Dictionary<(int, int), List<(int Track, int Piece)>>();
        for (var s = 0; s < points.Length; s++)
            for (var k = 0; k + 1 < points[s].Length; k++)
                foreach (var cell in Cells(points[s][k], points[s][k + 1]))
                {
                    if (!cells.TryGetValue(cell, out var list))
                        cells[cell] = list = [];
                    list.Add((s, k));
                }

        void Look((double X, double Z)[] line, double clear, RoadSegment? road, int own)
        {
            var seen = new HashSet<(int, int, int)>();
            for (var k = 0; k + 1 < line.Length; k++)
                foreach (var cell in Cells(line[k], line[k + 1]))
                {
                    if (!cells.TryGetValue(cell, out var list))
                        continue;
                    foreach (var (s, j) in list)
                    {
                        if (s == own || !seen.Add((k, s, j)))
                            continue;
                        if (own >= 0 && (tracks[s].From == tracks[own].From || tracks[s].From == tracks[own].To || tracks[s].To == tracks[own].From || tracks[s].To == tracks[own].To))
                            continue;
                        var (a, b, c, d) = (points[s][j], points[s][j + 1], line[k], line[k + 1]);
                        var (ux, uz, vx, vz) = (b.X - a.X, b.Z - a.Z, d.X - c.X, d.Z - c.Z);
                        var cross = ux * vz - uz * vx;
                        if (Math.Abs(cross) < 1e-9)
                            continue;
                        var t = ((c.X - a.X) * vz - (c.Z - a.Z) * vx) / cross;
                        var u = ((c.X - a.X) * uz - (c.Z - a.Z) * ux) / cross;
                        if (t is < 0.0 or > 1.0 || u is < 0.0 or > 1.0)
                            continue;
                        var lengths = Math.Sqrt((ux * ux + uz * uz) * (vx * vx + vz * vz));
                        if (!found.TryGetValue(tracks[s].Id, out var crossed))
                            found[tracks[s].Id] = crossed = [];
                        crossed.Add(new PassedOver((j + t) / (points[s].Length - 1), Math.Abs(cross) / lengths, Math.Abs(ux * vx + uz * vz) / lengths, clear, road,
                            own >= 0 ? tracks[own] : null, (k + u) / (line.Length - 1)));
                    }
                }
        }

        for (var s = 0; s < points.Length; s++)
            Look(points[s], TrackClear, null, s);
        foreach (var road in roads)
            Look(Points(road.Part), road.Section.Outer + RoadClear, road, -1);
        return found;
    }

    /// What a segment's carried over: each road and track it crosses far enough above, where along its part (metres), and how far either
    /// side is to be kept clear of it.
    private IEnumerable<(double At, double Half, (double X, double Z) Way)> CarriedOver(TrackSegment segment)
    {
        foreach (var crossed in CrossedBy(segment))
        {
            var height = ProfileOf(segment).HeightAt(crossed.T);
            if (crossed.Road is { } road && height - GradeSolver.Interpolate(RoadNetwork.HeightsFor(road), crossed.There) > UnderRoad)
                yield return (crossed.T * segment.Part.Length, crossed.Half, road.Part.DirectionAt(crossed.There));
            else if (crossed.Track is { } track && height - ProfileOf(track).HeightAt(crossed.There) > UnderTrack && !InTunnel(track, crossed.There))
                yield return (crossed.T * segment.Part.Length, crossed.Half, track.Part.DirectionAt(crossed.There));
        }
    }

    /// Whether a track's in a tunnel so far along its part (a share of the way): one set by hand, or one found through a hill. A track
    /// crossed over there is under the ground, not under a bridge.
    private bool InTunnel(TrackSegment track, double share)
    {
        if (TunnelsOf(track) is { } bores && Array.Exists(bores, b => share >= b.From && share <= b.To))
            return true;
        var metres = share * track.Part.Length;
        return _bridgeGround is { } groundAt && GapsOf(track, groundAt).Gaps.Any(g => g.Bore && metres >= g.From && metres <= g.To);
    }

    /// What a run's carried over, along the run (its own segments', and those of the segments it meets at its ends that reach back past
    /// the node onto it).
    private List<(double At, double Half, (double X, double Z) Way)> CarriedOver(Run run)
    {
        var over = new List<(double At, double Half, (double X, double Z) Way)>();
        foreach (var (segment, _) in run.Segments)
        {
            var (s0, s1) = SpanOf(run, segment);
            foreach (var (at, half, across) in CarriedOver(segment))
                over.Add((s1 > s0 ? s0 + at : s0 - at, half, across));
        }

        foreach (var (node, s, way) in (ReadOnlySpan<(TrackNode, double, double)>)[(run.Start, 0.0, -1.0), (run.End, run.Length, 1.0)])
            foreach (var segment in node.Segments)
                if (!run.Spans.ContainsKey(segment.Id))
                    foreach (var (at, half, across) in CarriedOver(segment))
                        over.Add((s + way * (EndsOf(segment).First == node ? at : segment.Part.Length - at), half, across));
        return over;
    }

    /// The run a segment's on, each of its segments with where along the run its part starts and ends.
    public List<(TrackSegment Segment, double S0, double S1)> RunPieces(TrackSegment segment) => PiecesOf(GradeRunOf(segment));

    private static List<(TrackSegment Segment, double S0, double S1)> PiecesOf(Run run) =>
        [.. run.Segments.Select(r => (r.Segment, SpanOf(run, r.Segment).S0, SpanOf(run, r.Segment).S1))];

    /// What bridges are kept for dropped once anything they're worked out from has changed (each then checked again as it's asked for).
    private void FreshBridges(Func<double, double, double> groundAt)
    {
        _bridgeGround = groundAt;
        var now = (Version, GradeVersion, ObjectsVersion, RoadsUnder?.Version ?? 0, GroundState, _groundEdited, _decksSet);
        if (_bridgesOf == now)
            return;
        _bridgesOf = now;
        _bridgesChecked.Clear();
        _bridgesRound.Clear();
        _runsRound.Clear();
    }

    /// A bridge span: a Bridge object laid from one abutment to the other across a gap (its ends: X, Z and EndX, EndZ; its deck's
    /// height, Y), every track over it between its ends carried by it.
    public const string SpanModel = "span";

    public static bool IsSpan(RouteObject o) => o.Kind == ObjectKind.Bridge && o.Model == SpanModel;

    /// How far to either side of a span's line a track can be and be on it, and how far above or below its deck (metres).
    public const double SpanReach = 30.0, SpanLevel = 6.0;

    /// The stretches of a run over the bridge spans round it: each between the span's ends (square across its line at each), its track
    /// near its deck's height.
    private List<(RouteObject Span, (double From, double To) Stretch)> SpansOn(TrackBridge run)
    {
        var tiles = new HashSet<Tile>();
        foreach (var (segment, _, _) in run.Run)
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                    tiles.Add(new Tile(segment.Tile.I + di, segment.Tile.J + dj));
        var on = new List<(RouteObject, (double, double))>();
        var length = run.Run.Max(r => Math.Max(r.S0, r.S1));
        foreach (var tile in tiles)
        {
            if (!_tileObjects.TryGetValue(tile, out var objects))
                continue;
            foreach (var o in objects.Values)
            {
                if (!IsSpan(o))
                    continue;
                var (dx, dz) = (o.EndX - o.X, o.EndZ - o.Z);
                var span = Math.Sqrt(dx * dx + dz * dz);
                if (span < 1.0)
                    continue;
                var (ux, uz) = (dx / span, dz / span);
                bool Over(double s)
                {
                    var (at, _, height) = run.Point(this, s);
                    var (px, pz) = (at.X - o.X, at.Z - o.Z);
                    var t = px * ux + pz * uz;
                    return t >= 0.0 && t <= span && Math.Abs(-px * uz + pz * ux) <= SpanReach && Math.Abs(height - o.Y) <= SpanLevel;
                }

                const double step = 0.5;
                double? start = null;
                for (var s = 0.0; ; s = Math.Min(s + step, length))
                {
                    var inside = Over(s);
                    if (inside && start is null)
                        start = s;
                    if ((!inside || s >= length) && start is { } from)
                    {
                        var to = inside ? s : s - step;
                        if (to - from >= 1.0)
                            on.Add((o, (from, to)));
                        start = null;
                    }

                    if (s >= length)
                        break;
                }
            }
        }

        return on;
    }

    /// The bridges on the run a segment's on, on its own (groundAt: the ground under the trackbed, the route's metres; NaN where it's not
    /// in yet). What's drawn is BridgesOn: with those of the tracks beside it.
    public List<TrackBridge> BridgesOf(TrackSegment segment, Func<double, double, double> groundAt)
    {
        FreshBridges(groundAt);
        var run = GradeRunOf(segment);

        // (A crossover's track has none of its own: it's on its tracks' bridges' deck where they're bridged (BridgedOf).)
        if (run.Segments.TrueForAll(r => IsCrossoverLeg(r.Segment)))
            return [];
        if (_bridgesChecked.Contains(run.Key) && _bridges.TryGetValue(run.Key, out var known))
            return known.Bridges;
        var over = CarriedOver(run);
        var gaps = run.Segments.Select(r => (r.Segment, Found: GapsOf(r.Segment, groundAt))).ToList();
        var beyond = (Start: GapBeyond(run.Start, run, groundAt), End: GapBeyond(run.End, run, groundAt));
        var stamp = RunStamp(run, over, beyond, gaps.Select(g => g.Found.Number));
        _bridgesChecked.Add(run.Key);
        var had = _bridges.TryGetValue(run.Key, out known);
        if (had && known.Stamp == stamp)
            return known.Bridges;

        // (None in a tunnel, nor between its portals' wing walls, the ground held up to the track there round it: each cut back clear of
        // them, what's left too short for a bridge filled instead.)
        var held = new List<(double From, double To)>();
        foreach (var (each, _) in gaps)
        {
            var (s0, s1) = SpanOf(run, each);
            foreach (var bore in TunnelsOf(each) ?? [])
            {
                var (a, b) = (s0 + (s1 - s0) * bore.From, s0 + (s1 - s0) * bore.To);
                var past = Trackbed.PortalsHold(bore);
                held.Add((Math.Min(a, b) - past, Math.Max(a, b) + past));
            }
        }

        var stretches = new List<(double From, double To, bool Deep)>();
        foreach (var (each, found) in gaps)
        {
            var (s0, s1) = SpanOf(run, each);
            foreach (var gap in found.Gaps.Where(g => !g.Bore))
                stretches.Add(s1 > s0 ? (s0 + gap.From, s0 + gap.To, gap.Deep) : (s0 - gap.To, s0 - gap.From, gap.Deep));
        }

        stretches.Sort((a, b) => a.From.CompareTo(b.From));
        var spans = new List<(double From, double To)>();
        for (var k = 0; k < stretches.Count;)
        {
            // (A gap: every stretch within BridgeGap of the last.)
            var (from, to, j) = (stretches[k].From, stretches[k].To, k);
            while (++j < stretches.Count && stretches[j].From - to < BridgeGap)
                to = Math.Max(to, stretches[j].To);
            var length = to - from + (from < BridgeGap ? beyond.Start : 0.0) + (to > run.Length - BridgeGap ? beyond.End : 0.0);
            if (length <= BridgeWhole)
                spans.Add((from, to));
            else
                for (var d = k; d < j; d++)
                    if (stretches[d].Deep)
                        spans.Add((Math.Max(stretches[d].From - BridgeRunOn, from), Math.Min(stretches[d].To + BridgeRunOn, to)));
            k = j;
        }

        spans.AddRange(over.Select(o => (o.At - o.Half - EndsPast, o.At + o.Half + EndsPast)));
        // (None shorter than BridgeLeast; none past the run's ends; those near each other one; a step from a run's end, to its end.)
        var joined = new List<(double From, double To)>();
        foreach (var (from, to) in spans.Where(s => s.To > 0.0 && s.From < run.Length)
                     .Select(s => s.To - s.From < BridgeLeast ? (From: (s.From + s.To - BridgeLeast) * 0.5, To: (s.From + s.To + BridgeLeast) * 0.5) : s)
                     .Select(s => (From: s.From < BridgeStep ? 0.0 : s.From, To: s.To > run.Length - BridgeStep ? run.Length : s.To)).OrderBy(s => s.From))
            if (joined.Count > 0 && from - joined[^1].To < BridgeGap)
                joined[^1] = (joined[^1].From, Math.Max(joined[^1].To, to));
            else
                joined.Add((from, to));

        if (held.Count > 0)
            joined = [.. joined.SelectMany(j => Outside(j, held)).Where(j => j.To - j.From >= BridgeLeast)];

        var pieces = PiecesOf(run);
        (double, double)[] clear = [.. over.Select(o => (o.At - o.Half, o.At + o.Half))];
        var bridges = new List<TrackBridge>();
        var onDecks = DecksOn(new TrackBridge(pieces, 0.0, run.Length));
        // (On an outline's deck: nothing else there.)
        bool Decked((double From, double To) stretch) => onDecks.Exists(d => stretch.From < d.Stretch.To && stretch.To > d.Stretch.From);
        var onSpans = SpansOn(new TrackBridge(pieces, 0.0, run.Length)).FindAll(p => !Decked(p.Stretch));
        var set = BridgeObjectsOn(new TrackBridge(pieces, 0.0, run.Length)).Where(o => !onSpans.Exists(p => o.Stretch.From < p.Stretch.To && o.Stretch.To > p.Stretch.From) && !Decked(o.Stretch)).ToList();
        (double X, double Z)? AcrossIn(double from, double to) => over.Where(o => o.At >= from && o.At <= to).Select(o => ((double X, double Z)?)o.Way).FirstOrDefault();
        bridges.AddRange(onDecks.Select(d => new TrackBridge(pieces, d.Stretch.From, d.Stretch.To, null, true, clear, Deck: d.Deck)));
        bridges.AddRange(joined.Where(j => !Decked(j) && !set.Any(o => j.From < o.Stretch.To && j.To > o.Stretch.From) && !onSpans.Exists(p => j.From < p.Stretch.To && j.To > p.Stretch.From))
            .Select(j => new TrackBridge(pieces, j.From, j.To, Clear: clear, Across: AcrossIn(j.From, j.To))));
        bridges.AddRange(onSpans.Select(p => new TrackBridge(pieces, p.Stretch.From, p.Stretch.To, null, true, clear, BridgeType.Girder, null,
            (p.Span.DeckMaterial, p.Span.PierMaterial, p.Span.SteelMaterial), p.Span)));
        bridges.AddRange(set.Select(o => new TrackBridge(pieces, o.Stretch.From, o.Stretch.To, o.Bridge.Piers, true, clear, o.Bridge.Type, AcrossIn(o.Stretch.From, o.Stretch.To),
            (o.Bridge.DeckMaterial, o.Bridge.PierMaterial, o.Bridge.SteelMaterial))));
        bridges.Sort((a, b) => a.From.CompareTo(b.From));
        _bridges[run.Key] = (bridges, stamp);
        // (Where they've changed: those that weren't there, or aren't any more.)
        var was = had ? known.Bridges : [];
        foreach (var bridge in was.Where(a => !bridges.Exists(b => Same(a, b))).Concat(bridges.Where(a => !was.Exists(b => Same(a, b)))))
        {
            var (a, b) = EndsOn(bridge);
            _bridgesChanged.UnionWith([Tiles.Under(a), Tiles.Under(b), Tiles.Under(((a.X + b.X) * 0.5, (a.Z + b.Z) * 0.5))]);
            if (bridge.Span is { } span)
                _bridgesChanged.Add(span.Tile);
            BridgesVersion++;
        }

        return bridges;
    }

    /// The pieces of a stretch outside every one of some others.
    private static List<(double From, double To)> Outside((double From, double To) stretch, List<(double From, double To)> others)
    {
        var left = new List<(double From, double To)> { stretch };
        foreach (var (from, to) in others)
            left = [.. left.SelectMany(p => p.To <= from || p.From >= to
                ? [p]
                : new[] { (p.From, Math.Min(p.To, from)), (Math.Max(p.From, to), p.To) }.Where(q => q.Item2 - q.Item1 > 1e-6))];
        return left;
    }

    /// How far a gap at a run's end runs on past its node, along the track that does (the furthest of any there; no further looked than
    /// BridgeWhole).
    private double GapBeyond(TrackNode node, Run run, Func<double, double, double> groundAt)
    {
        double From(TrackNode at, TrackSegment came, double gone)
        {
            var furthest = 0.0;
            foreach (var segment in at.Segments)
            {
                if (segment == came || run.Spans.ContainsKey(segment.Id))
                    continue;
                var length = segment.Part.Length;
                var first = EndsOf(segment).First == at;
                var reached = 0.0;
                foreach (var gap in GapsOf(segment, groundAt).Gaps.Where(g => !g.Bore).Select(g => first ? (g.From, g.To) : (From: length - g.To, To: length - g.From)).OrderBy(g => g.From))
                {
                    if (gap.From - reached >= BridgeGap)
                        break;
                    reached = gap.To;
                }

                if (reached > length - BridgeGap && gone + reached < BridgeWhole)
                    reached += From(Other(segment, at), segment, gone + reached);
                furthest = Math.Max(furthest, reached);
            }

            return furthest;
        }

        var last = node.Segments.Find(s => run.Spans.ContainsKey(s.Id));
        return last is null ? 0.0 : Math.Round(From(node, last, 0.0), 1);
    }

    /// Where a bridge's ends are.
    private static ((double X, double Z) From, (double X, double Z) To) EndsOn(TrackBridge bridge)
    {
        (double X, double Z) At(double s)
        {
            foreach (var (segment, s0, s1) in bridge.Run)
                if (s >= Math.Min(s0, s1) - 1e-6 && s <= Math.Max(s0, s1) + 1e-6)
                    return segment.Part.At(Math.Clamp((s - s0) / (s1 - s0), 0.0, 1.0));
            return bridge.Run[^1].Segment.Part.To;
        }

        return (At(bridge.From), At(bridge.To));
    }

    /// Whether two bridges are the same: between the same places (whichever way their run's walked), with the same piers.
    private static bool Same(TrackBridge a, TrackBridge b)
    {
        static bool Near((double X, double Z) p, (double X, double Z) q) => Math.Abs(p.X - q.X) < 0.05 && Math.Abs(p.Z - q.Z) < 0.05;
        var ((a0, a1), (b0, b1)) = (EndsOn(a), EndsOn(b));
        var (pa, pb) = (a.Piers ?? [], b.Piers ?? []);
        return a.Deck?.Id == b.Deck?.Id && (a.Piers is null) == (b.Piers is null) && a.Materials == b.Materials && (Near(a0, b0) && Near(a1, b1) && pa.SequenceEqual(pb) ||
                                                        Near(a0, b1) && Near(a1, b0) && pa.SequenceEqual(pb.Select(p => 1.0 - p).Reverse()));
    }

    /// The bridges on a segment's run, with the tracks beside it's (BridgesRound).
    public List<TrackBridge> BridgesOn(TrackSegment segment, Func<double, double, double> groundAt) =>
        BridgesRound(segment.Tile, groundAt).FindAll(b => b.Run.Exists(r => r.Segment == segment));

    /// Bridges added to a list, but those on a run and stretch one there is already on (the same, seen from another tile).
    public static void AddBridges(List<TrackBridge> to, IEnumerable<TrackBridge> bridges)
    {
        foreach (var bridge in bridges)
            if (!to.Exists(b => b.Run[0].Segment == bridge.Run[0].Segment && b.From < bridge.To && b.To > bridge.From))
                to.Add(bridge);
    }

    /// The bridges of the runs through a tile and the tiles round it: each run's own, and, tracks side by side bridged together, each
    /// carried as far as any beside it is (so none's bank fills another's span), and one beside a bridge with none of its own given one.
    public List<TrackBridge> BridgesRound(Tile tile, Func<double, double, double> groundAt)
    {
        FreshBridges(groundAt);
        if (_bridgesRound.TryGetValue(tile, out var known))
            return known;
        var segments = new List<TrackSegment>();
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
                if (_tileSegments.TryGetValue(new Tile(tile.I + di, tile.J + dj), out var filed))
                    segments.AddRange(filed);
        var runs = new Dictionary<int, (List<(TrackSegment Segment, double S0, double S1)> Pieces, double Length, int Heights)>();
        var bridges = new List<TrackBridge>();
        var from = new List<(int Run, List<TrackBridge> Own, int Heights)>();
        foreach (var segment in segments)
        {
            var run = GradeRunOf(segment);
            if (!runs.ContainsKey(run.Key))
            {
                if (!_runsRound.TryGetValue(run.Key, out var had))
                {
                    // (Its pieces the same list as its bridges', so one found beside it's on the same run.)
                    var own = BridgesOf(segment, groundAt);
                    var heights = new HashCode();
                    foreach (var (each, _) in run.Segments)
                    {
                        heights.Add(ProfileStamp(each));
                        heights.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(each.Part));
                    }

                    _runsRound[run.Key] = had = (own, own.Count > 0 ? own[0].Run : PiecesOf(run), run.Length, heights.ToHashCode());
                }

                runs[run.Key] = (had.Pieces, had.Length, had.Heights);
                bridges.AddRange(had.Own);
                from.Add((run.Key, had.Own, had.Heights));
            }
        }

        if (_bridgesMade.TryGetValue(tile, out var made) && made.From.Count == from.Count &&
            made.From.Zip(from).All(p => p.First.Run == p.Second.Run && p.First.Heights == p.Second.Heights &&
                                         (p.First.Own == p.Second.Own || p.First.Own.Count == 0 && p.Second.Own.Count == 0)))
            return _bridgesRound[tile] = made.Bridges;

        var whole = runs.Select(r => (r.Key, r.Value.Heights, Run: new TrackBridge(r.Value.Pieces, 0.0, r.Value.Length))).ToList();
        var numbered = whole.ToDictionary(r => r.Run.Run, r => (r.Key, r.Heights), (IEqualityComparer<List<(TrackSegment Segment, double S0, double S1)>>)ReferenceEqualityComparer.Instance);
        var beside = new Dictionary<BesideKey, Dictionary<int, (int Heights, (double From, double To)? Stretch)>>();
        for (var pass = 0; pass < 12 && bridges.Count > 0; pass++)
        {
            var grown = false;
            foreach (var group in Groups(bridges, this))
            {
                BesideGroup? looked = null;
                var (number, numberHeights) = numbered[group.Along.Run];
                var key = new BesideKey(number, numberHeights, group);
                if (!beside.TryGetValue(key, out var found))
                    beside[key] = found = BesideFound(tile, key);
                foreach (var (other, heights, run) in whole)
                {
                    if (!found.TryGetValue(other, out var stretch) || stretch.Heights != heights)
                        found[other] = stretch = (heights, BesideOf(looked ??= new BesideGroup(group, this), run));
                    if (stretch.Stretch is not var (start, end))
                        continue;
                    var pieces = run.Run;
                    var over = bridges.FindAll(b => b.Run == pieces && b.From < end && b.To > start);
                    if (over.Exists(b => b.Set || b.From <= start + 0.5 && b.To >= end - 0.5))
                        continue;
                    foreach (var b in over)
                    {
                        (start, end) = (Math.Min(start, b.From), Math.Max(end, b.To));
                        bridges.Remove(b);
                    }

                    bridges.Add(new TrackBridge(pieces, start, end, Clear: over.Count > 0 ? over[0].Clear : null, Across: over.Count > 0 ? over[0].Across : group.Across));
                    grown = true;
                }
            }

            if (!grown)
                break;
        }

        _besideFound[tile] = beside;
        _bridgesMade[tile] = (from, bridges);
        return _bridgesRound[tile] = bridges;
    }

    /// A group's bridge as the tracks round it are compared with it (BesideOf), worked out once for them all: its middle, how far from that
    /// a track can be and be beside it, and its places every BridgeStep along it, on each of its tracks (as they're first wanted).
    private sealed class BesideGroup(BridgeGroup group, TrackNetwork network)
    {
        public double Together { get; } = TrackNetwork.Together(group.Type, BridgeType.Girder);
        public (double X, double Z) Middle { get; } = group.Along.Point(network, (group.From + group.To) * 0.5).At;
        public double Reach => field > 0.0 ? field : field = (group.To - group.From) * 0.5 + Together + group.Offsets.Max(Math.Abs);

        public ((double X, double Z) Way, double Height, (double X, double Z)[] Places)[] Points => field ??= Lay();

        private ((double X, double Z) Way, double Height, (double X, double Z)[] Places)[] Lay()
        {
            var steps = Math.Max(1, (int)Math.Ceiling((group.To - group.From) / BridgeStep));
            var points = new ((double X, double Z) Way, double Height, (double X, double Z)[] Places)[steps + 1];
            for (var k = 0; k <= steps; k++)
            {
                var (at, way, height) = group.Along.Point(network, group.From + (group.To - group.From) * k / steps);
                var left = JunctionGeometry.LeftOf(way);
                points[k] = (way, height, Array.ConvertAll(group.Offsets, offset => (at.X + left.X * offset, at.Z + left.Z * offset)));
            }

            return points;
        }
    }

    /// The stretch of a run that lies beside a group's bridge: along it, no further than BridgeTogether from one of its tracks (a truss's,
    /// TrussTogether) and near level with it. None where that's nothing to speak of.
    private (double From, double To)? BesideOf(BesideGroup group, TrackBridge run)
    {
        // (Only the run's pieces that come within reach of its middle looked at: nothing on the rest is near enough to any of it.)
        var (middle, reach, together) = (group.Middle, group.Reach, group.Together);
        List<(TrackSegment Segment, double S0, double S1)>? within = null;
        foreach (var piece in run.Run)
            if (piece.Segment.Part.AtLeast(middle) <= reach)
                (within ??= []).Add(piece);
        if (within is null)
            return null;
        var near = within.Count == run.Run.Count ? run : new TrackBridge(within, 0.0, run.To);
        if (near.Nearest(middle).Distance > reach)
            return null;
        var (from, to) = (double.MaxValue, double.MinValue);
        foreach (var (way, height, places) in group.Points)
        {
            foreach (var place in places)
            {
                var n = near.Nearest(place);
                if (n.Distance >= together || n.Distance - Math.Abs(n.Left) > 0.3)
                    continue;
                var there = run.Point(this, n.S);
                if (Math.Abs(way.X * there.Way.X + way.Z * there.Way.Z) < 0.99 || Math.Abs(there.Height - height) > BridgeLevel)
                    continue;
                (from, to) = (Math.Min(from, n.S), Math.Max(to, n.S));
            }
        }

        return to - from > BridgeStep ? (from, to) : null;
    }

    /// Whether the track runs on past a bridge's end (its first, or its far one) on another run's bridge, there being a node between the
    /// two in the span; and whether this one's the one that stands a pier there.
    public (bool On, bool Pier) RunsOn(TrackBridge bridge, bool far)
    {
        if (bridge.Run.Count == 0)
            return (false, false);
        var length = bridge.Run.Max(r => Math.Max(r.S0, r.S1));
        if (_bridgeGround is not { } groundAt || (far ? bridge.To < length - 0.01 : bridge.From > 0.01))
            return (false, false);
        var ends = EndsOn(bridge);
        var end = far ? ends.To : ends.From;
        var last = bridge.Run.MinBy(r => Math.Abs((far ? Math.Max(r.S0, r.S1) : Math.Min(r.S0, r.S1)) - (far ? length : 0.0))).Segment;
        var node = Squared(end, last.From) <= Squared(end, last.To) ? last.From : last.To;
        var on = node.Segments.Exists(s => s != last && !bridge.Run.Exists(r => r.Segment == s) &&
                                           BridgesOn(s, groundAt).Exists(b => EndsOn(b) is var other && (Squared(other.From, node) < 0.25 || Squared(other.To, node) < 0.25)));
        return (on, on && node.Segments.TrueForAll(s => s.Id >= last.Id));
    }

    /// What a run's bridges are worked out from, as one number: its segments (the same ones, in order) and their gaps, what it's carried
    /// over, and the bridges set by hand round it (their places).
    private int RunStamp(Run run, List<(double At, double Half, (double X, double Z) Way)> over, (double, double) beyond, IEnumerable<int> gaps)
    {
        var stamp = new HashCode();
        var tiles = new HashSet<Tile>();
        foreach (var (segment, _) in run.Segments)
        {
            stamp.Add(segment);
            tiles.Add(segment.Tile);
        }

        foreach (var number in gaps)
            stamp.Add(number);
        foreach (var each in over)
            stamp.Add(each);
        stamp.Add(beyond);
        foreach (var deck in Decks)
            if (tiles.Any(t => Math.Abs(t.I - Tiles.Under(deck.Corners[0]).I) <= 1 && Math.Abs(t.J - Tiles.Under(deck.Corners[0]).J) <= 1))
                stamp.Add((deck.Id, deck.Stamp));

        foreach (var tile in tiles)
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                    if (_tileObjects.TryGetValue(new Tile(tile.I + di, tile.J + dj), out var objects))
                        foreach (var o in objects.Values)
                            if (o.Kind == ObjectKind.Bridge)
                            {
                                stamp.Add((o.Id, o.X, o.Z, o.EndX, o.EndZ, o.Type));
                                stamp.Add(o.Y);
                                stamp.Add((o.DeckMaterial, o.PierMaterial, o.SteelMaterial));
                                foreach (var pier in o.Piers ?? [])
                                    stamp.Add(pier);
                            }
        return stamp.ToHashCode();
    }

    /// The bridges set by hand on a bridge's run (both their ends on it), each with the stretch of the run it sets.
    private List<(RouteObject Bridge, (double From, double To) Stretch)> BridgeObjectsOn(TrackBridge run)
    {
        var tiles = new HashSet<Tile>();
        foreach (var (segment, _, _) in run.Run)
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                    tiles.Add(new Tile(segment.Tile.I + di, segment.Tile.J + dj));
        var on = new List<(RouteObject, (double, double))>();
        foreach (var tile in tiles)
        {
            if (!_tileObjects.TryGetValue(tile, out var objects))
                continue;
            foreach (var o in objects.Values)
                if (o.Kind == ObjectKind.Bridge && !RoadBridges.IsRoadBridge(o) && !IsSpan(o) && run.Nearest((o.X, o.Z)) is { Distance: <= BridgeOnRun } a &&
                    run.Nearest((o.EndX, o.EndZ)) is { Distance: <= BridgeOnRun } b && Math.Abs(b.S - a.S) > 1.0)
                    on.Add((o, (Math.Min(a.S, b.S), Math.Max(a.S, b.S))));
        }

        return on;
    }

    /// The bridge set by hand that sets a bridge (on its run, overlapping it), if there's one.
    public RouteObject? BridgeObjectOf(TrackBridge bridge) =>
        BridgeObjectsOn(bridge).Where(o => o.Stretch.From < bridge.To && o.Stretch.To > bridge.From).Select(o => o.Bridge).FirstOrDefault();

    /// Bridges gathered into ones that carry tracks side by side: running the same way (within a few degrees), each within BridgeTogether
    /// (either a truss, TrussTogether) of another of them at its middle, spanning the same gap. Those on a bridge span aren't: the span's
    /// built.
    public static List<BridgeGroup> Groups(List<TrackBridge> bridges, TrackNetwork network)
    {
        var groups = new List<List<TrackBridge>>();
        foreach (var bridge in bridges)
        {
            if (bridge.Span is not null || bridge.Deck is not null)
                continue;
            var (middle, way, _) = bridge.Point(network, (bridge.From + bridge.To) * 0.5);
            bool Beside(TrackBridge other)
            {
                var together = Together(bridge.Type, other.Type);
                if (other.Line is null && other.Run.TrueForAll(r => r.Segment.Part.AtLeast(middle) >= together))
                    return false;
                var n = other.Nearest(middle);
                var there = other.Point(network, n.S).Way;
                return n.Distance < together && Math.Abs(way.X * there.X + way.Z * there.Z) > 0.99 && n.S > other.From - 5.0 && n.S < other.To + 5.0;
            }

            var group = groups.Find(g => g.Exists(Beside));
            if (group is not null)
                group.Add(bridge);
            else
                groups.Add([bridge]);
        }

        var gathered = new List<BridgeGroup>();
        foreach (var group in groups)
        {
            // (Along the same track whichever tile it's gathered in: its first segment's lowest number.)
            var along = group.MinBy(g => (g.Run[0].Segment.Id, g.From))!;
            var (from, to) = (along.From, along.To);
            var offsets = new List<double>();
            foreach (var member in group)
            {
                offsets.Add(member == along ? 0.0 : along.Nearest(member.Point(network, (member.From + member.To) * 0.5).At).Left);
                foreach (var end in (ReadOnlySpan<double>)[member.From, member.To])
                {
                    var s = along.Nearest(member.Point(network, end).At).S;
                    (from, to) = (Math.Min(from, s), Math.Max(to, s));
                }
            }

            // (What's beneath any of them, along that one.)
            var clear = new List<(double, double)>();
            foreach (var member in group)
                foreach (var (c0, c1) in member.Clear ?? [])
                    if (c1 > member.From && c0 < member.To)
                    {
                        double Along(double s) => along.Nearest(member.Point(network, Math.Clamp(s, member.From, member.To)).At).S;
                        var (s0, s1) = (Along(c0), Along(c1));
                        clear.Add((Math.Min(s0, s1), Math.Max(s0, s1)));
                    }

            gathered.Add(new BridgeGroup(along, from, to, [.. offsets], group, [.. clear]));
        }

        return gathered;
    }

    /// The stretches of a segment's part its run's bridges carry (shares of the way along it), or null where there are none.
    public (double From, double To)[]? BridgedOf(TrackSegment segment, Func<double, double, double> groundAt)
    {
        if (segment.Building != 0)
            return null;
        if (IsCrossoverLeg(segment))
            return CrossoverBridged(segment, groundAt);
        var bridges = BridgesOn(segment, groundAt);
        if (bridges.Count == 0)
            return null;
        var (_, s0, s1) = bridges[0].Run.Find(r => r.Segment == segment);
        var shares = new List<(double, double)>();
        foreach (var bridge in bridges)
        {
            var (a, b) = ((bridge.From - s0) / (s1 - s0), (bridge.To - s0) / (s1 - s0));
            var (from, to) = (Math.Clamp(Math.Min(a, b), 0.0, 1.0), Math.Clamp(Math.Max(a, b), 0.0, 1.0));
            if (to > from)
                shares.Add((from, to));
        }

        return shares.Count > 0 ? [.. shares] : null;
    }

    /// Whether a segment's a crossover's own track (between its points).
    private bool IsCrossoverLeg(TrackSegment segment) => JunctionOfLeg(segment) is { Kind: JunctionKind.Crossover };

    /// The stretches of a crossover's track over its tracks' bridges' deck (shares of the way along it): wherever it's beside one of them
    /// (BridgeTogether from its run, between its ends), looked at every BridgeStep.
    private (double From, double To)[]? CrossoverBridged(TrackSegment segment, Func<double, double, double> groundAt)
    {
        // (Only those that come near enough any of it.)
        var (middle, near) = (segment.Part.At(0.5), segment.Part.Length * 0.5 + BridgeTogether);
        var bridges = BridgesRound(segment.Tile, groundAt).FindAll(b => b.Run.Exists(r => r.Segment.Part.AtLeast(middle) <= near) && !b.Run.Exists(r => r.Segment == segment));
        if (bridges.Count == 0 && !Decks.Any(d => segment.Part.DistanceTo(d.Corners[0]) < segment.Part.Length + 200.0))
            return null;
        bool Over(double t)
        {
            var p = segment.Part.At(t);
            return Decks.Any(d => OnDeck(d, p, ProfileOf(segment).HeightAt(t))) || bridges.Exists(b => b.Nearest(p) is var n && n.Distance < BridgeTogether && n.S >= b.From && n.S <= b.To);
        }

        var shares = new List<(double, double)>();
        var steps = Math.Max(2, (int)Math.Ceiling(segment.Part.Length / BridgeStep));
        double? from = null;
        for (var k = 0; k <= steps; k++)
        {
            var t = (double)k / steps;
            if (Over(t))
                from ??= t;
            else if (from is { } f)
            {
                shares.Add((f, (k - 1.0) / steps));
                from = null;
            }
        }

        if (from is { } last)
            shares.Add((last, 1.0));
        return shares.Count > 0 ? [.. shares] : null;
    }
}
