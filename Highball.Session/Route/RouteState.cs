using RailWerkz.Network;

namespace Highball.Session.Route;

/// The whole route as every player shares it: its facts and its cells. Copies share cells (they're never changed in
/// place), so copying it is cheap however big the route, and its hash is put together from each cell's, worked out once
/// per cell.
public sealed class RouteState
{
    private readonly SortedDictionary<CellKey, RouteCell> _cells;
    private RouteProjection? _projection;

    public RouteState(RouteInfo info, IEnumerable<RouteCell> cells)
    {
        Info = info;
        _cells = new SortedDictionary<CellKey, RouteCell>(cells.Where(c => !c.IsEmpty).ToDictionary(c => c.Key));
    }

    public static RouteState Empty() => new(new RouteInfo(), []);

    public RouteInfo Info { get; private set; }

    public IReadOnlyDictionary<CellKey, RouteCell> Cells => _cells;

    public bool IsEmpty => _cells.Count == 0 && Info.Name.Length == 0;

    /// The zone's plane every position is laid out on.
    public RouteProjection Projection => _projection ??= new RouteProjection(Info.Zone is >= 1 and <= 60 ? Info.Zone : 17);

    /// The cell a place in degrees falls in.
    public CellKey CellOf(double lat, double lon)
    {
        if (!double.IsFinite(lat) || !double.IsFinite(lon))
            return CellKey.Loose;
        return CellOf(Projection.Forward(new GeoPoint(lat, lon)));
    }

    /// The cell a place on the plane falls in.
    public CellKey CellOf(RoutePoint p) =>
        double.IsFinite(p.East) && double.IsFinite(p.North)
            ? new CellKey((int)Math.Floor(p.East / Info.CellSize), (int)Math.Floor(p.North / Info.CellSize))
            : CellKey.Loose;

    /// Puts a cell in (or takes it out, if it's empty), replacing the one there.
    public void SetCell(RouteCell cell)
    {
        _wayCells = null;
        _railNodes = null;
        if (cell.IsEmpty)
            _cells.Remove(cell.Key);
        else
            _cells[cell.Key] = cell;
    }

    public void SetInfo(RouteInfo info) => Info = info;

    public RouteState Clone() => new(Info.Clone(), _cells.Values);

    private Dictionary<long, CellKey>? _wayCells;

    /// A way by its id, wherever it's kept (the index is made the first time it's asked for, and again after an edit).
    public Way? FindWay(long id)
    {
        if (_wayCells is null)
        {
            var index = new Dictionary<long, CellKey>();
            foreach (var cell in _cells.Values)
                foreach (var key in cell.Ways.Keys)
                    index[key] = cell.Key;
            _wayCells = index;
        }

        return _wayCells.TryGetValue(id, out var at) && _cells.TryGetValue(at, out var c) ? c.Ways.GetValueOrDefault(id) : null;
    }

    private Dictionary<long, (double Lat, double Lon)>? _railNodes;

    /// Where a node on a rail line is, or null if no rail line goes through it (made the first time it's asked for).
    public (double Lat, double Lon)? RailNodeAt(long node)
    {
        if (_railNodes is null)
        {
            var index = new Dictionary<long, (double, double)>();
            foreach (var way in AllWays)
                if (way.Rail)
                    for (var i = 0; i < way.Nodes.Length && i < way.Lat.Length && i < way.Lon.Length; i++)
                        index.TryAdd(way.Nodes[i], (way.Lat[i], way.Lon[i]));
            _railNodes = index;
        }

        return _railNodes.TryGetValue(node, out var at) ? at : null;
    }

    // Every way, node and the rest across all cells: for checks and tools, not for anything that runs every frame.
    public IEnumerable<Way> AllWays => _cells.Values.SelectMany(c => c.Ways.Values);
    public IEnumerable<TaggedNode> AllNodes => _cells.Values.SelectMany(c => c.Nodes.Values);
    public IEnumerable<KeyValuePair<long, int>> AllSwitchSizes => _cells.Values.SelectMany(c => c.SwitchSizes);
    public IEnumerable<KeyValuePair<long, float>> AllSwitchCurves => _cells.Values.SelectMany(c => c.SwitchCurves);
    public IEnumerable<LineShape> AllShapes => _cells.Values.SelectMany(c => c.Shapes.Values);
    public IEnumerable<CarriedItem> AllItems => _cells.Values.SelectMany(c => c.Items);
    public IEnumerable<TerrainEdit> AllTerrainEdits => _cells.Values.SelectMany(c => c.TerrainEdits);

    public void Write(NetWriter w)
    {
        Info.Write(w);
        w.I32(_cells.Count);
        foreach (var cell in _cells.Values)
            w.Bytes(cell.Bytes);
    }

    public static RouteState Read(ref NetReader r)
    {
        var info = RouteInfo.Read(ref r);
        var count = RouteCodec.Count(ref r, 4);
        var cells = new List<RouteCell>(count);
        for (var i = 0; i < count; i++)
            cells.Add(RouteCell.Decode(r.Bytes()));
        return new RouteState(info, cells);
    }

    /// From the facts' bytes and each cell's hash, in cell order: equal on two machines exactly when the routes are.
    public ulong Hash()
    {
        var w = new NetWriter().Reset();
        Info.Write(w);
        w.I32(_cells.Count);
        foreach (var cell in _cells.Values)
            w.I32(cell.Key.I).I32(cell.Key.J).U64(cell.Hash);
        return SessionState.Fnv(w.Span);
    }
}
