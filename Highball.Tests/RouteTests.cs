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

public sealed class TrackCommandTests
{
    [Fact]
    public void LayingStraightTrackReachesEveryPlayer()
    {
        var route = RouteTests.Sample();
        var rig = new Rig(new LinkConditions(Latency: 0.1, Jitter: 0.05, Loss: 0.2, Seed: 5), new SessionState { Route = route });
        var a = rig.Join("Ann");
        var b = rig.Join("Bob");
        rig.Run(2.0);

        var from = a.View.Route.Projection.Forward(new GeoPoint(42.381, -83.489));
        var to = new RoutePoint(from.East + 300, from.North + 40);
        var lay = AddWay.Straight(a.View.Route, from, to);
        Assert.True(a.Submit(lay, out var why), why);
        Assert.NotNull(a.View.Route.FindWay(lay.Way.Id));
        rig.Run(2.0);

        var laid = b.Confirmed.Route.FindWay(lay.Way.Id);
        Assert.NotNull(laid);
        Assert.True(laid!.Rail);
        Assert.Equal(lay.Way.Lat, laid.Lat);
        Assert.True(b.Confirmed.Route.Info.NextId < lay.Way.Nodes.Min());
        rig.AssertAgree();
    }

    [Fact]
    public void TwoPlayersLayingAtOnceBothGetTrackWithoutSharingIds()
    {
        var rig = new Rig(new LinkConditions(Latency: 0.15, Jitter: 0.1, Seed: 9), new SessionState { Route = RouteTests.Sample() });
        var a = rig.Join("Ann");
        var b = rig.Join("Bob");
        rig.Run(2.0);

        var p = a.View.Route.Projection.Forward(new GeoPoint(42.381, -83.489));
        var refused = 0;
        a.Rejected += (_, _) => refused++;
        b.Rejected += (_, _) => refused++;
        // Both take the same next id; the server takes the first and refuses the other, who lays it again with a fresh one.
        Assert.True(a.Submit(AddWay.Straight(a.View.Route, p, new RoutePoint(p.East + 100, p.North)), out _));
        Assert.True(b.Submit(AddWay.Straight(b.View.Route, p, new RoutePoint(p.East, p.North + 100)), out _));
        rig.Run(2.0);
        Assert.Equal(1, refused);
        var loser = a.PendingCount == 0 && b.Confirmed.Route.AllWays.Count(w => w.Id < 0) == RouteTests.Sample().AllWays.Count(w => w.Id < 0) + 1 ? b : a;
        Assert.True(loser.Submit(AddWay.Straight(loser.View.Route, p, new RoutePoint(p.East - 100, p.North)), out _));
        rig.Run(2.0);
        Assert.Equal(RouteTests.Sample().AllWays.Count(w => w.Id < 0) + 2, a.Confirmed.Route.AllWays.Count(w => w.Id < 0));
        rig.AssertAgree();
    }
}

public sealed class TrackEndTests
{
    [Fact]
    public void CarryingOnFromAnEndJoinsItAndMovesTheEnd()
    {
        var route = RouteTests.Sample();
        var ends = TrackEnds.Find(route);
        var end = ends.First(e => e.Way == -3);
        var state = new SessionState { Route = route };
        var to = new RoutePoint(end.At.East + Math.Sin(end.Heading) * 200, end.At.North + Math.Cos(end.Heading) * 200);
        var lay = AddWay.Straight(route, end.At, to, end);
        Assert.Null(lay.Check(state, Protocol.ServerAuthor));
        Assert.Equal(end.Node, lay.Way.Nodes[0]);
        lay.Apply(state, Protocol.ServerAuthor);

        var after = TrackEnds.Find(state.Route);
        Assert.DoesNotContain(after, e => e.Node == end.Node);
        Assert.Contains(after, e => e.Node == lay.Way.Nodes[1]);
    }

    [Fact]
    public void AJoinedEndMustBeWhereTheTrackEnds()
    {
        var route = RouteTests.Sample();
        var end = TrackEnds.Find(route).First(e => e.Way == -3);
        var lay = AddWay.Straight(route, end.At, new RoutePoint(end.At.East + 50, end.At.North), end);
        var moved = lay with { Way = lay.Way with { Lat = [lay.Way.Lat[0] + 1e-5, lay.Way.Lat[1]] } };
        Assert.NotNull(moved.Check(new SessionState { Route = route }, Protocol.ServerAuthor));
    }
}

public sealed class RemoveTests
{
    [Fact]
    public void RemovingAndRestoringALineReachesEveryPlayer()
    {
        var rig = new Rig(new LinkConditions(Latency: 0.1, Jitter: 0.05, Loss: 0.2, Seed: 3), new SessionState { Route = RouteTests.Sample() });
        var a = rig.Join("Ann");
        var b = rig.Join("Bob");
        rig.Run(2.0);

        var way = a.View.Route.FindWay(-3)!;
        var hash = a.Confirmed.Route.Hash();
        Assert.True(a.Submit(new RemoveWay(-3), out _));
        rig.Run(2.0);
        Assert.Null(b.Confirmed.Route.FindWay(-3));

        Assert.True(a.Submit(new RestoreWay(way), out _));
        rig.Run(2.0);
        Assert.Equal(way.Lat, b.Confirmed.Route.FindWay(-3)!.Lat);
        Assert.Equal(hash, b.Confirmed.Route.Hash());
        rig.AssertAgree();
    }
}
