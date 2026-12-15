namespace Highball.World;

/// The tunnels (TrackNetwork.TunnelsNear), built as the common North American concrete tunnel is: a horseshoe bore (straight walls up
/// to its springing, a half circle over), its lining concrete, Trackbed.Lining thick, with a floor under the track; and at each portal a
/// plain concrete headwall across the cut, as high as Trackbed.HeadOver, its foot following the cut's sides, a horseshoe opening through
/// it, a ring course round the opening standing out from it, and a coping along its top. Each piece is built in the tile it stands in.
public sealed partial class BridgeMeshes
{
    /// How far along the track the lining's built a step at most (metres); how far either side of a portal its headwall stands (past
    /// the tunnel's mouth, Trackbed.Mouth, and the ground's samples beside it); how far the ring course stands out from the headwall and
    /// the coping past it; how far into the ground the headwall's foot goes; how many steps round the arch.
    private const double LiningStep = 4.0, HeadHalf = Trackbed.Headwall, RingOut = 0.15, CopingOut = 0.2, HeadFoot = 1.0;
    private const int ArchSteps = 16;

    /// The tunnels near a tile, those parts of them standing in it laid out.
    private static void Tunnels(MeshBuilder b, Tile tile, TrackNetwork network, float2 concrete, float2 trim)
    {
        foreach (var tunnel in network.TunnelsNear(tile))
            if (tunnel.Box)
                BoxTunnel(b, tile, network, tunnel, concrete);
            else
                Tunnel(b, tile, network, tunnel, concrete, trim);
    }

    /// How many steps along a box tunnel's wing wall it's built in; how far under the formation its floor's run out past its portals.
    private const int WingSteps = 8;
    private const double FloorUnder = 0.05;


    /// A box tunnel (cut and cover, as the I-15 box at Cajon Summit): a rectangular concrete box, Trackbed.Lining thick, flat roofed, with
    /// a floor under the track; at each portal its end, a headwall up to the fill over its roof (Trackbed.Cover) reaching back
    /// Trackbed.MouthCover over it, and a wing wall each side flaring out along the cut, its top sloping down from the headwall's to
    /// near the track (Trackbed.WingAt). Each portal turned with its headwall (TrackTunnel.SkewFrom): all of it slid along the track for
    /// how far across from the bore's middle it is (as far as Trackbed.SkewReach), the box's turn eased evenly from one portal's to the
    /// other's along it.
    private static void BoxTunnel(MeshBuilder b, Tile tile, TrackNetwork network, TrackTunnel tunnel, float2 concrete)
    {
        var along = tunnel.Along;
        var (half, crown, middle, top, head) = (tunnel.BoreHalf, tunnel.Crown, tunnel.Middle, tunnel.Top, tunnel.Head);
        var lining = Trackbed.Lining;
        var outer = half + lining;
        var length = along.Run.Max(r => Math.Max(r.S0, r.S1));

        double3 At(double s, double x, double y)
        {
            var (at, way, height) = along.Point(network, Math.Clamp(s, 0.0, length));
            var left = JunctionGeometry.LeftOf(way);
            var beyond = s < 0.0 ? s : s > length ? s - length : 0.0;
            return new double3(at.X + left.X * (middle + x) + way.X * beyond, height + y, at.Z + left.Z * (middle + x) + way.Z * beyond);
        }

        // (How far along a place so far across is slid, turned as a portal's headwall is: at From, at To, and evenly between along the box.)
        var reach = Trackbed.SkewReach(half, head);
        double Across(double x) => Math.Clamp(x, -reach, reach);
        double SkewAt(double s) => along.To > along.From
            ? tunnel.SkewFrom + (tunnel.SkewTo - tunnel.SkewFrom) * Math.Clamp((s - along.From) / (along.To - along.From), 0.0, 1.0)
            : tunnel.SkewFrom;
        double3 In(double s, double x, double y) => At(s + Across(x) * SkewAt(s), x, y);

        // (A quad from a to b along, across p to q, its normal toward hint, textured by its size.)
        void Face(double s0, double s1, (double X, double Y) p, (double X, double Y) q, double3 hint)
        {
            var width = Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y));
            b.Quad(In(s0, p.X, p.Y), In(s1, p.X, p.Y), In(s1, q.X, q.Y), In(s0, q.X, q.Y), hint,
                new float2((float)s0, 0f), new float2((float)s1, 0f), new float2((float)s1, (float)width), new float2((float)s0, (float)width), concrete);
        }

        // (The box, a step at a time, each in the tile its middle's in: its inside walls, roof and floor, and its outside.)
        var steps = Math.Max(1, (int)Math.Ceiling((along.To - along.From) / LiningStep));
        for (var k = 0; k < steps; k++)
        {
            var (s0, s1) = (along.From + (along.To - along.From) * k / steps, along.From + (along.To - along.From) * (k + 1) / steps);
            var sm = (s0 + s1) * 0.5;
            if (Tiles.Under(along.Point(network, sm).At) != tile)
                continue;
            var c = At(sm, 0.0, crown * 0.5);
            double3 Inward(double x, double y) => c - At(sm, x, y);
            double3 Out(double x, double y) => At(sm, x, y) - c;
            Face(s0, s1, (-half, 0.0), (-half, crown), Inward(-half, crown * 0.5));
            Face(s0, s1, (half, crown), (half, 0.0), Inward(half, crown * 0.5));
            Face(s0, s1, (-half, crown), (half, crown), Inward(0.0, crown));
            Face(s0, s1, (-half, 0.0), (half, 0.0), MeshBuilder.Up);
            Face(s0, s1, (-outer, -lining), (-outer, top), Out(-outer, crown * 0.5));
            Face(s0, s1, (outer, top), (outer, -lining), Out(outer, crown * 0.5));
            Face(s0, s1, (-outer, top), (outer, top), MeshBuilder.Up);
        }

        // (Each portal: the box's end, its parapet, and its wing walls.)
        var wingLength = Trackbed.WingAlong * head;
        foreach (var far in (ReadOnlySpan<bool>)[false, true])
        {
            var s = far ? along.To : along.From;
            if (Tiles.Under(along.Point(network, s).At) != tile)
                continue;
            var skew = far ? tunnel.SkewTo : tunnel.SkewFrom;
            double3 P(double x, double y, double outward) => At(s + (far ? outward : -outward) + Across(x) * skew, x, y);
            var o = P(0.0, 0.0, 1.0) - P(0.0, 0.0, 0.0);
            var back = new double3(-o.X, -o.Y, -o.Z);
            void Flat(double x0, double y0, double x1, double y1, double outward, double3 normal) =>
                b.Quad(P(x0, y0, outward), P(x1, y0, outward), P(x1, y1, outward), P(x0, y1, outward), normal,
                    new float2((float)x0, (float)y0), new float2((float)x1, (float)y0), new float2((float)x1, (float)y1), new float2((float)x0, (float)y1), concrete);

            // (Its end: over the opening up to the parapet's top, and the box's sides beside it.)
            var wide = outer + Trackbed.Wing;
            Flat(-wide, crown, wide, head, 0.0, o);
            Flat(-outer, -lining, -half, crown, 0.0, o);
            Flat(half, -lining, outer, crown, 0.0, o);
            // (Its floor run out past it under its mouth, as far as the ground's missing there (Trackbed.MouthCover), a little under the
            // formation so the ground meeting it there doesn't flicker through it; and out under its wing walls either side as far as the
            // ground's missing past the bore's width (a sample's cell's diagonal and a little: its cells round a missing sample left out),
            // so there's no gap between it and a wall flaring out from the portal.)
            var floor = Trackbed.MouthCover(skew);
            var wideFloor = half + Math.Sqrt(2.0) + 0.1;
            b.Quad(P(-wideFloor, -FloorUnder, 0.0), P(wideFloor, -FloorUnder, 0.0), P(wideFloor, -FloorUnder, floor), P(-wideFloor, -FloorUnder, floor), MeshBuilder.Up,
                new float2((float)-wideFloor, 0f), new float2((float)wideFloor, 0f), new float2((float)wideFloor, (float)floor), new float2((float)-wideFloor, (float)floor),
                concrete);

            // (The headwall's back, over the roof, and its top, reaching back over the mouth's strip with no ground.)
            var depth = Trackbed.MouthCover(skew);
            Flat(-wide, top, wide, head, -depth, back);
            b.Quad(P(-wide, head, -depth), P(wide, head, -depth), P(wide, head, 0.0), P(-wide, head, 0.0), MeshBuilder.Up,
                new float2((float)-wide, 0f), new float2((float)wide, 0f), new float2((float)wide, (float)depth), new float2((float)-wide, (float)depth), concrete);

            // (Each wing wall: its inner face, its outer, its top, and its end; its foot below the formation.)
            foreach (var side in (ReadOnlySpan<double>)[-1.0, 1.0])
                for (var k = 0; k < WingSteps; k++)
                {
                    var (p0, p1) = (wingLength * k / WingSteps, wingLength * (k + 1) / WingSteps);
                    var (w0, w1) = (Trackbed.WingAt(p0, half, head)!.Value, Trackbed.WingAt(p1, half, head)!.Value);
                    var (i0, i1) = (side * w0.Out, side * w1.Out);
                    var (e0, e1) = (side * (w0.Out + Trackbed.Wing), side * (w1.Out + Trackbed.Wing));
                    var foot = -HeadFoot;
                    var inward = P(-side, 0.0, (p0 + p1) * 0.5) - P(0.0, 0.0, (p0 + p1) * 0.5);
                    var outward = new double3(-inward.X, -inward.Y, -inward.Z);
                    b.Quad(P(i0, foot, p0), P(i1, foot, p1), P(i1, w1.Top, p1), P(i0, w0.Top, p0), inward,
                        new float2((float)p0, (float)foot), new float2((float)p1, (float)foot), new float2((float)p1, (float)w1.Top), new float2((float)p0, (float)w0.Top), concrete);
                    b.Quad(P(e0, foot, p0), P(e1, foot, p1), P(e1, w1.Top, p1), P(e0, w0.Top, p0), outward,
                        new float2((float)p0, (float)foot), new float2((float)p1, (float)foot), new float2((float)p1, (float)w1.Top), new float2((float)p0, (float)w0.Top), concrete);
                    b.Quad(P(i0, w0.Top, p0), P(i1, w1.Top, p1), P(e1, w1.Top, p1), P(e0, w0.Top, p0), MeshBuilder.Up,
                        new float2((float)p0, 0f), new float2((float)p1, 0f), new float2((float)p1, (float)Trackbed.Wing), new float2((float)p0, (float)Trackbed.Wing), concrete);
                    if (k == WingSteps - 1)
                        b.Quad(P(i1, foot, p1), P(e1, foot, p1), P(e1, w1.Top, p1), P(i1, w1.Top, p1), o,
                            new float2(0f, (float)foot), new float2((float)Trackbed.Wing, (float)foot), new float2((float)Trackbed.Wing, (float)w1.Top), new float2(0f, (float)w1.Top), concrete);
                }
        }
    }

    private static void Tunnel(MeshBuilder b, Tile tile, TrackNetwork network, TrackTunnel tunnel, float2 concrete, float2 trim)
    {
        var along = tunnel.Along;
        var (half, crown, middle) = (tunnel.BoreHalf, tunnel.Crown, tunnel.Middle);
        var springing = Math.Max(crown - half, 0.0);
        var lining = Trackbed.Lining;
        var head = tunnel.Head;
        var length = along.Run.Max(r => Math.Max(r.S0, r.S1));

        // (The bore's inside, from the floor up one wall, over the arch and down the other: across from its middle, over the formation.)
        (double X, double Y)[] Profile(double r)
        {
            var points = new List<(double, double)> { (-r, 0.0) };
            for (var k = 0; k <= ArchSteps; k++)
            {
                var a = Math.PI - Math.PI * k / ArchSteps;
                points.Add((r * Math.Cos(a), springing + r * Math.Sin(a)));
            }

            points.Add((r, 0.0));
            return [.. points];
        }

        var (inside, outside) = (Profile(half), Profile(half + lining));
        outside[0] = (outside[0].X, -lining);
        outside[^1] = (outside[^1].X, -lining);

        double3 At(double s, double x, double y)
        {
            var (at, way, height) = along.Point(network, Math.Clamp(s, 0.0, length));
            var left = JunctionGeometry.LeftOf(way);
            // (Past the run's ends, on along the way it goes there.)
            var beyond = s < 0.0 ? s : s > length ? s - length : 0.0;
            return new double3(at.X + left.X * (middle + x) + way.X * beyond, height + y, at.Z + left.Z * (middle + x) + way.Z * beyond);
        }

        // (The lining, through the headwalls: inside and out, a step at a time, each in the tile its middle's in.)
        var (from, to) = (along.From - HeadHalf, along.To + HeadHalf);
        var steps = Math.Max(1, (int)Math.Ceiling((to - from) / LiningStep));
        for (var k = 0; k < steps; k++)
        {
            var (s0, s1) = (from + (to - from) * k / steps, from + (to - from) * (k + 1) / steps);
            if (Tiles.Under(along.Point(network, Math.Clamp((s0 + s1) * 0.5, 0.0, length)).At) != tile)
                continue;
            foreach (var (ring, inward) in (ReadOnlySpan<((double X, double Y)[], bool)>)[(inside, true), (outside, false)])
            {
                var v = 0.0;
                for (var j = 0; j + 1 < ring.Length; j++)
                {
                    var (p, q) = (ring[j], ring[j + 1]);
                    var step = Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y));
                    var m = At((s0 + s1) * 0.5, (p.X + q.X) * 0.5, (p.Y + q.Y) * 0.5);
                    var c = At((s0 + s1) * 0.5, 0.0, springing);
                    var hint = inward ? c - m : m - c;
                    b.Quad(At(s0, p.X, p.Y), At(s1, p.X, p.Y), At(s1, q.X, q.Y), At(s0, q.X, q.Y), hint,
                        new float2((float)s0, (float)v), new float2((float)s1, (float)v), new float2((float)s1, (float)(v + step)), new float2((float)s0, (float)(v + step)),
                        concrete);
                    v += step;
                }
            }

            // (Its floor, under the track, and the lining's foot.)
            b.Quad(At(s0, -half, 0.0), At(s1, -half, 0.0), At(s1, half, 0.0), At(s0, half, 0.0), MeshBuilder.Up,
                new float2((float)s0, 0f), new float2((float)s1, 0f), new float2((float)s1, (float)(2 * half)), new float2((float)s0, (float)(2 * half)), concrete);
        }

        // (Each portal's headwall, facing out along the track.)
        foreach (var far in (ReadOnlySpan<bool>)[false, true])
        {
            var s = far ? along.To : along.From;
            if (Tiles.Under(along.Point(network, s).At) != tile)
                continue;
            // (Out of the tunnel: so far along the run outward.)
            double3 P(double x, double y, double outward) => At(s + (far ? outward : -outward), x, y);
            var o = P(0.0, 0.0, 1.0) - P(0.0, 0.0, 0.0);
            var back = new double3(-o.X, -o.Y, -o.Z);
            // (Its foot follows the cut's sides: flat on the formation between the outer tracks and past them, then up at the cut's slope.)
            var spread = (tunnel.Offsets.Max() - tunnel.Offsets.Min()) * 0.5;
            double Foot(double x) => Math.Max(Math.Max(Math.Abs(x) - spread, 0.0) - Trackbed.Formation, 0.0) * Trackbed.CutSlope - HeadFoot;
            var wide = spread + Trackbed.Formation + head / Trackbed.CutSlope;
            var opening = half + lining + Trackbed.Ring;
            // (Across it in strips: fine across the opening, coarser past it.)
            var xs = new List<double>();
            for (var x = -wide; x < wide - 1e-6;)
            {
                xs.Add(x);
                x += Math.Abs(x) < opening + 0.5 ? 0.25 : 1.0;
            }

            xs.Add(wide);
            // (The opening's and the ring course's edges among them, so no strip runs across one.)
            xs.AddRange([-half, half, -opening, opening]);
            xs = [.. xs.Distinct().Order()];
            double Arch(double x, double r) => springing + Math.Sqrt(Math.Max(r * r - x * x, 0.0));
            for (var k = 0; k + 1 < xs.Count; k++)
            {
                var (x0, x1) = (xs[k], xs[k + 1]);
                var over = Math.Abs((x0 + x1) * 0.5) < half;
                var (y0, y1) = over ? (Arch(x0, half), Arch(x1, half)) : (Foot(x0), Foot(x1));
                var top = head - Trackbed.Coping;
                // (Its face, and its back.)
                b.Quad(P(x0, y0, HeadHalf), P(x1, y1, HeadHalf), P(x1, top, HeadHalf), P(x0, top, HeadHalf), o,
                    new float2((float)x0, (float)y0), new float2((float)x1, (float)y1), new float2((float)x1, (float)top), new float2((float)x0, (float)top), concrete);
                b.Quad(P(x0, Foot(x0), -HeadHalf), P(x1, Foot(x1), -HeadHalf), P(x1, top, -HeadHalf), P(x0, top, -HeadHalf), back,
                    new float2((float)x0, 0f), new float2((float)x1, 0f), new float2((float)x1, (float)top), new float2((float)x0, (float)top), concrete);

                // (The ring course round the opening, standing out from the face.)
                if (Math.Abs((x0 + x1) * 0.5) < opening)
                {
                    var (r0, r1) = (Ringed(x0, over), Ringed(x1, over));
                    if (r0 is { } a && r1 is { } c)
                    {
                        b.Quad(P(x0, a.Low, HeadHalf + RingOut), P(x1, c.Low, HeadHalf + RingOut), P(x1, c.High, HeadHalf + RingOut), P(x0, a.High, HeadHalf + RingOut), o,
                            new float2((float)x0, (float)a.Low), new float2((float)x1, (float)c.Low), new float2((float)x1, (float)c.High), new float2((float)x0, (float)a.High), trim);
                        // (Its outer edge, and its inner, down to the face.)
                        foreach (var (e0, e1, way) in (ReadOnlySpan<(double, double, double)>)[(a.High, c.High, 1.0), (a.Low, c.Low, -1.0)])
                        {
                            var normal = P((x0 + x1) * 0.5, (e0 + e1) * 0.5 + way, HeadHalf) - P((x0 + x1) * 0.5, (e0 + e1) * 0.5, HeadHalf);
                            b.Quad(P(x0, e0, HeadHalf), P(x1, e1, HeadHalf), P(x1, e1, HeadHalf + RingOut), P(x0, e0, HeadHalf + RingOut), normal,
                                new float2((float)x0, 0f), new float2((float)x1, 0f), new float2((float)x1, (float)RingOut), new float2((float)x0, (float)RingOut), trim);
                        }
                    }
                }
            }

            // (The ring course's legs, down each side of the opening to the floor.)
            foreach (var side in (ReadOnlySpan<double>)[-1.0, 1.0])
            {
                var (inner, outer) = (side * half, side * opening);
                var (lo, hi) = (Math.Min(inner, outer), Math.Max(inner, outer));
                b.Quad(P(lo, 0.0, HeadHalf + RingOut), P(hi, 0.0, HeadHalf + RingOut), P(hi, springing, HeadHalf + RingOut), P(lo, springing, HeadHalf + RingOut), o,
                    new float2((float)lo, 0f), new float2((float)hi, 0f), new float2((float)hi, (float)springing), new float2((float)lo, (float)springing), trim);
                foreach (var edge in (ReadOnlySpan<double>)[inner, outer])
                {
                    var normal = P(edge + (edge == outer ? side : -side), 0.0, HeadHalf) - P(edge, 0.0, HeadHalf);
                    b.Quad(P(edge, 0.0, HeadHalf), P(edge, springing, HeadHalf), P(edge, springing, HeadHalf + RingOut), P(edge, 0.0, HeadHalf + RingOut), normal,
                        new float2(0f, 0f), new float2(0f, (float)springing), new float2((float)RingOut, (float)springing), new float2((float)RingOut, 0f), trim);
                }
            }

            // (Its ends, and the coping along its top.)
            foreach (var x in (ReadOnlySpan<double>)[-wide, wide])
                b.Quad(P(x, Foot(x), -HeadHalf), P(x, Foot(x), HeadHalf), P(x, head - Trackbed.Coping, HeadHalf), P(x, head - Trackbed.Coping, -HeadHalf),
                    P(x + Math.Sign(x), 0.0, 0.0) - P(x, 0.0, 0.0),
                    new float2(0f, 0f), new float2((float)(2 * HeadHalf), 0f), new float2((float)(2 * HeadHalf), (float)head), new float2(0f, (float)head), concrete);
            var (l, r) = (-wide - CopingOut, wide + CopingOut);
            double3 C(double x, double y, double outward) => P(x, y, outward);
            var (cb, ct, cf, ck) = (head - Trackbed.Coping, head, HeadHalf + CopingOut, -HeadHalf);
            b.Quad(C(l, ct, ck), C(r, ct, ck), C(r, ct, cf), C(l, ct, cf), MeshBuilder.Up,
                new float2((float)l, 0f), new float2((float)r, 0f), new float2((float)r, (float)(cf - ck)), new float2((float)l, (float)(cf - ck)), trim);
            b.Quad(C(l, cb, cf), C(r, cb, cf), C(r, ct, cf), C(l, ct, cf), o,
                new float2((float)l, 0f), new float2((float)r, 0f), new float2((float)r, (float)Trackbed.Coping), new float2((float)l, (float)Trackbed.Coping), trim);
            b.Quad(C(l, cb, ck), C(r, cb, ck), C(r, cb, cf), C(l, cb, cf), new double3(0.0, -1.0, 0.0),
                new float2((float)l, 0f), new float2((float)r, 0f), new float2((float)r, (float)(cf - ck)), new float2((float)l, (float)(cf - ck)), trim);
            foreach (var x in (ReadOnlySpan<double>)[l, r])
                b.Quad(C(x, cb, ck), C(x, cb, cf), C(x, ct, cf), C(x, ct, ck), C(x + Math.Sign(x), cb, ck) - C(x, cb, ck),
                    new float2(0f, 0f), new float2((float)(cf - ck), 0f), new float2((float)(cf - ck), (float)Trackbed.Coping), new float2(0f, (float)Trackbed.Coping), trim);
        }

        // (The ring course's band at a place across: from the arch's inside to its outside, over the springing; none beside it.)
        (double Low, double High)? Ringed(double x, bool over)
        {
            var outer = half + lining + Trackbed.Ring;
            if (Math.Abs(x) > outer + 1e-9)
                return null;
            var high = springing + Math.Sqrt(Math.Max(outer * outer - x * x, 0.0));
            var low = over ? springing + Math.Sqrt(Math.Max(half * half - x * x, 0.0)) : springing;
            return (low, high);
        }
    }
}
