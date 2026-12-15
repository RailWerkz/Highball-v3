namespace Highball.World;

/// A road bridge (RouteWorld.RoadDecksIn), built as the girder bridge is with a road deck in place of the ballast's: under the road
/// (RoadMeshes draws its surface over it) a concrete deck slab as wide as the road with a curb and a parapet each side, on precast
/// concrete I-girders RoadGirdersApart at most apart across it; piers of a cap beam on columns; and an abutment wall at each end.
public sealed partial class BridgeMeshes
{
    /// Its parts' sizes (metres): how far under the road's surface its deck's top is; its curbs' width and height over the road; its
    /// parapets' thickness; how far apart its girders are at most; how far along the road its girders' pieces run.
    private const double RoadDeckUnder = 0.1, CurbWide = 0.5, CurbHigh = 0.2, RoadParapet = 0.25, RoadGirdersApart = 2.5;

    /// A precast girder's section, an AASHTO Type IV's (metres; as deep as the girder bridge's, GirderDepth): its top flange's half width
    /// and depth, its web's half width, its bottom flange's half width and depth, and the taper up from it to the web, its half width
    /// and depth.
    private const double PrecastTopHalf = 0.254, PrecastTop = 0.2, PrecastWebHalf = 0.1015, PrecastFootHalf = 0.33, PrecastFoot = 0.2,
        PrecastTaperHalf = 0.2, PrecastTaper = 0.15;
    private const int GirderStride = 4;

    private static void RoadDeck(MeshBuilder b, RoadDeck road, Func<double, double, double> groundAt, float2 deck, float2 pier)
    {
        var points = road.Points;
        var count = points.Count;
        var (curb, outer) = (road.Half + CurbWide, road.Half + CurbWide + RoadParapet);

        // (Each place's way along the road, and its left.)
        (double X, double Z) WayAt(int k)
        {
            var (a, c) = (points[Math.Max(k - 1, 0)], points[Math.Min(k + 1, count - 1)]);
            var (dx, dz) = (c.X - a.X, c.Z - a.Z);
            var length = Math.Max(Math.Sqrt(dx * dx + dz * dz), 1e-9);
            return (dx / length, dz / length);
        }

        double3 Off(int k, double l, double dy)
        {
            var left = JunctionGeometry.LeftOf(WayAt(k));
            var p = points[k];
            return new double3(p.X + left.X * l, p.Y + dy, p.Z + left.Z * l);
        }

        var (top, bottom) = (-RoadDeckUnder, -RoadDeckUnder - DeckDepth);
        var along = 0.0;
        for (var k = 0; k + 1 < count; k++)
        {
            var step = Math.Sqrt((points[k + 1].X - points[k].X) * (points[k + 1].X - points[k].X) + (points[k + 1].Z - points[k].Z) * (points[k + 1].Z - points[k].Z));
            var (s0, s1) = ((float)along, (float)(along + step));
            along += step;
            void Face(double l0, double y0, double l1, double y1, double3 hint, float2 material) =>
                b.Quad(Off(k, l0, y0), Off(k + 1, l0, y0), Off(k + 1, l1, y1), Off(k, l1, y1), hint,
                    new float2(s0, 0f), new float2(s1, 0f), new float2(s1, (float)Math.Abs(l1 - l0 + y1 - y0)), new float2(s0, (float)Math.Abs(l1 - l0 + y1 - y0)), material);
            var left = JunctionGeometry.LeftOf(WayAt(k));
            var (toLeft, toRight) = (new double3(left.X, 0.0, left.Z), new double3(-left.X, 0.0, -left.Z));
            var down = new double3(0.0, -1.0, 0.0);
            // (The slab's underside and edges.)
            Face(-outer, bottom, outer, bottom, down, deck);
            Face(outer, bottom, outer, top, toLeft, deck);
            Face(-outer, bottom, -outer, top, toRight, deck);
            foreach (var side in (ReadOnlySpan<double>)[-1.0, 1.0])
            {
                var (outward, inward) = side > 0 ? (toLeft, toRight) : (toRight, toLeft);
                // (The curb: its face to the road, its top.)
                Face(side * road.Half, top, side * road.Half, CurbHigh, inward, deck);
                Face(side * road.Half, CurbHigh, side * curb, CurbHigh, MeshBuilder.Up, deck);
                // (The parapet: its inner face, its top, its outer face down the slab's edge.)
                Face(side * curb, CurbHigh, side * curb, ParapetHigh, inward, deck);
                Face(side * curb, ParapetHigh, side * outer, ParapetHigh, MeshBuilder.Up, deck);
                Face(side * outer, top, side * outer, ParapetHigh, outward, deck);
            }
        }

        // (The girders under it, a few metres a piece: each a top flange, a web, a bottom flange and the taper up from it to the web.)
        var girders = Math.Max(2, (int)Math.Ceiling(2.0 * road.Half / RoadGirdersApart) + 1);
        for (var k = 0; k + 1 < count; k += GirderStride)
        {
            var next = Math.Min(k + GirderStride, count - 1);
            for (var g = 0; g < girders; g++)
            {
                var l = -road.Half + 2.0 * road.Half * g / (girders - 1);
                var (head, foot) = (bottom, bottom - GirderDepth);
                void Part(double y0, double y1, double halfWidth) =>
                    b.Beam(Off(k, l, (y0 + y1) * 0.5), Off(next, l, (y0 + y1) * 0.5), MeshBuilder.Up, halfWidth, (y1 - y0) * 0.5, deck);
                Part(head - PrecastTop, head, PrecastTopHalf);
                Part(foot + PrecastFoot, head - PrecastTop, PrecastWebHalf);
                Part(foot, foot + PrecastFoot, PrecastFootHalf);
                Part(foot + PrecastFoot, foot + PrecastFoot + PrecastTaper, PrecastTaperHalf);
            }
        }

        // (The piers: a cap beam across under the girders on columns down into the ground.)
        var girderFoot = bottom - GirderDepth - BearingHigh;
        foreach (var share in road.Piers)
        {
            var k = Math.Clamp((int)Math.Round(share * (count - 1)), 0, count - 1);
            var way = WayAt(k);
            var left = JunctionGeometry.LeftOf(way);
            var p = points[k];
            var capTop = p.Y + girderFoot;
            b.Box((p.X, p.Z), left, road.Half + CapPast, CapAlong, capTop - CapDepth, capTop, pier);
            var columns = Math.Max(2, (int)Math.Ceiling(2.0 * road.Half / ColumnsApart) + 1);
            for (var c = 0; c < columns; c++)
            {
                var l = -road.Half + 2.0 * road.Half * c / (columns - 1);
                var at = (p.X + left.X * l, p.Z + left.Z * l);
                var ground = groundAt(at.Item1, at.Item2);
                if (double.IsNaN(ground) || ground >= capTop - CapDepth)
                    continue;
                b.Box(at, way, ColumnRadius, ColumnRadius, ground - Footing, capTop - CapDepth, pier);
            }
        }

        // (An abutment wall at each end, across under the deck down into the ground.)
        foreach (var k in (ReadOnlySpan<int>)[0, count - 1])
        {
            var way = WayAt(k);
            var outward = k == 0 ? (-way.X, -way.Z) : way;
            var left = JunctionGeometry.LeftOf(way);
            var p = points[k];
            var middle = (p.X + outward.Item1 * EndWall * 0.5, p.Z + outward.Item2 * EndWall * 0.5);
            var ground = Math.Min(groundAt(middle.Item1 + left.X * outer, middle.Item2 + left.Z * outer), groundAt(middle.Item1 - left.X * outer, middle.Item2 - left.Z * outer));
            if (double.IsNaN(ground))
                ground = p.Y + girderFoot;
            b.Box(middle, way, EndWall * 0.5, outer, Math.Min(ground, p.Y + girderFoot) - Footing, p.Y + top, deck);
        }
    }
}
