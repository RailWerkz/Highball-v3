using System.Diagnostics;
using System.Reflection;
using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The Extra Board travel the user reported lag after (read only: the route's never written): single player opened at Plymouth Diamond,
/// then travelled to Cajon Summit, and each stretch after timed: frame times, the main thread's steps at their longest, and what the main
/// thread was in whenever a frame took long (StackSampler). Held still, then flown along, at each place.
public sealed class TravelLag(string name = "travel-lag", bool fromCajon = false) : ITest
{
    public string Name => name;
    public TimeSpan Longest => TimeSpan.FromMinutes(12);

    private static readonly ExtraBoardPlace Plymouth = new("Plymouth Diamond", 1024827.189, 483.979, 444090.095, 35.258f, -37.815f);
    private static readonly ExtraBoardPlace Cajon = new("Cajon Summit", -1949098.997, 1350.297, -285745.084, -63.312f, -13.035f);

    private static readonly BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    public IEnumerable<Step> Run(Run run)
    {
        using var sampler = new StackSampler();
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        var (first, second) = fromCajon ? (Cajon, Plymouth) : (Plymouth, Cajon);
        Game.Instance.Push(new GameScreen(GameRole.Alone, TileFiles.Route, start: first));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game screen");
        var screen = (GameScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld?>(screen, "_world");
        if (!run.Check(world is not null, $"Single player opened on {TileFiles.Route}"))
            yield break;
        var loading = Peek.Field<LoadingScreen>(screen, "_loading");
        yield return Step.Until(() => world!.Ready && !loading.Holding, 300, "the route to load");
        run.Pass($"Loaded at {first.Name}");
        Input.Front();
        var camera = Peek.Field<Camera>(screen, "_camera");
        var source = world!.Terrain!.Source;

        // (What the main thread's in whenever a frame's been going 40 ms.)
        var stuck = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        long watchAt = Stopwatch.GetTimestamp();
        var watching = new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(10);
                if (Stopwatch.GetElapsedTime(Interlocked.Read(ref watchAt)).TotalMilliseconds > 40.0)
                    stuck.AddOrUpdate(sampler.Look(), 1, (_, n) => n + 1);
            }
        }) { IsBackground = true };
        watching.Start();

        IEnumerable<Step> Stretch(string name, double seconds, double flySpeed)
        {
            stuck.Clear();
            var frames = new List<double>();
            var most = new Dictionary<string, double>();
            var clock = Stopwatch.StartNew();
            var began = Stopwatch.GetTimestamp();
            var frameField = typeof(RailWerkz.Vulkan.Gpu).GetField("_frameNumber", BindingFlags.NonPublic | BindingFlags.Static)!;
            long FrameNumber() => Convert.ToInt64(frameField.GetValue(null));
            var frameWas = FrameNumber();
            var (g2, pause, alloc) = (GC.CollectionCount(2), GC.GetTotalPauseDuration(), GC.GetTotalAllocatedBytes());
            var way = (X: Math.Sin(camera.Yaw), Z: -Math.Cos(camera.Yaw));
            var track = world.Track;
            int[] Counters() => [track.Version, track.EditVersion, track.StreamVersion, track.GradeVersion, track.ObjectsVersion, track.BridgesVersion,
                track.TunnelsVersion, source.TilesVersion, source.GroundVersion, source.FullVersion, track.Loaded, source.TilesHeld.Count];
            string[] names = ["Version", "Edit", "Stream", "Grade", "Objects", "Bridges", "Tunnels", "TerrainTiles", "Ground", "Full", "TrackLoaded", "TerrainHeld"];
            var from = Counters();
            var meshDue = Peek.Field<HashSet<Tile>>(world, "_meshDue");
            var bridgeDue = Peek.Field<HashSet<Tile>>(world, "_bridgeMeshDue");
            var dueSeen = new Dictionary<Tile, int>();
            var wasDue = new HashSet<Tile>();
            var changedTiles = track.Changed.Listen();
            var changedSeen = new Dictionary<Tile, int>();
            yield return Step.Until(() =>
            {
                var now = Stopwatch.GetTimestamp();
                // (The runner's called once every few of the game's frames: each call's time shared by the frames since the last.)
                var frameNow = FrameNumber();
                var gap = (now - began) * 1000.0 / Stopwatch.Frequency;
                frames.Add(frameNow > frameWas ? gap / (frameNow - frameWas) : gap);
                (began, frameWas) = (now, frameNow);
                Interlocked.Exchange(ref watchAt, now);
                foreach (var t in meshDue.Concat(bridgeDue))
                    if (!wasDue.Contains(t))
                        dueSeen[t] = dueSeen.GetValueOrDefault(t) + 1;
                wasDue = [.. meshDue.Concat(bridgeDue)];
                foreach (var t in changedTiles)
                    changedSeen[t] = changedSeen.GetValueOrDefault(t) + 1;
                changedTiles.Clear();
                foreach (var w in Workers.List)
                    if (w.Current > 0.5)
                    {
                        var key = w.IsStep && w.Within is { } within ? $"{within.Name}/{w.Name}" : w.Name;
                        most[key] = Math.Max(most.GetValueOrDefault(key), w.Current);
                    }

                if (flySpeed > 0.0)
                {
                    var dt = gap / 1000.0;
                    (camera.X, camera.Z) = (camera.X + way.X * flySpeed * dt, camera.Z + way.Z * flySpeed * dt);
                }

                return clock.Elapsed.TotalSeconds > seconds;
            }, seconds + 30, name);
            frames.RemoveAt(0);
            var sorted = frames.Order().ToList();
            run.Note($"      {name}: {frames.Count} frames, median {sorted[sorted.Count / 2]:0.0} ms, worst {sorted[^1]:0} ms; over 25 ms {sorted.Count(m => m > 25.0)}, over 50 ms {sorted.Count(m => m > 50.0)}; " +
                     $"gen2 {GC.CollectionCount(2) - g2}, GC paused {(GC.GetTotalPauseDuration() - pause).TotalMilliseconds:0} ms, {(GC.GetTotalAllocatedBytes() - alloc) / 1e6:0} MB");
            var to = Counters();
            run.Note($"        counters: {string.Join(", ", names.Select((n, k) => $"{n} {from[k]}->{to[k]}"))}");
            run.Note($"        tiles made due: {dueSeen.Count} tiles, {dueSeen.Values.Sum()} times; most: {string.Join(", ", dueSeen.OrderByDescending(d => d.Value).Take(8).Select(d => $"({d.Key.I},{d.Key.J}) x{d.Value}"))}");
            run.Note($"        track tiles touched: {changedSeen.Count} tiles, {changedSeen.Values.Sum()} frame-touches; most: {string.Join(", ", changedSeen.OrderByDescending(d => d.Value).Take(8).Select(d => $"({d.Key.I},{d.Key.J}) x{d.Value}"))}");
            run.Note($"        longest: {string.Join(", ", most.Where(m => m.Value > 2.0).OrderByDescending(m => m.Value).Take(16).Select(m => $"{m.Key} {m.Value:0.0}"))}");
            run.Note("        while stuck: " + string.Join(Environment.NewLine + "            ", stuck.OrderByDescending(x => x.Value).Take(14).Select(x => $"{x.Key} x{x.Value}")));
        }

        yield return Step.For(5.0);
        foreach (var step in Stretch($"{first.Name}, held still", 20.0, 0.0))
            yield return step;
        foreach (var step in Stretch($"{first.Name}, flown at 60 m/s", 30.0, 60.0))
            yield return step;
        foreach (var step in Stretch($"{first.Name}, held still after flying", 20.0, 0.0))
            yield return step;

        typeof(GameScreen).GetMethod("Travel", Any)!.Invoke(screen, [source, second]);
        run.Note($"NOTE  Travelled to {second.Name}");
        foreach (var step in Stretch($"{second.Name}, the first 20 s", 20.0, 0.0))
            yield return step;
        foreach (var step in Stretch($"{second.Name}, 20-40 s", 20.0, 0.0))
            yield return step;
        foreach (var step in Stretch($"{second.Name}, flown at 60 m/s", 30.0, 60.0))
            yield return step;
        foreach (var step in Stretch($"{second.Name}, held still after flying", 20.0, 0.0))
            yield return step;
        run.Shot("after");
        run.Pass("Done");
    }
}
