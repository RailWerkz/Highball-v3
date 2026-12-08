using Highball.World;

namespace Highball.Sim;

/// The track wrecks have torn up: for each segment a wreck's been over, the stretches of it (metres along it from its From) that are
/// gone, and which wreck tore them. Trains running onto a torn stretch come off (Train.Step); it stays torn till it's repaired (the wreck
/// window, or its wreck cleared by time). Only the segments wrecks have torn: nothing kept for the rest of the route. The host's (a joined
/// player's a copy of it, from its snapshots).
public sealed class TrackDamage
{
    private readonly Dictionary<int, List<(double Lo, double Hi, int Site)>> _torn = [];

    /// Whether a place on a segment (metres along it from its From) is torn up.
    public bool At(TrackSegment segment, double along)
    {
        if (_torn.Count == 0 || !_torn.TryGetValue(segment.Id, out var spans))
            return false;
        foreach (var (lo, hi, _) in spans)
            if (along >= lo && along <= hi)
                return true;
        return false;
    }

    /// A stretch of a segment torn up by a wreck (its site), joined to any it overlaps of the same wreck.
    public void Tear(TrackSegment segment, double from, double to, int site)
    {
        var (lo, hi) = (Math.Clamp(Math.Min(from, to), 0.0, segment.Part.Length), Math.Clamp(Math.Max(from, to), 0.0, segment.Part.Length));
        if (hi - lo < 1e-3)
            return;
        if (!_torn.TryGetValue(segment.Id, out var spans))
            _torn[segment.Id] = spans = [];
        for (var k = spans.Count - 1; k >= 0; k--)
            if (spans[k].Site == site && spans[k].Hi >= lo - 0.5 && spans[k].Lo <= hi + 0.5)
            {
                (lo, hi) = (Math.Min(lo, spans[k].Lo), Math.Max(hi, spans[k].Hi));
                spans.RemoveAt(k);
            }

        spans.Add((lo, hi, site));
    }

    /// Everything a wreck tore up, mended.
    public void Repair(int site)
    {
        foreach (var spans in _torn.Values)
            spans.RemoveAll(s => s.Site == site);
        foreach (var id in _torn.Where(kv => kv.Value.Count == 0).Select(kv => kv.Key).ToList())
            _torn.Remove(id);
    }

    /// The stretches a wreck's torn up: each its segment's id and metres along it from its From.
    public IEnumerable<(int Segment, double Lo, double Hi)> TornOf(int site)
    {
        foreach (var (id, spans) in _torn)
            foreach (var (lo, hi, s) in spans)
                if (s == site)
                    yield return (id, lo, hi);
    }

    /// How many torn stretches there are, and each: its segment's id, metres along it from its From, and the wreck that tore it.
    public int Count => _torn.Values.Sum(spans => spans.Count);

    public IEnumerable<(int Segment, double Lo, double Hi, int Site)> Spans
    {
        get
        {
            foreach (var (id, spans) in _torn)
                foreach (var (lo, hi, site) in spans)
                    yield return (id, lo, hi, site);
        }
    }

    /// Every torn stretch as the host has them (a joined player's copy: Protocol.ReadSnapshot), in place of these.
    public void Take(IReadOnlyList<(int Segment, double Lo, double Hi, int Site)> spans)
    {
        _torn.Clear();
        foreach (var (segment, lo, hi, site) in spans)
        {
            if (!_torn.TryGetValue(segment, out var list))
                _torn[segment] = list = [];
            list.Add((lo, hi, site));
        }
    }
}
