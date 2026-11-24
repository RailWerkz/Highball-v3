using RailWerkz.Network;

namespace Highball.Session.Route;

/// Lays a new line of track: a way with a new (negative) id, taken from the route's next id down, through new nodes, except that
/// either end may be an existing rail node (carrying on from a track's end), placed exactly where that node is.
public sealed record AddWay(Way Way) : ICommand<AddWay>
{
    public static ushort Id => 10;

    public static AddWay Read(ref NetReader r) => new(Route.Way.Read(ref r));

    public void Write(NetWriter w) => Way.Write(w);

    public string? Check(SessionState state, int author)
    {
        var route = state.Route;
        var way = Way;
        if (author != Protocol.ServerAuthor && !state.Players.ContainsKey(author))
            return "Not a player here.";
        if (way.Id >= 0 || way.Id > route.Info.NextId || route.FindWay(way.Id) is not null)
            return "That id is already taken.";
        if (way.Nodes.Length < 2 || way.Lat.Length != way.Nodes.Length || way.Lon.Length != way.Nodes.Length)
            return "A line needs two points or more.";
        if (way.Lat.Any(v => !double.IsFinite(v)) || way.Lon.Any(v => !double.IsFinite(v)))
            return "A point isn't on the map.";
        for (var i = 0; i < way.Nodes.Length; i++)
        {
            var node = way.Nodes[i];
            if (route.RailNodeAt(node) is { } at)
            {
                if (i != 0 && i != way.Nodes.Length - 1)
                    return "Only a line's ends can join other track.";
                if (at.Lat != way.Lat[i] || at.Lon != way.Lon[i])
                    return "A joined end isn't where the track it joins ends.";
            }
            else if (node >= 0 || node > route.Info.NextId)
                return "Those ids are already taken.";
        }

        return null;
    }

    public void Apply(SessionState state, int author)
    {
        var route = state.Route;
        var key = route.CellOf(Way.Lat[0], Way.Lon[0]);
        var cell = route.Cells.GetValueOrDefault(key);
        route.SetCell(cell is null
            ? new RouteCell(key, [Way], [], [], [], [], [], [])
            : new RouteCell(key, [.. cell.Ways.Values, Way], cell.Nodes.Values, cell.SwitchSizes, cell.SwitchCurves, cell.Shapes.Values, cell.Items, cell.TerrainEdits));

        var info = route.Info.Clone();
        info.NextId = Math.Min(info.NextId, Math.Min(Way.Id, Way.Nodes.Where(n => n <= info.NextId).DefaultIfEmpty(Way.Id).Min()) - 1);
        route.SetInfo(info);
    }

    /// A straight line of track between two places, with ids from the route's next one down; carrying on from a track's end if
    /// one's given (its node joined, from exactly where it is).
    public static AddWay Straight(RouteState route, RoutePoint from, RoutePoint to, TrackEnd? end = null) => Through(route, [from, to], end, null);

    /// A line of track through places, with ids from the route's next one down; either end joined to a track's end if one's given
    /// (its node, from exactly where it is).
    public static AddWay Through(RouteState route, IReadOnlyList<RoutePoint> points, TrackEnd? start, TrackEnd? end)
    {
        var next = route.Info.NextId;
        var n = points.Count;
        var nodes = new long[n];
        var lat = new double[n];
        var lon = new double[n];
        for (var i = 0; i < n; i++)
        {
            var g = route.Projection.Inverse(points[i]);
            (nodes[i], lat[i], lon[i]) = (next - 1 - i, g.Lat, g.Lon);
        }

        if (start is { } s && route.RailNodeAt(s.Node) is { } first)
            (nodes[0], lat[0], lon[0]) = (s.Node, first.Lat, first.Lon);
        if (end is { } e && route.RailNodeAt(e.Node) is { } last)
            (nodes[n - 1], lat[n - 1], lon[n - 1]) = (e.Node, last.Lat, last.Lon);

        var tags = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["railway"] = "rail",
            ["highball:edited"] = "yes",
            ["highball:exact"] = "yes",
        };
        return new AddWay(new Way(next, true, 0, nodes, lat, lon, tags));
    }
}

/// Takes a line out of the route.
public sealed record RemoveWay(long WayId) : ICommand<RemoveWay>
{
    public static ushort Id => 11;

    public static RemoveWay Read(ref NetReader r) => new(r.I64());

    public void Write(NetWriter w) => w.I64(WayId);

    public string? Check(SessionState state, int author) =>
        author != Protocol.ServerAuthor && !state.Players.ContainsKey(author) ? "Not a player here."
        : state.Route.FindWay(WayId) is null ? "That line's already gone."
        : null;

    public void Apply(SessionState state, int author)
    {
        var route = state.Route;
        var cell = route.Cells.Values.First(c => c.Ways.ContainsKey(WayId));
        route.SetCell(new RouteCell(cell.Key, cell.Ways.Values.Where(w => w.Id != WayId), cell.Nodes.Values, cell.SwitchSizes, cell.SwitchCurves,
            cell.Shapes.Values, cell.Items, cell.TerrainEdits));
    }
}

/// Puts a line back exactly as it was (undoing its removal): its own ids, which must still be free.
public sealed record RestoreWay(Way Way) : ICommand<RestoreWay>
{
    public static ushort Id => 12;

    public static RestoreWay Read(ref NetReader r) => new(Route.Way.Read(ref r));

    public void Write(NetWriter w) => Way.Write(w);

    public string? Check(SessionState state, int author) =>
        author != Protocol.ServerAuthor && !state.Players.ContainsKey(author) ? "Not a player here."
        : state.Route.FindWay(Way.Id) is not null ? "That line's back already."
        : Way.Nodes.Length < 2 || Way.Lat.Length != Way.Nodes.Length || Way.Lon.Length != Way.Nodes.Length ? "A line needs two points or more."
        : null;

    public void Apply(SessionState state, int author)
    {
        var route = state.Route;
        var key = route.CellOf(Way.Lat[0], Way.Lon[0]);
        var cell = route.Cells.GetValueOrDefault(key);
        route.SetCell(cell is null
            ? new RouteCell(key, [Way], [], [], [], [], [], [])
            : new RouteCell(key, [.. cell.Ways.Values, Way], cell.Nodes.Values, cell.SwitchSizes, cell.SwitchCurves, cell.Shapes.Values, cell.Items, cell.TerrainEdits));
    }
}

/// Changes track as one edit: lines put in (new, or in place of the line with their id), lines taken out, and switches sized (0: the
/// size taken off). What a prefab lays, and what undoes it. A node of a line put in is new (a negative id not on any track) or one
/// already on track, where it is.
public sealed record SetTrack(Way[] Put, long[] Drop, (long Node, int Size)[] Sizes) : ICommand<SetTrack>
{
    public static ushort Id => 13;

    public static SetTrack Read(ref NetReader r)
    {
        var put = new Way[r.I32()];
        for (var i = 0; i < put.Length; i++)
            put[i] = Route.Way.Read(ref r);
        var drop = new long[r.I32()];
        for (var i = 0; i < drop.Length; i++)
            drop[i] = r.I64();
        var sizes = new (long, int)[r.I32()];
        for (var i = 0; i < sizes.Length; i++)
            sizes[i] = (r.I64(), r.I32());
        return new SetTrack(put, drop, sizes);
    }

    public void Write(NetWriter w)
    {
        w.I32(Put.Length);
        foreach (var way in Put)
            way.Write(w);
        w.I32(Drop.Length);
        foreach (var id in Drop)
            w.I64(id);
        w.I32(Sizes.Length);
        foreach (var (node, size) in Sizes)
            w.I64(node).I32(size);
    }

    public string? Check(SessionState state, int author)
    {
        var route = state.Route;
        if (author != Protocol.ServerAuthor && !state.Players.ContainsKey(author))
            return "Not a player here.";
        if (Drop.Any(id => route.FindWay(id) is null))
            return "That line's already gone.";
        if (Put.Select(w => w.Id).Concat(Drop).Distinct().Count() != Put.Length + Drop.Length)
            return "A line's in the edit twice.";
        foreach (var way in Put)
        {
            if (way.Id >= 0 && route.FindWay(way.Id) is null)
                return "That id is already taken.";
            if (way.Nodes.Length < 2 || way.Lat.Length != way.Nodes.Length || way.Lon.Length != way.Nodes.Length)
                return "A line needs two points or more.";
            if (way.Lat.Any(v => !double.IsFinite(v)) || way.Lon.Any(v => !double.IsFinite(v)))
                return "A point isn't on the map.";
            for (var i = 0; i < way.Nodes.Length; i++)
                if (route.RailNodeAt(way.Nodes[i]) is { } at)
                {
                    // (Where any of the lines put in had it before will do too: a node shared by lines that don't quite agree on it, as
                    // mapped data has, keeps the place its own line gave it.)
                    if ((at.Lat != way.Lat[i] || at.Lon != way.Lon[i]) && !Had(way.Nodes[i], way.Lat[i], way.Lon[i]))
                        return "A joined point isn't where the track it joins is.";
                }
                else if (way.Nodes[i] >= 0)
                    return "Those ids are already taken.";
        }

        bool Had(long node, double lat, double lon)
        {
            foreach (var put in Put)
                if (route.FindWay(put.Id) is { } old)
                    for (var k = 0; k < old.Nodes.Length; k++)
                        if (old.Nodes[k] == node && old.Lat[k] == lat && old.Lon[k] == lon)
                            return true;
            return false;
        }

        return Sizes.Any(s => s.Size < 0) ? "A switch can't be that size." : null;
    }

    public void Apply(SessionState state, int author)
    {
        var route = state.Route;
        var cells = new Dictionary<CellKey, (List<Way> Ways, SortedDictionary<long, int> Sizes, RouteCell Was)>();
        (List<Way> Ways, SortedDictionary<long, int> Sizes, RouteCell Was) Cell(CellKey key)
        {
            if (cells.TryGetValue(key, out var have))
                return have;
            var was = route.Cells.GetValueOrDefault(key) ?? new RouteCell(key, [], [], [], [], [], [], []);
            return cells[key] = ([.. was.Ways.Values], new SortedDictionary<long, int>(was.SwitchSizes.ToDictionary()), was);
        }

        foreach (var id in Drop.Concat(Put.Select(w => w.Id)))
            if (route.Cells.Values.FirstOrDefault(c => c.Ways.ContainsKey(id)) is { } holder)
                Cell(holder.Key).Ways.RemoveAll(w => w.Id == id);
        foreach (var way in Put)
            Cell(route.CellOf(way.Lat[0], way.Lon[0])).Ways.Add(way);
        foreach (var (node, size) in Sizes)
        {
            foreach (var holder in route.Cells.Values.Where(c => c.SwitchSizes.ContainsKey(node)).ToList())
                Cell(holder.Key).Sizes.Remove(node);
            if (size > 0 && Put.SelectMany(w => w.Nodes.Select((n, i) => (n, i, w))).FirstOrDefault(p => p.n == node) is { w: not null } at)
                Cell(route.CellOf(at.w.Lat[at.i], at.w.Lon[at.i])).Sizes[node] = size;
        }

        foreach (var (key, (ways, sizes, was)) in cells)
            route.SetCell(new RouteCell(key, ways, was.Nodes.Values, sizes, was.SwitchCurves, was.Shapes.Values, was.Items, was.TerrainEdits));

        var lowest = Put.SelectMany(w => w.Nodes.Append(w.Id)).DefaultIfEmpty(0).Min();
        if (lowest <= route.Info.NextId)
        {
            var info = route.Info.Clone();
            info.NextId = lowest - 1;
            route.SetInfo(info);
        }
    }

    /// What undoes this, from the route as it is before it's done.
    public SetTrack Undo(RouteState route)
    {
        var put = Drop.Select(id => route.FindWay(id)!).Concat(Put.Select(w => route.FindWay(w.Id)).OfType<Way>()).ToArray();
        var drop = Put.Where(w => route.FindWay(w.Id) is null).Select(w => w.Id).ToArray();
        var had = route.AllSwitchSizes.ToDictionary();
        return new SetTrack(put, drop, [.. Sizes.Select(s => (s.Node, had.GetValueOrDefault(s.Node)))]);
    }
}
