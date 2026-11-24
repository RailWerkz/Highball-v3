using Highball.Session;
using Highball.Session.Route;
using Highball.Track;
using Xunit;

namespace Highball.Tests;

/// The track rebuilt round an edit (LocalTrack) on a small made-up route: what it touches, and that it comes out as the full build of
/// the edited route does, whatever order the edits came in.
public sealed class LocalTrackTests
{
    /// Rolling ground over 6 by 3 tiles.
    private sealed class Rolling(IEnumerable<CellId> tiles) : ITerrainHeights
    {
        public int Samples => 1001;
        public float Spacing => 2f;
        public IReadOnlySet<CellId> Tiles { get; } = tiles.ToHashSet();

        public float[] Load(CellId tile)
        {
            var heights = new float[Samples * Samples];
            for (var sz = 0; sz < Samples; sz++)
                for (var sx = 0; sx < Samples; sx++)
                {
                    var (x, z) = ((tile.I * (Samples - 1) + sx) * 2.0, (-(tile.J + 1) * (Samples - 1) + sz) * 2.0);
                    heights[sz * Samples + sx] = (float)(100.0 + 20.0 * Math.Sin(x / 700.0) + 10.0 * Math.Cos(z / 500.0));
                }

            return heights;
        }
    }

    private static readonly CellId Corner = new(-100, 340);
    private const double ChunkSize = 500.0;

    /// A main line 9 km east across the tiles, a siding off it at 6 km, and a road crossing it at 2 km.
    private static (RouteState Route, Rolling Ground) Sample()
    {
        var route = new RouteState(new RouteInfo { Name = "Local", Zone = 17, NextId = -100000 }, []);
        var (east, north) = (Corner.I * 2000.0 + 1500.0, Corner.J * 2000.0 + 3000.0);
        var tags = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["railway"] = "rail", [TrackTags.Exact] = "yes" };
        Way Line(long id, bool rail, int cls, long[] nodes, (double E, double N)[] points, SortedDictionary<string, string> with)
        {
            var geo = points.Select(p => route.Projection.Inverse(new RoutePoint(p.E, p.N))).ToArray();
            return new Way(id, rail, cls, nodes, [.. geo.Select(g => g.Lat)], [.. geo.Select(g => g.Lon)], with);
        }

        var main = Line(-1, true, (int)RailClass.Main, [.. Enumerable.Range(0, 10).Select(i => -1000L - i)],
            [.. Enumerable.Range(0, 10).Select(i => (east + i * 1000.0, north + 40.0 * Math.Sin(i)))], tags);
        var siding = Line(-2, true, (int)RailClass.Yard, [-1006, -2001, -2002],
            [(east + 6000.0, north + 40.0 * Math.Sin(6)), (east + 6300.0, north + 40.0 * Math.Sin(6) + 12.0), (east + 6900.0, north + 40.0 * Math.Sin(6) + 14.0)], tags);
        var road = Line(-3, false, (int)RoadClass.Minor, [-3001, -3002, -3003], [(east + 2000.0, north - 600.0), (east + 2050.0, north), (east + 2100.0, north + 600.0)],
            new(StringComparer.Ordinal) { ["highway"] = "tertiary" });
        foreach (var way in new[] { main, siding, road })
        {
            var key = route.CellOf(way.Lat[0], way.Lon[0]);
            var cell = route.Cells.GetValueOrDefault(key);
            route.SetCell(new RouteCell(key, [.. cell?.Ways.Values ?? [], way], [], [], [], [], [], []));
        }

        var tiles = new List<CellId>();
        for (var j = 0; j < 3; j++)
            for (var i = 0; i < 6; i++)
                tiles.Add(new CellId(Corner.I + i, Corner.J + j));
        return (route, new Rolling(tiles));
    }

    /// The route with a command applied.
    private static RouteState With(RouteState route, ICommand command)
    {
        var state = new SessionState { Route = route.Clone() };
        Assert.Null(command.Check(state, Protocol.ServerAuthor));
        command.Apply(state, Protocol.ServerAuthor);
        return state.Route;
    }

    private static RoutePoint At(double e, double n) => new(Corner.I * 2000.0 + 1500.0 + e, Corner.J * 2000.0 + 3000.0 + n);

    /// A straight laid 15 m beside the main line, 7.5 km along.
    private static ICommand Beside(RouteState route) => AddWay.Straight(route, At(7400, 15 + 40 * Math.Sin(7.4)), At(7650, 15 + 40 * Math.Sin(7.65)));

    /// A straight carrying on from the siding's far end.
    private static ICommand OnFromSiding(RouteState route)
    {
        var end = TrackEnds.Find(route).Single(e => e.Node == -2002);
        return AddWay.Straight(route, end.At, new RoutePoint(end.At.East + 200.0, end.At.North + 3.0), end);
    }

    /// A No. 8 switch laid onto the main line 4.5 km along, leaving to the north: the main line with the switch's point put in, the
    /// diverging track from it, and the switch sized (as the editor's Prefabs lays one).
    private static ICommand Switch(RouteState route)
    {
        var main = route.FindWay(-1)!;
        var (a, b) = (At(4000, 40 * Math.Sin(4)), At(5000, 40 * Math.Sin(5)));
        var at = new RoutePoint(a.East + (b.East - a.East) * 0.5, a.North + (b.North - a.North) * 0.5);
        var length = Math.Sqrt((b.East - a.East) * (b.East - a.East) + (b.North - a.North) * (b.North - a.North));
        var (ue, un) = ((b.East - a.East) / length, (b.North - a.North) / length);
        var (le, ln) = (-un, ue);
        var angle = Math.Atan(1.0 / 8);
        var radius = 4.0 * Turnout.RailOffset / (angle * angle);
        var points = new List<RoutePoint>();
        for (var k = 0; k <= 12; k++)
        {
            var t = angle * k / 12;
            var (along, off) = (radius * Math.Sin(t), radius * (1.0 - Math.Cos(t)));
            points.Add(new RoutePoint(at.East + ue * along + le * off, at.North + un * along + ln * off));
        }

        for (var k = 1; k <= 10; k++)
        {
            var (along, off) = (radius * Math.Sin(angle) + Math.Cos(angle) * 2.5 * k, radius * (1.0 - Math.Cos(angle)) + Math.Sin(angle) * 2.5 * k);
            points.Add(new RoutePoint(at.East + ue * along + le * off, at.North + un * along + ln * off));
        }

        var geo = points.Select(p => route.Projection.Inverse(p)).ToArray();
        var through = main with
        {
            Nodes = [.. main.Nodes[..5], -5000, .. main.Nodes[5..]],
            Lat = [.. main.Lat[..5], geo[0].Lat, .. main.Lat[5..]],
            Lon = [.. main.Lon[..5], geo[0].Lon, .. main.Lon[5..]],
        };
        var tags = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["railway"] = "rail", [TrackTags.Exact] = "yes" };
        var branch = new Way(-5100, true, (int)RailClass.Yard, [-5000, .. Enumerable.Range(1, points.Count - 1).Select(i => -5000L - i)],
            [.. geo.Select(g => g.Lat)], [.. geo.Select(g => g.Lon)], tags);
        return new SetTrack([through, branch], [], [(-5000, 8)]);
    }

    private static TrackPrint Full(RouteState route, ITerrainHeights ground) => TrackPrint.Of(TrackBuild.Run(route, ground).Lines);

    /// The print rebuilt round the edit from before to after, from before's full build.
    private static (TrackPrint Print, LocalTrack Local) Local(TrackPrint solved, RouteState before, RouteState after, ITerrainHeights ground)
    {
        var local = LocalTrack.Rebuild(solved, before, after, ground, ChunkSize);
        Assert.NotNull(local);
        local.Apply(solved);
        return (solved, local);
    }

    private static void Same(TrackPrint expected, TrackPrint actual)
    {
        Assert.Equal(expected.Lines.Keys.Order(), actual.Lines.Keys.Order());
        foreach (var (name, line) in expected.Lines)
            Assert.Equal(line.Hash, actual.Lines[name].Hash);
        Assert.Equal(expected.Things.Keys.Order(StringComparer.Ordinal), actual.Things.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AnEditTouchesWhatsNearItAndNothingFar()
    {
        var (route, ground) = Sample();
        var solved = Full(route, ground);
        var before = solved.Lines.ToDictionary(l => l.Key, l => l.Value.Hash);
        var after = With(route, Beside(route));
        var (print, local) = Local(solved, route, after, ground);

        // The chunks built again are round the new straight, and so is every point of every line that changed.
        var (x, z) = (At(7525, 0).East, -At(7525, 0).North);
        Assert.NotEmpty(local.Chunks);
        Assert.All(local.Chunks, c => Assert.True(Math.Abs((c.X + 0.5) * ChunkSize - x) < 1500.0 && Math.Abs((c.Z + 0.5) * ChunkSize - z) < 1500.0));
        foreach (var (name, line) in print.Lines.Where(l => before.ContainsKey(l.Key)))
            for (var p = 0; p < line.Count; p++)
                if (line.Hash[p] != before[name][p])
                    Assert.True(Math.Abs(line.X[p] - x) < 1000.0, $"line {name} changed at {line.X[p] - x:0} m from the edit");

        // And the line laid is among those made.
        Assert.Contains(local.Changed, name => !before.ContainsKey(name));
    }

    [Fact]
    public void ALocalRebuildIsTheFullBuildOfTheEditedRoute()
    {
        var (route, ground) = Sample();
        var full = TrackBuild.Run(route, ground);
        var kept = new Dictionary<CellId, float[]>();
        full.ShapeGround((id, raw, _, shaped) => kept[id] = [.. shaped.Select((h, k) => h - raw[k])]);

        foreach (var edit in new Func<RouteState, ICommand>[] { Beside, OnFromSiding, _ => new RemoveWay(-2), Switch })
        {
            var after = With(route, edit(route));
            var (print, local) = Local(TrackPrint.Of(full.Lines), route, after, ground);
            var whole = TrackBuild.Run(after, ground);
            Same(TrackPrint.Of(whole.Lines), print);

            // The ground: the window's where it's taken, as kept elsewhere, is the full build's.
            var fresh = new Dictionary<CellId, float[]>();
            whole.ShapeGround((id, raw, _, shaped) => fresh[id] = [.. shaped.Select((h, k) => h - raw[k])]);
            var spliced = new Dictionary<CellId, float[]>();
            local.ShapeGround(kept.GetValueOrDefault, (id, _, change) => spliced[id] = change);
            Assert.NotEmpty(spliced);
            foreach (var (id, change) in spliced)
            {
                var expected = fresh.GetValueOrDefault(id) ?? new float[change.Length];
                for (var k = 0; k < change.Length; k++)
                    Assert.True(MathF.Abs(change[k] - expected[k]) < 1e-3f, $"tile {id} sample {k}: {change[k]} against {expected[k]}");
            }
        }
    }

    [Fact]
    public void TwoOrdersOfTheSameEditsComeOutTheSame()
    {
        var (route, ground) = Sample();
        var solved = Full(route, ground);
        var a = With(route, Beside(route));
        var ab = With(a, new RemoveWay(-2));
        var b = With(route, new RemoveWay(-2));
        var ba = With(b, Beside(b));
        Assert.Equal(ab.Hash(), ba.Hash());

        var first = Local(Local(Copy(solved), route, a, ground).Print, a, ab, ground).Print;
        var second = Local(Local(Copy(solved), route, b, ground).Print, b, ba, ground).Print;
        Same(first, second);
        Same(Full(ab, ground), first);
    }

    private static TrackPrint Copy(TrackPrint print)
    {
        var copy = new TrackPrint();
        foreach (var (name, line) in print.Lines)
            copy.Lines[name] = line;
        foreach (var (text, thing) in print.Things)
            copy.Things[text] = thing;
        return copy;
    }
}
