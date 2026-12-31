using System.Reflection;
using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The glow round bright lamps (Flare) at night: a headlight up in the open from half a metre off to seven hundred, in clear air and in
/// fog; and (plants) a row of them behind trees and bushes in a wind, each one's brightness on the screen taken picture after picture for
/// how steady it is, the camera still and creeping. The lamps are only in what's drawn: the route's neither changed nor written.
public sealed class LampGlow(bool plants) : ITest
{
    public string Name => plants ? "lamp-glow-plants" : "lamp-glow";
    public TimeSpan Longest => TimeSpan.FromMinutes(5);

    private static readonly ExtraBoardPlace Plymouth = new("Plymouth Diamond", 1024827.189, 483.979, 444090.095, 35.258f, -37.815f);
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private const string High = "rw_prop_dumpster", Low = "rw_prop_bollard";
    private const double Up = 60.0, LowUp = 3.0, Off = 170.0;

    public IEnumerable<Step> Run(Run run)
    {
        var s = Settings.Current;
        var was = (s.SkyMonth, s.SkyDay, s.SkyHour, s.WeatherMode, s.Temperature, s.SnowCover, s.Precipitation, s.PrecipitationRate, s.WindSpeed, s.Fog, s.Bloom);
        try
        {
            foreach (var step in Look(run))
                yield return step;
        }
        finally
        {
            (s.SkyMonth, s.SkyDay, s.SkyHour, s.WeatherMode, s.Temperature, s.SnowCover, s.Precipitation, s.PrecipitationRate, s.WindSpeed, s.Fog, s.Bloom) = was;
        }
    }

    private IEnumerable<Step> Look(Run run)
    {
        var s = Settings.Current;
        (s.SkyMonth, s.SkyDay, s.SkyHour) = (6, 15, 0.5f);
        (s.WeatherMode, s.Temperature, s.SnowCover, s.Precipitation, s.PrecipitationRate, s.WindSpeed, s.Fog) = ("Fixed", 22f, 0f, "None", 0f, 9f, 0f);
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        Game.Instance.Push(new GameScreen(GameRole.Alone, TileFiles.Route, start: Plymouth));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game screen");
        var screen = (GameScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld?>(screen, "_world")!;
        var loading = Peek.Field<LoadingScreen>(screen, "_loading");
        yield return Step.Until(() => world.Ready && !loading.Holding, 150, "the route to load");
        var camera = Peek.Field<Camera>(screen, "_camera");
        var fly = Peek.Field<FlyCamera>(screen, "_fly");
        var (source, renderer) = (world.Terrain!.Source, world.Renderer!);
        var (cx, cz) = (Plymouth.East + 300.0, -Plymouth.North + 300.0);
        double Ground(double x, double z) => source.FromRoute((x, z)) is var w && source.TryHeightAt(w.Item1, w.Item2, out var h) ? h : Plymouth.Height;

        // (One high up facing north; and the row, from 60 to 130 degrees off to the east where the trees are, low to high, each facing the middle.)
        var placed = new List<RouteObject> { new() { Id = 900001, Kind = ObjectKind.Structure, Model = High, X = cx, Z = cz, Y = Ground(cx, cz), Heading = 0.0, Tile = Tiles.Under(cx, cz) } };
        for (var k = 0; k < 24; k++)
        {
            var bearing = 70.0 + k * 1.5;
            var (sin, cos) = Math.SinCos(bearing * Math.PI / 180.0);
            var (x, z) = (cx + sin * Off, cz - cos * Off);
            placed.Add(new RouteObject { Id = 900002 + k, Kind = ObjectKind.Structure, Model = Low, X = x, Z = z, Y = Ground(cx, cz) + k % 4 * 2.5, Heading = bearing + 180.0, Tile = Tiles.Under(x, z) });
        }

        renderer.Buildings.Set(placed, placed.Select(o => o.Tile).ToHashSet());
        var lamps = (System.Collections.IDictionary)typeof(BuildingMeshes).GetField("_lamps", Any)!.GetValue(renderer.Buildings)!;
        yield return Step.Until(() => lamps.Contains(High) && lamps.Contains(Low), 60, "the props to be read");
        var kindOf = typeof(BuildingMeshes).GetNestedType("LampKind", BindingFlags.NonPublic)!;
        var lampOf = typeof(BuildingMeshes).GetNestedType("BuildingLamp", BindingFlags.NonPublic)!;
        void Light(string model, float up, float along = 0f)
        {
            // (As a locomotive's headlight: Settings.LocoLamps.)
            var kind = Activator.CreateInstance(kindOf, Any, null, [4300f, 12000f, 450f, 3f, 10f, 10f, true, null], null);
            var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(lampOf))!;
            list.Add(Activator.CreateInstance(lampOf, Any, null, [kind, new Brutal.Numerics.float3(0f, up, along), new Brutal.Numerics.float3(0f, 0f, 1f), null, default(Brutal.Numerics.float2)], null));
            lamps[model] = list;
        }

        Light(High, (float)Up);
        Light(Low, -500f);
        var way0 = TrackNetwork.WayOf(270.0);
        run.Note($"NOTE  heading 270 is ({way0.X:0.0}, {way0.Z:0.0})");
        yield return Step.For(3.0);

        void Stand((double X, double Y, double Z) at, float yaw, float pitch)
        {
            var (x, z) = source.FromRoute((at.X, at.Z));
            (camera.X, camera.Y, camera.Z) = (x, at.Y, z);
            fly.Look(yaw, pitch, 1f, fly.Speed);
            fly.Stop();
        }

        var ahead = TrackNetwork.WayOf(0.0);
        foreach (var fog in plants ? [] : new[] { 0f, 1f })
        {
            s.Fog = fog;
            yield return Step.For(3.0);
            foreach (var d in new[] { 0.5, 1.0, 2.0, 4.0, 10.0, 40.0, 150.0, 500.0, 700.0 })
            {
                Stand((cx + ahead.X * d, placed[0].Y + Up, cz + ahead.Z * d), MathF.Atan2((float)-ahead.X, (float)ahead.Z), 0f);
                yield return Step.For(1.2);
                run.Shot($"open-{(fog > 0f ? "fog" : "clear")}-{d:000.0}m");
                if (fog > 0f || d is not (1.0 or 2.0))
                    continue;
                // (The same with the bloom pass off: whose edge it is.)
                s.Bloom = false;
                yield return Step.For(0.6);
                run.Shot($"nobloom-{d:000.0}m");
                s.Bloom = true;
            }
        }

        if (!plants)
        {
            // (One going by at 45 m/s, a hundred mph: the same glare from frame to frame, never let go and brought up again.)
            Stand((cx + ahead.X * 200.0, placed[0].Y + Up, cz + ahead.Z * 200.0), MathF.Atan2((float)-ahead.X, (float)ahead.Z), 0f);
            yield return Step.For(1.0);
            var kept = (System.Collections.IList)Peek.Field<object>(Peek.Field<Flare>(renderer, "_flare"), "_kept");
            var first = kept.Cast<object>().ToHashSet();
            var (began, lost, frames) = (System.Diagnostics.Stopwatch.GetTimestamp(), 0, 0);
            for (var at = 0.0; at < 30.0; at = System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalSeconds * 45.0)
            {
                Light(High, (float)Up, (float)at);
                yield return Step.Next;
                frames++;
                if (kept.Cast<object>().Any(g => !first.Contains(g)) || kept.Count != first.Count)
                    lost++;
            }

            run.Check(first.Count == 1 && lost == 0, $"a moving lamp keeps its glare ({first.Count} glaring, {frames} frames, {lost} with another)");
            run.Pass("Done");
            yield break;
        }

        // The row behind the plants.
        s.Fog = 0f;
        Light(High, -500f);
        Light(Low, (float)LowUp);
        var middle = (X: cx, Y: Ground(cx, cz) + LowUp, Z: cz);
        var grab = typeof(Screenshot).GetMethod("Grab", Any)!;
        foreach (var creeping in new[] { false, true })
        {
            var (changes, jumps, count) = (0.0, 0, 0);
            for (var side = 0; side < 1; side++)
            {
                var yaw = 87f * MathF.PI / 180f;
                Stand(middle, yaw, 0f);
                yield return Step.For(side == 0 ? 4.0 : 1.5);
                var seen = new Dictionary<int, List<double>>();
                for (var shot = 0; shot < 80; shot++)
                {
                    if (creeping)
                    {
                        camera.X += camera.Right.X * 0.06;
                        camera.Z += camera.Right.Z * 0.06;
                    }

                    yield return Step.Next;
                    yield return Step.Next;
                    var window = Window.Find();
                    var (_, width, height) = Window.Client(window);
                    var pixels = (byte[])grab.Invoke(null, [window, width, height, true, 0, 0])!;
                    var tan = MathF.Tan(camera.FieldOfView * 0.5f);
                    for (var k = 1; k < placed.Count; k++)
                    {
                        var (lx, lz) = source.FromRoute((placed[k].X, placed[k].Z));
                        var to = new Brutal.Numerics.float3((float)(lx - camera.X), (float)(placed[k].Y + LowUp - camera.Y), (float)(lz - camera.Z));
                        float Dot(Brutal.Numerics.float3 a) => a.X * to.X + a.Y * to.Y + a.Z * to.Z;
                        var depth = Dot(camera.Forward);
                        if (depth < 1f)
                            continue;
                        var px = (int)((Dot(camera.Right) / (depth * tan) / width * height * 0.5f + 0.5f) * width);
                        var py = (int)((0.5f - Dot(camera.Up) / (depth * tan) * 0.5f) * height);
                        const int half = 14;
                        if (px < half || py < half || px >= width - half || py >= height - half)
                            continue;
                        var sum = 0.0;
                        for (var y = py - half; y < py + half; y++)
                            for (var x = px - half; x < px + half; x++)
                                sum += pixels[(y * width + x) * 4 + 1];
                        (seen.TryGetValue(k, out var list) ? list : seen[k] = []).Add(sum / (4 * half * half));
                    }
                }

                run.Shot($"row-{(creeping ? "creeping" : "still")}-{side}");
                foreach (var (k, list) in seen.Where(p => p.Value.Count == 80))
                {
                    var steps = list.Zip(list.Skip(1), (a, b) => Math.Abs(a - b)).ToList();
                    changes += steps.Average();
                    jumps += steps.Count(d => d > 12.0);
                    count++;
                    run.Note($"NOTE  {(creeping ? "creeping" : "still")} {side} lamp {k}: brightness {list.Average():0.0} ({list.Min():0.0} to {list.Max():0.0}), change a picture {steps.Average():0.00}, most {steps.Max():0.0}");
                }
            }

            run.Note($"NOTE  {(creeping ? "creeping" : "still")}: {count} lamps, change a picture {changes / Math.Max(count, 1):0.000} on average, {jumps} jumps");
        }

        // What it costs, the whole row glaring.
        var took = new Dictionary<string, List<float>>();
        for (var f = 0; f < 200; f++)
        {
            foreach (var (pass, ms) in Game.Instance.GpuPasses)
                (took.TryGetValue(pass, out var list) ? list : took[pass] = []).Add(ms);
            yield return Step.Next;
        }

        run.Note("NOTE  GPU: " + string.Join(", ", new[] { "Particles", "Lamp glow" }.Where(took.ContainsKey).Select(p => $"{p} {took[p].Order().ElementAt(took[p].Count / 2):0.000} ms")));
        run.Pass("Done");
    }
}
