namespace Highball.World;

/// Paved track (Plans/Track-Paved.md): a piece set in concrete or asphalt (TrackSegment.Paved), its rails level with the ground there or
/// the surface over it, no ties or ballast showing (PavedStrip). Trains run on it as on any: its rails stand as high over its height as
/// ever, so its height's that far under the ground (GradeWindowAt), and the track either side slopes down to it.
public sealed partial class TrackNetwork
{
    /// How far along the track from paved track it climbs back to its own height (metres): on shorter vertical curves (GradeSolver), and
    /// set in the ground as far as it's under it (Trackbed).
    public const double PavedReach = 150.0;

    /// The paved segments held (their ids).
    private readonly HashSet<int> _paved = [];

    /// Whether any track held is paved.
    public bool AnyPaved => _paved.Count > 0;

    /// Whether a switch, a crossover or a connection can go on a segment: not one with something else's shape, nor a paved one.
    public bool TakesSwitch(TrackSegment segment) => !IsFixed(segment) && segment.Paved == Paving.None;

    /// Whether a node's on paved track.
    private static bool OnPaved(TrackNode node) => node.Segments.Exists(s => s.Paved != Paving.None);

    /// What a segment's paved in set (or taken off), as part of the change being made. Never a junction's leg or a building's own.
    public void SetPaved(TrackSegment segment, Paving paved)
    {
        if (segment.Paved == paved || IsFixed(segment))
            return;
        if (_change is { } change)
            change.Pavings[segment] = (change.Pavings.TryGetValue(segment, out var known) ? known.Before : segment.Paved, paved);
        Pave(segment, paved);
        Bump();
    }

    private void Pave(TrackSegment segment, Paving paved)
    {
        segment.Paved = paved;
        if (paved != Paving.None && _segments.ContainsKey(segment.Id))
            _paved.Add(segment.Id);
        else
            _paved.Remove(segment.Id);
        Changed.Touch(segment.Tile);
    }

    /// What's beyond a paved segment's part's From and its To.
    public (PavedEnd From, PavedEnd To) BeyondOf(TrackSegment segment)
    {
        PavedEnd At(TrackNode node) => node.Segments.Exists(s => s != segment && s.Paved != Paving.None) ? PavedEnd.Paved
            : node.Segments.Count > 1 ? PavedEnd.Track : PavedEnd.None;
        var (first, last) = EndsOf(segment);
        return (At(first), At(last));
    }

    /// How far along the track paved track is from a segment's part's From and from its To, away from it (metres; none: further than
    /// PavedReach); null where it's from neither. As far as GradeSolver.NearPaved goes: a main line's only near what's paved along it.
    public (double From, double To)? NearPaved(TrackSegment segment)
    {
        if (_paved.Count == 0 || segment.Paved != Paving.None)
            return null;
        double Walk(TrackNode node, TrackSegment from, double gone)
        {
            var nearest = double.PositiveInfinity;
            foreach (var next in node.Segments)
            {
                if (next == from || from.TrackType == "Main" && (next.TrackType != "Main" || node.Segments.Count != 2))
                    continue;
                if (next.Paved != Paving.None)
                    return gone;
                var further = gone + next.Part.Length;
                if (further < PavedReach && next.Part.Length > 1e-3)
                    nearest = Math.Min(nearest, Walk(Other(next, node), next, further));
            }

            return nearest;
        }

        var (first, last) = EndsOf(segment);
        var near = (From: Walk(first, segment, 0.0), To: Walk(last, segment, 0.0));
        return double.IsInfinity(near.From) && double.IsInfinity(near.To) ? null : near;
    }

    /// How far either way along a paved piece the ground's taken for its height at a place (metres): its slope over that, not its bumps.
    private const double PavedEvenly = 30.0;

    /// The heights a paved segment's to lie at, at its stations: its rails level with the surface over it (surfaceAt), or with the ground
    /// (fine: the ground along it, GradeWindow.FineEach to a station), evened out along it.
    private static double[] PavedHeights(TrackPart part, int n, double[] fine, Func<double, double, double?>? surfaceAt)
    {
        var heights = new double[n + 1];
        var step = part.Length / (fine.Length - 1);
        double?[] surface = [.. Enumerable.Range(0, fine.Length).Select(k => part.At((double)k / (fine.Length - 1)) is var p ? surfaceAt?.Invoke(p.X, p.Z) : null)];
        var reach = Math.Max(2, (int)Math.Round(PavedEvenly / Math.Max(step, 1e-6)));
        for (var k = 0; k <= n; k++)
        {
            var at = k * GradeWindow.FineEach;
            if (surface[at] is { } over)
            {
                heights[k] = over + PavedStrip.Under - Crossings.RailTop;
                continue;
            }

            // (The straight line nearest the ground round it, read there.)
            var (sum, x, y, xx, xy) = (0.0, 0.0, 0.0, 0.0, 0.0);
            for (var j = Math.Max(0, at - reach); j <= Math.Min(fine.Length - 1, at + reach); j++)
            {
                var h = surface[j] ?? fine[j];
                if (double.IsNaN(h))
                    continue;
                var d = (j - at) * step;
                (sum, x, y, xx, xy) = (sum + 1.0, x + d, y + h, xx + d * d, xy + d * h);
            }

            var spread = sum * xx - x * x;
            heights[k] = sum == 0.0 ? double.NaN : (spread > 1e-6 ? (y * xx - x * xy) / spread : y / sum) - Crossings.RailTop;
        }

        return heights;
    }
}
