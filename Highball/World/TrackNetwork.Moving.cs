namespace Highball.World;

/// Track at bridges that move (MovingModels): a drawbridge's own is a building's (TrackNetwork.Buildings), its model's rails drawn, not
/// the track's; a turntable's is closed at both ends, and the tracks round it end on its rim, pointing at its middle, joined to its
/// bridge only while it's lined up with them (Sim.MovingBridges).
public sealed partial class TrackNetwork
{
    /// How far off a turntable's rim a track's end can be, across the ground and up or down (metres), and how far off pointing at its
    /// middle (degrees), to be one of its tracks'.
    private const double RimNear = 0.15, RimLevel = 0.3, RimAim = 0.5;

    /// The least two tracks' ends on a rim can be apart (5 ft 9 in: a rail's head clear of the next track's).
    public const double RimApart = 1.7526;

    /// The model of a building's own track that moves, and the building; none for any other track.
    public (RouteObject Placed, MovingModel Model)? MovingOf(TrackSegment segment) =>
        segment.Building != 0 && Objects.TryGetValue(segment.Building, out var placed) && MovingModels.Of(placed) is { } model ? (placed, model) : null;

    /// A track's end on a turntable's rim: its node, its segment, and its bearing from the turntable's middle.
    public readonly record struct RimEnd(TrackNode Node, TrackSegment Segment, double Bearing);

    /// The tracks on a turntable's rim (those read in), clockwise from north.
    public List<RimEnd> RimEnds(RouteObject table)
    {
        var found = new List<RimEnd>();
        if (MovingModels.Of(table) is not { Rim: { } rim })
            return found;
        foreach (var segment in SegmentsNear((table.X, table.Z), rim + 1.0))
            foreach (var node in (ReadOnlySpan<TrackNode>)[segment.From, segment.To])
                if (segment.Building != table.Id && OnRim(node, table, rim) is { } bearing)
                    found.Add(new RimEnd(node, segment, bearing));
        return [.. found.OrderBy(e => e.Bearing)];
    }

    /// The turntable whose rim a track's end is on, if it's one's.
    public RouteObject? TableAt(TrackNode node)
    {
        foreach (var o in ObjectsAround(Tiles.Under((node.X, node.Z))))
            if (MovingModels.Of(o) is { Rim: { } rim } && OnRim(node, o, rim) is not null)
                return o;
        return null;
    }

    /// The bearing from a turntable's middle of a track's end on its rim, if it's there, level with it and pointing at its middle.
    private static double? OnRim(TrackNode node, RouteObject table, double rim)
    {
        var (dx, dz) = (node.X - table.X, node.Z - table.Z);
        var off = Math.Sqrt(dx * dx + dz * dz);
        if (Math.Abs(off - rim) > RimNear || !IsFreeEnd(node) || node.Closed || Math.Abs(node.Y - table.Y) > RimLevel)
            return null;
        var (x, z) = EndOf(node).Out;
        return -(x * dx + z * dz) / off < Math.Cos(RimAim * Math.PI / 180.0) ? null : BearingOf((dx, dz));
    }

    /// Where on a turntable's rim track laid from near a place would start: the place there, its height, and the way out from the middle;
    /// none where there's no rim within reach (metres), or another track's too near.
    public ((double X, double Z) At, double Y, (double X, double Z) Out)? RimAt((double X, double Z) p, double reach)
    {
        foreach (var o in ObjectsAround(Tiles.Under(p)))
        {
            if (MovingModels.Of(o) is not { Rim: { } rim })
                continue;
            var (dx, dz) = (p.X - o.X, p.Z - o.Z);
            var off = Math.Sqrt(dx * dx + dz * dz);
            if (off < 1.0 || Math.Abs(off - rim) > reach)
                continue;
            var (x, z) = (dx / off, dz / off);
            var at = (X: o.X + x * rim, Z: o.Z + z * rim);
            if (RimEnds(o).Exists(e => Squared(at, e.Node) < RimApart * RimApart))
                continue;
            return (at, o.Y, (x, z));
        }

        return null;
    }

    /// Where a turntable goes to have a track's free end on its rim: straight on from it, its bridge lined up with it (its first end that
    /// way, or its last, whichever is nearer the way given).
    public ((double X, double Z) At, double Y, double Heading) TableAtEnd(TrackNode end, double rim, double facing)
    {
        var ((x, z), way) = EndOf(end);
        var (bearing, set) = (BearingOf(way), WayOf(facing));
        return ((x + way.X * rim, z + way.Z * rim), NodeHeight(end), way.X * set.X + way.Z * set.Z >= 0.0 ? bearing : (bearing + 180.0) % 360.0);
    }
}
