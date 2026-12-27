namespace Highball.World;

/// A bridge's outline worked out as it's built (BridgeMeshes.Outline) and as the ground's shaped to it (Trackbed): the tracks on it, its
/// deck's height, its slab's edge, its abutments and its spans. In the route's metres. Made again whenever what it's worked out from
/// changes (Stamp), never changed.
public sealed class OutlineDeck
{
    /// How far either side of a track's middle the deck's as high as it is there; how far a wing wall runs on from a corner; how thick an
    /// abutment and a wing wall are; and how near an end a retaining wall has to be to be its abutment (metres).
    private const double TrackHalf = 2.6, Wing = 6.0, EndThick = 0.8, WingThick = 0.4, OnWall = 1.0;

    /// How far apart its girders stand, how far in from its sides the outer ones do, and how much clear of what's beneath a pier's kept
    /// (metres).
    private const double GirdersApart = 2.4, GirderIn = 0.6, PierClear = 1.0;

    public int Id { get; }
    public DeckLook Look { get; }
    public (double X, double Z)[] Corners => Look.Corners;

    /// Its tracks, each the places along it over the deck (a metre or so apart, and one past each side), at its height there.
    public (double X, double Z, double Height)[][] Tracks { get; }

    /// The slab's edge: the outline's, its ends carried on over what they rest on, to where the ground behind is cut.
    public (double X, double Y, double Z)[] Ring { get; }

    /// The abutments and wing walls it needs of its own, as retaining walls.
    public RetainingWall[] Abutments { get; }

    /// Its ends with an abutment or a wall under them, for the walls there to be topped off flush with it.
    public DeckEnd[] Rests { get; }

    /// Its girders' lines, each from one end to the other; and its piers (shares of the way along).
    public ((double X, double Z) A, (double X, double Z) B)[] Girders { get; }
    public double[] Piers { get; }

    /// What it's built as: as it's set (Look.Type), but a girder bridge where it hasn't two sides from end to end for steelwork to stand along
    /// (Sided). With plate girders or trusses, how they're laid out and the bridge they are, between its abutments.
    public BridgeType Type { get; }
    public bool Sided { get; }
    public (DeckFrame Frame, BridgeGroup Bridge)? Steel { get; }

    /// Its surface's edge: its slab's; between plate girders or trusses, the middle of each.
    public (double X, double Z)[] Floor { get; }

    /// The narrowest a deck between plate girders or trusses can be, and the shortest a side of it (metres).
    private const double SidedWide = 4.0, SidedLong = 6.0;

    public (double X0, double Z0, double X1, double Z1) Bounds { get; }

    /// What it's built from, as one number (its paint aside).
    public int Stamp { get; }

    private readonly double _turn;
    private readonly (double X, double Y, double Z)[] _laid;
    private readonly List<(int A, int B, int C)> _triangles;

    private OutlineDeck(BridgeOutline outline, (double X, double Z, double Height)[][] tracks, IReadOnlyList<WallLine> walls, IReadOnlyCollection<(double X, double Z)> wallEnds,
        Func<(double X, double Z), double, double, bool> beneath)
    {
        (Id, Look, Tracks) = (outline.Id, outline.Look, tracks);
        var corners = Corners;
        var n = corners.Length;
        var area = 0.0;
        for (int i = 0, j = n - 1; i < n; j = i++)
            area += corners[j].X * corners[i].Z - corners[i].X * corners[j].Z;
        _turn = area >= 0.0 ? 1.0 : -1.0;
        _laid = [.. corners.Select((c, k) => (c.X, Look.Heights[k], c.Z))];
        _triangles = Outline.Triangles(_laid);

        // (Each end: how far past it the ground's cut, and whether a wall already stands under it.)
        var (past, walled) = (new double[n], new bool[n]);
        for (var k = 0; k < n; k++)
        {
            if (!Look.Ends[k])
                continue;
            past[k] = WingThick * 0.5;
            foreach (var wall in walls)
                if (Under(wall, k) is { } off)
                    (past[k], walled[k]) = (off, true);
        }

        Ring = [.. Offset([.. corners], past).Select(p => (p.X, 0.0, p.Z))];
        for (var k = 0; k < n; k++)
            Ring[k] = Ring[k] with { Y = Height(Ring[k].X, Ring[k].Z) };
        Abutments = AbutmentsOf(walled, wallEnds);
        Rests = [.. Enumerable.Range(0, n).Where(k => Look.Ends[k]).Select(k => new DeckEnd(corners[k], corners[(k + 1) % n], Height))];
        Bounds = (Ring.Min(p => p.X), Ring.Min(p => p.Z), Ring.Max(p => p.X), Ring.Max(p => p.Z));
        var chains = Chains();
        Girders = GirdersOf(chains);
        Sided = Framed(chains, 0.0) is { } plain && plain.Narrowest >= SidedWide;
        Type = Sided ? Look.Type : BridgeType.Girder;
        if (Type == BridgeType.Girder)
            (Floor, Piers) = ([.. Ring.Select(p => (p.X, p.Z))], Look.Piers ?? Evenly(beneath));
        else
        {
            var (sideIn, endIn) = Type == BridgeType.ThroughTruss ? (BridgeMeshes.TrussSideIn, BridgeMeshes.TrussEndIn) : (BridgeMeshes.PlateSideIn, BridgeMeshes.PlateEndIn);
            var frame = Framed(chains, sideIn)!;
            Steel = (frame, SteelOf(frame, endIn, beneath));
            Floor = Offset([.. Ring.Select(p => (p.X, p.Z))], [.. Enumerable.Range(0, n).Select(k => Look.Ends[k] ? 0.0 : -sideIn)]);
            var (from, long_) = (Steel.Value.Bridge.From, Steel.Value.Bridge.To - Steel.Value.Bridge.From);
            Piers = [.. Steel.Value.Bridge.Piers.Select(p => (from + p * long_) / Length)];
        }

        var stamp = new HashCode();
        stamp.Add(Id);
        foreach (var p in Ring)
            stamp.Add(p);
        foreach (var p in _laid)
            stamp.Add(p);
        foreach (var end in Look.Ends)
            stamp.Add(end);
        foreach (var pier in Piers)
            stamp.Add(pier);
        stamp.Add(Type);
        stamp.Add((Look.DeckMaterial, Look.PierMaterial, Look.SteelMaterial));
        foreach (var track in tracks)
            foreach (var p in track)
                stamp.Add(p);
        foreach (var wall in Abutments)
            foreach (var p in wall.Look.Points)
                stamp.Add(p);
        Stamp = stamp.ToHashCode();
    }

    /// An outline's deck as things are now: the tracks on it, the retaining walls round it (their lines in the route's metres, and their
    /// ends), and the roads under it.
    public static OutlineDeck Of(BridgeOutline outline, TrackNetwork network, IReadOnlyList<WallLine> walls, IReadOnlyCollection<(double X, double Z)> wallEnds,
        TrackNetwork.DeckSurroundings? round = null) =>
        new(outline, network.TracksOver(outline.Look), walls, wallEnds, (round ?? network.RoundDeck(outline.Look.Corners)).Beneath);

    /// Its deck's height at a place: its tracks', evenly between them (each flat across under its ballast); with none, level between its
    /// corners.
    public double Height(double x, double z)
    {
        if (Tracks.Length == 0)
        {
            if (Outline.HeightAt(_laid, _triangles, (x, z)) is { } inside)
                return inside;
            var (edge, t, _, _) = Outline.Nearest(_laid, (x, z));
            return Outline.EdgeHeight(_laid, edge, t);
        }

        var (sum, weight) = (0.0, 0.0);
        foreach (var track in Tracks)
        {
            var (d, height) = Off(track, x, z);
            var far = Math.Max(d - TrackHalf, 0.0) + 0.05;
            var w = 1.0 / (far * far);
            (sum, weight) = (sum + height * w, weight + w);
        }

        return sum / weight;
    }

    /// How far a place is from the nearest of its tracks, and that track's height there.
    public (double Distance, double Height) Track((double X, double Z) p) =>
        Tracks.Length == 0 ? (double.MaxValue, 0.0) : Tracks.Select(t => Off(t, p.X, p.Z)).MinBy(t => t.Distance);

    /// The height, by a place on one of its tracks, of whichever of the others is furthest from its height there (with no other, its own).
    public double TrackHeight(int track, (double X, double Z) p, bool others)
    {
        var own = Off(Tracks[track], p.X, p.Z).Height;
        return Tracks.Where((_, k) => k != track == others).Select(t => Off(t, p.X, p.Z).Height).DefaultIfEmpty(own).MaxBy(h => Math.Abs(h - own));
    }

    private static (double Distance, double Height) Off((double X, double Z, double Height)[] track, double x, double z)
    {
        // (Its places are a metre or so apart on a smooth line: roughly where first, then round there.)
        const int Rough = 8;
        var (about, nearest) = (0, double.MaxValue);
        for (var k = 0; k < track.Length; k += Rough)
            if ((track[k].X - x) * (track[k].X - x) + (track[k].Z - z) * (track[k].Z - z) is var far && far < nearest)
                (about, nearest) = (k, far);
        var best = (Distance: double.MaxValue, Height: 0.0);
        for (var k = Math.Max(about - Rough, 0); k + 1 < Math.Min(about + Rough + 2, track.Length); k++)
        {
            var (a, b) = (track[k], track[k + 1]);
            var (dx, dz) = (b.X - a.X, b.Z - a.Z);
            var t = Math.Clamp(((x - a.X) * dx + (z - a.Z) * dz) / Math.Max(dx * dx + dz * dz, 1e-9), 0.0, 1.0);
            var (ox, oz) = (x - a.X - dx * t, z - a.Z - dz * t);
            var d = ox * ox + oz * oz;
            if (d < best.Distance)
                best = (d, a.Height + (b.Height - a.Height) * t);
        }

        return (Math.Sqrt(best.Distance), best.Height);
    }

    public bool Contains((double X, double Z) p) =>
        p.X >= Bounds.X0 && p.X <= Bounds.X1 && p.Z >= Bounds.Z0 && p.Z <= Bounds.Z1 && Outline.Contains(Ring, p);

    /// Whether a place is straight behind one of its ends (over none of it).
    public bool Behind((double X, double Z) p) => Outline.Nearest(Ring, p) is { T: > 0.0 and < 1.0 } near && Look.Ends[near.Edge];

    /// The way out across an edge of it.
    public (double X, double Z) Out(int edge)
    {
        var (a, b) = (Corners[edge], Corners[(edge + 1) % Corners.Length]);
        var way = Way(a, b);
        return (way.Z * _turn, -way.X * _turn);
    }

    private static (double X, double Z) Way((double X, double Z) a, (double X, double Z) b)
    {
        var (dx, dz) = (b.X - a.X, b.Z - a.Z);
        var length = Math.Max(Math.Sqrt(dx * dx + dz * dz), 1e-9);
        return (dx / length, dz / length);
    }

    /// The outline (or its slab's edge) with each edge moved out so far (in: less than nothing), its corners where the edges meet then.
    public (double X, double Z)[] Offset((double X, double Z)[] ring, double[] by)
    {
        var n = ring.Length;
        var moved = new (double X, double Z)[n];
        for (var k = 0; k < n; k++)
        {
            var before = (k + n - 1) % n;
            var (p, q) = (Out(before), Out(k));
            var (a, b) = (by[before], by[k]);
            var det = p.X * q.Z - p.Z * q.X;
            var (dx, dz) = Math.Abs(det) > 0.05 ? ((a * q.Z - b * p.Z) / det, (p.X * b - q.X * a) / det) : (q.X * b, q.Z * b);
            var (far, most) = (Math.Sqrt(dx * dx + dz * dz), Math.Max(Math.Abs(a), Math.Abs(b)) * 4.0);
            var scale = far > most ? most / far : 1.0;
            moved[k] = (ring[k].X + dx * scale, ring[k].Z + dz * scale);
        }

        return moved;
    }

    /// How far past an end a retaining wall's line runs, if it's under all of it, holding up the ground behind it.
    private double? Under(WallLine wall, int edge)
    {
        var (a, b) = (Corners[edge], Corners[(edge + 1) % Corners.Length]);
        var o = Out(edge);
        var most = double.MinValue;
        foreach (var t in (ReadOnlySpan<double>)[0.05, 0.5, 0.95])
        {
            var (x, z) = (a.X + (b.X - a.X) * t, a.Z + (b.Z - a.Z) * t);
            var place = wall.Nearest(x, z);
            var (at, left) = wall.Point(place.Along);
            var off = (at.X - x) * o.X + (at.Z - z) * o.Z;
            if (place.Past || place.Off > OnWall || left.X * o.X + left.Z * o.Z < 0.9)
                return null;
            most = Math.Max(most, off);
        }

        return most;
    }

    /// The abutment under each stretch of ends with no wall there, a wing wall on from each of its corners along the line of the side it
    /// meets there, but where a retaining wall's end is at the corner.
    private RetainingWall[] AbutmentsOf(bool[] walled, IReadOnlyCollection<(double X, double Z)> wallEnds)
    {
        var n = Corners.Length;
        var walls = new List<RetainingWall>();
        bool Bare(int k) => Look.Ends[k] && !walled[k];
        void Add((double X, double Z)[] points, double[] tops, double thick) => walls.Add(new RetainingWall
        {
            Id = -(Id * 64 + walls.Count + 1), Tile = Tiles.Under(points[0]),
            Look = new WallLook([.. points.Select(p => (Math.Round(p.X, 3), Math.Round(p.Z, 3)))], _turn > 0.0) { Tops = tops, Thick = thick, Material = Look.DeckMaterial, Abutment = true },
        });

        var all = Enumerable.Range(0, n).All(Bare);
        for (var first = 0; first < (all ? 1 : n); first++)
        {
            if (!Bare(first) || !all && Bare((first + n - 1) % n))
                continue;
            var count = 1;
            while (count < n && Bare((first + count) % n))
                count++;
            var points = Enumerable.Range(first, count + 1).Select(k => Corners[k % n]).ToArray();
            double Top((double X, double Z) p) => Height(p.X, p.Z);

            void WingAt((double X, double Z) corner, (double X, double Z) along, int end, bool before)
            {
                if (all || wallEnds.Any(w => Math.Abs(w.X - corner.X) + Math.Abs(w.Z - corner.Z) < 0.05))
                    return;
                var (way, o) = (Way(along, corner), Out(end));
                if (way.X * o.X + way.Z * o.Z < 0.3)
                    way = o;
                var far = (corner.X + way.X * Wing, corner.Z + way.Z * Wing);
                Add(before ? [far, corner] : [corner, far], [Top(corner), Top(corner)], WingThick);
            }

            WingAt(points[0], Corners[(first + n - 1) % n], first, true);
            Add(points, [.. points.Select(Top)], EndThick);
            WingAt(points[^1], Corners[(first + count + 1) % n], (first + count - 1) % n, false);
        }

        return [.. walls];
    }

    // --- What's under it. ---

    private double Long(int k) => DeckFrame.Between(Corners[k], Corners[(k + 1) % Corners.Length]);

    /// Its one end and its other, each the edges it's made of in order: its two longest stretches of ends; with fewer, the edge furthest from
    /// what there is stands in.
    private List<List<int>> Chains()
    {
        var n = Corners.Length;
        var chains = new List<List<int>>();
        for (var k = 0; k < n; k++)
            if (Look.Ends[k] && (!Look.Ends[(k + n - 1) % n] || Look.Ends.All(e => e)))
            {
                var chain = new List<int> { k };
                while (chain.Count < n && Look.Ends[(k + chain.Count) % n] && !Look.Ends.All(e => e))
                    chain.Add((k + chain.Count) % n);
                chains.Add(chain);
            }

        (double X, double Z) Middle(int k) => ((Corners[k].X + Corners[(k + 1) % n].X) * 0.5, (Corners[k].Z + Corners[(k + 1) % n].Z) * 0.5);
        chains = [.. chains.OrderByDescending(c => c.Sum(Long)).Take(2)];
        if (chains.Count == 0)
            chains.Add([Enumerable.Range(0, n).MinBy(Long)]);
        if (chains.Count == 1)
        {
            var from = Middle(chains[0][0]);
            chains.Add([Enumerable.Range(0, n).Where(k => !chains[0].Contains(k)).MaxBy(k => Math.Pow(Middle(k).X - from.X, 2) + Math.Pow(Middle(k).Z - from.Z, 2))]);
        }

        return chains;
    }

    /// Its sides, from its one end to the other, each so far in from its edge, to lay steelwork out along; none where it hasn't two (one's too
    /// short, or has another end in it).
    private DeckFrame? Framed(List<List<int>> chains, double sideIn)
    {
        var n = Corners.Length;
        List<int> After(List<int> from, List<int> to)
        {
            var side = new List<int>();
            for (var k = (from[^1] + 1) % n; k != to[0]; k = (k + 1) % n)
                side.Add(k);
            return side;
        }

        var (there, back) = (After(chains[0], chains[1]), After(chains[1], chains[0]));
        if (there.Sum(Long) < SidedLong || back.Sum(Long) < SidedLong || there.Concat(back).Any(k => Look.Ends[k]))
            return null;
        var moved = Offset(Corners, [.. Enumerable.Range(0, n).Select(k => there.Contains(k) || back.Contains(k) ? -sideIn : 0.0)]);
        (double X, double Z)[] one = [.. there.Append(chains[1][0]).Select(k => moved[k])];
        (double X, double Z)[] other = [.. back.Append(chains[0][0]).Select(k => moved[k]).Reverse()];
        // (Which is on its left, going from its one end to the other.)
        var left = JunctionGeometry.LeftOf(Way(one[0], one[^1]));
        var oneLeft = (one[0].X - other[0].X) * left.X + (one[0].Z - other[0].Z) * left.Z > 0.0;
        return new DeckFrame(oneLeft ? other : one, oneLeft ? one : other, Length, Height);
    }

    /// Its plate girders or trusses as a bridge, so far in from its ends: its piers as set by hand, else evenly, clear of what's beneath.
    private BridgeGroup SteelOf(DeckFrame frame, double endIn, Func<(double X, double Z), double, double, bool> beneath)
    {
        var (from, to) = (endIn, frame.Length - endIn);
        var (start, finish) = (frame.Place(0.5, 0.0), frame.Place(0.5, 1.0));
        var piers = Look.Piers?.Select(p => (p * frame.Length - from) / (to - from)).Where(p => p is > 0.0 and < 1.0).Order().ToArray();
        var clear = piers is null ? Clear(frame.Length, frame.Half * 2.0, frame.Place, beneath) : [];
        var along = new TrackBridge([], from, to, piers, true, clear, Type, Line: new SpanLine(start.X, start.Z, Way(start, finish), frame.Length, [Height(start.X, start.Z), Height(finish.X, finish.Z)]));
        return new BridgeGroup(along, from, to, [0.0], [along], clear);
    }

    /// Its girders, evenly across it from its one end to its other: what of each is within it.
    private ((double X, double Z) A, (double X, double Z) B)[] GirdersOf(List<List<int>> chains)
    {
        var n = Corners.Length;

        // (A place a share of the way along an end, each kept in from its sides.)
        (double X, double Z) On(List<int> chain, double share)
        {
            var length = chain.Sum(Long);
            var s = Math.Min(GirderIn, length * 0.25) + share * (length - 2.0 * Math.Min(GirderIn, length * 0.25));
            foreach (var k in chain)
            {
                if (s <= Long(k) || k == chain[^1])
                    return (Corners[k].X + (Corners[(k + 1) % n].X - Corners[k].X) * s / Long(k), Corners[k].Z + (Corners[(k + 1) % n].Z - Corners[k].Z) * s / Long(k));
                s -= Long(k);
            }

            return Corners[chain[0]];
        }

        var wide = Math.Max(chains[0].Sum(Long), chains[1].Sum(Long));
        var count = Math.Max(2, (int)Math.Round((wide - 2.0 * GirderIn) / GirdersApart) + 1);
        return [.. Enumerable.Range(0, count).Select(i => (On(chains[0], i / (count - 1.0)), On(chains[1], 1.0 - i / (count - 1.0))))];
    }

    /// Along its middle, from one end to the other: how long it is, and the place a share of the way.
    public double Length => Girders is [var a, ..] && Girders[^1] is var b
        ? Math.Sqrt(Math.Pow((a.B.X + b.B.X - a.A.X - b.A.X) * 0.5, 2) + Math.Pow((a.B.Z + b.B.Z - a.A.Z - b.A.Z) * 0.5, 2)) : 0.0;

    public (double X, double Z) Middle(double share) => Steel is { } steel ? steel.Frame.Place(0.5, share) : Between(0.5, share);

    /// A place so far across it (a share from its first girder to its last) and so far along it.
    public (double X, double Z) Between(double across, double share)
    {
        var (a, b) = (Girders[0], Girders[^1]);
        static (double X, double Z) Mix((double X, double Z) p, (double X, double Z) q, double t) => (p.X + (q.X - p.X) * t, p.Z + (q.Z - p.Z) * t);
        return Mix(Mix(a.A, a.B, share), Mix(b.A, b.B, share), across);
    }

    /// Its piers evenly spaced, none a girder bridge's longest span apart, each clear of the roads and tracks beneath it.
    private double[] Evenly(Func<(double X, double Z), double, double, bool> beneath)
    {
        var length = Length;
        if (length <= TrackNetwork.BridgeSpanMost)
            return [];
        var clear = Clear(length, DeckFrame.Between(Girders[0].A, Girders[^1].A), Between, beneath);
        var way = Way(Middle(0.0), Middle(1.0));
        var along = new TrackBridge([], 0.0, length, null, true, clear, Line: new SpanLine(Middle(0.0).X, Middle(0.0).Z, way, length, [0.0, 0.0]));
        return new BridgeGroup(along, 0.0, length, [0.0], [along], clear).Piers;
    }

    /// The stretches along it with a road or track beneath anywhere across it (place: so far across and along it, in shares).
    private (double, double)[] Clear(double length, double wide, Func<double, double, (double X, double Z)> place, Func<(double X, double Z), double, double, bool> beneath)
    {
        var clear = new List<(double, double)>();
        var (steps, across) = ((int)Math.Ceiling(length / 0.5), Math.Max(1, (int)Math.Ceiling(wide / 2.0)));
        double? from = null;
        for (var k = 0; k <= steps + 1; k++)
        {
            var share = (double)k / steps;
            var over = k <= steps && Enumerable.Range(0, across + 1).Any(i => place((double)i / across, share) is var p && beneath(p, Height(p.X, p.Z), PierClear));
            if (over)
                from ??= share * length;
            else if (from is { } f)
            {
                clear.Add((f, share * length));
                from = null;
            }
        }

        return [.. clear];
    }

    // --- Its surface. ---

    /// Some edge's inside as convex pieces, none reaching across a whole multiple of step either way (so the pieces either side of a line
    /// share their corners), and each corner's height the deck's.
    public List<(double X, double Z)[]> Pieces((double X, double Z)[] ring, double step)
    {
        (double X, double Y, double Z)[] flat = [.. ring.Select(p => (p.X, 0.0, p.Z))];
        var pieces = new List<(double X, double Z)[]>();
        foreach (var (a, b, c) in Outline.Triangles(flat))
        {
            List<(double X, double Z)> whole = [ring[a], ring[b], ring[c]];
            foreach (var row in Sliced(whole, step, p => p.Z))
                foreach (var cell in Sliced(row, step, p => p.X))
                    pieces.Add([.. cell]);
        }

        return pieces;
    }

    /// A convex piece cut along every whole multiple of step one way.
    private static IEnumerable<List<(double X, double Z)>> Sliced(List<(double X, double Z)> piece, double step, Func<(double X, double Z), double> of)
    {
        var (low, high) = ((int)Math.Floor(piece.Min(of) / step), (int)Math.Ceiling(piece.Max(of) / step));
        for (var k = low; k < high; k++)
        {
            var cut = Kept(Kept(piece, of, k * step, 1.0), of, (k + 1) * step, -1.0);
            if (cut.Count >= 3)
                yield return cut;
        }
    }

    /// What of a convex piece is past a line (sign 1) or short of it (-1).
    private static List<(double X, double Z)> Kept(List<(double X, double Z)> piece, Func<(double X, double Z), double> of, double at, double sign)
    {
        var kept = new List<(double X, double Z)>();
        for (var k = 0; k < piece.Count; k++)
        {
            var (p, q) = (piece[k], piece[(k + 1) % piece.Count]);
            var (dp, dq) = ((of(p) - at) * sign, (of(q) - at) * sign);
            if (dp >= 0.0)
                kept.Add(p);
            if (dp > 0.0 && dq < 0.0 || dp < 0.0 && dq > 0.0)
            {
                // (From the same end whichever way it's walked, so the piece beside it has the very same corner.)
                var (u, v, du, dv) = p.X < q.X || p.X == q.X && p.Z < q.Z ? (p, q, dp, dq) : (q, p, dq, dp);
                var t = du / (du - dv);
                kept.Add((u.X + (v.X - u.X) * t, u.Z + (v.Z - u.Z) * t));
            }
        }

        return kept;
    }
}

/// An end of a deck, from a corner to the next, and the deck's height at a place.
public sealed record DeckEnd((double X, double Z) A, (double X, double Z) B, Func<double, double, double> Height)
{
    /// Whether a stretch of a wall (its middle, and the way it runs) is under it.
    public bool Over((double X, double Z) p, (double X, double Z) way)
    {
        var (dx, dz) = (B.X - A.X, B.Z - A.Z);
        var length = Math.Sqrt(dx * dx + dz * dz);
        var t = ((p.X - A.X) * dx + (p.Z - A.Z) * dz) / (length * length);
        var off = Math.Abs((p.X - A.X) * dz - (p.Z - A.Z) * dx) / length;
        return t is > 0.0 and < 1.0 && off <= 1.0 && Math.Abs(way.X * dx + way.Z * dz) / length > 0.9;
    }
}
