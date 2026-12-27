namespace Highball.World;

/// The margin TrackCache drops what's kept round a tile read in or let go by, for what keeps its own.
public static class TrackCache
{
    /// How far round the tiles one was worked out from a tile read in or let go drops it (tiles): track only runs on into the tiles
    /// beside its own (it's cut at their edges), and a junction or signal is filed in a tile beside its track's at most; one more kept
    /// over that.
    public const int Margin = 2;

    /// The tiles given, and those within Margin of them.
    public static Tile[] Round(IEnumerable<Tile> from)
    {
        var round = new HashSet<Tile>();
        foreach (var tile in from.Distinct())
            for (var dj = -Margin; dj <= Margin; dj++)
                for (var di = -Margin; di <= Margin; di++)
                    round.Add(new Tile(tile.I + di, tile.J + dj));
        return [.. round];
    }
}

/// What's worked out from the track, each kept with the tiles it was worked out from. A change to the track (an edit, undone, redone)
/// drops them all, as before; a tile only read in or let go as the camera and the trains move (TrackNetwork.StreamedTiles) drops only those
/// worked out from track within TrackCache.Margin tiles of it, so streaming never throws the whole of it away. Main thread.
public sealed class TrackCache<TKey, TValue> where TKey : notnull
{
    private readonly TrackNetwork _network;
    private readonly HashSet<Tile> _streamed;
    private readonly Dictionary<TKey, (TValue Value, Tile[] Tiles)> _entries = [];
    private readonly Dictionary<Tile, HashSet<TKey>> _byTile = [];
    private int _editedAt = int.MinValue;
    private long _also = long.MinValue;

    public TrackCache(TrackNetwork network)
    {
        _network = network;
        _streamed = network.StreamedTiles.Listen();
    }

    /// Taken before working one out, and given back with it (Set): one worked out while the track changed (read in more of it, say)
    /// isn't kept.
    public (int Edited, int Streamed) Stamp => (_network.EditVersion, _network.StreamVersion);

    /// One kept, if it is. Also: anything else they all hang on (a grading's version, say), all dropped when it's other than before.
    public bool TryGetValue(TKey key, out TValue value, long also = 0)
    {
        CatchUp(also);
        if (_entries.TryGetValue(key, out var entry))
        {
            value = entry.Value;
            return true;
        }

        value = default!;
        return false;
    }

    /// One kept, worked out from the track filed in some tiles (from the Stamp taken before).
    public void Set(TKey key, TValue value, IEnumerable<Tile> from, (int, int) stamp) => SetAll([key], value, from, stamp);

    /// The same kept for each of some keys (each segment of a circuit, say), worked out from the track filed in some tiles.
    public void SetAll(IEnumerable<TKey> keys, TValue value, IEnumerable<Tile> from, (int, int) stamp)
    {
        if (stamp != Stamp)
            return;
        var tiles = TrackCache.Round(from);
        foreach (var key in keys)
        {
            Remove(key);
            _entries[key] = (value, tiles);
            foreach (var tile in tiles)
            {
                if (!_byTile.TryGetValue(tile, out var keyed))
                    _byTile[tile] = keyed = [];
                keyed.Add(key);
            }
        }
    }

    public void Remove(TKey key)
    {
        if (!_entries.Remove(key, out var entry))
            return;
        foreach (var tile in entry.Tiles)
            if (_byTile.TryGetValue(tile, out var keyed))
            {
                keyed.Remove(key);
                if (keyed.Count == 0)
                    _byTile.Remove(tile);
            }
    }

    public void Clear()
    {
        _entries.Clear();
        _byTile.Clear();
    }

    private void CatchUp(long also)
    {
        if (_network.EditVersion != _editedAt || also != _also)
        {
            (_editedAt, _also) = (_network.EditVersion, also);
            Clear();
            _streamed.Clear();
            return;
        }

        if (_streamed.Count == 0)
            return;
        foreach (var tile in _streamed)
            Drop(tile);
        _streamed.Clear();
    }

    /// Those worked out from track within TrackCache.Margin tiles of a tile dropped.
    public void Drop(Tile tile)
    {
        if (_byTile.Remove(tile, out var keyed))
            foreach (var key in keyed)
                Remove(key);
    }

}
