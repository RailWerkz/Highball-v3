namespace Highball.World;

/// The tiles a network's changes have touched (what's filed in them come, gone or moved: a tile taken in or let go touches it too), for
/// each of what's made from the network to make again only round them: each has a set of its own (Listen), the network adding to all of
/// them as it changes, each taking what's in its own and clearing it as it looks. Main thread.
public sealed class ChangedTiles
{
    private readonly List<HashSet<Tile>> _sets = [];

    /// A set of one's own, the tiles touched from now on added to it.
    public HashSet<Tile> Listen()
    {
        var set = new HashSet<Tile>();
        _sets.Add(set);
        return set;
    }

    public void Touch(Tile tile)
    {
        foreach (var set in _sets)
            set.Add(tile);
    }

    public void Touch(IEnumerable<Tile> tiles)
    {
        foreach (var tile in tiles)
            Touch(tile);
    }
}
