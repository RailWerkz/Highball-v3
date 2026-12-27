namespace Highball.World;

/// A run from a node: its segments in order away from it (through nodes that were made, not placed) to the node at its far end, the
/// way it leaves the node, the way it leaves its far end (back towards the node), and whether it's all straight.
public sealed record TrackRun(List<TrackSegment> Segments, TrackNode End, (double X, double Z) AtNode, (double X, double Z) AtEnd, bool Straight);

/// How the track runs between placed nodes: a run is what's between one placed node and the next (the tile-edge nodes and joints
/// along it are only made, so they're walked through), which is what's selected, deleted and moved as one.
public sealed partial class TrackNetwork
{
    /// The way a segment leaves a node it's on (a unit vector).
    public static (double X, double Z) Leaving(TrackSegment segment, TrackNode node) =>
        (segment.From == node ? segment.Part.StartDirection() : segment.Part.Reversed().StartDirection()) ?? (1.0, 0.0);

    /// The other segment at a node with two.
    public static TrackSegment Beyond(TrackNode node, TrackSegment segment) => node.Segments[0] == segment ? node.Segments[1] : node.Segments[0];

    /// Whether a run walks on through a node: a made one with two segments.
    private static bool WalkedThrough(TrackNode node) => node.Made && node.Segments.Count == 2;

    /// Where a free end is, and the way leading out of the track there.
    public static ((double X, double Z) At, (double X, double Z) Out) EndOf(TrackNode node)
    {
        var (x, z) = Leaving(node.Segments[0], node);
        return ((node.X, node.Z), (-x, -z));
    }

    /// The way the track goes at a node: out of it at a free end, else along its first segment away from the node.
    public static (double X, double Z) Forward(TrackNode node) => IsFreeEnd(node) ? EndOf(node).Out : Leaving(node.Segments[0], node);

    /// The segments of a run, from one along it both ways, in order, and its two ends.
    public static (List<TrackSegment> Segments, TrackNode A, TrackNode B) RunOf(TrackSegment segment)
    {
        var seen = new HashSet<TrackSegment> { segment };
        List<TrackSegment> Walk(ref TrackNode node, TrackSegment from)
        {
            var walked = new List<TrackSegment>();
            while (WalkedThrough(node))
            {
                var next = Beyond(node, from);
                if (!seen.Add(next))
                    break;
                walked.Add(next);
                (node, from) = (Other(next, node), next);
            }

            return walked;
        }

        var (a, b) = (segment.From, segment.To);
        var before = Walk(ref a, segment);
        var after = Walk(ref b, segment);
        before.Reverse();
        before.Add(segment);
        before.AddRange(after);
        return (before, a, b);
    }

    /// The track on from a place a share t of the way along a segment, one way along it (forward: towards its To), segment by segment,
    /// each with its part the way it's walked (the first from the place): through every node where a segment carries straight on (a
    /// junction's straight on), until none does.
    public static IEnumerable<(TrackSegment Segment, TrackPart Part)> Walk(TrackSegment segment, double t, bool forward)
    {
        var part = forward ? segment.Part.Between(t, 1.0) : segment.Part.Between(0.0, t).Reversed();
        yield return (segment, part);
        var (node, current) = (forward ? segment.To : segment.From, segment);
        var seen = new HashSet<TrackSegment> { segment };
        while (part.EndDirection() is { } way)
        {
            TrackSegment? next = null;
            var best = 0.9999;
            foreach (var s in node.Segments)
            {
                var (x, z) = Leaving(s, node);
                if (s != current && x * way.X + z * way.Z is var along && along > best)
                    (next, best) = (s, along);
            }

            if (next is null || !seen.Add(next))
                yield break;
            part = next.From == node ? next.Part : next.Part.Reversed();
            yield return (next, part);
            (node, current) = (Other(next, node), next);
        }
    }

    /// The path on from a place (Walk) as parts in order, as far as it goes or so far.
    public static List<TrackPart> Ahead(TrackSegment segment, double t, bool forward, double reach)
    {
        var (parts, length) = (new List<TrackPart>(), 0.0);
        foreach (var (_, part) in Walk(segment, t, forward))
        {
            parts.Add(part);
            length += part.Length;
            if (length >= reach)
                break;
        }

        return parts;
    }

    /// The place so far on from a place along the path (Walk), and the segment it's on; null if the track ends first.
    public static (TrackSegment Segment, (double X, double Z) At)? Along(TrackSegment segment, double t, bool forward, double distance)
    {
        foreach (var (s, part) in Walk(segment, t, forward))
        {
            if (distance <= part.Length)
                return (s, part.At(distance / Math.Max(part.Length, 1e-9)));
            distance -= part.Length;
        }

        return null;
    }

    /// The runs from a node. (A run back round to the node itself is left out: it can't follow it when it moves.)
    public static List<TrackRun> Runs(TrackNode node)
    {
        var runs = new List<TrackRun>();
        foreach (var first in node.Segments)
        {
            var (segments, parts) = (new List<TrackSegment>(), new List<TrackPart>());
            var (at, segment) = (node, first);
            while (true)
            {
                segments.Add(segment);
                parts.Add(segment.From == at ? segment.Part : segment.Part.Reversed());
                at = Other(segment, at);
                if (!WalkedThrough(at) || at == node)
                    break;
                segment = Beyond(at, segment);
            }

            if (at == node)
                continue;
            // (The way to leave the far end: on in line with the track beyond it, where there's one track beyond, so a joint that's
            // kinked is put back in line; else the way the run leaves it.)
            var atEnd = parts[^1].Reversed().StartDirection() ?? (1.0, 0.0);
            if (at.Segments.Count == 2)
            {
                var (x, z) = Leaving(Beyond(at, segments[^1]), at);
                atEnd = (-x, -z);
            }

            runs.Add(new TrackRun(segments, at, parts[0].StartDirection() ?? (1.0, 0.0), atEnd, parts.All(p => p.IsStraight)));
        }

        return runs;
    }

    /// The runs from a node with it moved to a place, each as parts from there to its far end (and which joints between them are
    /// inner). Every far end keeps the way it leaves (so what's beyond it stays in line). With track on more than one side, the node
    /// keeps the way the track goes through it too: each side's two arcs meeting smoothly (a biarc), so no joint kinks; a straight
    /// moved along itself stays straight. At a free end (one side), the run bends round to it from its far end, in line there (a
    /// straight moved along itself staying straight); a straight with nothing beyond its far end either just pivots.
    public static List<(TrackRun Run, List<TrackPart> Parts, bool[] Inner)> Reshaped(List<TrackRun> runs, (double X, double Z) at)
    {
        var reshaped = new List<(TrackRun, List<TrackPart>, bool[])>();
        foreach (var run in runs)
        {
            var end = (run.End.X, run.End.Z);
            if (runs.Count < 2)
            {
                var pivots = run.Straight && run.End.Segments.Count == 1;
                reshaped.Add((run, [pivots ? TrackPart.Straight(at, end) : TrackGeometry.ArcTo(end, run.AtEnd, at).Reversed()], [false]));
                continue;
            }

            // (Both halves straight: they're in line, so one straight, with no joint.)
            var arcs = TrackGeometry.Biarc(end, run.AtEnd, at, (-run.AtNode.X, -run.AtNode.Z), flatten: false);
            if (arcs.Count == 1 || (!arcs[0].Curve && !arcs[1].Curve))
                reshaped.Add((run, [TrackPart.Straight(at, end)], [false]));
            else
                reshaped.Add((run, [arcs[1].Reversed(), arcs[0].Reversed()], [true, false]));
        }

        return reshaped;
    }

    /// Segments taken away (part of the change being made), the made nodes between them, and any of the nodes given left with no
    /// track. Never a building's own track: it goes with its building.
    public void TakeUp(IEnumerable<TrackSegment> segments, IEnumerable<TrackNode>? ends = null)
    {
        foreach (var segment in segments.Where(s => s.Building == 0).ToList())
        {
            RemoveSegment(segment);
            foreach (var end in (ReadOnlySpan<TrackNode>)[segment.From, segment.To])
                if (end.Made && end.Segments.Count == 0 && _nodes.ContainsKey(end.Id))
                    RemoveNode(end);
        }

        foreach (var end in ends ?? [])
            if (end.Segments.Count == 0 && _nodes.ContainsKey(end.Id))
                RemoveNode(end);
    }
}
