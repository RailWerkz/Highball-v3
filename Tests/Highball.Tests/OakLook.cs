using System.Collections;
using System.Reflection;
using Brutal.Numerics;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The two test oaks, SpeedTree's and our own RW Oak (Plans/SpeedTreeOak.md), and our bur oak, drawn as the game draws them with no window (OffScreen), on a farmland tile of
/// the real route: only read, its paint put on in memory and never saved.
///   oak-look look <summer|autumn>   a stand of each side by side (RW Oak and SpeedTree's), from near to far, with the sun and against it
///   oak-look levels <rw|oak|ours>    each version drawn from the same place, and on both sides of where its impostor takes over: how much it covers, how bright it is
///   oak-look paints                 what each vegetation paint grows, and the land unpainted: each test oak only from its own
///   oak-look time <rw|oak|ours|none>        a wood of one of them, all round the camera, timed
///   oak-look woods <mixed|conifer|leafy|each>   (each: every kind of tree by itself, from the air, its last model then its impostor all the way: how much each covers and how bright it is; names after it: only those; against: into the sun) whole woods as the game's played: drawn half size and built up over frames, from the track and from the air, and each frame before that alone
/// look, levels ours and time ours take a tree's name after that (elm, white_pine...): that one in our bur oak's place, by itself in look.
public static class OakLook
{
    public const string Name = "oak-look";
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;
    private const byte Deciduous = 3;

    public static int Check(string[] args)
    {
        var (what, which) = (args.ElementAtOrDefault(0) ?? "look", args.ElementAtOrDefault(1) ?? "summer");
        var subject = args.ElementAtOrDefault(2);
        var size = what == "time" ? new int2(3440, 1440) : what == "woods" ? new int2(1280, 604) : new int2(1720, 720);
        var run = new Run($"{Name}-{what}-{which}{(subject is null || what == "woods" ? "" : "-" + subject)}");
        RailWerkz.Core.IO.ContentPath.AppName = "Highball";
        var s = Settings.Current;
        (s.GrassDensity, s.TreeDistance, s.AntiAliasing, s.Upscaling, s.FrameGenerator, s.FieldOfView, s.ViewDistance) = (3, 3, 0, 0, 0, 45f, 40233.6f);
        (s.ShadowDistance, s.AmbientOcclusion, s.AutoExposure, s.Exposure, s.Bloom, s.GodRays, s.LensFlare, s.Clouds) = (3000f, 0, false, 1.25f, false, false, false, "Clear");
        (s.SkyYear, s.WeatherMode, s.Temperature, s.Humidity, s.WindSpeed, s.WindDirection, s.Precipitation, s.SnowCover, s.Fog) = (2028, "Fixed", 15f, 0.3f, 4f, 180f, "None", 0f, 0f);
        (s.SkyMonth, s.SkyDay, s.SkyHour) = which == "autumn" ? (10, 18, 15f) : (7, 27, 16.1f);
        if (what == "woods")
            (s.AntiAliasing, s.Upscaling, s.TreeDensity, s.SkyMonth, s.SkyDay, s.SkyHour) = (1, 3, 1, 7, 27, 16.5f);
        OffScreen.Start(size);
        var known = TileFiles.Known();
        var (field, _) = ((Tile, double))typeof(GrassLook).GetMethod("Field", Any)!.Invoke(null, [known])!;
        var source = TerrainSource.Open(known).Result;
        var terrain = new Terrain(source) { ViewLimit = 12000.0, DetailFactor = Quality.TerrainDetail };
        var renderer = new WorldRenderer();
        renderer.Sky.SetViewLimit(40000f);
        var (lat, lon) = Tiles.Inverse((field.I + 0.5) * Tiles.Size, (field.J + 0.5) * Tiles.Size);
        LocalTime.UseRoute(lat, lon);
        var lighting = new Lighting(renderer, lat, lon, Tiles.Convergence(lon));
        var camera = new Camera();
        var (cx, cz) = source.FromRoute(((field.I + 0.5) * Tiles.Size, -(field.J + 0.5) * Tiles.Size));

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
            while (clock.Elapsed.TotalSeconds < (Peek.Field<bool>(Peek.Field<Vegetation>(renderer, "_vegetation"), "_loaded") ? 60 : 240) && calm < 20)
            {
                Draw(x, z, 10.0, yaw, 0f, 1, false);
                calm = terrain.Settled && renderer.PlantsLoading == 0 && renderer.PaintPacking == 0 && Peek.Field<int>(Peek.Field<Vegetation>(renderer, "_vegetation"), "_building") == 0 ? calm + 1 : 0;
                Thread.Sleep(2);
            }

            if (calm < 20)
                run.Fail("the world never settled");
        }

        Settle(cx, cz, 0f);
        var vegetation = Peek.Field<Vegetation>(renderer, "_vegetation");
        var all = (Array)typeof(Vegetation).GetField("All", Any)!.GetValue(null)!;
        string NameOf(int k) => (string)all.GetValue(k)!.GetType().GetProperty("Name")!.GetValue(all.GetValue(k))!;
        var rw = Enumerable.Range(0, all.Length).First(k => NameOf(k) == "rw_oak");
        var (oak, bur) = (Enumerable.Range(0, all.Length).First(k => NameOf(k) == "speedtree_oak"), Enumerable.Range(0, all.Length).First(k => NameOf(k) == (subject ?? "bur_oak")));
        // (A conifer grows from its own paint; one of dry or wet land anywhere here.)
        var grows = all.GetValue(bur)!;
        var Ours = (bool)grows.GetType().GetProperty("Conifer")!.GetValue(grows)! ? (byte)4 : Deciduous;
        grows.GetType().GetField("<Habitat>k__BackingField", Any)!.SetValue(grows, Enum.ToObject(grows.GetType().GetProperty("Habitat")!.PropertyType, 0));
        // (Deciduous trees painted grow only bur oaks here: the other broadleaves taken for not loaded.)
        var present = Peek.Field<bool[]>(vegetation, "_present");
        if (!present[rw] || !present[oak] || !present[bur])
            run.Fail("one of the oaks isn't loaded");
        for (var k = 0; k < present.Length; k++)
            present[k] &= what is "paints" or "woods" || k == oak || k == bur || k == rw;

        // The land about cleared, then painted by a rule (metres from the middle).
        void Paint(double reach, Func<double, double, byte> kindAt)
        {
            const double Cell = TileEdits.VegetationCell;
            var touched = new HashSet<TileEdits>();
            for (var gz = Math.Floor((cz - reach) / Cell); gz * Cell < cz + reach; gz++)
                for (var gx = Math.Floor((cx - reach) / Cell); gx * Cell < cx + reach; gx++)
                {
                    var (x, z) = ((gx + 0.5) * Cell, (gz + 0.5) * Cell);
                    var tile = Tiles.Under(x, z);
                    var edits = source.EditsOf(tile);
                    var (tx, tz) = ((int)((x - Math.Floor(x / Tiles.Size) * Tiles.Size) / Cell), (int)((z - Math.Floor(z / Tiles.Size) * Tiles.Size) / Cell));
                    ref var cell = ref edits.Vegetation.At(tx, tz, null);
                    (cell.Kind, cell.Density) = (kindAt(x - cx, z - cz), 255);
                    touched.Add(edits);
                }

            foreach (var edits in touched)
                edits.Painted(0, TileEdits.GroundCells - 1);
            TerrainSource.Edits.PaintChanged();
        }

        void Save(string name, byte[] pixels) => File.WriteAllBytes(Path.Combine(run.Folder, name + ".png"), WorldPicture.Png((OffScreen.PictureSize, false, pixels)));

        lighting.Apply();
        var sun = renderer.Sun;
        var toSun = MathF.Atan2(sun.X, -sun.Z);
        // (Along the way to the sun, and across it to the right of someone facing it.)
        double Along(double x, double z) => x * Math.Sin(toSun) - z * Math.Cos(toSun);
        double Across(double x, double z) => x * Math.Cos(toSun) + z * Math.Sin(toSun);
        const byte Grass = 1;
        if (what == "look")
        {
            // (A stand of each, 60 m wide and 30 deep: RW Oak on the right with the sun behind the camera, on the left against it.)
            Paint(900, (x, z) => Math.Abs(Along(x, z)) < 15 && Math.Abs(Across(x, z)) is > 8 and < 68 ? subject is not null ? Ours : Across(x, z) > 0 ? TileEdits.SpeedTreeOak : TileEdits.RwOak : Grass);
            foreach (var (way, side) in new[] { ("sunlit", 1), ("against-sun", -1) })
                foreach (var away in new[] { 12.0, 45.0, 100.0, 300.0, 600.0 })
                {
                    var yaw = side > 0 ? toSun + MathF.PI : toSun;
                    var (x, z) = (cx + Math.Sin(toSun) * side * (15 + away), cz - Math.Cos(toSun) * side * (15 + away));
                    s.FieldOfView = MathF.Min(45f, 114.6f * MathF.Atan(32f / (float)(away + 15)));
                    Settle(x, z, yaw);
                    Save($"{way}-{away:000}m", Draw(x, z, 2.5, yaw, away < 20 ? 0.12f : 0.035f, 4)!);
                }
        }
        else if (what == "woods")
        {
            // (Woods all round but a clearing along the way looked, as a yard and the line out of it.)
            var yaw = toSun + (args.Contains("against") ? 0f : MathF.PI * 0.75f);
            var (fx, fz) = (Math.Sin(yaw), -Math.Cos(yaw));
            double Off(double x, double z) => Math.Abs(x * fz - z * fx);
            if (which == "each")
            {
                s.FieldOfView = 2f * MathF.Atan(MathF.Tan(22.5f * MathF.PI / 180f) * 604f / 1276f) * 180f / MathF.PI;
                Paint(1100, (_, _) => Grass);
                Settle(cx, cz, yaw);
                var bare = Draw(cx, cz, 160.0, yaw, -0.31f, 24)!;
                var levels = Peek.Field<IList>(vegetation, "_levels").Cast<object>().ToList();
                object Of(object level, string name) => level.GetType().GetProperty(name)!.GetValue(level)!;
                void Put(object level, string name, float value) => level.GetType().GetField($"<{name}>k__BackingField", Any)!.SetValue(level, value);
                for (var k = 0; k < all.Length; k++)
                {
                    if (args.Length > (args.Contains("against") ? 3 : 2) && !args[2..].Contains(NameOf(k)))
                        continue;
                    var its = all.GetValue(k)!;
                    if (its.GetType().GetProperty("Group")!.GetValue(its)!.ToString() != "Tree" || k == rw || k == oak)
                        continue;
                    for (var j = 0; j < present.Length; j++)
                        present[j] = j == k;
                    its.GetType().GetField("<Habitat>k__BackingField", Any)!.SetValue(its, Enum.ToObject(its.GetType().GetProperty("Habitat")!.PropertyType, 0));
                    var kind = (bool)its.GetType().GetProperty("Conifer")!.GetValue(its)! ? (byte)4 : Deciduous;
                    Paint(1100, (x, z) => x * fx + z * fz is > 250 and < 950 && Off(x, z) < 260 ? kind : Grass);
                    Settle(cx, cz, yaw);
                    Save(NameOf(k), Draw(cx, cz, 160.0, yaw, -0.31f, 24)!);
                    var said = new List<string>();
                    foreach (var far in new[] { false, true })
                    {
                        foreach (var level in levels.Where(l => (int)Of(l, "Species") == k))
                        {
                            var shown = (bool)Of(level, "Impostor") ? far : !far && (bool)Of(level, "Plainest");
                            Put(level, "From", shown ? 0f : 5e8f);
                            Put(level, "To", shown ? far ? float.PositiveInfinity : 1e9f : 6e8f);
                            // (Its last model still casting its shadows.)
                            if (far && (bool)Of(level, "Plainest"))
                            {
                                Put(level, "From", 0f);
                                Put(level, "To", 1f);
                            }
                        }

                        var pixels = Draw(cx, cz, 160.0, yaw, -0.31f, 24)!;
                        Save(NameOf(k) + (far ? "-impostor" : "-model"), pixels);
                        // (The far half of the stand: from a sixth to half way down the picture.)
                        var (covered, light, n, all4) = (0, 0.0, 0, pixels.Length / 4);
                        for (var at = all4 / 8; at < all4 / 2; at++)
                        {
                            n++;
                            var o = at * 4;
                            double Light(byte[] of) => 0.2126 * Math.Pow(of[o] / 255.0, 2.2) + 0.7152 * Math.Pow(of[o + 1] / 255.0, 2.2) + 0.0722 * Math.Pow(of[o + 2] / 255.0, 2.2);
                            if (Math.Abs(pixels[o] - bare[o]) + Math.Abs(pixels[o + 1] - bare[o + 1]) + Math.Abs(pixels[o + 2] - bare[o + 2]) < 24)
                                continue;
                            covered++;
                            light += Light(pixels);
                        }

                        said.Add($"{(far ? "impostor" : "model")} {covered / (double)n:P1} {light / Math.Max(covered, 1):0.000}");
                    }

                    run.Note($"      {NameOf(k)}: {string.Join(", ", said)}");
                }

                run.Write();
                Environment.Exit(run.Passed ? 0 : 1);
            }

            Paint(2500, (x, z) => Off(x, z) < 30 && x * fx + z * fz < 700 || x * fx + z * fz < 430 && x * fx + z * fz > -100 && Off(x, z) < 200 ? Grass
                : which == "conifer" ? (byte)4 : which == "leafy" ? Deciduous : (x * x + z * z) % 90000 < 45000 ? (byte)4 : Deciduous);
            // (The middle of a 2700 x 1276 screen, its pixels as they are: a picture saved is no wider than 1280.)
            s.FieldOfView = 2f * MathF.Atan(MathF.Tan(22.5f * MathF.PI / 180f) * 604f / 1276f) * 180f / MathF.PI;
            foreach (var (name, up, pitch) in new[] { ("track", 4.0, 0.03f), ("air", 70.0, -0.05f), ("high", 160.0, -0.24f) })
            {
                Settle(cx, cz, yaw);
                Save(name, Draw(cx, cz, up, yaw, pitch, 48)!);
            }
        }
        else if (what == "paints")
        {
            Dictionary<string, int> Grown()
            {
                var counts = new int[all.Length];
                foreach (DictionaryEntry cell in Peek.Field<IDictionary>(vegetation, "_cells"))
                {
                    var (tile, x0, z0) = ((bool)cell.Key.GetType().GetProperty("Grass")!.GetValue(cell.Key)!, (double)cell.Key.GetType().GetProperty("X0")!.GetValue(cell.Key)!,
                        (double)cell.Key.GetType().GetProperty("Z0")!.GetValue(cell.Key)!);
                    if (!tile && Math.Abs(x0 + 64 - cx) < 400 && Math.Abs(z0 + 64 - cz) < 400 && cell.Value!.GetType().GetField("Drawn")!.GetValue(cell.Value) is { } drawn)
                    {
                        var its = (int[])drawn.GetType().GetProperty("Count")!.GetValue(drawn)!;
                        for (var k = 0; k < its.Length; k++)
                            counts[k] += its[k];
                    }
                }

                return Enumerable.Range(0, all.Length).Where(k => counts[k] > 0).ToDictionary(NameOf, k => counts[k]);
            }

            for (var kind = 0; kind <= TileEdits.VegetationKinds.Length; kind++)
            {
                if (kind > 0)
                    Paint(900, (_, _) => (byte)kind);
                Settle(cx, cz, 0f);
                var grown = Grown();
                var (oaks, rws) = (grown.GetValueOrDefault("speedtree_oak"), grown.GetValueOrDefault("rw_oak"));
                var others = grown.Values.Sum() - oaks - rws;
                var right = kind switch { 5 => oaks + rws + others == 0, TileEdits.SpeedTreeOak => oaks > 0 && rws + others == 0, TileEdits.RwOak => rws > 0 && oaks + others == 0, _ => oaks + rws == 0 };
                run.Note($"      {(kind == 0 ? "unpainted" : TileEdits.VegetationKinds[kind - 1])}: " + string.Join(", ", grown.Select(g => $"{g.Value} {g.Key}")));
                if (!right)
                    run.Fail("not what that paint should grow");
            }
        }
        else if (what == "levels")
        {
            var levels = Peek.Field<IList>(vegetation, "_levels");
            object Of(object level, string name) => level.GetType().GetProperty(name)!.GetValue(level)!;
            void Put(object level, string name, float value) => level.GetType().GetField($"<{name}>k__BackingField", Any)!.SetValue(level, value);
            var yaw = toSun + MathF.PI;
            var (x, z) = (cx + Math.Sin(toSun) * 60, cz - Math.Cos(toSun) * 60);
            Paint(900, (_, _) => Grass);
            Settle(x, z, yaw);
            var empty = Draw(x, z, 2.5, yaw, 0.1f, 3)!;
            var (kind, species, name) = which == "rw" ? (TileEdits.RwOak, rw, "RW Oak") : which == "oak" ? (TileEdits.SpeedTreeOak, oak, "SpeedTree oak") : (Ours, bur, "our " + (subject ?? "bur_oak"));
            {
                Paint(900, (px, pz) => Math.Abs(Along(px, pz)) < 6 && Math.Abs(Across(px, pz)) < 45 ? kind : Grass);
                Settle(x, z, yaw);
                var its = levels.Cast<object>().Where(l => (int)Of(l, "Species") == species).ToList();
                var froms = its.ToDictionary(l => l, l => (float)Of(l, "From"));
                var starts = froms.Values.Distinct().Order().ToList();
                void Measure(byte[] pixels, byte[] bare, string what)
                {
                    var (covered, light, n) = (0, 0.0, 0);
                    for (var k = 0; k < pixels.Length * 58 / 100 / 4 * 4; k += 4)
                    {
                        n++;
                        if (Math.Abs(pixels[k] - bare[k]) + Math.Abs(pixels[k + 1] - bare[k + 1]) + Math.Abs(pixels[k + 2] - bare[k + 2]) < 24)
                            continue;
                        covered++;
                        light += 0.2126 * Math.Pow(pixels[k] / 255.0, 2.2) + 0.7152 * Math.Pow(pixels[k + 1] / 255.0, 2.2) + 0.0722 * Math.Pow(pixels[k + 2] / 255.0, 2.2);
                    }

                    run.Note($"      {name}, {what}: covers {covered / (double)n:P1} of the picture's top, brightness {light / Math.Max(covered, 1):0.000}");
                }

                foreach (var at in starts)
                {
                    foreach (var level in its)
                    {
                        var shown = froms[level] == at;
                        (float a, float b) = shown ? (0f, 1e9f) : (5e8f, 6e8f);
                        Put(level, "From", a);
                        Put(level, "To", b);
                    }

                    var pixels = Draw(x, z, 2.5, yaw, 0.1f, 4)!;
                    Measure(pixels, empty, $"its version from {at:0} m");
                    Save($"{which}-from-{at:000}m", pixels);
                }

                // (Where its impostor takes over, from there: its last model and its impostor, shadowed as they are there.)
                var last = starts[^1];
                (x, z) = (cx + Math.Sin(toSun) * last, cz - Math.Cos(toSun) * last);
                s.FieldOfView = 6f;
                var handover = new List<byte[]>();
                foreach (var painted in new[] { true, false })
                {
                    Paint(900, (px, pz) => painted && Math.Abs(Along(px, pz)) < 6 && Math.Abs(Across(px, pz)) < 45 ? kind : Grass);
                    Settle(x, z, yaw);
                    if (!painted)
                        empty = Draw(x, z, 2.5, yaw, 0.01f, 3)!;
                    else
                        foreach (var far in new[] { false, true })
                        {
                            foreach (var level in its)
                            {
                                var (impostor, before) = ((bool)Of(level, "Impostor"), froms[level] == starts[^2]);
                                Put(level, "From", impostor ? far ? 0f : 5e8f : before && !far ? 0f : before ? 0f : 5e8f);
                                Put(level, "To", impostor ? far ? float.PositiveInfinity : 6e8f : before && !far ? 1e9f : before ? 1f : 6e8f);
                            }

                            handover.Add(Draw(x, z, 2.5, yaw, 0.01f, 4)!);
                        }
                }

                Measure(handover[0], empty, $"its last model at {last:0} m");
                Measure(handover[1], empty, $"its impostor at {last:0} m");
                Save($"{which}-handover-model", handover[0]);
                Save($"{which}-handover-impostor", handover[1]);
            }
        }
        else
        {
            Paint(900, (_, _) => which == "oak" ? TileEdits.SpeedTreeOak : which == "rw" ? TileEdits.RwOak : which == "ours" ? Ours : Grass);
            Settle(cx, cz, 0f);
            var timed = new Dictionary<string, List<float>>();
            OffScreen.Timed();
            for (var way = 0; way < 4; way++)
                Draw(cx, cz, 2.5, way * MathF.PI / 2f, 0.05f, 40, false);
            foreach (var (owner, ms) in OffScreen.Timed())
                (timed.TryGetValue($"{owner}", out var list) ? list : timed[$"{owner}"] = []).Add(ms);
            run.Note("      GPU at 3440x1440, medians: " + string.Join(", ", timed.Where(t => t.Key is "Vegetation" or "Vegetation culling" or "Shadows" or "Grass")
                .Select(t => $"{t.Key} {t.Value.Order().ElementAt(t.Value.Count / 2):0.00} ms")));
            Save("wood", Draw(cx, cz, 2.5, 0f, 0.05f, 2)!);
        }

        run.Write();
        Environment.Exit(run.Passed ? 0 : 1);
        return 0;
    }
}
