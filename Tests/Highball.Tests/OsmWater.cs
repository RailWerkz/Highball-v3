using System.Reflection;
using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;

namespace Highball.Tests;

/// OpenStreetMap's water fetched for some tiles of a copy of a route (HIGHBALL_TEST_ROUTE; never the route itself), as the Tiles window's
/// Fetch water does: what came in counted, its lines' levels checked (falling along them, not buried in the ground), and the editor's 3D
/// view over the longest river and a stream, before (the land cover's water) and after.
public sealed class OsmWater : ITest
{
    public string Name => "osm-water";
    public TimeSpan Longest => TimeSpan.FromMinutes(20);

    private static readonly BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    public IEnumerable<Step> Run(Run run)
    {
        var copy = Environment.GetEnvironmentVariable("HIGHBALL_TEST_ROUTE");
        if (copy is null || !Directory.Exists(copy) || Path.GetFullPath(copy).StartsWith(Path.GetFullPath(RailWerkz.Core.IO.ContentPath.SourceRoot), StringComparison.OrdinalIgnoreCase))
        {
            run.Fail("HIGHBALL_TEST_ROUTE isn't a copy of a route");
            yield break;
        }

        var centre = Environment.GetEnvironmentVariable("HIGHBALL_TEST_TILE")?.Split(',') is [var ci, var cj] ? new Tile(int.Parse(ci), int.Parse(cj)) : new Tile(515, 211);
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        typeof(TileFiles).GetMethod("Use", Any)!.Invoke(null, [copy]);
        if (!Path.GetFullPath(TileFiles.RouteFolder).Equals(Path.GetFullPath(copy), StringComparison.OrdinalIgnoreCase))
        {
            run.Fail($"The route's {TileFiles.RouteFolder}");
            yield break;
        }

        var downloaded = TileFiles.Downloaded();
        var tiles = new List<Tile>();
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
                if (downloaded.ContainsKey(new Tile(centre.I + di, centre.J + dj)))
                    tiles.Add(new Tile(centre.I + di, centre.J + dj));
        foreach (var tile in tiles)
            File.Delete(Path.Combine(TileFiles.FolderOf(tile), WaterTile.FileName));

        // Before: the land cover's water.
        // (Where to look: from OSM's water of the centre tile, fetched once to the side, read and removed before the editor opens.)
        var probe = new WaterFetch([centre]);
        yield return Step.Until(() => probe.Finished, 300, "the centre tile's water");
        var spots = SpotsFromFiles(centre);
        foreach (var step in Editor(run, "before", spots, centre))
            yield return step;

        // The fetch.
        var started = DateTime.UtcNow;
        var fetch = new WaterFetch(tiles);
        yield return Step.Until(() => fetch.Finished, 600, "the water");
        run.Check(fetch.Error is null && fetch.Failed == 0 && fetch.Done == fetch.Total,
            $"Fetched {fetch.Done} of {fetch.Total} tiles in {(DateTime.UtcNow - started).TotalSeconds:0} s, {fetch.Bytes / 1024.0:0} KB ({fetch.Error ?? "no error"})");

        var (rising, buried, points) = (0, 0, 0);
        foreach (var tile in tiles)
        {
            var path = Path.Combine(TileFiles.FolderOf(tile), WaterTile.FileName);
            if (!File.Exists(path))
                continue;
            var water = WaterTile.Read(path);
            run.Note($"NOTE  {TileFiles.NameOf(tile)}: {string.Join(", ", water.Areas.GroupBy(a => a.Kind).Select(g => $"{g.Key} x{g.Count()}"))}; " +
                     $"lakes at {string.Join(" ", water.Areas.Where(a => a.Kind == WaterKind.Lake).Select(a => a.Level.ToString("0.0")).Distinct().Take(8))}; " +
                     $"{string.Join(", ", water.Lines.GroupBy(l => l.Kind).Select(g => $"{g.Key} x{g.Count()}"))}");
            var heights = Heights(tile);
            foreach (var line in water.Lines)
            {
                for (var k = 0; k + 1 < line.Points.Length; k++)
                    rising += line.Points[k + 1].Level > line.Points[k].Level + 0.001f ? 1 : 0;
                foreach (var (x, z, level) in line.Points)
                {
                    if (x < 0 || z < 0 || x >= Tiles.Size || z >= Tiles.Size)
                        continue;
                    points++;
                    var ground = HeightIn(heights, x, z);
                    buried += level < ground - 1f ? 1 : 0;
                }
            }
        }
        run.Note($"NOTE  {points} line points in the tiles: {rising} steps rising, {buried} more than 1 m under the ground (1 m heights)");
        run.Check(rising == 0, "Every line's level falls along it");

        // After: OSM's.
        foreach (var step in Editor(run, "after", spots, centre))
            yield return step;
        run.Pass("Water fetched");
    }

    /// The editor opened over the tiles, each spot shot (name-when), and closed.
    private static IEnumerable<Step> Editor(Run run, string when, List<(string Name, (double X, double Z) At, (double X, double Z) Toward, double Back, double Up, float Pitch)> spots, Tile centre)
    {
        Game.Instance.Push(new EditorScreen());
        yield return Step.Until(() => Game.Instance.Top is EditorScreen, 10, "the editor");
        var editor = (EditorScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld>(editor, "_world");
        yield return Step.For(1.0);
        if (!Peek.Field<bool>(editor, "_world3D"))
            typeof(EditorScreen).GetMethod("SetWorld3D", Any)!.Invoke(editor, [true]);
        yield return Step.Until(() => world.Terrain is not null, 240, "the editor's 3D view");
        var source = world.Terrain!.Source;
        var camera = Peek.Field<Camera>(editor, "_camera");
        var fly = Peek.Field<FlyCamera>(editor, "_fly");
        var middle = source.FromRoute(((centre.I + 0.5) * Tiles.Size, -(centre.J + 0.5) * Tiles.Size));
        camera.Pitch = -1.2f;
        (camera.X, camera.Y, camera.Z) = (middle.X, 1500.0, middle.Z);
        yield return Step.For(2.0);
        yield return Step.Until(() => world.Ready, 240, "the tiles to be read in");

        foreach (var (name, at, toward, back, up, pitch) in spots)
        {
            var (a, b) = (source.FromRoute(at), source.FromRoute(toward));
            var (dx, dz) = (b.X - a.X, b.Z - a.Z);
            var length = Math.Max(Math.Sqrt(dx * dx + dz * dz), 1e-3);
            (dx, dz) = (dx / length, dz / length);
            var (x, z) = (a.X - dx * back, a.Z - dz * back);
            (camera.X, camera.Y, camera.Z) = (x, source.HeightAt(x, z) + up, z);
            fly.Look(MathF.Atan2((float)dx, (float)-dz), pitch, 1f, fly.Speed);
            fly.Stop();
            yield return Step.For(3.0);
            yield return Step.Until(() => world.Ready, 120, "the ground there");
            yield return Step.For(3.0);
            run.Shot($"{when}-{name}");
        }

        Game.Instance.Pop();
        yield return Step.For(2.0);
    }

    /// The spots worked out from the centre tile's OSM water (its Water.bin read and removed).
    private static List<(string Name, (double X, double Z) At, (double X, double Z) Toward, double Back, double Up, float Pitch)> SpotsFromFiles(Tile centre)
    {
        var path = Path.Combine(TileFiles.FolderOf(centre), WaterTile.FileName);
        var spots = new List<(string Name, (double X, double Z) At, (double X, double Z) Toward, double Back, double Up, float Pitch)>();
        if (!File.Exists(path))
            return spots;
        var water = WaterTile.Read(path);
        File.Delete(path);
        var river = water.Lines.Where(l => l.Kind is WaterKind.River or WaterKind.Canal).OrderByDescending(Length).FirstOrDefault();
        var stream = water.Lines.Where(l => l.Kind == WaterKind.Stream).OrderByDescending(Length).FirstOrDefault();
        if (river is not null)
        {
            var (a, b) = Middle(Route(river, centre));
            spots.Add(("river-overview", a, b, 0.0, 700.0, -1.3f));
            spots.Add(("river", a, b, 250.0, 60.0, -0.25f));
            spots.Add(("river-low", a, b, 80.0, 12.0, -0.1f));
        }
        if (stream is not null)
        {
            var (a, b) = Middle(Route(stream, centre));
            spots.Add(("stream", a, b, 60.0, 15.0, -0.3f));
            spots.Add(("stream-above", a, b, 40.0, 120.0, -1.2f));
        }
        spots.Add(("centre", ((centre.I + 0.5) * Tiles.Size, -(centre.J + 0.5) * Tiles.Size), ((centre.I + 0.5) * Tiles.Size, -(centre.J + 0.9) * Tiles.Size), 0.0, 1500.0, -1.2f));
        return spots;
    }

    private static float Length(WaterLine line)
    {
        var sum = 0f;
        for (var k = 0; k + 1 < line.Points.Length; k++)
            sum += MathF.Sqrt(MathF.Pow(line.Points[k + 1].X - line.Points[k].X, 2) + MathF.Pow(line.Points[k + 1].Z - line.Points[k].Z, 2));
        return sum;
    }

    /// A line's points in the route's metres (x east, z south).
    private static WaterLine Route(WaterLine line, Tile tile) =>
        line with { Points = [.. line.Points.Select(p => ((float)(p.X + tile.I * Tiles.Size), (float)(p.Z - (tile.J + 1) * Tiles.Size), p.Level))] };

    /// A line's middle point and the next one along it, in the route's metres.
    private static ((double X, double Z), (double X, double Z)) Middle(WaterLine line)
    {
        var k = Math.Clamp(line.Points.Length / 2, 0, line.Points.Length - 2);
        return ((line.Points[k].X, line.Points[k].Z), (line.Points[k + 1].X, line.Points[k + 1].Z));
    }

    private static float[] Heights(Tile tile)
    {
        using var r = RailWerkz.Core.IO.Files.OpenDeflated(Path.Combine(TileFiles.FolderOf(tile), "Heights.bin"), "HBH1"u8);
        var samples = r.ReadInt32();
        var spacing = r.ReadSingle();
        var heights = new float[samples * samples + 2];
        RailWerkz.Core.IO.Files.ReadExactly(r, heights.AsSpan(0, samples * samples));
        (heights[^2], heights[^1]) = (samples, spacing);
        return heights;
    }

    /// The ground at a point from a tile's north-west corner (x east, z south).
    private static float HeightIn(float[] heights, float x, float z)
    {
        var (samples, spacing) = ((int)heights[^2], heights[^1]);
        var (col, row) = (Math.Clamp((int)(x / spacing), 0, samples - 1), Math.Clamp((int)((Tiles.Size - z) / spacing), 0, samples - 1));
        return heights[row * samples + col];
    }
}
