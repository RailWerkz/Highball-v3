namespace Highball.Editor.Tools;

/// Track being laid piece by piece, shared by Straight and Curve so either carries on from where the other got to: where the next
/// piece starts, the track end it joins there, and which way the track runs out of it (radians on the plane: 0 north, clockwise;
/// null: any way, at a free start).
public sealed class Laying
{
    public static readonly Laying Current = new();

    public RoutePoint? Start { get; private set; }
    public TrackEnd? From { get; private set; }
    public double? Heading { get; private set; }

    public void Clear() => (Start, From, Heading) = (null, null, null);

    /// The first click: on a track's loose end it carries on from that track; anywhere else it starts free.
    public void Begin(RoutePoint at, TrackEnd? end) =>
        (Start, From, Heading) = end is { } e ? (e.At, (TrackEnd?)e, (double?)e.Heading) : (at, (TrackEnd?)null, (double?)null);

    /// A piece laid: the next one carries on from its last point, the way it runs out there.
    public void Carry(Way way, IReadOnlyList<RoutePoint> points)
    {
        var (end, before) = (points[^1], points[^2]);
        var heading = Math.Atan2(end.East - before.East, end.North - before.North);
        (Start, From, Heading) = (end, new TrackEnd(way.Nodes[^1], way.Id, end, heading), heading);
    }

    /// Lets go if the track it carries on from is gone (undone).
    public void Forget(RouteState route)
    {
        if (From is { } end && route.RailNodeAt(end.Node) is null)
            Clear();
    }

    /// Stops when a laying tool's picked up or put down; carries on between Straight and Curve.
    public static bool Lays(EditorTool tool) => tool is StraightTool or CurveTool;
}
