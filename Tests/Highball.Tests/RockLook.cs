using System.Reflection;
using Brutal.Numerics;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The rocks on the ground (Vegetation.Rocks.cs) as the game draws them, with no window (OffScreen), on the real route's land (only read): where they
/// lie thickest in a tile found by growing it, how many there are and how long that takes, then pictures from near to far.
///   rock-look dry      the desert mountains     rock-look shore    a wooded tile with water in it
///   rock-look time     the desert's, at 3440 x 1440, with the rocks and without: what they cost the GPU
public static class RockLook
{
    public const string Name = "rock-look";
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;

    public static int Check(string[] args)
    {
        var what = args.ElementAtOrDefault(0) ?? "dry";
        var time = what == "time";
        var size = time ? new int2(3440, 1440) : new int2(1720, 720);
        var run = new Run($"{Name}-{what}");
        RailWerkz.Core.IO.ContentPath.AppName = "Highball";
        var s = Settings.Current;
        (s.GrassDensity, s.TreeDensity, s.TreeDistance, s.AntiAliasing, s.Upscaling, s.FrameGenerator, s.FieldOfView, s.ViewDistance) = (3, 3, 3, 0, 0, 0, 45f, 40233.6f);
        (s.ShadowDistance, s.AmbientOcclusion, s.AutoExposure, s.Exposure, s.Bloom, s.GodRays, s.LensFlare, s.Clouds) = (3000f, 0, false, 1.25f, false, false, false, "Clear");
        (s.SkyYear, s.WeatherMode, s.Temperature, s.Humidity, s.WindSpeed, s.WindDirection, s.Precipitation, s.SnowCover, s.Fog) = (2028, "Fixed", 15f, 0.3f, 4f, 180f, "None", 0f, 0f);
        (s.SkyMonth, s.SkyDay, s.SkyHour) = (7, 27, 16.1f);
        OffScreen.Start(size);
        var known = TileFiles.Known();
        var place = what == "shore" ? Shore(known) : new Tile(-955, -137);
        run.Note($"      tile {place.I} {place.J}");
        var source = TerrainSource.Open(known).Result;
        var terrain = new Terrain(source) { ViewLimit = 12000.0, DetailFactor = Quality.TerrainDetail };
        var renderer = new WorldRenderer();
        renderer.Sky.SetViewLimit(40000f);
        var (lat, lon) = Tiles.Inverse((place.I + 0.5) * Tiles.Size, (place.J + 0.5) * Tiles.Size);
        LocalTime.UseRoute(lat, lon);
        var lighting = new Lighting(renderer, lat, lon, Tiles.Convergence(lon));
        var camera = new Camera();
        var (cx, cz) = source.FromRoute(((place.I + 0.5) * Tiles.Size, -(place.J + 0.5) * Tiles.Size));
        var vegetation = Peek.Field<Vegetation>(renderer, "_vegetation");

        byte[]? Draw(double x, double z, double up, float yaw, float pitch, int frames, bool picture = true)
        {
            (camera.X, camera.Z, camera.Yaw, camera.Pitch) = (x, z, yaw, pitch);
            byte[]? made = null;
            for (var k = 0; k < frames; k++)
            {
                camera.Y = source.HeightAt(x, z) + up;
                lighting.Apply();
                var forward = camera.Forward;
                terrain.Facing = (forward.X, forward.Z);
                terrain.Update(camera.X, camera.Y, camera.Z);
                made = OffScreen.Frame(renderer, camera, terrain, size, picture && k == frames - 1);
            }

            return made;
        }

        void Settle(double x, double z, float yaw)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var calm = 0;
            while (clock.Elapsed.TotalSeconds < (Peek.Field<bool>(vegetation, "_loaded") ? 45 : 200) && calm < 20)
            {
                Draw(x, z, 2.0, yaw, 0f, 1, false);
                calm = terrain.Settled && renderer.PlantsLoading == 0 && renderer.PaintPacking == 0 && Peek.Field<int>(vegetation, "_building") == 0 ? calm + 1 : 0;
                Thread.Sleep(2);
            }

            if (calm < 20)
                run.Fail("the world never settled");
        }

        Settle(cx, cz, 0f);

        // The tile grown, as its cells are, with the rocks and without.
        var type = typeof(Vegetation);
        var all = (Array)type.GetField("All", Any)!.GetValue(null)!;
        var first = all.Length - 4;
        var present = Peek.Field<bool[]>(vegetation, "_present");
        run.Check(Enumerable.Range(first, 4).All(k => present[k]), "the four kinds of rock are loaded");
        var tile = Tiles.Under(cx, cz);
        var data = source.TilesHeld[tile];
        var route = source.Route(tile);
        var keyType = type.GetNestedType("CellKey", Any)!;
        var grow = type.GetMethod("Grow", Any)!;
        (List<PlantInstance> Rocks, double Ms, ulong Others) GrowAll(bool rocks)
        {
            var have = (bool[])present.Clone();
            for (var k = first; k < have.Length; k++)
                have[k] &= rocks;
            var found = new List<PlantInstance>();
            var others = 0UL;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (x0, z0) = ((int)Math.Floor(cx / 2048.0) * 16, (int)Math.Floor(cz / 2048.0) * 16);
            for (var j = 0; j < 16; j++)
                for (var i = 0; i < 16; i++)
                {
                    var key = Activator.CreateInstance(keyType, false, 0, x0 + i, z0 + j);
                    var (instances, _) = ((PlantInstance[], int[]))grow.Invoke(null, [key, data, data.Edits, route, source.Quads, have, Peek.Field<float[]>(vegetation, "_sizes"), 1f, 1f])!;
                    foreach (var p in instances)
                        if ((int)p.Look.W % 64 >= first)
                            found.Add(p);
                        else
                            others = others * 31 + (ulong)p.Place.GetHashCode();
                }

            return (found, watch.Elapsed.TotalMilliseconds / 256, others);
        }

        GrowAll(true);
        var (rocks, with, plants) = GrowAll(true);
        var (_, without, plantsBefore) = GrowAll(false);
        run.Check(plants == plantsBefore, "the trees and bushes stand exactly where they did without the rocks");
        run.Note($"      a 128 m cell grown in {with:0.00} ms, {without:0.00} without rocks; in the tile " + string.Join(", ", Enumerable.Range(first, 4).Select(k => $"{rocks.Count(r => (int)r.Look.W % 64 == k)} {all.GetValue(k)!.GetType().GetProperty("Name")!.GetValue(all.GetValue(k))}")));
        if (!run.Check(rocks.Count > 0, "rocks lie in it"))
            return End();

        // (Bunches: a boulder with the most rocks close by; not two near each other.)
        bool Big(PlantInstance p) => (int)p.Look.W % 64 - first < 2;
        var near = rocks.Where(p => Math.Abs(Camera.Wrap(cx) - p.Place.X) < 900 && Math.Abs(Camera.Wrap(cz) - p.Place.Z) < 900).ToList();
        double Off(PlantInstance a, PlantInstance b) => Math.Sqrt((a.Place.X - b.Place.X) * (a.Place.X - b.Place.X) + (a.Place.Z - b.Place.Z) * (a.Place.Z - b.Place.Z));
        var spots = new List<PlantInstance>();
        foreach (var p in near.Where(Big).OrderByDescending(p => near.Count(q => Off(p, q) < 5) + 6 * near.Count(q => Big(q) && Off(p, q) < 6)))
            if (spots.All(q => Off(p, q) > 60) && spots.Count < 3)
                spots.Add(p);

        void Save(string name, byte[] pixels) => File.WriteAllBytes(Path.Combine(run.Folder, name + ".png"), WorldPicture.Png((OffScreen.PictureSize, false, pixels)));
        for (var k = 0; k < (time ? 1 : spots.Count); k++)
        {
            var (x, z) = (cx + spots[k].Place.X - Camera.Wrap(cx), cz + spots[k].Place.Z - Camera.Wrap(cz));
            // (From below it, so the bank's behind it.)
            var (gx, gz) = (source.HeightAt(x + 4, z) - source.HeightAt(x - 4, z), source.HeightAt(x, z + 4) - source.HeightAt(x, z - 4));
            var yaw = (float)Math.Atan2(gx, -gz);
            foreach (var away in time ? [30.0] : k == 0 ? new[] { 7.0, 25.0, 90.0 } : [9.0])
            {
                var (ex, ez) = (x - Math.Sin(yaw) * away, z + Math.Cos(yaw) * away);
                var up = away < 10 ? 1.7 : 3.0;
                var eye = source.HeightAt(ex, ez) + up;
                var pitch = (float)Math.Atan2(source.HeightAt(x, z) + 0.5 - eye, away);
                Settle(ex, ez, yaw);
                if (!time)
                {
                    Save($"spot{k + 1}-{away:000}m", Draw(ex, ez, up, yaw, pitch, 4)!);
                    continue;
                }

                var medians = new List<string>();
                foreach (var shown in new[] { true, false, true, false })
                {
                    for (var r = first; r < present.Length; r++)
                        present[r] = shown;
                    foreach (var cell in (System.Collections.IEnumerable)type.GetField("_cells", Any)!.GetValue(vegetation)! is System.Collections.IDictionary cells ? cells.Values.Cast<object>() : [])
                        Peek.Set(cell, "Stale", true);
                    Settle(ex, ez, yaw);
                    OffScreen.Timed();
                    Draw(ex, ez, up, yaw, pitch, 80, false);
                    var timed = OffScreen.Timed().GroupBy(t => $"{t.Owner}").ToDictionary(g => g.Key, g => g.Select(t => t.Milliseconds).Order().ElementAt(g.Count() / 2));
                    medians.Add((shown ? "with rocks    " : "without rocks ") + string.Join(", ", timed.Where(t => t.Key is "Vegetation" or "Vegetation culling" or "Shadows").Select(t => $"{t.Key} {t.Value:0.00} ms")) + $", all {timed.Values.Sum():0.00} ms; {Peek.Field<long[]>(vegetation, "_speciesTotal").Skip(first).Sum()} rocks round the camera");
                }

                foreach (var line in medians)
                    run.Note("      " + line);
            }
        }

        return End();

        int End()
        {
            run.Write();
            Environment.Exit(run.Passed ? 0 : 1);
            return 0;
        }
    }

    /// A tile with some water, mostly woods, its neighbours downloaded, near the Midwest's middle.
    private static Tile Shore(Dictionary<Tile, TileFiles.TileEntry> known)
    {
        var read = typeof(TerrainSource).GetMethod("ReadCover", Any)!;
        var (best, most, gate) = (new Tile(0, 0), -1.0, new object());
        Parallel.ForEach(known.Keys.Where(t => Math.Abs(t.I - 500) < 14 && Math.Abs(t.J - 216) < 14), t =>
        {
            if (Enumerable.Range(0, 9).Any(k => !known.ContainsKey(new Tile(t.I + k % 3 - 1, t.J + k / 3 - 1))) || read.Invoke(null, [TileFiles.FolderOf(t)]) is not byte[] cover)
                return;
            var water = cover.Count(c => c == 80) / (double)cover.Length;
            var score = water is > 0.04 and < 0.35 ? cover.Count(c => c is 10 or 30) / (double)cover.Length : 0;
            lock (gate)
                if (score > most)
                    (best, most) = (t, score);
        });
        return best;
    }
}
