using System.Reflection;
using Brutal.Numerics;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The grass as the game draws it, with no window (OffScreen), over a flat grassy tile of the real route (only read): from many places, so
/// the land's own patches even out and what's left is what goes with how far off it is. A ring round the camera, a bright patch about it
/// like a flashlight's, shows as the grass's brightness or colour changing with distance. Pictures too (*.png).
public static class GrassLook
{
    public const string Name = "grass-look";
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;
    private static int2 Size = new(1720, 720);

    /// The seasons and hours looked at: month, day, hour.
    private static readonly (string Name, int Month, int Day, float Hour)[] Times =
        [("autumn-low", 10, 25, 17.2f), ("autumn-noon", 10, 25, 13.5f), ("summer", 7, 27, 16.1f), ("summer-low", 7, 27, 19.6f), ("winter", 1, 20, 14f)];

    /// How far off each band of distance begins (metres): each an eighth further than the last.
    private static readonly double[] Bands = [.. Enumerable.Range(0, 30).Select(k => 12.0 * Math.Pow(1.125, k))];

    public static int Check(string[] only)
    {
        // ("full": only looked at and timed, at the size of a whole wide screen, or "small" as the rest are.)
        var full = only.Contains("full");
        if (full)
            Size = only.Contains("small") ? Size : new int2(3440, 1440);
        // ("dry": the desert tile looked at, not the farmland one.)
        var dryTile = only.Contains("dry");
        only = [.. only.Where(o => o is not ("full" or "small" or "dry"))];
        // (A folder for each, so several can be run side by side.)
        var run = new Run(Name + (full ? "-full" : "") + (dryTile ? "-dry" : "") + (only.Length > 0 ? "-" + only[0] : ""));
        RailWerkz.Core.IO.ContentPath.AppName = "Highball";
        var s = Settings.Current;
        (s.GrassDensity, s.TreeDensity, s.TreeDistance, s.AntiAliasing, s.Upscaling, s.FrameGenerator, s.FieldOfView, s.ViewDistance) = (3, -1, 3, 0, 0, 0, 45f, 40233.6f);
        (s.ShadowDistance, s.Quality, s.AmbientOcclusion, s.AutoExposure, s.Exposure, s.Bloom, s.GodRays, s.LensFlare, s.Clouds, s.Skybox) = (3000f, 0, 0, false, 1.25f, false, false, false, "Clear", "Procedural");
        (s.SkyYear, s.WeatherMode, s.Temperature, s.Humidity, s.WindSpeed, s.WindDirection, s.Precipitation, s.SnowCover, s.Fog, s.Tonemapper) = (2028, "Fixed", 15f, 0.3f, 4f, 180f, "None", 0f, 0f, "Hable");
        OffScreen.Start(Size);
        var known = TileFiles.Known();
        var (field, share) = dryTile ? (new Tile(-955, -137), 0.66) : Field(known);
        run.Note($"      the field: tile {field.I} {field.J}, {share:P0} grass");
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
                made = OffScreen.Frame(renderer, camera, terrain, Size, picture && k == frames - 1);
            }

            return made;
        }

        void Settle(double x, double z)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var calm = 0;
            while (clock.Elapsed.TotalSeconds < 40 && calm < 30)
            {
                Draw(x, z, 10.0, 0f, -0.3f, 1, false);
                var vegetation = Peek.Field<Vegetation>(renderer, "_vegetation");
                calm = terrain.Settled && renderer.PlantsLoading == 0 && renderer.PaintPacking == 0 && Peek.Field<GroundTextures>(renderer, "_ground").Binding is not null
                    && Peek.Field<int>(vegetation, "_building") == 0 ? calm + 1 : 0;
                Thread.Sleep(2);
            }

            if (calm < 30)
                run.Fail($"the world never settled at {x:0} {z:0}");
        }

        var timed = new Dictionary<string, List<float>>();
        const int Places = 4, Shown = 10;
        var sums = Times.ToDictionary(t => t.Name, _ => new double[3, Bands.Length, 4]);
        var bare = Times.ToDictionary(t => t.Name, _ => new double[3, Bands.Length, 4]);
        for (var each = 0; each < Places * Places * 2 && run.Passed; each++)
        {
            if (full && each != Places * Places + Shown)
                continue;
            // (Each place without its grass first, the ground alone; then with it: what the grass makes of it, whatever the land, the haze and the sun do.)
            var (place, grass) = (each % (Places * Places), each >= Places * Places);
            s.GrassDensity = grass ? 3 : -1;
            var into = grass ? sums : bare;
            var (x, z) = (cx + (place % Places - 2) * 170.0, cz + (place / Places - 2) * 170.0);
            Settle(x, z);
            var ground = source.HeightAt(x, z);
            foreach (var (name, month, day, hour) in Times)
            {
                if (only.Length > 0 && !only.Contains(name))
                    continue;
                (s.SkyMonth, s.SkyDay, s.SkyHour) = (month, day, hour);
                lighting.Apply();
                var sun = renderer.Sun;
                if (each == 0 || full)
                    run.Note($"      {name}: the sun {MathF.Asin(sun.Y) * 57.3f:0} degrees up");
                var toSun = MathF.Atan2(sun.X, -sun.Z);
                for (var way = 0; way < 3; way++)
                {
                    // (Toward the sun, across it and with it behind; from 10 m up, looking down.)
                    var pixels = Draw(x, z, 10.0, toSun + way * MathF.PI / 2f, -0.3f, way == 0 ? 4 : 2)!;
                    if (!full)
                        Add(into[name], way, pixels, camera);
                    if (place == Shown && grass)
                        File.WriteAllBytes(Path.Combine(run.Folder, $"{name}-{(way == 0 ? "to-sun" : way == 1 ? "side-on" : "sun-behind")}.png"), Png(pixels));
                    if (place != Shown || !grass || way != 1)
                        continue;
                    File.WriteAllBytes(Path.Combine(run.Folder, $"{name}-standing.png"), Png(Draw(x, z, 1.7, toSun + MathF.PI / 2f, -0.08f, 3)!));
                    File.WriteAllBytes(Path.Combine(run.Folder, $"{name}-close.png"), Png(Draw(x, z, 1.5, toSun + MathF.PI / 2f, -0.55f, 3)!));
                    File.WriteAllBytes(Path.Combine(run.Folder, $"{name}-standing-sun.png"), Png(Draw(x, z, 1.7, toSun + 0.35f, -0.08f, 3)!));
                }

                if (place == Shown && grass)
                {
                    OffScreen.Timed();
                    Draw(x, z, 1.7, toSun + MathF.PI / 2f, -0.05f, 40, false);
                    foreach (var (owner, ms) in OffScreen.Timed())
                        if (owner is "Grass" or "Terrain" or "Vegetation culling")
                            (timed.TryGetValue($"{owner}", out var list) ? list : timed[$"{owner}"] = []).Add(ms);
                }
            }
        }

        foreach (var (name, _, _, _) in Times)
            if (!full && (only.Length == 0 || only.Contains(name)))
                Report(run, name, sums[name], bare[name]);
        run.Note($"      GPU at {Size.X}x{Size.Y}, standing: " + string.Join(", ", timed.Select(t => $"{t.Key} {t.Value.Order().ElementAt(t.Value.Count / 2):0.00} ms")));
        run.Write();
        // (The GPU's left to the process's end: nothing's kept.)
        Environment.Exit(run.Passed ? 0 : 1);
        return 0;
    }

    /// The tile with the most open grassland and farmland round Plymouth Diamond: flat country.
    private static (Tile Tile, double Share) Field(Dictionary<Tile, TileFiles.TileEntry> known)
    {
        var read = typeof(TerrainSource).GetMethod("ReadCover", Any)!;
        var best = (new Tile(0, 0), -1.0);
        var gate = new object();
        Parallel.ForEach(known.Keys.Where(t => Math.Abs(t.I - 500) < 14 && Math.Abs(t.J - 216) < 14), t =>
        {
            for (var j = -1; j <= 1; j++)
                for (var i = -1; i <= 1; i++)
                    if (!known.ContainsKey(new Tile(t.I + i, t.J + j)))
                        return;
            if (read.Invoke(null, [TileFiles.FolderOf(t)]) is not byte[] cover)
                return;
            var share = cover.Count(c => c is 30 or 40) / (double)cover.Length;
            lock (gate)
                if (share > best.Item2)
                    best = (t, share);
        });
        return best;
    }

    /// A picture's pixels of the ground (taken as flat where the camera stands) added to their band of distance: their linear red, green
    /// and blue, and how many.
    private static void Add(double[,,] sums, int way, byte[] pixels, Camera camera)
    {
        var tanY = MathF.Tan(camera.FieldOfView * 0.5f);
        var tanX = tanY * Size.X / Size.Y;
        var (forward, right, up) = (camera.Forward, camera.Right, camera.Up);
        for (var v = 0; v < Size.Y; v += 2)
            for (var u = 0; u < Size.X; u += 2)
            {
                var d = forward + right * ((u + 0.5f) / Size.X * 2f - 1f) * tanX + up * (1f - (v + 0.5f) / Size.Y * 2f) * tanY;
                if (d.Y > -0.005f)
                    continue;
                var away = 10.0 * Math.Sqrt(d.X * d.X + d.Z * d.Z) / -d.Y;
                var band = (int)Math.Floor(Math.Log(away / Bands[0]) / Math.Log(1.125));
                if (band < 0 || band >= Bands.Length)
                    continue;
                var at = (v * Size.X + u) * 4;
                for (var c = 0; c < 3; c++)
                    sums[way, band, c] += Math.Pow(pixels[at + c] / 255.0, 2.2);
                sums[way, band, 3]++;
            }
    }

    private static void Report(Run run, string name, double[,,] sums, double[,,] bare)
    {
        string[] ways = ["to the sun", "side-on", "sun behind"];
        for (var way = 0; way < 3; way++)
        {
            var bright = new double[Bands.Length];
            var brown = new double[Bands.Length];
            for (var b = 0; b < Bands.Length; b++)
            {
                double Of(double[,,] of, int c) => of[way, b, c] / Math.Max(of[way, b, 3], 1);
                double Light(double[,,] of) => 0.2126 * Of(of, 0) + 0.7152 * Of(of, 1) + 0.0722 * Of(of, 2);
                (bright[b], brown[b]) = (Light(sums) / Light(bare), Of(sums, 0) / Of(sums, 1) / (Of(bare, 0) / Of(bare, 1)));
            }

            var within = Enumerable.Range(0, Bands.Length).Where(b => Bands[b] < 200.0).ToArray();
            run.Note($"      {name}, {ways[way]}: over the ground's alone, brightness / red over green by distance: " + string.Join("  ", within.Where(b => b % 2 == 0).Select(b => $"{Bands[b]:0}m {bright[b]:0.00}/{brown[b]:0.00}")));
            var edge = within.Skip(2).Max(b => Math.Abs(Math.Log(bright[b] / bright[b - 1])));
            var span = within.Max(b => bright[b]) / within.Min(b => bright[b]);
            var hue = within.Max(b => brown[b]) / within.Min(b => brown[b]);
            run.Note($"{(edge < 0.06 && span < 1.35 && hue < 1.15 ? "even" : "RING")}  {name}, {ways[way]}: steepest step {Math.Exp(edge) - 1:P0}, brightest over darkest {span:0.00}, reddest over greenest {hue:0.00}");
        }
    }

    private static byte[] Png(byte[] rgba) => WorldPicture.Png((OffScreen.PictureSize, false, rgba));
}
