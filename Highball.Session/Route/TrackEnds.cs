namespace Highball.Session.Route;

/// A loose end of track: a node at the end of a laid rail line that no other laid rail line goes through, where track can be carried on
/// from. Heading: the way the track runs out of it (radians on the plane: 0 north, clockwise), from its last stretch.
public readonly record struct TrackEnd(long Node, long Way, RoutePoint At, double Heading);

public static class TrackEnds
{
    /// Every loose end of laid track in the route.
    public static List<TrackEnd> Find(RouteState route)
    {
        // Track that's been laid (by hand, or along a guide): mapped track not laid yet is only a guide, nothing to carry on from.
        var rails = route.AllWays.Where(w => w.Rail && (w.Id < 0 || w.Tags.ContainsKey("highball:exact")) &&
                                             w.Nodes.Length >= 2 && w.Lat.Length == w.Nodes.Length && w.Lon.Length == w.Nodes.Length).ToList();
        var uses = new Dictionary<long, int>();
        foreach (var way in rails)
            foreach (var node in way.Nodes.Distinct())
                uses[node] = uses.GetValueOrDefault(node) + 1;

        var ends = new List<TrackEnd>();
        foreach (var way in rails)
        {
            var n = way.Nodes.Length;
            if (way.Nodes[0] == way.Nodes[n - 1])
                continue; // a loop
            Add(way, 0, 1);
            Add(way, n - 1, n - 2);
        }

        return ends;

        void Add(Way way, int end, int inner)
        {
            if (uses[way.Nodes[end]] != 1)
                return;
            var at = route.Projection.Forward(new GeoPoint(way.Lat[end], way.Lon[end]));
            var from = route.Projection.Forward(new GeoPoint(way.Lat[inner], way.Lon[inner]));
            ends.Add(new TrackEnd(way.Nodes[end], way.Id, at, Math.Atan2(at.East - from.East, at.North - from.North)));
        }
    }
}
