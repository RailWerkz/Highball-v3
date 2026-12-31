using System.Reflection;
using Brutal.Numerics;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The dead wood (Vegetation.DeadWood.cs) as the game draws it, with no window (OffScreen), on the real route's land (only read): how much there is, whether
/// it lies on its ground and clear of the trees, how long it takes to grow, then pictures of each kind.
///   dead-look woods    a wooded tile in the Midwest      dead-look west    a wooded one in the West
///   dead-look time     the Midwest's, at 3440 x 1440, with it and without: what it costs the GPU
public static class DeadLook
{
    public const string Name = "dead-look";
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;

    public static int Check(string[] args)
    {
        var what = args.ElementAtOrDefault(0) ?? "woods";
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
        var place = Wooded(known, what == "west" ? (-1000, -137, 60) : (500, 216, 14));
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

        var standing = new List<PlantInstance>();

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
        var first = all.Length - 12;
        var present = Peek.Field<bool[]>(vegetation, "_present");
        run.Check(Enumerable.Range(first, 8).All(k => present[k]), "the eight kinds of dead wood are loaded");
        var tile = Tiles.Under(cx, cz);
        var data = source.TilesHeld[tile];
        var route = source.Route(tile);
        var keyType = type.GetNestedType("CellKey", Any)!;
        var grow = type.GetMethod("Grow", Any)!;
        (List<PlantInstance> Rocks, double Ms, ulong Others) GrowAll(bool rocks)
        {
            var have = (bool[])present.Clone();
            for (var k = first; k < first + 8; k++)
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
                        if ((int)p.Look.W % 64 is var its && its >= first && its < first + 8)
                            found.Add(p);
                        else
                            others = others * 31 + (ulong)p.Place.GetHashCode();
                }

            return (found, watch.Elapsed.TotalMilliseconds / 256, others);
        }

        GrowAll(true);
        var (dead, with, plants) = GrowAll(true);
        var (_, without, plantsBefore) = GrowAll(false);
        string NameOf(int k) => $"{all.GetValue(k)!.GetType().GetProperty("Name")!.GetValue(all.GetValue(k))}";
        run.Check(plants == plantsBefore, "the trees, bushes and rocks stand exactly where they did without it");
        var cover = data.Cover!;
        var woods = cover.Count(c => c == 10) * 64 / 10000.0;
        run.Note($"      a 128 m cell grown in {with:0.00} ms, {without:0.00} without it; {woods:0} ha of woods in the tile; for each: " + string.Join(", ", Enumerable.Range(first, 8).Select(k => $"{NameOf(k)} {dead.Count(r => (int)r.Look.W % 64 == k) / woods:0.00}")));
        if (!run.Check(dead.Count > 0, "there's dead wood in it"))
            return End();

        // (A fallen one's ends, turned and leaned as rock.vert does: how far its line's off the ground there.)
        var worst = 0.0;
        foreach (var p in dead.Where(p => (int)p.Look.W % 64 - first is 3 or 4))
        {
            var random = p.Look.W - MathF.Floor(p.Look.W);
            var turn = random * 37.7f;
            turn = (turn - MathF.Floor(turn)) * MathF.Tau;
            var up = new System.Numerics.Vector3(p.Look.Y, MathF.Sqrt(1f - p.Look.Y * p.Look.Y - p.Look.Z * p.Look.Z), p.Look.Z);
            var along = System.Numerics.Vector3.Normalize(new(up.Y, -up.X, 0f));
            var over = System.Numerics.Vector3.Cross(along, up);
            foreach (var end in (int)p.Look.W % 64 - first == 3 ? new[] { -7.2f, 0f, 6.5f } : [-4.6f, 0f, 5.1f])
            {
                var off = (along * MathF.Cos(turn) + over * MathF.Sin(turn)) * (end * p.Place.W);
                worst = Math.Max(worst, Math.Abs(p.Place.Y + off.Y - source.HeightAt(cx + Camera.Wrap(p.Place.X - Camera.Wrap(cx)) + off.X, cz + Camera.Wrap(p.Place.Z - Camera.Wrap(cz)) + off.Z)));
            }
        }

        run.Check(worst < 0.45, $"the fallen ones lie on the ground, end to end (the worst {worst:0.00} m off it)");

        // (What stands or lies low: how far the ground a metre round it is over or under the plane it's square to.)
        double Ground(PlantInstance p, double dx, double dz) => source.HeightAt(cx + Camera.Wrap(p.Place.X - Camera.Wrap(cx)) + dx, cz + Camera.Wrap(p.Place.Z - Camera.Wrap(cz)) + dz);
        foreach (var k in new[] { 6, 7 })
        {
            var its = dead.Where(p => (int)p.Look.W % 64 - first == k).Select(p =>
            {
                var up = MathF.Sqrt(1f - p.Look.Y * p.Look.Y - p.Look.Z * p.Look.Z);
                return Enumerable.Range(0, 8).Select(a => (Math.Cos(a * Math.PI / 4), Math.Sin(a * Math.PI / 4))).Select(d => Ground(p, d.Item1, d.Item2) - p.Place.Y + (p.Look.Y * d.Item1 + p.Look.Z * d.Item2) / up).ToArray();
            }).ToList();
            var (over, under) = (its.Max(i => i.Max()), its.Min(i => i.Min()));
            run.Check(over < 0.2 && under > -0.2, $"{NameOf(first + k)}: the ground round it within 0.2 m of where it lies (at most {over:0.00} over, {-under:0.00} under)");
        }

        void Save(string name, byte[] pixels) => File.WriteAllBytes(Path.Combine(run.Folder, name + ".png"), WorldPicture.Png((OffScreen.PictureSize, false, pixels)));
        var near = dead.Where(p => Math.Abs(Camera.Wrap(cx) - p.Place.X) < 900 && Math.Abs(Camera.Wrap(cz) - p.Place.Z) < 900).ToList();
        double Off(PlantInstance a, PlantInstance b) => Math.Sqrt((a.Place.X - b.Place.X) * (a.Place.X - b.Place.X) + (a.Place.Z - b.Place.Z) * (a.Place.Z - b.Place.Z));
        // (Each kind: the one with the most other dead wood by it, seen from where the ground's most open.)
        (double X, double Z, float Yaw) From(PlantInstance p, double away)
        {
            var (x, z) = (cx + p.Place.X - Camera.Wrap(cx), cz + p.Place.Z - Camera.Wrap(cz));
            var trees = Trees().Where(t => Off(t, p) < away + 8).ToList();
            var best = (X: x, Z: z, Yaw: 0f, Score: -1e9);
            for (var k = 0; k < 24; k++)
            {
                var yaw = (float)(k * Math.Tau / 24);
                var (ex, ez) = (x - Math.Sin(yaw) * away, z + Math.Cos(yaw) * away);
                var clear = trees.Select(t =>
                {
                    var (tx, tz) = (t.Place.X - p.Place.X, t.Place.Z - p.Place.Z);
                    var (dx, dz) = (-Math.Sin(yaw) * away, Math.Cos(yaw) * away);
                    var f = Math.Clamp((tx * dx + tz * dz) / (away * away), 0.0, 1.0);
                    return Math.Sqrt(Math.Pow(tx - dx * f, 2) + Math.Pow(tz - dz * f, 2));
                }).DefaultIfEmpty(9.0).Min();
                if (Math.Min(clear, 5.0) + (Math.Cos(yaw - 4.4) + 1) * 0.6 is var score && score > best.Score)
                    best = (ex, ez, yaw, score);
            }

            return (best.X, best.Z, best.Yaw);
        }

        List<PlantInstance> Trees()
        {
            if (standing.Count == 0)
            {
                var (x0, z0) = ((int)Math.Floor(cx / 2048.0) * 16, (int)Math.Floor(cz / 2048.0) * 16);
                for (var j = 0; j < 16; j++)
                    for (var i = 0; i < 16; i++)
                        standing.AddRange((((PlantInstance[], int[]))grow.Invoke(null, [Activator.CreateInstance(keyType, false, 0, x0 + i, z0 + j), data, data.Edits, route, source.Quads, present, Peek.Field<float[]>(vegetation, "_sizes"), 1f, 1f])!).Item1.Where(p => (int)p.Look.W % 64 < 44));
            }

            return standing;
        }

        if (time)
        {
            var (ex, ez, yaw) = From(near.OrderByDescending(p => near.Count(q => Off(p, q) < 60)).First(), 12);
            Settle(ex, ez, yaw);
            foreach (var shown in new[] { true, false, false, true, true, false, false, true })
            {
                for (var r = first; r < first + 8; r++)
                    present[r] = shown;
                foreach (var cell in (System.Collections.IEnumerable)type.GetField("_cells", Any)!.GetValue(vegetation)! is System.Collections.IDictionary cells ? cells.Values.Cast<object>() : [])
                    Peek.Set(cell, "Stale", true);
                Settle(ex, ez, yaw);
                OffScreen.Timed();
                Draw(ex, ez, 2.0, yaw, 0f, 80, false);
                var timed = OffScreen.Timed().GroupBy(t => $"{t.Owner}").ToDictionary(g => g.Key, g => g.Select(t => t.Milliseconds).Order().ElementAt(g.Count() / 2));
                run.Note("      " + (shown ? "with it    " : "without it ") + string.Join(", ", timed.Where(t => t.Key is "Vegetation" or "Vegetation culling" or "Shadows").Select(t => $"{t.Key} {t.Value:0.00} ms")) + $", all {timed.Values.Sum():0.00} ms; {Peek.Field<long[]>(vegetation, "_speciesTotal").Skip(first).Take(8).Sum()} pieces round the camera");
            }

            return End();
        }

        for (var k = 0; k < 8; k++)
        {
            var kind = near.Where(p => (int)p.Look.W % 64 == first + k).OrderByDescending(p => near.Count(q => Off(p, q) < 12)).ToList();
            if (kind.Count == 0)
                continue;
            var away = k < 3 ? 22.0 : k == 3 ? 13.0 : k == 4 ? 9.0 : 5.0;
            var (ex, ez, yaw) = From(kind[0], away);
            var (up, tall) = (1.7, k < 2 ? 7.0 : k == 2 ? 4.0 : 0.6);
            Settle(ex, ez, yaw);
            var pitch = (float)Math.Atan2(kind[0].Place.Y + tall - source.HeightAt(ex, ez) - up, away);
            Save($"{k + 1}-{NameOf(first + k)}", Draw(ex, ez, up, yaw, pitch, 4)!);
            // (And from its sunny side, whatever stands in the way.)
            var sun = renderer.Sky.SunDirection;
            var bright = (float)Math.Atan2(-sun.X, sun.Z);
            var (sx, sz) = (kind[0].Place.X - Camera.Wrap(cx) + cx + Math.Sin(-bright) * away * 0.8, kind[0].Place.Z - Camera.Wrap(cz) + cz + Math.Cos(bright) * away * 0.8);
            Save($"{k + 1}-sunny", Draw(sx, sz, up, bright, (float)Math.Atan2(kind[0].Place.Y + tall - source.HeightAt(sx, sz) - up, away * 0.8), 30)!);
            if (k is 1 or 3)
                Save($"{k + 1}-air", Draw(ex - Math.Sin(yaw) * 60, ez + Math.Cos(yaw) * 60, 45.0, yaw, -0.5f, 30)!);
        }

        return End();

        int End()
        {
            run.Write();
            Environment.Exit(run.Passed ? 0 : 1);
            return 0;
        }
    }

    /// The most wooded tile, its neighbours downloaded, so near a place (its woods not all: an edge or two to see).
    private static Tile Wooded(Dictionary<Tile, TileFiles.TileEntry> known, (int I, int J, int Within) round)
    {
        var read = typeof(TerrainSource).GetMethod("ReadCover", Any)!;
        var (best, most, gate) = (new Tile(0, 0), -1.0, new object());
        Parallel.ForEach(known.Keys.Where(t => Math.Abs(t.I - round.I) < round.Within && Math.Abs(t.J - round.J) < round.Within), t =>
        {
            if (Enumerable.Range(0, 9).Any(k => !known.ContainsKey(new Tile(t.I + k % 3 - 1, t.J + k / 3 - 1))) || read.Invoke(null, [TileFiles.FolderOf(t)]) is not byte[] cover)
                return;
            var woods = cover.Count(c => c == 10) / (double)cover.Length;
            lock (gate)
                if (woods < 0.9 && woods > most)
                    (best, most) = (t, woods);
        });
        return best;
    }
}
