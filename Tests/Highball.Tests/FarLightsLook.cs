using System.Numerics;
using Brutal.Numerics;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// Lights from far off (FarLights) as the game draws them, with no window (OffScreen), on the real route's land (only read): a signal at
/// clear, a cell tower and an engine's headlight, side by side up in the open, at night and by day from half a kilometre to seven; the tower
/// half a blink apart; and an intermodal yard at night, what the GPU took for it, and how much its lamps' light in fog flickers.
/// "far" or "yard": only that half; "fog": only the fog.
public static class FarLightsLook
{
    public const string Name = "far-lights";
    private const double X = 1055218.44, Z = -436530.53, Up = 45.0;
    private const string Tower = "rw_cell_tower_252", Yard = "rw_intermodal_yard";

    public static int Check(string[] only)
    {
        var size = new int2(2560, 1440);
        var run = new Run(Name + (only.Length > 0 ? "-" + only[0] : ""));
        RailWerkz.Core.IO.ContentPath.AppName = "Highball";
        var s = Settings.Current;
        (s.GrassDensity, s.TreeDensity, s.AntiAliasing, s.Upscaling, s.FrameGenerator, s.FieldOfView, s.ViewDistance) = (-1, -1, 0, 0, 0, 45f, 12000f);
        (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour, s.WeatherMode, s.Temperature, s.Humidity, s.WindSpeed) = (2028, 6, 20, 23f, "Fixed", 15f, 0.3f, 3f);
        (s.Precipitation, s.SnowCover, s.Fog, s.Clouds, s.VolumetricLights, s.LampShadows, s.Bloom, s.LensFlare) = ("None", 0f, 0f, "Clear", 3, 2, true, false);
        OffScreen.Start(size);
        var source = TerrainSource.Open(TileFiles.Known()).Result;
        var terrain = new Terrain(source) { ViewLimit = 12000.0, DetailFactor = Quality.TerrainDetail };
        var renderer = new WorldRenderer();
        renderer.Sky.SetViewLimit(12000f);
        var (lat, lon) = Tiles.Inverse(X, -Z);
        LocalTime.UseRoute(lat, lon);
        var lighting = new Lighting(renderer, lat, lon, Tiles.Convergence(lon));
        var camera = new Camera();
        var (cx, cz) = source.FromRoute((X, Z));
        var level = 0.0;

        void Frames(int count, Action<Brutal.VulkanApi.CommandBuffer>? after = null)
        {
            for (var k = 0; k < count; k++)
            {
                lighting.Apply();
                var f = camera.Forward;
                terrain.Facing = (f.X, f.Z);
                terrain.Update(camera.X, camera.Y, camera.Z);
                renderer.Parts.TakeIn();
                renderer.Buildings.TakeIn();
                renderer.Signals.TakeIn();
                OffScreen.Frame(renderer, camera, terrain, size, false, k == count - 1 ? after : null);
            }
        }

        byte[] Seen(int frames)
        {
            var full = new FullPicture();
            Frames(frames, cmd => full.Record(cmd, renderer, size));
            return full.Take();
        }

        void Save(string name, byte[] pixels) => File.WriteAllBytes(Path.Combine(run.Folder, name + ".png"), WorldPicture.Png((size, false, pixels)));

        // (From the south, looking north at what faces it.)
        void From(double off, double up)
        {
            (camera.X, camera.Y, camera.Z, camera.Yaw) = (cx, level + up, cz + off, 0f);
            camera.Pitch = (float)Math.Atan2(Up - up, off);
        }

        void Settle(double off, double up, double most)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (var calm = 0; calm < 20 && clock.Elapsed.TotalSeconds < most; Thread.Sleep(1))
            {
                From(off, up);
                Frames(1);
                calm = terrain.Settled && !Peek.Field<System.Collections.IEnumerable>(renderer.Vehicles, "_waiting").Cast<object>().Any() ? calm + 1 : 0;
            }
        }

        Settle(500.0, 60.0, 15.0);
        level = source.HeightAt(cx, cz);
        RouteObject Stood(int id, string model, double x, double y) => new() { Id = id, Kind = ObjectKind.Structure, Model = model, X = x, Y = y, Z = Z, Heading = 180.0, Tile = Tiles.Under((x, Z)) };

        if (only.Length == 0 || only.Contains("far"))
            Far();
        if (only.Length == 0 || only.Contains("yard") || only.Contains("fog"))
            InYard();
        run.Write();
        Environment.Exit(run.Passed ? 0 : 1);
        return 0;

        // (The brightest a colour channel gets round the middle of the picture, in a part of it: left, middle or right.)
        int Brightest(byte[] seen, double at, int channel)
        {
            var (x, most) = ((int)(size.X * (0.5 + at)), 0);
            for (var y = size.Y / 2 - 60; y < size.Y / 2 + 60; y++)
                for (var dx = -12; dx <= 12; dx++)
                    most = Math.Max(most, seen[(y * size.X + Math.Clamp(x + dx, 0, size.X - 1)) * 4 + channel]);
            return most;
        }

        void Far()
        {
            var engine = VehicleLibrary.All.First(v => v.Id.Contains("es44ac", StringComparison.OrdinalIgnoreCase));
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0f);
            foreach (var hour in new[] { 23f, 13f })
                foreach (var off in new[] { 500.0, 1000.0, 2000.0, 4000.0, 7000.0 })
                {
                    // (Side by side a tenth of the picture apart, however far off: the signal, the tower, the engine.)
                    var apart = off * 0.1;
                    s.SkyHour = hour;
                    var tower = Stood(900001, Tower, X, level - 32.0);
                    renderer.Buildings.Set([tower], Around(X));
                    var signal = new SignalPlacement(Tiles.Under((X - apart, Z)), X - apart, level + Up - 5.0, Z, 0.0, 1.0, "ColorLight", false, "G", "", false, 900002);
                    renderer.Signals.Set([signal], [], [], Around(X - apart, X));
                    var body = new PartPose((X + apart, level + Up - 3.0, Z), turn);
                    renderer.Vehicles.Set([new VehiclePose(900003L * TrainPoses.KeysPerTrain, engine.Id, engine.Liveries[0].Model, engine.Hide, null, VehicleLibrary.Coupler.Model, body, body, body, 0.0, 0.0, body, body, 0.0,
                        new VehicleLights(1f, 0f, 0f, 0f), Length: (float)engine.Length)]);
                    Settle(off, Up + 2.0, off == 500.0 && hour == 23f ? 25.0 : 3.0);
                    var name = $"{(hour > 20f ? "night" : "day")}-{off / 1000.0:0.0}km";
                    // (The tower at the brightest and the darkest of its blink: looked at through one whole.)
                    var (most, least, lit, dark) = (-1, 256, (byte[]?)null, (byte[]?)null);
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    while (clock.Elapsed.TotalSeconds < 2.1)
                    {
                        var seen = Seen(1);
                        var red = Brightest(seen, 0.0, 0);
                        if (red > most)
                            (most, lit) = (red, seen);
                        if (red < least)
                            (least, dark) = (red, seen);
                    }

                    Save(name, lit!);
                    var (green, white) = (Brightest(lit!, -0.1 / (2.0 * Math.Tan(Math.PI / 8.0) * 16.0 / 9.0), 1), Brightest(lit!, 0.1 / (2.0 * Math.Tan(Math.PI / 8.0) * 16.0 / 9.0), 1));
                    run.Note($"      {name}: signal {green}, headlight {white}, tower {least} to {most}");
                    if (hour < 20f)
                        continue;
                    if (off is 1000.0 or 4000.0)
                        Save(name + "-tower-dark", dark!);
                    run.Check(most - least > 40, $"{name}: the tower blinks");
                    run.Check(white > 60, $"{name}: the headlight shows");
                    run.Check(off > 5000.0 || green > 60, $"{name}: the signal shows");
                }
        }

        static HashSet<Tile> Around(params double[] xs) =>
            [.. xs.SelectMany(x => Enumerable.Range(-1, 3).SelectMany(i => Enumerable.Range(-1, 3).Select(j => Tiles.Under((x + i * Tiles.Size, Z + j * Tiles.Size)))))];

        void InYard()
        {
            s.SkyHour = 23f;
            // (Five side by side, lit by their flood masts, as a big one would be: nothing in them blinks or moves.)
            List<RouteObject> all = [.. Enumerable.Range(0, 5).Select(k => Stood(900001 + k, Yard, X + (k - 2) * 220.0, level))];
            renderer.Buildings.Set(all, Around([.. all.Select(o => o.X)]));
            foreach (var (name, off, up) in only.Contains("fog") ? [] : new[] { ("yard-near", 250.0, 60.0), ("yard-1.2km", 1200.0, 160.0), ("yard-2km", 2000.0, 250.0) })
            {
                Settle(off, up, name == "yard-near" ? 12.0 : 3.0);
                Save(name, Seen(20));
                OffScreen.Timed();
                Frames(40);
                run.Note($"      {name}: {renderer.LampsLit} lamps; GPU {size.X}x{size.Y}: " + string.Join(", ", OffScreen.Timed().GroupBy(t => t.Owner.ToString())
                    .Select(g => (g.Key, Ms: g.Select(t => t.Milliseconds).Order().ElementAt(g.Count() / 2))).Where(t => t.Ms > 0.03f).Select(t => $"{t.Key} {t.Ms:0.00}")));
            }

            // (In fog, the camera still, once it's come up whole: how much of the picture jumps up and down from frame to frame, a slow
            // change one way left out; and the same with no light in the air, to tell its own from the rest's.)
            s.Fog = 0.45f;
            var (air, share) = (s.VolumetricLights, new double[2]);
            for (var pass = 0; pass < 2; pass++)
            {
                s.VolumetricLights = pass == 0 ? air : 0;
                Settle(400.0, 40.0, 3.0);
                Frames(400);
                var (count, jumps, first, last, seen) = (size.X * size.Y, new int[size.X * size.Y], new byte[size.X * size.Y], new byte[size.X * size.Y], Array.Empty<byte>());
                for (var k = 0; k < 24; k++)
                {
                    seen = Seen(1);
                    for (var i = 0; i < count; i++)
                    {
                        var now = seen[i * 4 + 1];
                        if (k == 0)
                            first[i] = now;
                        else
                            jumps[i] += Math.Abs(now - last[i]);
                        last[i] = now;
                    }
                }

                // (How far it goes up and down a frame, as a mean.)
                var mean = Enumerable.Range(0, count).Select(i => (jumps[i] - Math.Abs(last[i] - first[i])) / 23.0).ToArray();
                share[pass] = mean.Count(m => m > 1.5) / (double)count;
                run.Note($"      in fog, {(pass == 0 ? "light in the air on" : "off")}: {share[pass]:0.00%} jumps over 1.5 levels a frame, {mean.Count(m => m > 4.0) / (double)count:0.00%} over 4; the most {mean.Max():0.0}; drifted {Enumerable.Range(0, count).Average(i => Math.Abs(last[i] - first[i])):0.00}");
                var name = pass == 0 ? "yard-fog" : "yard-fog-no-air";
                Save(name, seen);
                // (Where, thirty times over.)
                Save(name + "-jumps", [.. mean.SelectMany(m => new[] { (byte)Math.Min(m * 30.0, 255.0), (byte)Math.Min(m * 30.0, 255.0), (byte)Math.Min(m * 30.0, 255.0), byte.MaxValue })]);
            }

            run.Check(share[0] - share[1] < 0.002, $"the light in the air's own flicker: {share[0] - share[1]:0.00%} of the picture");
        }
    }
}
