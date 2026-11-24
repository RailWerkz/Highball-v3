using Highball.Session.Route;
using Highball.Track;
using Xunit;

namespace Highball.Tests;

public sealed class TrackTests
{
    /// Flat ground at one height over a few tiles.
    private sealed class FlatGround(IEnumerable<CellId> tiles, float height) : ITerrainHeights
    {
        public int Samples => 1001;
        public float Spacing => 2f;
        public IReadOnlySet<CellId> Tiles { get; } = tiles.ToHashSet();

        public float[] Load(CellId tile)
        {
            var heights = new float[Samples * Samples];
            Array.Fill(heights, height);
            return heights;
        }
    }

    /// A track laid by hand 600 m east across the middle of one cell, and a road crossing it on a bridge.
    private static (RouteState Route, FlatGround Ground) Sample()
    {
        var route = new RouteState(new RouteInfo { Name = "Track", Zone = 17 }, []);
        var cell = new CellId(-100, 340);
        var (east, north) = (cell.I * 2000.0 + 700.0, cell.J * 2000.0 + 1000.0);
        GeoPoint At(double e, double n) => route.Projection.Inverse(new RoutePoint(e, n));
        Way Line(long id, bool rail, int cls, (double E, double N)[] points, SortedDictionary<string, string> tags)
        {
            var geo = points.Select(p => At(p.E, p.N)).ToArray();
            return new Way(id, rail, cls, [.. points.Select((_, i) => id * 100 - i)], [.. geo.Select(g => g.Lat)], [.. geo.Select(g => g.Lon)], tags);
        }

        var track = Line(-1, true, (int)RailClass.Main, [(east, north), (east + 300, north), (east + 600, north)],
            new(StringComparer.Ordinal) { ["railway"] = "rail", [TrackTags.Exact] = "yes" });
        var road = Line(-2, false, (int)RoadClass.Minor, [(east + 300, north - 200), (east + 300, north - 20), (east + 300, north + 20), (east + 300, north + 200)],
            new(StringComparer.Ordinal) { ["highway"] = "tertiary" });
        var split = new[]
        {
            road with { Id = -2, Nodes = road.Nodes[..2], Lat = road.Lat[..2], Lon = road.Lon[..2] },
            road with { Id = -3, Nodes = road.Nodes[1..3], Lat = road.Lat[1..3], Lon = road.Lon[1..3], Tags = new(road.Tags, StringComparer.Ordinal) { ["bridge"] = "yes" } },
            road with { Id = -4, Nodes = road.Nodes[2..], Lat = road.Lat[2..], Lon = road.Lon[2..] },
        };
        route.SetCell(new RouteCell(route.CellOf(track.Lat[0], track.Lon[0]), [track, .. split], [], [], [], [], [], []));
        var tiles = new List<CellId>();
        for (var j = -1; j <= 1; j++)
            for (var i = -1; i <= 1; i++)
                tiles.Add(new CellId(cell.I + i, cell.J + j));
        return (route, new FlatGround(tiles, 120f));
    }

    [Fact]
    public void TrackOnFlatGroundLiesOnItAndTheRoadBridgesIt()
    {
        var (route, ground) = Sample();
        var lines = TrackBuild.Run(route, ground).Lines;

        var rail = Assert.Single(lines.Lines, l => l.Rail);
        Assert.InRange(rail.S[^1], 599f, 601f);
        Assert.All(rail.Y, y => Assert.InRange(y, 119.99f, 120.01f));
        Assert.All(rail.S.Zip(rail.S.Skip(1)), s => Assert.InRange(s.Second - s.First, 0.5f, 2.5f));

        // The road's bridge is lifted clear of the track, and is found as a bridge over it.
        var deck = lines.Lines.Where(l => !l.Rail && l.Structures.Contains(Structure.Bridge)).ToList();
        Assert.NotEmpty(deck);
        Assert.True(deck.Max(l => l.Y.Max()) > 125f);
        Assert.Contains(lines.Bridges!, b => !b.Rail && b.Under.Count > 0);
    }

    [Fact]
    public void TheGroundIsShapedTheSameEveryTime()
    {
        var (route, ground) = Sample();
        float[] Shape()
        {
            var build = TrackBuild.Run(route, ground);
            float[]? shaped = null;
            var middle = new CellId(-100, 340);
            build.ShapeGround((id, _, track, _) =>
            {
                if (id == middle)
                    shaped = track;
            });
            return shaped!;
        }

        var (a, b) = (Shape(), Shape());
        Assert.Equal(a, b);
        Assert.Contains(a, h => MathF.Abs(h - 120f) > 0.5f);
    }
}
