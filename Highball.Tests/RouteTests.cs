using Highball.Session;
using Highball.Session.Route;
using Xunit;

namespace Highball.Tests;

public sealed class RouteTests
{
    /// A small route: a few ways (one laid by hand), a switch node, a size, a shape, a carried item, a terrain edit.
    internal static RouteState Sample()
    {
        var info = new RouteInfo { Name = "Sample", Zone = 17, OriginLat = 42.38, OriginLon = -83.49, NextId = -10 };
        var route = new RouteState(info, []);
        Way WayAt(long id, bool rail, double lat, double lon, params long[] nodes) =>
            new(id, rail, rail ? 1 : 4, nodes, [.. nodes.Select((_, i) => lat + i * 1e-4)], [.. nodes.Select((_, i) => lon + i * 1e-4 + 1e-9 / 3)],
                new SortedDictionary<string, string>(StringComparer.Ordinal) { ["railway"] = rail ? "rail" : "", ["highball:edited"] = "1" });

        var ways = new[] { WayAt(-3, true, 42.38, -83.49, -1, -2, 5), WayAt(100, true, 42.38, -83.4899, 5, 6, 7), WayAt(200, false, 42.40, -83.50, 8, 9) };
        var cells = new Dictionary<CellKey, List<Way>>();
        foreach (var way in ways)
            (cells.TryGetValue(route.CellOf(way.Lat[0], way.Lon[0]), out var list) ? list : cells[route.CellOf(way.Lat[0], way.Lon[0])] = []).Add(way);

        var first = true;
        foreach (var (key, list) in cells)
        {
            route.SetCell(new RouteCell(key, list,
                first ? [new TaggedNode(5, 42.3802, -83.4898, new(StringComparer.Ordinal) { ["railway"] = "switch" })] : [],
                first ? [new KeyValuePair<long, int>(5, 8)] : [], [],
                first ? [new LineShape(77, [new TrackPiece(1.5, -2.25, 0.1, 30, 1e-3, true)], [0, 0.5])] : [],
                first ? [new CarriedItem("object", 0, "{\"Id\":1,\"Lat\":42.38,\"Lon\":-83.49}")] : [],
                first ? [new TerrainEdit(new CellId(key.I, key.J), [1, 2, 3])] : []));
            first = false;
        }

        return route;
    }

    [Fact]
    public void CellsRoundTripToTheBit()
    {
        var route = Sample();
        foreach (var cell in route.Cells.Values)
        {
            var back = RouteCell.Decode(cell.Bytes);
            Assert.Equal(cell.Bytes, back.Bytes);
            Assert.Equal(cell.Hash, back.Hash);
        }

        var text = RouteCanon.ToText(route);
        var again = new SessionState { Route = route };
        Assert.Equal(text, RouteCanon.ToText(SessionState.FromBytes(again.ToBytes()).Route));
    }

    [Fact]
    public void RoutesSaveAndLoadExactly()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"hb-route-{Guid.NewGuid():N}");
        try
        {
            var route = Sample();
            RouteFiles.Save(folder, route);
            var back = RouteFiles.Load(folder);
            Assert.Equal(route.Hash(), back.Hash());
            Assert.Equal(RouteCanon.ToText(route), RouteCanon.ToText(back));
            Assert.Equal(-10, back.Info.NextId);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void CopiesShareCellsAndAChangeShowsInTheHash()
    {
        var route = Sample();
        var copy = route.Clone();
        Assert.Equal(route.Hash(), copy.Hash());
        foreach (var (key, cell) in route.Cells)
            Assert.Same(cell, copy.Cells[key]);

        // A changed cell in the copy: the copy's hash moves, the original's doesn't.
        var (k, c) = route.Cells.First();
        var hash = route.Hash();
        copy.SetCell(new RouteCell(k, c.Ways.Values.Skip(1), c.Nodes.Values, c.SwitchSizes, c.SwitchCurves, c.Shapes.Values, c.Items, c.TerrainEdits));
        Assert.NotEqual(hash, copy.Hash());
        Assert.Equal(hash, route.Hash());
    }

    [Fact]
    public void CorruptCellsAreRefusedNotHalfRead()
    {
        var bytes = Sample().Cells.Values.First().Bytes;
        Assert.ThrowsAny<InvalidDataException>(() => RouteCell.Decode(bytes.AsSpan(0, bytes.Length - 3)));
        Assert.ThrowsAny<InvalidDataException>(() => RouteCell.Decode([.. bytes, 0]));
    }

    [Fact]
    public void PlayersJoiningUnderBadNetworkGetTheWholeRoute()
    {
        var route = Sample();
        var rig = new Rig(new LinkConditions(Latency: 0.2, Jitter: 0.1, Loss: 0.3, Seed: 11), new SessionState { Route = route });
        var a = rig.Join("Ann");
        var b = rig.Join("Bob");
        rig.Run(3.0);
        Assert.Equal(route.Hash(), a.Confirmed.Route.Hash());
        Assert.Equal(RouteCanon.ToText(route), RouteCanon.ToText(b.Confirmed.Route));
        rig.AssertAgree();
    }
}
