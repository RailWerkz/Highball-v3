namespace Highball.World;

/// The level pads of gravel signal masts and signal bridges' towers stand on (Plans/SignalPads.md): their blocks are at their track's
/// height, but at its formation's edge or past it, over its side. Each a Trackbed.Pad, under its blocks and PadPast round them, run in to its track's
/// formation; the trackbed's shaped to it with the track's own (RouteWorld.UpdateTrackbed). None for a dwarf (in the ballast) or a signal
/// on a bridge, or by track a bridge carries or in a tunnel.
public sealed partial class TrackNetwork
{
    /// How far past its blocks a pad's level (metres: more than the ground's samples are apart corner to corner, so the ground's level all under them).
    private const double PadPast = 1.5;

    /// How far from its middle a pad's track is looked for (metres: a mast's furthest out, MostOut, and a little); how far the pad's run in to its
    /// formation at most; and how far apart in height the two can be for that.
    private const double PadTrack = 20.0, PadJoin = 4.0, PadStep = 0.5;

    /// A mast's footing (Tools/Models/blender/masts.py), half as wide; how far behind it its ladder's foot is at most and half its width
    /// (Tools/Models/signal_masts.py).
    private const double FootingHalf = 0.3, LadderBehind = 1.43;

    /// The tiles where signals or signal bridges have come, gone or changed (not those read in or let go): the ground round them's to be shaped again.
    public ChangedTiles PadsChanged { get; } = new();

    private void PadChanged(Tile tile)
    {
        if (_streaming == 0)
            PadsChanged.Touch(tile);
    }

    /// The pads that reach a tile: those of the masts and bridges filed in it and the tiles round it (all read: SegmentsNear). groundAt: as BridgedOf's.
    public List<Trackbed.Pad> PadsNear(Tile tile, Func<double, double, double> groundAt)
    {
        var pads = new List<Trackbed.Pad>();
        void Add((double X, double Z) foot, double y, (double X, double Z) way, double x0, double x1, double z0, double z1)
        {
            var pad = new Trackbed.Pad(foot, y, way, x0 - PadPast, x1 + PadPast, z0 - PadPast, z1 + PadPast);
            if (!Trackbed.Near(pad, tile))
                return;
            var middle = pad.Middle;
            if (SegmentsNear(middle, PadTrack).MinBy(s => s.Part.DistanceTo(middle)) is { } by)
            {
                var t = by.Part.NearestShare(middle);
                if (Array.Exists(BridgedOf(by, groundAt) ?? [], b => t >= b.From && t <= b.To) || Array.Exists(TunnelsOf(by) ?? [], b => t >= b.From && t <= b.To))
                    return;
                if (Math.Abs(ProfileOf(by).HeightAt(t) - y) <= PadStep)
                    pad = pad.JoinedTo(by.Part.At(t), PadJoin);
            }

            pads.Add(pad);
        }

        var round = new List<Tile>();
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
                round.Add(new Tile(tile.I + di, tile.J + dj));
        foreach (var near in round)
            if (_tileSignals.TryGetValue(near, out var filed))
                foreach (var signal in filed.Values.Where(s => s.Heads.Length > 0 && !s.Dwarf).OrderBy(s => s.Id))
                    if (MastOf(signal) is { OnBridge: false } mast)
                        // (Its heads face against the way it governs, its ladder behind them.)
                        Add(mast.At, mast.Y, mast.Way, -FootingHalf, FootingHalf, -FootingHalf, LadderBehind);
        foreach (var bridge in BridgePlacements(round).OrderBy(b => b.Id))
            foreach (var (origin, side) in SignalMeshes.Towers(bridge))
                Add(origin, bridge.Y, WayOf(bridge.Heading), side > 0 ? SignalMeshes.TowerFrom : -SignalMeshes.TowerTo,
                    side > 0 ? SignalMeshes.TowerTo : -SignalMeshes.TowerFrom, SignalMeshes.TowerBack, SignalMeshes.TowerAhead);
        return pads;
    }
}
