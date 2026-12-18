namespace Highball.World;

/// A bridge span (TrackNetwork.IsSpan) built to fit the tracks on it, as a concrete girder bridge is: across its line at each row, its
/// deck reaches from its outermost track to the other (DeckHalf past each), parapets along those edges; two girders under each track
/// along its own line; piers set evenly, each a cap across every track there on columns; and at each end an abutment across the tracks
/// there with its wing walls. With no track on it, a bare deck along its line at its own height. Never narrower than its Tracks set at
/// its Spacing, about its line. Set to be a through plate girder or a truss, built as one (BridgeMeshes.PlateGirder, Truss) along its
/// line, straight, as wide as its widest place, the tracks inside it.
public sealed partial class BridgeMeshes
{
    /// The spans filed in a tile.
    private static IEnumerable<RouteObject> SpansIn(Tile tile, TrackNetwork network) =>
        network.TileObjects.TryGetValue(tile, out var objects) ? objects.Values.Where(TrackNetwork.IsSpan) : [];

    private static void Span(MeshBuilder b, RouteObject span, List<TrackBridge> on, TrackNetwork network, Func<double, double, double> groundAt,
        float2 deck, float2 pier, float2 steel)
    {
        var (dx, dz) = (span.EndX - span.X, span.EndZ - span.Z);
        var length = Math.Sqrt(dx * dx + dz * dz);
        if (length < 1.0)
            return;
        var way = (X: dx / length, Z: dz / length);
        var side = JunctionGeometry.LeftOf(way);
        var rows = Math.Max(1, (int)Math.Ceiling(length / RowStep));
        double AlongOf((double X, double Z) p) => (p.X - span.X) * way.X + (p.Z - span.Z) * way.Z;
        double LeftOf((double X, double Z) p) => (p.X - span.X) * side.X + (p.Z - span.Z) * side.Z;

        // (Each row's tracks: where each crosses it, to its line's left, and its height there.)
        var crossings = new List<(double Left, double Height)>[rows + 1];
        for (var k = 0; k <= rows; k++)
            crossings[k] = [];
        foreach (var track in on)
        {
            var nearest = new (double Off, double Left, double Height)?[rows + 1];
            var steps = Math.Max(1, (int)Math.Ceiling((track.To - track.From) / 0.5));
            for (var i = 0; i <= steps; i++)
            {
                var (at, _, height) = track.Point(network, track.From + (track.To - track.From) * i / steps);
                var t = AlongOf(at) / length * rows;
                var k = (int)Math.Round(t);
                if (k < 0 || k > rows)
                    continue;
                var off = Math.Abs(t - k);
                if (nearest[k] is not { } was || off < was.Off)
                    nearest[k] = (off, LeftOf(at), height);
            }

            for (var k = 0; k <= rows; k++)
                if (nearest[k] is { } n)
                    crossings[k].Add((n.Left, n.Height));
        }

        // (Each row's outer tracks and height: a row none crosses, as the nearest one that's crossed; none crossed at all, its own line.)
        var (low, high, top) = (new double[rows + 1], new double[rows + 1], new double[rows + 1]);
        var crossed = Enumerable.Range(0, rows + 1).Where(k => crossings[k].Count > 0).ToList();
        for (var k = 0; k <= rows; k++)
        {
            if (crossed.Count == 0)
            {
                (low[k], high[k], top[k]) = (0.0, 0.0, span.Y);
                continue;
            }

            var from = crossed.MinBy(c => Math.Abs(c - k));
            (low[k], high[k], top[k]) = (crossings[from].Min(c => c.Left), crossings[from].Max(c => c.Left), crossings[from].Max(c => c.Height));
        }

        // (Never narrower than its tracks as set.)
        if (span.Tracks > 1)
        {
            var half = (span.Tracks - 1) * span.Spacing * 0.5;
            for (var k = 0; k <= rows; k++)
                (low[k], high[k]) = (Math.Min(low[k], -half), Math.Max(high[k], half));
        }

        var piers = span.Piers ?? BridgeGroup.Even(length, span.Type == BridgeType.PlateGirder ? BridgeGroup.PlateSpanMost : TrackNetwork.BridgeSpanMost);
        if (span.Type != BridgeType.Girder)
        {
            // (Straight, as wide as its widest place: lines across it near enough each other for one box or truss to take them all.)
            var (right, left) = (low.Min(), high.Max());
            var lines = Math.Max(1, (int)Math.Ceiling((left - right) / 4.0));
            double[] offsets = [.. Enumerable.Range(0, lines + 1).Select(i => right + (left - right) * i / lines)];
            var along = new TrackBridge([], 0.0, length, piers, true, [], span.Type, null, default, span, new SpanLine(span.X, span.Z, way, length, top));
            var group = new BridgeGroup(along, 0.0, length, offsets, [along], []);
            if (span.Type == BridgeType.ThroughTruss)
                Truss(b, group, network, groundAt, deck, pier, steel);
            else
                PlateGirder(b, group, network, groundAt, deck, pier, steel);
            return;
        }

        double3 P(int k, double l, double y)
        {
            var t = length * k / rows;
            return new double3(span.X + way.X * t + side.X * l, y, span.Z + way.Z * t + side.Z * l);
        }

        // (A strip from row k to the next, between two edges, each an offset and a height from the row's top.)
        void Strip(int k, Func<int, double> l0, double y0, Func<int, double> l1, double y1, double3 hint, float2 material)
        {
            var (s0, s1) = ((float)(length * k / rows), (float)(length * (k + 1) / rows));
            var across = Math.Abs(l1(k) - l0(k)) > Math.Abs(y1 - y0);
            var (v0, v1) = across ? ((float)l0(k), (float)l1(k)) : ((float)y0, (float)y1);
            b.Quad(P(k, l0(k), top[k] + y0), P(k + 1, l0(k + 1), top[k + 1] + y0), P(k + 1, l1(k + 1), top[k + 1] + y1), P(k, l1(k), top[k] + y1), hint,
                new float2(s0, v0), new float2(s1, v0), new float2(s1, v1), new float2(s0, v1), material);
        }

        double Left(int k) => high[k] + DeckHalf;
        double Right(int k) => low[k] - DeckHalf;
        var down = new double3(0.0, -1.0, 0.0);
        var outLeft = new double3(side.X, 0.0, side.Z);
        var outRight = new double3(-side.X, 0.0, -side.Z);
        for (var k = 0; k < rows; k++)
        {
            // The deck: its top (under the ballast), its underside, its edges and their parapets (outside, inside, top).
            Strip(k, Right, 0.0, Left, 0.0, MeshBuilder.Up, deck);
            Strip(k, Right, -DeckDepth, Left, -DeckDepth, down, deck);
            Strip(k, Left, -DeckDepth, Left, ParapetHigh, outLeft, deck);
            Strip(k, i => Left(i) - ParapetThick, 0.0, i => Left(i) - ParapetThick, ParapetHigh, outRight, deck);
            Strip(k, Left, ParapetHigh, i => Left(i) - ParapetThick, ParapetHigh, MeshBuilder.Up, deck);
            Strip(k, Right, -DeckDepth, Right, ParapetHigh, outRight, deck);
            Strip(k, i => Right(i) + ParapetThick, 0.0, i => Right(i) + ParapetThick, ParapetHigh, outLeft, deck);
            Strip(k, Right, ParapetHigh, i => Right(i) + ParapetThick, ParapetHigh, MeshBuilder.Up, deck);
        }

        // Two girders under each track, along its own line: each its web's faces, its bottom flange's sides, underside and top.
        var (girderTop, girderBottom) = (-DeckDepth, -DeckDepth - GirderDepth);
        foreach (var track in on)
        {
            double3 Off(double s, double l, double y)
            {
                var (at, w, height) = track.Point(network, s);
                var left = JunctionGeometry.LeftOf(w);
                return new double3(at.X + left.X * l, height + y, at.Z + left.Z * l);
            }

            var pieces = Math.Max(1, (int)Math.Ceiling((track.To - track.From) / RowStep));
            for (var p = 0; p < pieces; p++)
            {
                var (s0, s1) = (track.From + (track.To - track.From) * p / pieces, track.From + (track.To - track.From) * (p + 1) / pieces);
                var across = JunctionGeometry.LeftOf(track.Point(network, s0).Way);
                var (gl, gr) = (new double3(across.X, 0.0, across.Z), new double3(-across.X, 0.0, -across.Z));
                void Face(double l0, double y0, double l1, double y1, double3 hint) =>
                    b.Quad(Off(s0, l0, y0), Off(s1, l0, y0), Off(s1, l1, y1), Off(s0, l1, y1), hint,
                        new float2((float)s0, (float)y0), new float2((float)s1, (float)y0), new float2((float)s1, (float)y1), new float2((float)s0, (float)y1), steel);
                foreach (var sign in (ReadOnlySpan<double>)[1.0, -1.0])
                {
                    var g = sign * GirderOffset;
                    Face(g + WebHalf, girderTop, g + WebHalf, girderBottom + FlangeDepth, gl);
                    Face(g - WebHalf, girderTop, g - WebHalf, girderBottom + FlangeDepth, gr);
                    Face(g + FlangeHalf, girderBottom, g + FlangeHalf, girderBottom + FlangeDepth, gl);
                    Face(g - FlangeHalf, girderBottom, g - FlangeHalf, girderBottom + FlangeDepth, gr);
                    Face(g - FlangeHalf, girderBottom, g + FlangeHalf, girderBottom, down);
                    Face(g - FlangeHalf, girderBottom + FlangeDepth, g + FlangeHalf, girderBottom + FlangeDepth, MeshBuilder.Up);
                }
            }
        }

        (double X, double Z) Beside(int k, double ahead, double l)
        {
            var t = length * k / rows + ahead;
            return (span.X + way.X * t + side.X * l, span.Z + way.Z * t + side.Z * l);
        }

        // The piers, set evenly: a cap across every track at its row, bearings under the girders, columns as many as its width needs.
        foreach (var share in piers)
        {
            var k = Math.Clamp((int)Math.Round(share * rows), 1, rows - 1);
            var capTop = top[k] + girderBottom - BearingHigh;
            var (capLeft, capRight) = (high[k] + GirderOffset + CapPast, low[k] - GirderOffset - CapPast);
            if (groundAt(Beside(k, 0.0, 0.0).X, Beside(k, 0.0, 0.0).Z) > capTop)
                continue;
            b.Box(Beside(k, 0.0, (capLeft + capRight) * 0.5), way, CapAlong, (capLeft - capRight) * 0.5, capTop - CapDepth, capTop, pier);
            foreach (var (l, _) in crossings[k])
                foreach (var sign in (ReadOnlySpan<double>)[1.0, -1.0])
                    b.Box(Beside(k, 0.0, l + sign * GirderOffset), way, 0.3, 0.3, capTop, capTop + BearingHigh, steel);
            var (inner0, inner1) = (capRight + CapPast, capLeft - CapPast);
            var columns = Math.Max(2, (int)Math.Ceiling((inner1 - inner0) / ColumnsApart) + 1);
            for (var c = 0; c < columns; c++)
            {
                var foot = Beside(k, 0.0, inner0 + (inner1 - inner0) * c / (columns - 1));
                var ground = groundAt(foot.X, foot.Z);
                if (ground < capTop - CapDepth)
                    b.Column(foot, ColumnRadius, ground - Footing, capTop - CapDepth, pier);
            }
        }

        // The abutments, just past each end: an end wall across the tracks there, a wing wall each side back into the embankment.
        foreach (var (k, out_) in (ReadOnlySpan<(int, double)>)[(0, -1.0), (rows, 1.0)])
        {
            var (wallLeft, wallRight) = (high[k] + AbutmentHalf, low[k] - AbutmentHalf);
            var height = top[k];
            var end = Beside(k, 0.0, 0.0);
            var foot = Math.Min(groundAt(end.X, end.Z), height + girderBottom) - Footing;
            b.Box(Beside(k, out_ * EndWall * 0.5, (wallLeft + wallRight) * 0.5), way, EndWall * 0.5, (wallLeft - wallRight) * 0.5, foot, height, deck);
            foreach (var l in (ReadOnlySpan<double>)[wallLeft - WingThick * 0.5, wallRight + WingThick * 0.5])
                b.Box(Beside(k, out_ * (EndWall + WingLength * 0.5), l), way, WingLength * 0.5, WingThick * 0.5, foot, height + ParapetHigh * 0.5, deck);
        }
    }
}
