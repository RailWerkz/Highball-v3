namespace Highball.World;

/// A truss bridge, built to fit: a Warren through truss with verticals, generalized from Southern Avenue's (Dearborn, 1930; two riveted
/// trusses side by side over Southern Avenue and the ex-Michigan Central). The tracks on it are gathered into trusses, two side by side
/// too near for each to have one of its own sharing one; each truss's two sides stand clear of its outer tracks by the clearance rules,
/// one beside another the gap Southern Avenue's stand apart. Each side: the bottom chord a deep plate girder, an end post from each end
/// up to the top chord, a vertical at every panel point and a diagonal across each panel the other way from the last; between the sides, a
/// laced strut at each top panel point with crossed laterals between, a sway frame under the struts, and at each end a portal (a strut
/// at the top, one at the clearance under it, Vs between and knee braces down to the end posts); under the deck, cross beams close
/// together. Its panels Southern Avenue's long (BridgeGroup.TrussPanel), evened out to fit; its ends square to what it crosses (a road or a
/// track; none, square to itself). On tall steel bearings on concrete wall piers with round ends at its panel points (BridgeGroup.Piers),
/// and at each end an abutment's seat, its back wall and wing walls.
public sealed partial class BridgeMeshes
{
    /// The clearance under it: 23 ft over the rail (FHWA, 23 CFR 646 subpart B appendix; Illinois 92 IAC 1500.160), out to 8 ft either side
    /// of each track's middle (Illinois), metres.
    private const double Clear = 7.0104, SideClear = 2.4384;

    /// How wide across its members are: the AREA's 1935 single-track truss's 18 ft 2 in between its sides' middles, less the 16 ft clear
    /// between them (metres).
    private const double Member = 5.5372 - 2.0 * SideClear;

    /// Measured from Southern Avenue's photographs against its panel (metres): the top chord's depth, the outside girder's (its bottom
    /// chord's), and how far from the top chord's top to the girder's; how far apart two trusses side by side stand, their facing sides'
    /// middles.
    private const double TopChord = 1.0, Girder = 1.7, TopToGirder = 9.27, TrussGap = 1.36;

    /// Proportioned from the photographs to those (metres): the end posts', diagonals' and verticals' depths; the struts' depth and
    /// thickness along; the laterals' and lacing's half size; the deck plate's depth, the cross beams' depth, flange and spacing; the
    /// bearings' height, half length along and half width; a pier's thickness along and its round ends' radius, how far past the outer
    /// sides it reaches; the portal's knee braces' reach up and across.
    private const double PostDepth = 1.0, DiagonalDepth = 0.55, VerticalDepth = 0.45, StrutDepth = 0.6, StrutAlong = 0.35, Lacing = 0.08,
        DeckPlate = 0.2, FloorBeam = 0.6, FloorFlange = 0.3, FloorStep = 0.55, Stool = 1.2, StoolAlong = 0.6, StoolAcross = 0.5,
        PierThick = 1.5, PierPast = 1.0, KneeUp = 1.5, KneeAcross = 1.0;

    /// Its joints (metres): each a gusset plate on both faces of the side, 5/8 in. thick, reaching so far either side of the panel point
    /// and so far past the chord, its corners cut back; riveted, 7/8 in. rivets (their button heads 1 3/8 in. across, drawn as low points) in blocks
    /// of rows along each member where it meets the plate, so far apart (the AREA's 3 in. pitch, and a little), so far in from the plate's
    /// edge, from so far out from the joint's middle (where the members cross);
    /// how far the top chord runs on past the hip over the end post, and the bottom chord past the end post's foot.
    private const double Gusset = 0.016, GussetHalf = 1.0, GussetPast = 0.9, GussetCut = 0.35, RivetRadius = 0.0175, RivetHigh = 0.012,
        RivetPitch = 0.12, RivetEdge = 0.06, RivetFrom = 0.45, HipOver = 0.45, ShoePast = 0.8;

    /// How far ends are skewed at most (the tangent of the angle: 45 degrees).
    private const double SkewMost = 1.0;

    private static void Truss(MeshBuilder b, BridgeGroup group, TrackNetwork network, Func<double, double, double> groundAt, float2 concrete, float2 pierStone, float2 steel,
        DeckFrame? frame = null)
    {
        var (bridge, from, to) = (group.Along, group.From, group.To);
        var middle = group.Middle;
        var up = new double3(0.0, 1.0, 0.0);

        // (Its ends skewed square to what it crosses: how far along a place to the left is moved for each metre left.)
        var skew = 0.0;
        if (group.Across is { } across)
        {
            var way = bridge.Point(network, (from + to) * 0.5).Way;
            var left = JunctionGeometry.LeftOf(way);
            var (along, sideways) = (across.X * way.X + across.Z * way.Z, across.X * left.X + across.Z * left.Z);
            if (Math.Abs(sideways) > 1e-6)
                skew = Math.Clamp(along / sideways, -SkewMost, SkewMost);
        }

        // (Laid out as its tracks lie at its middle; each place moved with them as they lie where it is: BridgeGroup.Lateral.)
        var lateral = group.Lateral(network);
        // (On a deck laid by outline: along its sides, by its frame.)
        double3 At(double s, double l, double y)
        {
            if (frame is not null)
                return frame.At(s, l, y);
            var along = s + (l - middle) * skew;
            var (at, way, height) = bridge.Point(network, along);
            var side = JunctionGeometry.LeftOf(way);
            l = lateral(along, l);
            return new double3(at.X + side.X * l, height + y, at.Z + side.Z * l);
        }

        (double X, double Z) WayAt(double s, double l) => frame?.Way(s, l) ?? bridge.Point(network, s).Way;
        double3 Along(double s, double l)
        {
            var way = WayAt(s, l);
            return new double3(way.X, 0.0, way.Z);
        }

        // (Heights over the formation: the clearance's top over the rail, the top chord's, the girder's (the bottom chord) top and
        // middle; the web's feet on the girder's top, its heads at the top chord's middle.)
        var rail = (double)TrackMesh.RailTop;
        var clearTop = rail + Clear;
        var chordTop = clearTop + StrutDepth + TopChord;
        var (chordMiddle, chordUnder) = (chordTop - TopChord * 0.5, chordTop - TopChord);
        var girderTop = chordTop - TopToGirder;
        var (girderMiddle, girderBottom) = (girderTop - Girder * 0.5, girderTop - Girder);
        var (foot, head) = (girderTop, chordMiddle);

        // (Its trusses: tracks side by side too near for each to have its own share one; each one's sides' offsets.)
        var tracks = group.Offsets.Order().ToList();
        var half = SideClear + Member * 0.5;
        var trusses = new List<(double Right, double Left)>();
        var (first, last) = (tracks[0], tracks[0]);
        foreach (var offset in tracks.Skip(1))
        {
            if (offset - last < half * 2.0 + TrussGap)
            {
                last = offset;
                continue;
            }

            trusses.Add((first - half, last + half));
            (first, last) = (offset, offset);
        }

        trusses.Add(frame is null ? (first - half, last + half) : (-frame.Half, frame.Half));

        var n = group.Panels;
        var panel = (to - from) / n;
        double S(int k) => from + panel * k;

        // (Whether the diagonal across panel k (1 to n - 2) runs down from the top at its start, as the sides are built.)
        bool Down(int k) => (k - 1) % 2 == 0;
        var kk = (head - foot) / panel;
        var unit = Math.Sqrt(1.0 + kk * kk);
        (double S, double Y) Diagonal(int way, bool fromTop) => (way / unit, (fromTop ? -kk : kk) / unit);

        // A side's joints: at each a gusset plate on both its faces, riveted along each member meeting it. Each plate's outline in (u, y):
        // u along the run from the panel point, toward the bridge's nearer end at an end (e: the way that is), and its members' ways.
        void Joints(double l)
        {
            var hv = PostDepth * 0.5 * unit;
            var top = chordTop - 0.03;
            var below = chordUnder - GussetPast;
            // (Members' ways in (s, y): u's the way e, so turned by it.)
            static List<((double S, double Y) Way, double Depth)> Turned(List<((double S, double Y) Way, double Depth)> members, double e) =>
                [.. members.Select(m => ((m.Way.S * e, m.Way.Y), m.Depth))];
            for (var k = 0; k <= n; k++)
            {
                var e = k < n * 0.5 ? -1.0 : 1.0;
                if (k == 0 || k == n)
                {
                    // (A shoe: the end post's foot on the bottom chord.)
                    double ShoePost(double u) => foot - kk * u;
                    Plate(l, k, e, [(0.9, girderBottom + 0.15), (0.9, girderTop + 0.05), (-1.1, ShoePost(-1.1) + hv + 0.08), (-1.7, ShoePost(-1.7) - hv - 0.08), (-1.7, girderBottom + 0.15)],
                        (-0.4, girderTop + 0.2), foot, Turned([((-e, 0.0), Girder), ((-e / unit, kk / unit), PostDepth)], e));
                    continue;
                }

                // (Top: the chord, the vertical, the diagonals from it, and at a hip the end post (the chord only inward of it).)
                var hip = k == 1 || k == n - 1;
                var members = new List<((double S, double Y) Way, double Depth)> { ((0.0, -1.0), VerticalDepth) };
                if (k <= n - 2 && Down(k))
                    members.Add((Diagonal(1, true), DiagonalDepth));
                if (k >= 2 && Down(k - 1) == false)
                    members.Add((Diagonal(-1, true), DiagonalDepth));
                if (hip)
                {
                    double HipPost(double u) => head - kk * u;
                    var u2 = Math.Max(0.0, (head + hv + 0.08 - top) / kk);
                    var u5 = Math.Clamp((head - hv - 0.08 - below) / kk, -GussetHalf + GussetCut + 0.05, 1.5);
                    members.Add(((-e, 0.0), TopChord));
                    members.Add(((e / unit, -kk / unit), PostDepth));
                    Plate(l, k, e, [(-GussetHalf, top), (u2, top), (1.6, HipPost(1.6) + hv + 0.08), (1.6, HipPost(1.6) - hv - 0.08), (u5, below),
                        (-GussetHalf + GussetCut, below), (-GussetHalf, below + GussetCut)], (0.2, chordMiddle - 0.4), head, Turned(members, e));
                }
                else
                {
                    members.Add(((1.0, 0.0), TopChord));
                    members.Add(((-1.0, 0.0), TopChord));
                    Plate(l, k, 1.0, [(-GussetHalf, top), (GussetHalf, top), (GussetHalf, below + GussetCut), (GussetHalf - GussetCut, below),
                        (-GussetHalf + GussetCut, below), (-GussetHalf, below + GussetCut)], (0.0, chordMiddle - 0.4), head, members);
                }

                // (Bottom: on the girder, the vertical's foot and the diagonals up from it.)
                var low = new List<((double S, double Y) Way, double Depth)> { ((1.0, 0.0), Girder), ((-1.0, 0.0), Girder), ((0.0, 1.0), VerticalDepth) };
                if (k <= n - 2 && !Down(k))
                    low.Add(((1.0 / unit, kk / unit), DiagonalDepth));
                if (k >= 2 && Down(k - 1))
                    low.Add(((-1.0 / unit, kk / unit), DiagonalDepth));
                Plate(l, k, 1.0, [(-GussetHalf, girderMiddle), (GussetHalf, girderMiddle), (GussetHalf, girderTop + GussetPast - GussetCut),
                    (GussetHalf - GussetCut, girderTop + GussetPast), (-GussetHalf + GussetCut, girderTop + GussetPast), (-GussetHalf, girderTop + GussetPast - GussetCut)],
                    (0.0, girderTop + 0.1), foot, low);
            }
        }

        // A gusset plate over a joint on both faces of a side (l), its outline and members in (u, y) about panel point k (u along the run
        // the way e from it), its rivets in rows along each member: two rows, three on a deep one, from clear of the joint to the plate's
        // edge.
        void Plate(double l, int k, double e, (double U, double Y)[] outline, (double U, double Y) centre, double jointY,
            List<((double S, double Y) Way, double Depth)> members)
        {
            double Su(double u) => S(k) + e * u;
            var rivets = new List<(double U, double Y)>();
            foreach (var ((wu, wy), depth) in members)
            {
                // (A block of rows across the member, a pitch apart, filling most of its depth; each row on from clear of the joint's
                // middle to the plate's edge.)
                var rows = Math.Max(2, (int)Math.Floor(depth * 0.6 / RivetPitch) + 1);
                for (var row = 0; row < rows; row++)
                {
                    var across = (row - (rows - 1) * 0.5) * RivetPitch;
                    for (var r = RivetFrom; r < 3.0; r += RivetPitch)
                    {
                        var p = (U: wu * r - wy * across, Y: jointY + wy * r + wu * across);
                        if (!Inside(outline, p, RivetEdge))
                        {
                            if (r > 1.0)
                                break;
                            continue;
                        }

                        if (!rivets.Exists(q => Math.Abs(q.U - p.U) < RivetPitch * 0.7 && Math.Abs(q.Y - p.Y) < RivetPitch * 0.7))
                            rivets.Add(p);
                    }
                }
            }

            foreach (var face in (ReadOnlySpan<double>)[-1.0, 1.0])
            {
                var (inner, outer) = (l + face * Member * 0.5, l + face * (Member * 0.5 + Gusset));
                var left = JunctionGeometry.LeftOf(WayAt(Su(centre.U), l));
                var side = new double3(left.X * face, 0.0, left.Z * face);
                var (fc, bc) = (At(Su(centre.U), outer, centre.Y), At(Su(centre.U), inner, centre.Y));
                for (var i = 0; i < outline.Length; i++)
                {
                    var (a, c) = (outline[i], outline[(i + 1) % outline.Length]);
                    var (fa, fb) = (At(Su(a.U), outer, a.Y), At(Su(c.U), outer, c.Y));
                    var (ba, bb) = (At(Su(a.U), inner, a.Y), At(Su(c.U), inner, c.Y));
                    var (ta, tb, tc) = (new float2((float)Su(a.U), (float)a.Y), new float2((float)Su(c.U), (float)c.Y), new float2((float)Su(centre.U), (float)centre.Y));
                    b.Triangle(fc, fa, fb, side, tc, ta, tb, steel);
                    b.Triangle(bc, ba, bb, side * -1.0, tc, ta, tb, steel);
                    b.Quad(ba, bb, fb, fa, (fa + fb) * 0.5 - fc, new float2(0f, 0f), new float2(1f, 0f), new float2(1f, (float)Gusset), new float2(0f, (float)Gusset), steel);
                }

                foreach (var (u, y) in rivets)
                    b.Stud(At(Su(u), outer, y), side, RivetRadius, RivetHigh, 4, 0.0, steel);
            }
        }

        // (Whether a place is inside an outline, at least so far in from its edges.)
        static bool Inside((double U, double Y)[] outline, (double U, double Y) p, double margin)
        {
            var inside = false;
            for (int i = 0, j = outline.Length - 1; i < outline.Length; j = i++)
            {
                var (a, c) = (outline[i], outline[j]);
                if ((a.Y > p.Y) != (c.Y > p.Y) && p.U < (c.U - a.U) * (p.Y - a.Y) / (c.Y - a.Y) + a.U)
                    inside = !inside;
                var (du, dy) = (c.U - a.U, c.Y - a.Y);
                var t = Math.Clamp(((p.U - a.U) * du + (p.Y - a.Y) * dy) / Math.Max(du * du + dy * dy, 1e-12), 0.0, 1.0);
                var (qu, qy) = (a.U + du * t - p.U, a.Y + dy * t - p.Y);
                if (qu * qu + qy * qy < margin * margin)
                    return false;
            }

            return inside;
        }

        foreach (var (right, left) in trusses)
        {
            // Each side: its bottom chord (the girder), end posts, top chord, verticals and diagonals.
            foreach (var l in (ReadOnlySpan<double>)[right, left])
            {
                // (The bottom chord run on past each end post's foot, the end posts' feet sunk into it so their square ends are inside it,
                // and the top chord run on over the hips, so neither end of an end post stands out of what it meets.)
                for (var k = 0; k < n; k++)
                    b.Beam(At(S(k) - (k == 0 ? ShoePast : 0.0), l, girderMiddle), At(S(k + 1) + (k == n - 1 ? ShoePast : 0.0), l, girderMiddle), up, Member * 0.5, Girder * 0.5, steel);
                var slope = Math.Sqrt(panel * panel + (head - foot) * (head - foot));
                var (postAlong, postUp) = (panel / slope, (head - foot) / slope);
                var sunk = (PostDepth * 0.5 * postAlong + 0.02) / postUp;
                b.Beam(At(S(0) - postAlong * sunk, l, foot - postUp * sunk), At(S(1), l, head), up, Member * 0.5, PostDepth * 0.5, steel);
                b.Beam(At(S(n) + postAlong * sunk, l, foot - postUp * sunk), At(S(n - 1), l, head), up, Member * 0.5, PostDepth * 0.5, steel);
                for (var k = 1; k < n - 1; k++)
                    b.Beam(At(S(k) - (k == 1 ? HipOver : 0.0), l, chordMiddle), At(S(k + 1) + (k == n - 2 ? HipOver : 0.0), l, chordMiddle), up, Member * 0.5, TopChord * 0.5, steel);
                Joints(l);
                for (var k = 1; k < n; k++)
                    b.Beam(At(S(k), l, foot), At(S(k), l, chordUnder), Along(S(k), l), Member * 0.5, VerticalDepth * 0.5, steel);
                for (var k = 1; k < n - 1; k++)
                {
                    var down = (k - 1) % 2 == 0;
                    b.Beam(At(S(k), l, down ? head : foot), At(S(k + 1), l, down ? foot : head), up, Member * 0.5, DiagonalDepth * 0.5, steel);
                }
            }

            // Between its sides: a strut at each top panel point, crossed laterals between, and under each strut a sway frame.
            var (inRight, inLeft) = (right + Member * 0.5, left - Member * 0.5);
            var strutMiddle = chordMiddle;
            var swayMiddle = clearTop + StrutDepth * 0.5;
            for (var k = 1; k < n; k++)
            {
                b.Beam(At(S(k), inRight, strutMiddle), At(S(k), inLeft, strutMiddle), up, StrutAlong * 0.5, StrutDepth * 0.5, steel);
                if (k < n - 1)
                {
                    b.Beam(At(S(k), inRight, chordUnder + Lacing), At(S(k + 1), inLeft, chordUnder + Lacing), up, Lacing * 1.5, Lacing, steel);
                    b.Beam(At(S(k), inLeft, chordUnder + Lacing), At(S(k + 1), inRight, chordUnder + Lacing), up, Lacing * 1.5, Lacing, steel);
                }

                if (k is 1 || k == n - 1)
                    continue;
                b.Beam(At(S(k), inRight, swayMiddle), At(S(k), inLeft, swayMiddle), up, StrutAlong * 0.5, StrutDepth * 0.5, steel);
                b.Beam(At(S(k), inRight, swayMiddle), At(S(k), (inRight + inLeft) * 0.5, strutMiddle), up, Lacing, Lacing, steel);
                b.Beam(At(S(k), inLeft, swayMiddle), At(S(k), (inRight + inLeft) * 0.5, strutMiddle), up, Lacing, Lacing, steel);
            }

            // Each end's portal, in its end posts' slope: a strut where they meet the top chord (the first strut), one at the clearance's
            // top, Vs between, and knee braces down to the end posts.
            foreach (var (end, hip) in (ReadOnlySpan<(int, int)>)[(0, 1), (n, n - 1)])
            {
                double Up(double y) => S(end) + (S(hip) - S(end)) * (y - foot) / (head - foot);
                var low = clearTop + StrutDepth * 0.5;
                b.Beam(At(Up(low), inRight, low), At(Up(low), inLeft, low), up, StrutAlong * 0.5, StrutDepth * 0.5, steel);
                var vs = Math.Max(2, (int)Math.Round((inLeft - inRight) / 1.5));
                for (var v = 0; v < vs; v++)
                {
                    var (l0, l1, l2) = (inRight + (inLeft - inRight) * v / vs, inRight + (inLeft - inRight) * (v + 0.5) / vs, inRight + (inLeft - inRight) * (v + 1) / vs);
                    b.Beam(At(Up(head), l0, head), At(Up(low), l1, low), up, Lacing, Lacing, steel);
                    b.Beam(At(Up(low), l1, low), At(Up(head), l2, head), up, Lacing, Lacing, steel);
                }

                var knee = low - KneeUp;
                b.Beam(At(Up(knee), inRight, knee), At(Up(low), inRight + KneeAcross, low), up, Lacing * 1.5, Lacing * 1.5, steel);
                b.Beam(At(Up(knee), inLeft, knee), At(Up(low), inLeft - KneeAcross, low), up, Lacing * 1.5, Lacing * 1.5, steel);
            }

            // The floor: a deck plate between its sides that the ballast lies on, cross beams close together under it.
            var rows = Math.Max(1, (int)Math.Ceiling((to - from) / 2.0));
            for (var k = 0; k < (frame is null ? rows : 0); k++)
            {
                var (s0, s1) = (from + (to - from) * k / rows, from + (to - from) * (k + 1) / rows);
                b.Quad(At(s0, inRight, 0.0), At(s1, inRight, 0.0), At(s1, inLeft, 0.0), At(s0, inLeft, 0.0), up,
                    new float2((float)s0, (float)inRight), new float2((float)s1, (float)inRight), new float2((float)s1, (float)inLeft), new float2((float)s0, (float)inLeft), steel);
                b.Quad(At(s0, inRight, -DeckPlate), At(s1, inRight, -DeckPlate), At(s1, inLeft, -DeckPlate), At(s0, inLeft, -DeckPlate), -up,
                    new float2((float)s0, (float)inRight), new float2((float)s1, (float)inRight), new float2((float)s1, (float)inLeft), new float2((float)s0, (float)inLeft), steel);
            }

            var beams = Math.Max(1, (int)Math.Floor((to - from) / FloorStep));
            for (var k = 0; k <= beams; k++)
            {
                var s = from + (to - from) * k / beams;
                var y = -DeckPlate - FloorBeam * 0.5;
                FloorAcross(b, frame, At, s, inRight, inLeft, y, FloorFlange * 0.5, FloorBeam * 0.5, steel);
            }
        }

        // Its bearings, piers and abutments: a pier at each of its piers' panel points, and at each end (where the track doesn't run on
        // over the gap on another bridge) an abutment's seat with a back wall and wing walls.
        var (outRight, outLeft) = (trusses[0].Right - PierPast, trusses[^1].Left + PierPast);
        void Bearings(double s)
        {
            foreach (var (right, left) in trusses)
                foreach (var l in (ReadOnlySpan<double>)[right, left])
                {
                    var p = At(s, l, girderBottom);
                    var way = WayAt(s, l);
                    b.Box((p.X, p.Z), way, StoolAlong, StoolAcross, (frame is null ? p.Y : frame.Low(s) + girderBottom) - Stool, p.Y, steel);
                }
        }

        void Pier(double s)
        {
            var (a, c) = (At(s, outRight, 0.0), At(s, outLeft, 0.0));
            var top = (frame?.Low(s) ?? bridge.Point(network, s).Height) + girderBottom - Stool;
            var (mx, mz) = ((a.X + c.X) * 0.5, (a.Z + c.Z) * 0.5);
            var ground = groundAt(mx, mz);
            if (double.IsNaN(ground) || ground > top)
                return;
            var (dx, dz) = (c.X - a.X, c.Z - a.Z);
            var length = Math.Sqrt(dx * dx + dz * dz);
            var dir = (dx / length, dz / length);
            b.Box((mx, mz), dir, length * 0.5, PierThick * 0.5, ground - Footing, top, pierStone);
            foreach (var e in (ReadOnlySpan<double3>)[a, c])
                b.Column((e.X, e.Z), PierThick * 0.5, Math.Min(groundAt(e.X, e.Z), top) - Footing, top, pierStone);
            Bearings(s);
        }

        var length = to - from;
        foreach (var share in group.Piers)
            Pier(from + length * share);

        // (A deck laid by outline has its walls: only a seat before each.)
        if (frame is not null)
        {
            foreach (var s in (ReadOnlySpan<double>)[from, to])
            {
                Seat(b, frame, s, s == from ? -1.0 : 1.0, Member * 0.5 + 0.1, PierThick * 0.5, TrussEndIn - 0.1, frame.Low(s) + girderBottom - Stool, groundAt, concrete);
                Bearings(s);
            }

            return;
        }

        foreach (var (s, out_) in (ReadOnlySpan<(double, double)>)[(from, -1.0), (to, 1.0)])
        {
            if (network.RunsOn(bridge with { From = from, To = to }, out_ > 0.0) is (true, var pierHere))
            {
                if (pierHere)
                    Pier(s);
                continue;
            }

            Pier(s);
            var (at, way, height) = bridge.Point(network, s);
            var (a, c) = (At(s, outRight, 0.0), At(s, outLeft, 0.0));
            var outward = (X: way.X * out_, Z: way.Z * out_);
            var (dx, dz) = (c.X - a.X, c.Z - a.Z);
            var wide = Math.Sqrt(dx * dx + dz * dz);
            var dir = (dx / wide, dz / wide);
            var back = (X: (a.X + c.X) * 0.5 + outward.X * (PierThick + EndWall * 0.5), Z: (a.Z + c.Z) * 0.5 + outward.Z * (PierThick + EndWall * 0.5));
            var wallFoot = Math.Min(groundAt(back.X, back.Z), height + girderBottom) - Footing;
            b.Box(back, dir, wide * 0.5, EndWall * 0.5, wallFoot, height, concrete);
            // (Each wing wall on along the line the bridge's side comes in on: WingOn, past its pier too.)
            foreach (var (e, l) in (ReadOnlySpan<(double3, double)>)[(a, outRight), (c, outLeft)])
            {
                var (wing, along) = WingOn(e, At(s - out_, l, 0.0), (0.0, 0.0), 0.0);
                wing = (wing.X + along.X * PierThick, wing.Z + along.Z * PierThick);
                b.Box(wing, along, WingLength * 0.5, WingThick * 0.5, wallFoot, height + ParapetHigh * 0.5, concrete);
            }
        }
    }
}
