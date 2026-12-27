namespace Highball.World;

/// Segments to be made one: the segments, in order from one end of them to the other; the nodes at the ends, which stay, and between,
/// which go; the parts laid in their place (one, or two meeting smoothly), which joints between those are inner, and how far at most
/// the rails move (metres). Why they can't be (null where they can): then there's only what's known of the rest.
public sealed record SimplifyPlan(List<TrackSegment> Segments, TrackNode? A, TrackNode? B, List<TrackNode> Between, List<TrackPart> Parts, bool[] Inner, double Moved, string? Why);

/// Simplify: pieces of track one after another made one. Their ends stay where they are and keep the way the track goes there, so
/// nothing beyond them moves; the rails between are laid again as the simplest thing that keeps within MostMoved of where they were.
public sealed partial class TrackNetwork
{
    /// The furthest Simplify moves a rail, metres.
    public const double MostMoved = 0.5;

    /// What making segments one comes to (its Why, where it can't be done).
    public SimplifyPlan PlanSimplify(IReadOnlyCollection<TrackSegment> picked)
    {
        static SimplifyPlan No(string why, List<TrackPart>? parts = null, double moved = 0.0) => new([], null, null, [], parts ?? [], [], moved, why);

        // (In order, from one end: every node of theirs has one of them on it, an end, or two.)
        var at = new Dictionary<TrackNode, List<TrackSegment>>();
        foreach (var segment in picked)
            foreach (var node in (ReadOnlySpan<TrackNode>)[segment.From, segment.To])
                (at.TryGetValue(node, out var on) ? on : at[node] = []).Add(segment);
        var ends = at.Where(n => n.Value.Count == 1).Select(n => n.Key).ToList();
        if (at.Any(n => n.Value.Count > 2) || ends.Count != 2)
            return No("Not one after another");
        var (chain, between, parts) = (new List<TrackSegment>(), new List<TrackNode>(), new List<TrackPart>());
        var (a, here) = (ends[0], ends[0]);
        while (at[here].Find(s => !chain.Contains(s)) is { } next)
        {
            chain.Add(next);
            parts.Add(next.From == here ? next.Part : next.Part.Reversed());
            here = Other(next, here);
            if (at[here].Count == 2)
                between.Add(here);
        }

        if (chain.Count != picked.Count)
            return No("Not one after another");
        if (a.Made || here.Made)
            return No("Runs on past what's loaded");
        foreach (var node in between)
        {
            if (node.Segments.Count > 2 || JunctionAt(node) is not null)
                return No("A switch is in the way");
            if (node.CircuitJoint)
                return No("A circuit joint is in the way");
            if (node.Held)
                return No("A node's height is set by hand");
        }

        foreach (var segment in chain)
            if (segment.Building != 0)
                return No("A building's own track is in the way");
            else if (IsLeg(segment))
                return No("A junction's track is in the way");
            else if (_dependents.ContainsKey(segment.Id))
                return No("A diamond is in the way");
        for (var k = 1; k < chain.Count; k++)
        {
            var (s, t) = (chain[0], chain[k]);
            if (s.TrackType != t.TrackType)
                return No("Track types differ");
            if (s.SpeedLimit != t.SpeedLimit)
                return No("Speed limits differ");
            if (s.Name != t.Name)
                return No("Names differ");
            if (s.RuleSet != t.RuleSet)
                return No("Signal rules differ");
            if (s.Cant != t.Cant || s.Rail != t.Rail || s.Ties != t.Ties)
                return No("Cant, rail or ties differ");
            if (s.Paved != t.Paved)
                return No("Paving differs");
        }

        // (The way into each end's that of the track beyond it, where that carries on in line: made one over and over, it never drifts.)
        static (double X, double Z) Way(TrackNode node, TrackSegment own)
        {
            var (x, z) = Leaving(own, node);
            var (best, most) = ((X: x, Z: z), 0.9998);
            foreach (var beyond in node.Segments)
                if (beyond != own && Leaving(beyond, node) is var (bx, bz) && -(bx * x + bz * z) is var along && along > most)
                    (best, most) = ((-bx, -bz), along);
            return best;
        }

        var (wayA, wayB) = (Way(a, chain[0]), Way(here, chain[^1]));
        if (TrackGeometry.Simplified(parts, (a.X, a.Z), wayA, (here.X, here.Z), (-wayB.X, -wayB.Z), IsFreeEnd(a), IsFreeEnd(here), MostMoved) is not var (laid, inner, moved))
            return No("Would need too tight a curve");
        return moved > MostMoved ? No($"Would move the rails {RailWerkz.Core.Settings.Units.Length(moved)}", laid, moved) : new SimplifyPlan(chain, a, here, between, laid, inner, moved, null);
    }

    /// The segments made one, as part of the change being made.
    public void Simplify(SimplifyPlan plan, Func<double, double, double> heightAt)
    {
        if (plan is not { Why: null, A: { } a, B: { } b })
            return;
        var first = plan.Segments[0];
        TakeUp(plan.Segments, plan.Between);
        foreach (var segment in LayChain(heightAt, plan.Parts, a, b, first.TrackType, plan.Inner, first.SpeedLimit, first.Name, first.RuleSet))
        {
            SetRide(segment, new SegmentRide(first.Cant, first.Rail, first.Ties, first.Look));
            SetPaved(segment, first.Paved);
        }
    }
}
