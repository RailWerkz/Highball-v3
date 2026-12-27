namespace Highball.World;

/// A through plate girder bridge, built to fit, proportioned from the reference kit (JR 1 Span Plate Girder: its 72 ft and 85 ft spans,
/// its support and abutment): each span two deep riveted plate girders standing either side of the track (tracks side by side too near
/// for each to have its own between one pair), the track between them on a steel deck plate the ballast lies on, floor beams under it
/// from web to web at each panel point, a knee brace from each up the girder's inside, and stiffeners down both faces of each web; a span
/// of 72 ft or less the kit's shallower girder, a longer one its deeper. Each span's girders on steel shoes; between spans a support as
/// the kit's: a round column under each girder, flared at its foot, braced across with steel crosses under a strut; at each end (where
/// the track doesn't run on over the gap on another bridge) an abutment, a seat for the shoes with a back wall over it and a wing wall
/// each side running back into the embankment.
public sealed partial class BridgeMeshes
{
    /// The kit's girders (metres): a span longer than ShortSpan (72 ft) has the deeper; each one's depth and how high its top stands over
    /// the rail; how far its web's middle is from the track's middle (the kit's 2.5, out to clear the ballast's toe), half its web's
    /// thickness, half its flanges' width and their thickness, its flange angles' depth down the web and thickness; its cover plate's
    /// thickness and how much of the span's middle it covers.
    private const double ShortSpan = 21.95, ShortDeep = 2.34, ShortTop = 1.23, LongDeep = 3.14, LongTop = 2.11, PlateWeb = 2.75,
        PlateWebHalf = 0.022, PlateFlangeHalf = 0.235, PlateFlange = 0.03, AngleDown = 0.13, AngleThick = 0.015, Cover = 0.02, CoverShare = 0.6;

    /// Its floor and bracing (metres): the deck plate's thickness; the floor beams' spacing (the kit's), their flange's half width; the knee
    /// braces' reach in along the deck from the web, how far under the girder's top they meet it, their half width; the stiffeners' spacing,
    /// how far they stand out from the web, their thickness; the shoes' height, half length along and half width; the least gap between
    /// tracks for each to have its own pair of girders.
    private const double PlateDeck = 0.02, FloorBeamStep = 2.965, FloorBeamHalf = 0.15, KneeIn = 0.65, KneeUnder = 0.25, KneeHalf = 0.08,
        StiffenerStep = 1.4825, StiffenerOut = 0.15, StiffenerThick = 0.012, ShoeHigh = 0.25, ShoeAlong = 0.3, ShoeAcross = 0.28, PlateBoxGap = 1.0,
        ShoeIn = 0.4;

    /// Its supports (metres), the kit's: a column's radius, its flared foot's radius and height; the bracing's half width and thickness;
    /// the strut under the girders' depth; the gap between two spans' girder ends over a support.
    private const double SupportRadius = 0.9, FlareRadius = 1.28, FlareHigh = 3.2, BraceHalf = 0.1, BraceThick = 0.012, SupportStrut = 0.4,
        SpanGap = 0.1;

    private static void PlateGirder(MeshBuilder b, BridgeGroup group, TrackNetwork network, Func<double, double, double> groundAt, float2 concrete,
        float2 pierStone, float2 steel, DeckFrame? frame = null)
    {
        var (bridge, from, to) = (group.Along, group.From, group.To);
        var up = MeshBuilder.Up;

        // (Laid out as its tracks lie at its middle; each place moved with them as they lie where it is: BridgeGroup.Lateral.)
        var lateral = group.Lateral(network);
        // (On a deck laid by outline: along its sides, by its frame.)
        double3 At(double s, double l, double y)
        {
            if (frame is not null)
                return frame.At(s, l, y);
            var (at, way, height) = bridge.Point(network, s);
            var side = JunctionGeometry.LeftOf(way);
            l = lateral(s, l);
            return new double3(at.X + side.X * l, height + y, at.Z + side.Z * l);
        }

        (double X, double Z) WayAt(double s, double l) => frame?.Way(s, l) ?? bridge.Point(network, s).Way;
        double3 Along(double s, double l = 0.0)
        {
            var way = WayAt(s, l);
            return new double3(way.X, 0.0, way.Z);
        }

        // (Its boxes: tracks side by side too near for each to have its own pair of girders between one pair; each one's girders' offsets.)
        var tracks = group.Offsets.Order().ToList();
        var boxes = new List<(double Right, double Left)>();
        var (first, last) = (tracks[0], tracks[0]);
        foreach (var offset in tracks.Skip(1))
        {
            if (offset - last < PlateWeb * 2.0 + PlateBoxGap)
            {
                last = offset;
                continue;
            }

            boxes.Add((first - PlateWeb, last + PlateWeb));
            (first, last) = (offset, offset);
        }

        boxes.Add(frame is null ? (first - PlateWeb, last + PlateWeb) : (-frame.Half, frame.Half));
        var lines = boxes.SelectMany(x => new[] { x.Right, x.Left }).ToList();

        // (Its spans, between its piers; each one's girders' top and bottom over the formation.)
        var length = to - from;
        var ends = new List<double> { from };
        ends.AddRange(group.Piers.Select(p => from + length * p));
        ends.Add(to);
        var rail = (double)TrackMesh.RailTop;
        (double Top, double Bottom) Girders(double s0, double s1) =>
            s1 - s0 > ShortSpan + 0.5 ? (rail + LongTop, rail + LongTop - LongDeep) : (rail + ShortTop, rail + ShortTop - ShortDeep);

        for (var i = 0; i + 1 < ends.Count; i++)
        {
            // (Its girders' ends: clear of the next span's over a support.)
            var s0 = ends[i] + (i > 0 ? SpanGap * 0.5 : 0.0);
            var s1 = ends[i + 1] - (i + 2 < ends.Count ? SpanGap * 0.5 : 0.0);
            var (top, bottom) = Girders(ends[i], ends[i + 1]);
            var span = s1 - s0;
            var rows = Math.Max(1, (int)Math.Ceiling(span / RowStep));
            double S(int k) => s0 + span * k / rows;
            var (coverFrom, coverTo) = (s0 + span * (1.0 - CoverShare) * 0.5, s1 - span * (1.0 - CoverShare) * 0.5);
            var webMiddle = (top + bottom) * 0.5;
            var webHalf = (top - bottom) * 0.5 - PlateFlange;

            // Each girder: its web, its flanges top and bottom with their angles along the web, a cover plate over the middle of its top.
            foreach (var l in lines)
                for (var k = 0; k < rows; k++)
                {
                    var (a, c) = (S(k), S(k + 1));
                    b.Beam(At(a, l, webMiddle), At(c, l, webMiddle), up, PlateWebHalf, webHalf, steel);
                    b.Beam(At(a, l, top - PlateFlange * 0.5), At(c, l, top - PlateFlange * 0.5), up, PlateFlangeHalf, PlateFlange * 0.5, steel);
                    b.Beam(At(a, l, bottom + PlateFlange * 0.5), At(c, l, bottom + PlateFlange * 0.5), up, PlateFlangeHalf, PlateFlange * 0.5, steel);
                    foreach (var face in (ReadOnlySpan<double>)[-1.0, 1.0])
                    {
                        var lf = l + face * (PlateWebHalf + AngleThick * 0.5);
                        b.Beam(At(a, lf, top - PlateFlange - AngleDown * 0.5), At(c, lf, top - PlateFlange - AngleDown * 0.5), up, AngleThick * 0.5, AngleDown * 0.5, steel);
                        b.Beam(At(a, lf, bottom + PlateFlange + AngleDown * 0.5), At(c, lf, bottom + PlateFlange + AngleDown * 0.5), up, AngleThick * 0.5, AngleDown * 0.5, steel);
                    }

                    var (ca, cc) = (Math.Max(a, coverFrom), Math.Min(c, coverTo));
                    if (cc > ca)
                        b.Beam(At(ca, l, top + Cover * 0.5), At(cc, l, top + Cover * 0.5), up, PlateFlangeHalf, Cover * 0.5, steel);
                }

            // The stiffeners down both faces of each web, evenly; the end ones over the shoes.
            var stiffeners = Math.Max(2, (int)Math.Round((span - ShoeIn * 2.0) / StiffenerStep));
            for (var k = 0; k <= stiffeners; k++)
            {
                var s = s0 + ShoeIn + (span - ShoeIn * 2.0) * k / stiffeners;
                foreach (var l in lines)
                    foreach (var face in (ReadOnlySpan<double>)[-1.0, 1.0])
                    {
                        var ls = l + face * (PlateWebHalf + StiffenerOut * 0.5);
                        b.Beam(At(s, ls, bottom + PlateFlange), At(s, ls, top - PlateFlange), Along(s, l), StiffenerOut * 0.5, StiffenerThick * (k == 0 || k == stiffeners ? 1.0 : 0.5), steel);
                    }
            }

            // Each box's floor: the deck plate the ballast lies on, between its webs; the floor beams under it at the panel points, and
            // a knee brace from each beam's ends up the girders' insides.
            var beamTop = frame is null ? -PlateDeck : -TopUnder - PlateDeck;
            var floorUnder = bottom + PlateFlange + 0.04;
            var beams = Math.Max(1, (int)Math.Round((span - ShoeIn * 2.0) / FloorBeamStep));
            foreach (var (right, left) in boxes)
            {
                var (inRight, inLeft) = (right + PlateWebHalf, left - PlateWebHalf);
                for (var k = 0; k < (frame is null ? rows : 0); k++)
                {
                    var (a, c) = (S(k), S(k + 1));
                    b.Quad(At(a, inRight, 0.0), At(c, inRight, 0.0), At(c, inLeft, 0.0), At(a, inLeft, 0.0), up,
                        new float2((float)a, (float)inRight), new float2((float)c, (float)inRight), new float2((float)c, (float)inLeft), new float2((float)a, (float)inLeft), steel);
                    b.Quad(At(a, inRight, -PlateDeck), At(c, inRight, -PlateDeck), At(c, inLeft, -PlateDeck), At(a, inLeft, -PlateDeck), up * -1.0,
                        new float2((float)a, (float)inRight), new float2((float)c, (float)inRight), new float2((float)c, (float)inLeft), new float2((float)a, (float)inLeft), steel);
                }

                for (var k = 0; k <= beams; k++)
                {
                    var s = s0 + ShoeIn + (span - ShoeIn * 2.0) * k / beams;
                    var y = (beamTop + floorUnder) * 0.5;
                    FloorAcross(b, frame, At, s, inRight, inLeft, y, FloorBeamHalf, (beamTop - floorUnder) * 0.5, steel);
                    foreach (var (web, inward) in (ReadOnlySpan<(double, double)>)[(inRight, 1.0), (inLeft, -1.0)])
                        b.Beam(At(s, web + inward * KneeIn, 0.0), At(s, web + inward * StiffenerOut, top - KneeUnder), Along(s, web), KneeHalf, StiffenerThick * 0.5, steel);
                }
            }

            // Its shoes, under each girder at each end.
            foreach (var s in (ReadOnlySpan<double>)[s0 + ShoeIn, s1 - ShoeIn])
                foreach (var l in lines)
                {
                    var p = At(s, l, bottom);
                    b.Box((p.X, p.Z), WayAt(s, l), ShoeAlong, ShoeAcross, p.Y - ShoeHigh, p.Y, steel);
                }
        }

        // (Under the shoes at a support or an abutment: the lower of the girders either side's.)
        double Seat(int end)
        {
            var low = double.MaxValue;
            if (end > 0)
                low = Math.Min(low, Girders(ends[end - 1], ends[end]).Bottom);
            if (end + 1 < ends.Count)
                low = Math.Min(low, Girders(ends[end], ends[end + 1]).Bottom);
            return low - ShoeHigh;
        }

        // A support: a round column under each girder, flared at its foot, a strut across their tops and steel crosses between them down
        // to their flares (as many as square panels need).
        void Support(int end)
        {
            var s = ends[end];
            var top = (frame?.Low(s) ?? bridge.Point(network, s).Height) + Seat(end);
            var feet = new List<(double3 Top, double Ground)>();
            foreach (var l in lines)
            {
                var p = At(s, l, 0.0);
                var ground = groundAt(p.X, p.Z);
                if (double.IsNaN(ground) || ground > top)
                    continue;
                var foot = ground - Footing;
                // (Up to its own girder's shoes, where one side's deck is higher than the other's.)
                var under = frame is null ? top : p.Y + Seat(end);
                Round(b, (p.X, p.Z), FlareRadius, SupportRadius, foot, Math.Min(ground + FlareHigh, under), pierStone);
                if (ground + FlareHigh < under)
                    Round(b, (p.X, p.Z), SupportRadius, SupportRadius, ground + FlareHigh, under, pierStone);
                feet.Add((new double3(p.X, top, p.Z), ground));
            }

            var way = Along(s);
            for (var k = 0; k + 1 < feet.Count; k++)
            {
                var (a, c) = (feet[k].Top, feet[k + 1].Top);
                var strut = top - SupportStrut * 0.5;
                b.Beam(new double3(a.X, strut, a.Z), new double3(c.X, strut, c.Z), way, SupportStrut * 0.5, SupportStrut * 0.5, steel);
                var low = Math.Max(feet[k].Ground, feet[k + 1].Ground) + FlareHigh;
                var high = top - SupportStrut;
                var wide = Math.Sqrt((c.X - a.X) * (c.X - a.X) + (c.Z - a.Z) * (c.Z - a.Z));
                if (high - low < 1.5)
                    continue;
                var panels = Math.Max(1, (int)Math.Round((high - low) / wide));
                for (var p = 0; p < panels; p++)
                {
                    var (y0, y1) = (high - (high - low) * p / panels, high - (high - low) * (p + 1) / panels);
                    b.Beam(new double3(a.X, y0, a.Z), new double3(c.X, y1, c.Z), way, BraceHalf, BraceThick, steel);
                    b.Beam(new double3(c.X, y0, c.Z), new double3(a.X, y1, a.Z), way, BraceHalf, BraceThick, steel);
                    b.Beam(new double3(a.X, y1, a.Z), new double3(c.X, y1, c.Z), way, BraceHalf, BraceHalf, steel);
                }
            }
        }

        for (var end = 1; end + 1 < ends.Count; end++)
            if (!group.Clear.Any(c => ends[end] > c.From && ends[end] < c.To))
                Support(end);

        // (A deck laid by outline has its walls: only a seat before each.)
        if (frame is not null)
        {
            foreach (var (end, s) in (ReadOnlySpan<(int, double)>)[(0, from + ShoeIn), (ends.Count - 1, to - ShoeIn)])
                BridgeMeshes.Seat(b, frame, s, end == 0 ? -1.0 : 1.0, PlateFlangeHalf, (ShoeIn + ShoeAlong) * 0.6, PlateEndIn + ShoeIn - 0.1, frame.Low(s) + Seat(end), groundAt, concrete);
            return;
        }

        // The abutments, at each end (none where the track runs on over the gap, past a node, on another bridge: a support there): a seat
        // under the shoes, a back wall over it to the formation, and a wing wall each side back into the embankment.
        var (wallLeft, wallRight) = (lines.Max() + PlateFlangeHalf + 0.5, lines.Min() - PlateFlangeHalf - 0.5);
        foreach (var (end, out_) in (ReadOnlySpan<(int, double)>)[(0, -1.0), (ends.Count - 1, 1.0)])
        {
            var s = ends[end];
            if (network.RunsOn(bridge with { From = from, To = to }, out_ > 0.0) is (true, var pierHere))
            {
                if (pierHere && !group.Clear.Any(c => s > c.From && s < c.To))
                    Support(end);
                continue;
            }

            var (at, way, height) = bridge.Point(network, s);
            var outward = (X: way.X * out_, Z: way.Z * out_);
            var side = JunctionGeometry.LeftOf(way);
            (double X, double Z) Place(double ahead, double w) => (at.X + outward.X * ahead + side.X * w, at.Z + outward.Z * ahead + side.Z * w);
            var seat = height + Seat(end);
            var foot = Math.Min(groundAt(at.X, at.Z), seat) - Footing;
            var (wl, wr) = (lateral(s, wallLeft), lateral(s, wallRight));
            var middle = (wl + wr) * 0.5;
            var halfWide = (wl - wr) * 0.5;
            b.Box(Place(-(ShoeIn + ShoeAlong + 0.2) * 0.5, middle), way, (ShoeIn + ShoeAlong + 0.2) * 0.5, halfWide, foot, seat, concrete);
            b.Box(Place(EndWall * 0.5, middle), way, EndWall * 0.5, halfWide, foot, height, concrete);
            foreach (var (l, thick) in (ReadOnlySpan<(double, double)>)[(wallLeft, -WingThick * 0.5), (wallRight, WingThick * 0.5)])
            {
                var (middleOf, along) = WingOn(At(s, l, 0.0), At(s - out_, l, 0.0), side, thick);
                b.Box(middleOf, along, WingLength * 0.5, WingThick * 0.5, foot, height + ParapetHigh * 0.5, concrete);
            }
        }
    }

    /// A round post standing upright, tapering from one radius at its bottom to another at its top (sixteen-sided), textured round it and
    /// up it, in metres.
    private static void Round(MeshBuilder b, (double X, double Z) foot, double bottomRadius, double topRadius, double bottom, double top, float2 material)
    {
        const int Sides = 16;
        var slope = (bottomRadius - topRadius) / Math.Max(top - bottom, 1e-6);
        for (var k = 0; k < Sides; k++)
        {
            var (a0, a1) = (Math.PI * 2.0 * k / Sides, Math.PI * 2.0 * (k + 1) / Sides);
            double3 P(double a, double r, double y) => new(foot.X + Math.Cos(a) * r, y, foot.Z + Math.Sin(a) * r);
            var am = (a0 + a1) * 0.5;
            var out_ = new double3(Math.Cos(am), slope, Math.Sin(am));
            var (u0, u1) = ((float)(bottomRadius * (a0)), (float)(bottomRadius * (a1)));
            b.Quad(P(a0, bottomRadius, bottom), P(a1, bottomRadius, bottom), P(a1, topRadius, top), P(a0, topRadius, top), out_,
                new float2(u0, (float)bottom), new float2(u1, (float)bottom), new float2(u1, (float)top), new float2(u0, (float)top), material);
        }

        for (var k = 1; k + 1 < Sides; k++)
        {
            double3 T(int i) => new(foot.X + Math.Cos(Math.PI * 2.0 * i / Sides) * topRadius, top, foot.Z + Math.Sin(Math.PI * 2.0 * i / Sides) * topRadius);
            b.Triangle(T(0), T(k), T(k + 1), MeshBuilder.Up, new float2(0f, 0f), new float2(1f, 0f), new float2(1f, 1f), material);
        }
    }
}
