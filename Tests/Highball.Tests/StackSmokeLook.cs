using Brutal.Numerics;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The smoke from the power plant's stacks as the game draws it, with no window (OffScreen), the plant standing at its place on the real route
/// (only read): pictures from round it at a few hours and winds, whether the Industry smoke setting takes it away, and what it costs.
public static class StackSmokeLook
{
    public const string Name = "stack-smoke";
    private const string Plant = "rw_power_plant";
    private const double X = 1055218.44, Z = -436530.53, Heading = 192.56;

    private static readonly (string Name, float Hour, float Wind, float From, double Bearing, double Away, double Up, float Aim)[] Views =
    [
        ("noon", 13f, 4f, 270f, 200.0, 620.0, 25.0, 100f), ("low-sun", 18.6f, 4f, 270f, 150.0, 520.0, 12.0, 110f), ("windy", 13f, 12f, 300f, 200.0, 700.0, 40.0, 90f),
        ("calm", 10f, 0.5f, 270f, 20.0, 520.0, 20.0, 140f), ("close", 13f, 4f, 270f, 200.0, 170.0, 125.0, 135f), ("night", 0.5f, 4f, 270f, 200.0, 560.0, 20.0, 100f), ("under", 13f, 4f, 270f, 90.0, 150.0, 1.7, 90f),
    ];

    /// Round the plant itself ("plant"): where from and what at, in its plan's metres (power_plant.py's u and v) and up, and the hour.
    private static readonly (string Name, double U, double V, double Up, double AtU, double AtV, double AtUp, float Hour)[] Plants =
    [
        ("whole", 560, -20, 150, 260, -240, 20, 15f), ("south", 350, -10, 9, 345, -240, 32, 13f), ("hall", 300, -200, 3, 345, -245, 16, 15f), ("north", 250, -440, 45, 345, -330, 30, 9f), ("yard", 170, -20, 45, 30, -190, 5, 15f),
        ("pile", 5, -95, 5, 60, -190, 9, 15f), ("switchyard", 300, -56, 3, 350, -130, 7, 15f), ("tower", 440, -40, 5, 370, -80, 18, 16f), ("dumper", 45, 40, 14, 10, 0, 5, 15f), ("coal-end", 175, -330, 25, 90, -350, 6, 13f),
        ("roofs", 420, -210, 95, 340, -320, 45, 15f), ("ducts", 420, -420, 30, 340, -345, 22, 9f),
    ];

    public static int Check(string[] only)
    {
        var (timing, round) = (only.Contains("cost"), only.Contains("plant"));
        only = [.. only.Where(o => o is not ("cost" or "plant"))];
        var size = timing ? new int2(3440, 1440) : new int2(1720, 900);
        var run = new Run(Name + (timing ? "-cost" : round ? "-plant" : "") + (only.Length > 0 ? "-" + only[0] : ""));
        RailWerkz.Core.IO.ContentPath.AppName = "Highball";
        var s = Settings.Current;
        (s.GrassDensity, s.TreeDensity, s.AntiAliasing, s.Upscaling, s.FrameGenerator, s.FieldOfView, s.ViewDistance) = (-1, -1, 0, 0, 0, 55f, 40233.6f);
        (s.SkyYear, s.SkyMonth, s.SkyDay, s.WeatherMode, s.Temperature, s.Humidity, s.Precipitation, s.SnowCover, s.Fog, s.Clouds) = (2028, 6, 20, "Fixed", 15f, 0.5f, "None", 0f, 0f, "Clear");
        (s.SmokeQuality, s.IndustrySmoke) = (2, true);
        OffScreen.Start(size);
        var known = TileFiles.Known();
        var source = TerrainSource.Open(known).Result;
        var terrain = new Terrain(source) { ViewLimit = 12000.0, DetailFactor = Quality.TerrainDetail };
        var renderer = new WorldRenderer();
        renderer.Sky.SetViewLimit(40000f);
        var (lat, lon) = Tiles.Inverse(X, -Z);
        LocalTime.UseRoute(lat, lon);
        var lighting = new Lighting(renderer, lat, lon, Tiles.Convergence(lon));
        var camera = new Camera();
        var (px, pz) = source.FromRoute((X, Z));
        // (Round the stacks, not the plant's own middle.)
        var way = TrackNetwork.WayOf(Heading);
        var (sx, sz) = (px + way.Z * 191.0 - way.X * 264.0, pz - way.X * 191.0 - way.Z * 264.0);

        byte[]? Draw((double Bearing, double Away, double Up, float Aim) v, double ground, int frames, bool picture)
        {
            var out_ = TrackNetwork.WayOf(v.Bearing);
            var (x, z) = (sx + out_.X * v.Away, sz + out_.Z * v.Away);
            (camera.X, camera.Z, camera.Y) = (x, z, ground + v.Up);
            (camera.Yaw, camera.Pitch) = ((float)Math.Atan2(-out_.X, out_.Z), (float)Math.Atan2(v.Aim - v.Up, v.Away));
            return Frames(frames, picture);
        }

        byte[]? Frames(int frames, bool picture)
        {
            byte[]? made = null;
            for (var k = 0; k < frames; k++)
            {
                lighting.Apply();
                var f = camera.Forward;
                terrain.Facing = (f.X, f.Z);
                terrain.Update(camera.X, camera.Y, camera.Z);
                renderer.Buildings.TakeIn();
                renderer.Objects.TakeIn();
                made = OffScreen.Frame(renderer, camera, terrain, size, picture && k == frames - 1);
            }

            return made;
        }

        var first = Views[0];
        (s.SkyHour, s.WindSpeed, s.WindDirection) = (first.Hour, first.Wind, first.From);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var calm = 0;
        var level = 0.0;
        while (clock.Elapsed.TotalSeconds < 50 && calm < 30)
        {
            Draw((first.Bearing, first.Away, first.Up, first.Aim), level, 1, false);
            if (level == 0.0 && source.TryHeightAt(px, pz, out var h))
            {
                level = h;
                var plant = new RouteObject { Id = 900001, Kind = ObjectKind.Structure, Model = Plant, X = X, Y = h, Z = Z, Heading = Heading, Tile = Tiles.Under((X, Z)) };
                renderer.Buildings.Set([plant], new HashSet<Tile> { plant.Tile });
                var poles = renderer.Buildings.PolesOf(Plant).Select((p, k) => (p, k)).Select(p => new RouteObject
                {
                    Id = 900002 + p.k, Kind = ObjectKind.Pole, Model = p.p.Model, Building = plant.Id, Y = h + p.p.Y, X = X + way.Z * p.p.X + way.X * p.p.Z, Z = Z - way.X * p.p.X + way.Z * p.p.Z, Heading = Heading,
                }).Select(p => p with { Tile = Tiles.Under((p.X, p.Z)) }).ToList();
                renderer.Objects.Set(poles, [(poles[0], poles[1])], poles.Select(p => p.Tile).ToHashSet());
            }

            calm = level != 0.0 && terrain.Settled && renderer.Buildings.Chimneys(X, Z).Any() && renderer.PaintPacking == 0 ? calm + 1 : 0;
            Thread.Sleep(2);
        }

        var stacks = renderer.Buildings.Chimneys(X, Z).ToList();
        run.Check(calm >= 30 && stacks.Select(c => c.Kind).Order().SequenceEqual([StackKind.Steam, StackKind.Black, StackKind.Haze]),
            $"settled in {clock.Elapsed.TotalSeconds:0} s; stacks: {string.Join(", ", stacks.Select(c => $"{c.Kind} {c.Y - level:0.0} m up, {c.Radius:0.0} m"))}");
        var smoke = Peek.Field<StackSmoke>(renderer, "_stackSmoke");
        // (A place in its plan, in the world's metres.)
        (double X, double Z) Of(double u, double v) => (px + way.Z * (u - 150.0) + way.X * (v + 80.0), pz - way.X * (u - 150.0) + way.Z * (v + 80.0));
        foreach (var p in round ? Plants : [])
        {
            if (only.Length > 0 && !only.Contains(p.Name))
                continue;
            s.SkyHour = p.Hour;
            var ((x, z), (tx, tz)) = (Of(p.U, p.V), Of(p.AtU, p.AtV));
            (camera.X, camera.Y, camera.Z) = (x, level + p.Up, z);
            (camera.Yaw, camera.Pitch) = ((float)Math.Atan2(tx - x, -(tz - z)), (float)Math.Atan2(p.AtUp - p.Up, Math.Sqrt((tx - x) * (tx - x) + (tz - z) * (tz - z))));
            var seen = Frames(25, true)!;
            File.WriteAllBytes(Path.Combine(run.Folder, $"{p.Name}.png"), WorldPicture.Png((OffScreen.PictureSize, false, seen)));
        }

        foreach (var v in round ? [] : Views)
        {
            if (only.Length > 0 && !only.Contains(v.Name))
                continue;
            (s.SkyHour, s.WindSpeed, s.WindDirection, s.IndustrySmoke) = (v.Hour, v.Wind, v.From, false);
            Draw((v.Bearing, v.Away, v.Up, v.Aim), level, 20, false);
            run.Check(smoke.Segments.Count == 0, $"{v.Name}: the setting off, none");
            OffScreen.Timed();
            if (timing)
                Draw((v.Bearing, v.Away, v.Up, v.Aim), level, 60, false);
            var off = Pass();
            s.IndustrySmoke = true;
            var pixels = Draw((v.Bearing, v.Away, v.Up, v.Aim), level, 40, !timing);
            run.Note($"      {v.Name}: {smoke.Segments.Count} pieces, furthest {smoke.Segments.Max(p => Math.Sqrt((p.BX - X) * (p.BX - X) + (p.BZ - Z) * (p.BZ - Z))):0} m off, highest {smoke.Segments.Max(p => p.BY) - level:0} m, widest {smoke.Segments.Max(p => p.RadiusB):0} m");
            run.Check(smoke.Segments.Count > 100 && smoke.Segments.All(p => float.IsFinite(p.Density + p.RadiusA + p.RadiusB) && double.IsFinite(p.BX + p.BY + p.BZ)), "  smoking");
            if (pixels is not null)
                File.WriteAllBytes(Path.Combine(run.Folder, $"{v.Name}.png"), WorldPicture.Png((OffScreen.PictureSize, false, pixels)));
            if (!timing)
                continue;
            OffScreen.Timed();
            var cpu = System.Diagnostics.Stopwatch.StartNew();
            for (var k = 0; k < 1000; k++)
                smoke.Update(renderer.Buildings.Chimneys(X, Z), (4.0, 0.0), 0.016f);
            var each = cpu.Elapsed.TotalMilliseconds / 1000.0;
            Draw((v.Bearing, v.Away, v.Up, v.Aim), level, 120, false);
            run.Note($"      {v.Name} at {size.X}x{size.Y}: GPU {Pass():0.00} ms with it, {off:0.00} without; CPU {each:0.000} ms");
        }

        run.Write();
        Environment.Exit(run.Passed ? 0 : 1);
        return 0;

        static float Pass()
        {
            var its = OffScreen.Timed().Where(t => t.Owner is "Exhaust").Select(t => t.Milliseconds).Order().ToList();
            return its.Count == 0 ? 0f : its[its.Count / 2];
        }
    }
}
