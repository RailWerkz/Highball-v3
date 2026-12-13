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

    /// How far ends are skewed at most (the tangent of the angle: 45 degrees).
    private const double SkewMost = 1.0;

    private static void Truss(MeshBuilder b, BridgeGroup group, TrackNetwork network, Func<double, double, double> groundAt, float2 concrete, float2 pierStone, float2 steel)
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

        double3 At(double s, double l, double y)
        {
            var (at, way, height) = bridge.Point(network, s + (l - middle) * skew);
            var side = JunctionGeometry.LeftOf(way);
            return new double3(at.X + side.X * l, height + y, at.Z + side.Z * l);
        }

        double3 Along(double s)
        {
            var way = bridge.Point(network, s).Way;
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

        trusses.Add((first - half, last + half));

        var n = group.Panels;
        var panel = (to - from) / n;
        double S(int k) => from + panel * k;

        foreach (var (right, left) in trusses)
        {
            // Each side: its bottom chord (the girder), end posts, top chord, verticals and diagonals.
            foreach (var l in (ReadOnlySpan<double>)[right, left])
            {
                for (var k = 0; k < n; k++)
                    b.Beam(At(S(k), l, girderMiddle), At(S(k + 1), l, girderMiddle), up, Member * 0.5, Girder * 0.5, steel);
                b.Beam(At(S(0), l, foot), At(S(1), l, head), up, Member * 0.5, PostDepth * 0.5, steel);
                b.Beam(At(S(n), l, foot), At(S(n - 1), l, head), up, Member * 0.5, PostDepth * 0.5, steel);
                for (var k = 1; k < n - 1; k++)
                    b.Beam(At(S(k), l, chordMiddle), At(S(k + 1), l, chordMiddle), up, Member * 0.5, TopChord * 0.5, steel);
                for (var k = 1; k < n; k++)
                    b.Beam(At(S(k), l, foot), At(S(k), l, chordUnder), Along(S(k)), Member * 0.5, VerticalDepth * 0.5, steel);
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
            for (var k = 0; k < rows; k++)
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
                b.Beam(At(s, inRight, y), At(s, inLeft, y), up, FloorFlange * 0.5, FloorBeam * 0.5, steel);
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
                    var way = bridge.Point(network, s).Way;
                    b.Box((p.X, p.Z), way, StoolAlong, StoolAcross, p.Y - Stool, p.Y, steel);
                }
        }

        void Pier(double s)
        {
            var (a, c) = (At(s, outRight, 0.0), At(s, outLeft, 0.0));
            var top = bridge.Point(network, s).Height + girderBottom - Stool;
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
            foreach (var e in (ReadOnlySpan<double3>)[a, c])
            {
                var wing = (X: e.X + outward.X * (PierThick + EndWall + WingLength * 0.5), Z: e.Z + outward.Z * (PierThick + EndWall + WingLength * 0.5));
                b.Box(wing, way, WingLength * 0.5, WingThick * 0.5, wallFoot, height + ParapetHigh * 0.5, concrete);
            }
        }
    }
}
