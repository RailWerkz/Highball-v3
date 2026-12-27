using System.Reflection;
using Highball.World;

namespace Highball.Tests;

/// What flying over the route does to its track, with no window, on a copy of a route's track (its folder given; never the route itself):
/// the grading as the editor runs it, the camera taken over every tile of track, none of it to be graded or saved again; then a tile's
/// change made due and one's grades lost, each to be graded; and the tunnels near each tile as kept against worked out afresh, as
/// tiles come and go. The ground's not in (made up flat, for what's graded).
public static class FlightGrading
{
    public const string Name = "flight-grading";

    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;

    public static int Check(string folder)
    {
        var run = new Run(Name);
        var grades = Directory.GetFiles(folder, "*.xml", SearchOption.AllDirectories).Where(f => Path.GetFileName(Path.GetDirectoryName(f)) == "Grades").ToList();
        Dictionary<string, string> Now() => grades.Where(File.Exists).ToDictionary(f => f, File.ReadAllText);
        var before = Now();
        var source = (TerrainSource)typeof(TerrainSource).GetConstructors(Any)[0].Invoke([new Tile(500, 216), new Dictionary<Tile, TileFiles.TileEntry>()]);
        var update = typeof(RouteWorld).GetMethod("UpdateGrading", Any)!;
        using var world = new RouteWorld(folder, true);
        var track = world.Track;
        track.GroundWhole = (_, _) => true;
        track.ReadAll();
        var tiles = track.TileSegments.Where(t => t.Value.Count > 0).Select(t => t.Key).OrderBy(t => t.I).ThenBy(t => t.J).ToList();

        // (Each tile the camera's over: every window due round it solved and taken in.)
        int Over(IEnumerable<Tile> path)
        {
            var passes = Peek.Field<System.Collections.IDictionary>(world, "_gradeStamps");
            int Solved() => passes.Values.Cast<(int Edits, int Grade, int Passes)>().Sum(p => p.Passes);
            var solved = Solved();
            foreach (var tile in path)
                for (var quiet = 0; quiet < 3;)
                {
                    update.Invoke(world, [source, tile]);
                    var now = Peek.Field<bool>(world, "_grading");
                    quiet = now ? 0 : quiet + 1;
                    if (now)
                        Thread.Sleep(1);
                }

            return Solved() - solved;
        }

        var flown = Over(tiles);
        track.Flush();
        var after = Now();
        var rewritten = after.Count(a => before[a.Key] != a.Value);
        run.Check(flown == 0 && rewritten == 0, $"Flown over {tiles.Count} tiles of track: {flown} windows graded, {rewritten} files of grades changed");

        // (A tile changed: graded, and settled, there; and nowhere else.)
        var changed = tiles[tiles.Count / 2];
        world.Edited();
        world.GradeDue([changed]);
        var near = Over([changed]);
        var far = Over(tiles.Where(t => Math.Abs(t.I - changed.I) > 4 || Math.Abs(t.J - changed.J) > 4));
        run.Check(near > 1 && far == 0, $"A change at {changed.I},{changed.J}: {near} windows graded near it, {far} further off");

        // (Track with no grades: graded.)
        var bare = tiles.First(t => Math.Abs(t.I - changed.I) > 6);
        var had = Peek.Field<Dictionary<int, double[]>>(track, "_solved");
        var lost = track.TileSegments[bare].First();
        had.Remove(lost.Id);
        Peek.Field<HashSet<Tile>>(world, "_gradeWhole").Clear();
        var again = Over([bare]);
        run.Check(again > 0 && had.ContainsKey(lost.Id), $"Track never graded at {bare.I},{bare.J}: {again} windows graded");
        run.Write();
        return run.Passed ? 0 : 1;
    }

    /// The bridges round every tile, as they're come to flying over the route and back, written to a file (to lay beside another build's).
    public static int Bridges(string folder, string to)
    {
        Func<double, double, double> none = (_, _) => double.NaN;
        List<Tile> tiles;
        using (var whole = new RouteWorld(folder, false))
        {
            whole.Track.ReadAll();
            tiles = [.. whole.Track.TileSegments.Where(t => t.Value.Count > 0).Select(t => t.Key).OrderBy(t => t.I).ThenBy(t => t.J)];
        }

        using var world = new RouteWorld(folder, false);
        var track = world.Track;
        var lines = new List<string>();
        foreach (var at in tiles.Concat(tiles.AsEnumerable().Reverse()))
        {
            do
            {
                track.Stream(at, 2, () => []);
                Thread.Sleep(1);
            } while (track.Reading > 0);
            track.Stream(at, 2, () => []);
            track.BridgesRound(at, none);
            track.SegmentsNear(at);
            lines.Add($"{at.I},{at.J}: " + string.Join("; ", track.BridgesRound(at, none).Select(b =>
                $"{b.Run[0].Segment.Id} {b.From:R} {b.To:R} {b.Set} {b.Type} {b.Across} {b.Clear?.Length} {b.Piers?.Length}").Order(StringComparer.Ordinal)));
        }

        File.WriteAllLines(to, lines);
        Console.WriteLine($"{lines.Count} written, {lines.Count(l => l.Contains(" True ") || l.Contains(" False "))} with bridges");
        return 0;
    }

    /// A tile's paint packed in the background while it's being painted, and the rows painted since packed again over it, as TerrainCover
    /// does: the same as packed whole once it's done. The tile with the most track (read only: nothing's saved).
    public static int Paint()
    {
        var run = new Run("flight-paint");
        var most = Directory.GetFiles(TileFiles.TilesFolder, "Trackbed.bin", SearchOption.AllDirectories).MaxBy(p => new FileInfo(p).Length)!;
        var at = Path.GetFileName(Path.GetDirectoryName(most)!)["Tile_".Length..].Split('_');
        var edits = TerrainSource.Edits.Find(new Tile(int.Parse(at[0]), int.Parse(at[1])))!;
        const int cells = TileEdits.GroundCells, row = cells * TileEdits.Words;
        var (random, wrong, during) = (new Random(7), 0, 0);
        var (kept, whole) = (new uint[row * cells], new uint[row * cells]);
        for (var n = 0; n < 12; n++)
        {
            edits.TakePaintRows();
            var version = edits.PaintVersion;
            var work = Task.Run(() => edits.Pack(0, cells - 1, kept));
            while (!work.IsCompleted)
            {
                var (x0, z0) = (random.Next(cells - 40), random.Next(cells - 40));
                for (var z = z0; z < z0 + 40; z++)
                    for (var x = x0; x < x0 + 40; x++)
                        edits.Ground.At(x, z, null).Set(random.Next(12), random.Next(256));
                edits.Painted(z0, z0 + 39);
                during++;
                Thread.Sleep(3);
            }

            if (edits.PaintVersion != version && edits.TakePaintRows() is var (a, b))
                edits.Pack(a, b, kept.AsSpan(a * row, (b - a + 1) * row));
            edits.Pack(0, cells - 1, whole);
            wrong += kept.AsSpan().SequenceEqual(whole) ? 0 : 1;
        }

        run.Check(wrong == 0 && during > 12, $"12 packings with {during} strokes painted meanwhile: {wrong} not as packed whole");
        run.Write();
        return run.Passed ? 0 : 1;
    }

    /// The tunnels kept for each tile against worked out afresh, streamed over the whole route and back.
    public static int Tunnels(string folder)
    {
        var run = new Run("flight-tunnels");
        var fresh = typeof(TrackNetwork).GetMethod("TunnelsNear", Any, [typeof(Tile), typeof(HashSet<Tile>)])!;
        using var world = new RouteWorld(folder, false);
        var track = world.Track;
        List<Tile> tiles;
        using (var whole = new RouteWorld(folder, false))
        {
            whole.Track.ReadAll();
            tiles = [.. whole.Track.TileSegments.Where(t => t.Value.Count > 0).Select(t => t.Key).OrderBy(t => t.I).ThenBy(t => t.J)];
        }

        static string Text(IEnumerable<TrackTunnel> tunnels) => string.Join("; ", tunnels.Select(t =>
            $"{t.Object.Id} {t.Object.X:R} {t.Object.Y:R} {t.Object.Z:R} {t.Members.Count} {string.Join(',', t.Members.Select(m => $"{m.From:R}-{m.To:R}:{string.Join('.', m.Run.Select(r => r.Segment.Id))}"))}"));
        var (looked, some, wrong) = (0, 0, new List<string>());
        foreach (var at in tiles.Concat(tiles.AsEnumerable().Reverse()))
        {
            do
            {
                track.Stream(at, 1, () => []);
                Thread.Sleep(1);
            } while (track.Reading > 0);
            track.Stream(at, 1, () => []);
            foreach (var tile in track.TileSegments.Keys.ToList())
            {
                var kept = Text(track.TunnelsNear(tile));
                var now = Text((List<TrackTunnel>)fresh.Invoke(track, [tile, new HashSet<Tile>()])!);
                // (Working one out can read in more track: the kept one then asked for again.)
                if (kept != now)
                    kept = Text(track.TunnelsNear(tile));
                looked++;
                some += now.Length > 0 ? 1 : 0;
                if (kept != now)
                    wrong.Add($"{tile.I},{tile.J}: kept {kept} | now {now}");
            }
        }

        foreach (var text in wrong.Take(5))
            run.Note("BAD   " + text);
        run.Check(wrong.Count == 0 && some > 0, $"{looked} looked at, {some} with tunnels, {wrong.Count} not as they are");
        run.Write();
        return run.Passed ? 0 : 1;
    }
}
