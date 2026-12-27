namespace Highball.World;

/// A tunnel (a Tunnel object: its portals, X Z and EndX EndZ, on the track it's built along): that track's stretch between its portals
/// (Along), and every track through it (Members, Along first, each its own stretch), each one's offset to Along's left at the tunnel's
/// middle (Offsets, in Members' order). Its bore is sized from them (BoreHalf, Crown): a horseshoe 23 ft clear over the rail and 8 ft
/// clear either side of the outer tracks' middles, as the truss is.
public sealed record TrackTunnel(RouteObject Object, TrackBridge Along, List<TrackBridge> Members, double[] Offsets)
{
    /// How far over the rail it's clear, and either side of the outer tracks' middles (metres): 23 ft and 8 ft; a box's either side
    /// (measured, the I-15 box at Cajon Summit against its rails: its opening 6.4 m across over one track).
    public const double Clear = 7.0104, SideClear = 2.4384, BoxSideClear = 3.2;

    /// Its bore's middle (to Along's left) and its half width, clear.
    public double Middle => (Offsets.Max() + Offsets.Min()) * 0.5;
    public double BoreHalf => (Offsets.Max() - Offsets.Min()) * 0.5 + (Box ? BoxSideClear : SideClear);

    /// How far over the formation its crown is, clear (the rail's TrackMesh.RailTop over it): a box's roof's underside.
    public double Crown => TrackMesh.RailTop + Clear;

    /// Whether it's a box (cut and cover) rather than bored.
    public bool Box => Object.Bore == TunnelType.Box;


    /// How high over the formation its lining's top is, and its portals' headwalls (a box's level with the fill over it, as at the
    /// I-15 box).
    public double Top => Crown + Trackbed.Lining;
    public double Head => Box ? Top + Trackbed.Cover : Trackbed.HeadOver(Crown);

    /// A box's portals each turned from square to the track (RouteObject.Skew): how far along Along its headwall's line runs for each
    /// metre to Along's left from its bore's middle, at Along's From and at its To (the same whichever way the track's taken: the way
    /// along and the left both turn round). None for a bored one. Whether its object's first portal (X, Z) is at Along's To.
    public double SkewFrom { get; init; }
    public double SkewTo { get; init; }
    public bool Turned { get; init; }

    /// How far a portal's headwall can be turned from square to the track (degrees).
    public const double MostSkew = 45.0;

    /// How far along Along its portal at From (or To, far) is so far to Along's left (metres; turned with its headwall, Trackbed.SkewReach).
    public double PortalAt(bool far, double left) =>
        (far ? Along.To : Along.From) + Math.Clamp(left - Middle, -Trackbed.SkewReach(BoreHalf, Head), Trackbed.SkewReach(BoreHalf, Head)) * (far ? SkewTo : SkewFrom);

    /// Its middle, where it's filed (the tile its portals and lining are built in are those they stand in).
    public (double X, double Z) At(TrackNetwork network) => Along.Point(network, (Along.From + Along.To) * 0.5).At;
}

/// Where the track runs through a hill. A tunnel's found (FoundTunnels: where the track runs deep enough under the ground for a bored
/// tunnel's portals, or OpenStreetMap has it in a tunnel), or set by hand, a Tunnel object for its portals, in place of any found on the
/// same stretch; the tracks through both its portals are in it. The trackbed leaves the ground whole over it, built up over it where
/// it's thin (TunnelsOf), and its lining and portals are built with the bridges (BridgeMeshes.Tunnels).
public sealed partial class TrackNetwork
{
    /// How near a tunnel's portals its first track runs, and how near them any other track through it; how far apart along a track the
    /// ground over it's looked at for where a tunnel could be (metres).
    private const double TunnelOnRun = 3.0, TunnelTogether = 7.0, CoverStep = 4.0;

    /// The shortest tunnel found where the track's only deep in the ground, and where OpenStreetMap has one; how near each other two
    /// stretches through a hill are to be one tunnel (metres).
    public const double TunnelFound = 50.0, TunnelFoundOsm = 20.0, TunnelJoin = 4.0;

    /// Goes up when where the track's through a hill's found otherwise than it was (the tunnels found may have changed).
    public int TunnelsVersion { get; private set; }

    /// Whether a place is over a tunnel: between its portals and within its sides (its lining and a metre past it).
    public bool InTunnel((double X, double Z) p)
    {
        var tile = Tiles.Under(p);
        if (!TileSegments.ContainsKey(tile))
            return false;
        foreach (var tunnel in TunnelsNear(tile))
        {
            var (s, _, left) = tunnel.Along.Nearest(p);
            if (s >= tunnel.PortalAt(false, left) && s <= tunnel.PortalAt(true, left) && Math.Abs(left - tunnel.Middle) <= tunnel.BoreHalf + Trackbed.Lining + 1.0)
                return true;
        }

        return false;
    }

    /// Each run's tunnels found (by its key): all dropped when the track's changed, only those round a tile read in or let go, or whose
    /// gaps have changed.
    private TrackCache<int, List<TrackTunnel>>? _tunnelsFound;

    /// How deep in the untouched ground a single track's tunnel's portal has to be (its headwall's height over the formation).
    public static double PortalCover => Trackbed.HeadOver(TrackMesh.RailTop + TrackTunnel.Clear);

    /// Where a segment lies deeper in the untouched ground (groundAt: the ground under the trackbed, NaN where it's not in) than a
    /// portal's headwall stands, so a tunnel could be: those stretches (shares of the way along it).
    public List<(double From, double To)> TunnelCandidates(TrackSegment segment, Func<double, double, double> groundAt)
    {
        var deep = new List<(double, double)>();
        var profile = ProfileOf(segment);
        var steps = Math.Max(1, (int)Math.Ceiling(segment.Part.Length / CoverStep));
        double? start = null;
        for (var k = 0; k <= steps; k++)
        {
            var t = k / (double)steps;
            var at = segment.Part.At(t);
            var ground = groundAt(at.X, at.Z);
            if (!double.IsNaN(ground) && ground - profile.HeightAt(t) >= PortalCover)
                start ??= t;
            else if (start is { } s)
            {
                deep.Add((s, (k - 1) / (double)steps));
                start = null;
            }
        }

        if (start is { } open)
            deep.Add((open, 1.0));
        return deep;
    }

    /// The tunnels near a tile: those set (filed in it and the tiles round it), each worked out from the track there; and those found
    /// on the runs of the track there, but where one's set on the same stretch.
    /// Kept (asked for by every segment near one, each time anything's worked out from it): not to be changed by what asks.
    public IReadOnlyList<TrackTunnel> TunnelsNear(Tile tile)
    {
        _tunnelsNear ??= new TrackCache<Tile, List<TrackTunnel>>(this);
        if (_tunnelsNear.TryGetValue(tile, out var known))
            return known;
        var stamp = _tunnelsNear.Stamp;
        var from = new HashSet<Tile> { tile };
        var near = TunnelsNear(tile, from);
        _tunnelsNear.Set(tile, near, from, stamp);
        return near;
    }

    /// The tunnels near each tile (TunnelsNear), kept with the tiles of every run they were looked for on.
    private TrackCache<Tile, List<TrackTunnel>>? _tunnelsNear;

    /// TunnelsNear worked out, the tiles of the runs looked at added to those given (from).
    private List<TrackTunnel> TunnelsNear(Tile tile, HashSet<Tile> from)
    {
        var near = new List<TrackTunnel>();
        var runs = new HashSet<int>();
        void From(TrackSegment segment) => from.UnionWith(GradeRunOf(segment).Segments.Select(r => r.Segment.Tile));
        var found = new List<TrackTunnel>();
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
            {
                var at = new Tile(tile.I + di, tile.J + dj);
                if (_tileObjects.TryGetValue(at, out var objects))
                    foreach (var o in objects.Values)
                    {
                        if (o.Kind != ObjectKind.Tunnel)
                            continue;
                        foreach (var segment in SegmentsNear((o.X, o.Z), TunnelTogether))
                            From(segment);
                        if (TunnelOf(o) is { } tunnel)
                            near.Add(tunnel);
                    }

                if (_tileSegments.TryGetValue(at, out var filed))
                    foreach (var segment in filed)
                        if (runs.Add(GradeRunOf(segment).Key))
                        {
                            From(segment);
                            found.AddRange(FoundTunnels(segment));
                        }
            }

        // (In order of their ids, so a pair of tracks' found tunnels come to the same one whichever tile they're looked at from.)
        foreach (var tunnel in found.OrderBy(t => t.Object.Id))
        {
            var on = tunnel.Along;
            var set = near.Exists(t => t.Members.Exists(m => m.Run.Exists(r => on.Run.Exists(q => q.Segment == r.Segment))) && Overlap(t, on));
            if (!set && !near.Exists(t => t.Object.Id == tunnel.Object.Id))
                near.Add(tunnel);
        }

        return near;

        // (Whether a tunnel's portals reach over a stretch of a run.)
        static bool Overlap(TrackTunnel tunnel, TrackBridge on)
        {
            var (a, b) = ((tunnel.Object.X, tunnel.Object.Z), (tunnel.Object.EndX, tunnel.Object.EndZ));
            var (sa, sb) = (on.Nearest(a).S, on.Nearest(b).S);
            return Math.Min(sa, sb) < on.To && Math.Max(sa, sb) > on.From;
        }
    }

    /// The tunnels found on a segment's run, from the stretches through a hill found with its gaps (Gap.Bore): each stretch, those near
    /// each other one, so long at least (TunnelFound; where OpenStreetMap has it, TunnelFoundOsm); bored where both its portals are deep
    /// enough for a headwall, else a box. Each a Tunnel object of its own, not set (its id below nought, the same each time it's found).
    public List<TrackTunnel> FoundTunnels(TrackSegment segment)
    {
        _tunnelsFound ??= new TrackCache<int, List<TrackTunnel>>(this);
        var run = GradeRunOf(segment);
        if (_tunnelsFound.TryGetValue(run.Key, out var known))
            return known;
        var stamp = _tunnelsFound.Stamp;
        var stretches = new List<(double From, double To, bool Deep)>();
        foreach (var (each, _) in run.Segments)
        {
            if (_gaps.GetValueOrDefault(each.Id) is not { } gaps)
                continue;
            var (s0, s1) = SpanOf(run, each);
            foreach (var gap in gaps.Gaps.Where(g => g.Bore))
                stretches.Add(s1 > s0 ? (s0 + gap.From, s0 + gap.To, gap.Deep) : (s0 - gap.To, s0 - gap.From, gap.Deep));
        }

        stretches.Sort((a, b) => a.From.CompareTo(b.From));
        var tunnels = new List<TrackTunnel>();
        var pieces = PiecesOf(run);
        for (var k = 0; k < stretches.Count;)
        {
            var (from, to, j, osm) = (stretches[k].From, stretches[k].To, k, !stretches[k].Deep);
            while (++j < stretches.Count && stretches[j].From - to < TunnelJoin)
            {
                to = Math.Max(to, stretches[j].To);
                osm |= !stretches[j].Deep;
            }

            var (first, last) = (stretches[k], stretches[j - 1]);
            k = j;
            if (to - from < (osm ? TunnelFoundOsm : TunnelFound))
                continue;
            var along = new TrackBridge(pieces, 0.0, run.Length);
            var (a, _, height) = along.Point(this, from);
            var (b, _, _) = along.Point(this, to);
            var o = new RouteObject
            {
                Id = -1 - (HashCode.Combine(run.Key, (int)Math.Round(from)) & 0x3FFFFFFF), Kind = ObjectKind.Tunnel, Model = "tunnel",
                X = a.X, Y = height, Z = a.Z, EndX = b.X, EndZ = b.Z, Bore = first.Deep && last.Deep ? TunnelType.Bored : TunnelType.Box,
            };
            if (TunnelOf(o) is { } tunnel)
                tunnels.Add(tunnel);
        }

        _tunnelsFound.Set(run.Key, tunnels, run.Segments.Select(r => r.Segment.Tile), stamp);
        return tunnels;
    }

    /// A Tunnel object worked out from the track through its portals; null where no track runs through both.
    public TrackTunnel? TunnelOf(RouteObject o)
    {
        var (a, b) = ((o.X, o.Z), (o.EndX, o.EndZ));
        TrackBridge? StretchOn(TrackSegment segment, double reach)
        {
            var pieces = RunPieces(segment);
            var run = new TrackBridge(pieces, 0.0, pieces.Max(r => Math.Max(r.S0, r.S1)));
            var (na, nb) = (run.Nearest(a), run.Nearest(b));
            if (na.Distance > reach || nb.Distance > reach || Math.Abs(nb.S - na.S) < 1.0)
                return null;
            return run with { From = Math.Min(na.S, nb.S), To = Math.Max(na.S, nb.S) };
        }

        var first = SegmentsNear(a, TunnelOnRun).OrderBy(s => s.Part.DistanceTo(a)).Select(s => StretchOn(s, TunnelOnRun)).FirstOrDefault(s => s is not null);
        if (first is null)
            return null;
        var members = new List<TrackBridge> { first };
        var seen = new HashSet<TrackSegment>(first.Run.Select(r => r.Segment));
        foreach (var segment in SegmentsNear(a, TunnelTogether))
        {
            if (seen.Contains(segment) || StretchOn(segment, TunnelTogether) is not { } other)
                continue;
            seen.UnionWith(other.Run.Select(r => r.Segment));
            members.Add(other);
        }

        var offsets = members.Select(m => m == first ? 0.0 : first.Nearest(m.Point(this, (m.From + m.To) * 0.5).At).Left).ToArray();
        var turned = first.Nearest(a).S > first.Nearest(b).S;
        double SkewOf(double degrees) =>
            o.Bore == TunnelType.Box ? Math.Tan(Math.Clamp(degrees, -TrackTunnel.MostSkew, TrackTunnel.MostSkew) * Math.PI / 180.0) : 0.0;
        var (skewA, skewB) = (SkewOf(o.Skew), SkewOf(o.EndSkew));
        return new TrackTunnel(o, first, members, offsets) { SkewFrom = turned ? skewB : skewA, SkewTo = turned ? skewA : skewB, Turned = turned };
    }

    /// The tunnels through a segment's part, as the trackbed takes them (Trackbed.Bore): where along it each one's portals are (shares
    /// of the way along it, beyond its ends where they're on the track before or after it), how far its bore's insides are from this
    /// track on either side, and how high over the formation its portal's headwall stands. Null where there are none.
    /// A segment on from either end of a track's run through a tunnel (at the node it ends at) has it too, where the tunnel's portal is
    /// within PortalReach of that node: a box's wing walls stand out over the track before or after the run.
    public Trackbed.Bore[]? TunnelsOf(TrackSegment segment)
    {
        List<Trackbed.Bore>? bores = null;
        foreach (var tunnel in TunnelsNear(segment.Tile))
        {
            var k = tunnel.Members.FindIndex(m => m.Run.Exists(r => r.Segment == segment));
            var inRun = k >= 0;
            double s0, s1;
            if (inRun)
                (_, s0, s1) = tunnel.Members[k].Run.Find(r => r.Segment == segment);
            else if (OnFromRun(tunnel, segment) is { } on)
                (k, s0, s1) = on;
            else
                continue;
            var member = tunnel.Members[k];
            var (a, b) = ((member.From - s0) / (s1 - s0), (member.To - s0) / (s1 - s0));
            var (from, to) = (Math.Min(a, b), Math.Max(a, b));
            if (inRun && (to < -0.5 || from > 1.5))
                continue;
            // (Its insides from this track, to Along's left and right; then to its part's, the way it runs against Along's.)
            var off = tunnel.Offsets[k];
            var (toLeft, toRight) = (tunnel.Middle + tunnel.BoreHalf - off, off - tunnel.Middle + tunnel.BoreHalf);
            var (at, way, _) = member.Point(this, (member.From + member.To) * 0.5);
            var along = tunnel.Along.Point(this, tunnel.Along.Nearest(at).S).Way;
            var same = (way.X * along.X + way.Z * along.Z >= 0.0) == (s1 >= s0);
            (bores ??= []).Add(new Trackbed.Bore(from, to, same ? toLeft : toRight, same ? toRight : toLeft, tunnel.Head, tunnel.Top, tunnel.Box,
                same ? tunnel.SkewFrom : tunnel.SkewTo, same ? tunnel.SkewTo : tunnel.SkewFrom));
        }

        return bores?.ToArray();
    }

    /// How far out from its portals a tunnel shapes the ground (metres): a box's wing walls and the ground eased past their ends, a
    /// bored one's mouth; and as far again as its portals are turned.
    private static double PortalReach(TrackTunnel tunnel) =>
        tunnel.Box
            ? Trackbed.WingAlong * tunnel.Head + Trackbed.WingEndEase(tunnel.BoreHalf * 2.0, tunnel.Head) + 1.0 +
              Trackbed.SkewReach(tunnel.BoreHalf, tunnel.Head) * Math.Max(Math.Abs(tunnel.SkewFrom), Math.Abs(tunnel.SkewTo))
            : Trackbed.Mouth + 1.0;

    /// A segment on from an end of one of a tunnel's tracks' runs (meeting it at the node the run ends at) whose portal there is within
    /// PortalReach of that node: which track, and where the segment's ends would be along its run, carried on past it.
    private (int Member, double S0, double S1)? OnFromRun(TrackTunnel tunnel, TrackSegment segment)
    {
        var reach = PortalReach(tunnel);
        for (var k = 0; k < tunnel.Members.Count; k++)
        {
            var member = tunnel.Members[k];
            var run = member.Run;
            var (start, end) = (run.Min(r => Math.Min(r.S0, r.S1)), run.Max(r => Math.Max(r.S0, r.S1)));
            var (portalFrom, portalTo) = (Math.Min(member.From, member.To), Math.Max(member.From, member.To));
            var first = run.MinBy(r => Math.Min(r.S0, r.S1));
            var last = run.MaxBy(r => Math.Max(r.S0, r.S1));
            var length = segment.Part.Length;
            if (portalFrom - start <= reach && (first.S0 <= first.S1 ? first.Segment.From : first.Segment.To) is var before && (segment.From == before || segment.To == before))
                return segment.From == before ? (k, start, start - length) : (k, start - length, start);
            if (end - portalTo <= reach && (last.S0 <= last.S1 ? last.Segment.To : last.Segment.From) is var after && (segment.From == after || segment.To == after))
                return segment.From == after ? (k, end, end + length) : (k, end + length, end);
        }

        return null;
    }
}
