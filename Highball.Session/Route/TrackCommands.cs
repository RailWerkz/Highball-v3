using RailWerkz.Network;

namespace Highball.Session.Route;

/// Lays a new line of track: a way with new (negative) ids for itself and its nodes, taken from the route's next id down.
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
        if (way.Id >= 0 || way.Nodes.Any(n => n >= 0))
            return "New track takes new ids.";
        if (way.Id > route.Info.NextId || way.Nodes.Any(n => n > route.Info.NextId))
            return "Those ids are already taken.";
        if (way.Nodes.Length < 2 || way.Lat.Length != way.Nodes.Length || way.Lon.Length != way.Nodes.Length)
            return "A line needs two points or more.";
        if (way.Lat.Any(v => !double.IsFinite(v)) || way.Lon.Any(v => !double.IsFinite(v)))
            return "A point isn't on the map.";
        if (route.FindWay(way.Id) is not null)
            return "That id is already taken.";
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
        info.NextId = Math.Min(info.NextId, Math.Min(Way.Id, Way.Nodes.Min()) - 1);
        route.SetInfo(info);
    }

    /// A straight line of track between two places, with ids from the route's next one down.
    public static AddWay Straight(RouteState route, RoutePoint from, RoutePoint to)
    {
        var next = route.Info.NextId;
        var a = route.Projection.Inverse(from);
        var b = route.Projection.Inverse(to);
        var tags = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["railway"] = "rail",
            ["highball:edited"] = "yes",
            ["highball:exact"] = "yes",
        };
        return new AddWay(new Way(next, true, 0, [next - 1, next - 2], [a.Lat, b.Lat], [a.Lon, b.Lon], tags));
    }
}
