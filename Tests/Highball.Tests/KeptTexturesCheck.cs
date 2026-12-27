using System.Collections;
using System.Diagnostics;
using System.Reflection;
using Highball.World;
using RailWerkz.Vulkan;

namespace Highball.Tests;

/// The buildings', signs', signals', poles' and crossings' memory as tiles come and go, on the GPU itself but with no window: a route's
/// own (its folder given; only read), half its tiles in, the other half in and out again, and all of them out.
public static class KeptTexturesCheck
{
    public const string Name = "kept-textures";
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;

    public static int Check(string folder)
    {
        var run = new Run(Name);
        VramReport.BareGpu();
        var track = new TrackNetwork(folder, Regions.Load(folder));
        track.Open();
        track.ReadAll();
        using var buildings = new BuildingMeshes();
        using var signs = new SignMeshes();
        using var signals = new SignalMeshes();
        using var objects = new ObjectMeshes();
        using var crossings = new CrossingMeshes();

        var tiles = track.TileObjects.Where(t => t.Value.Count > 0).Select(t => t.Key).Concat(track.TileSignals.Where(t => t.Value.Count > 0).Select(t => t.Key))
            .Distinct().OrderBy(t => t.I).ThenBy(t => t.J).ToList();
        // (The half with fewer kinds of building first, so the other brings its own.)
        var halves = new[] { tiles.Take(tiles.Count / 2).ToHashSet(), tiles.Skip(tiles.Count / 2).ToHashSet() }
            .OrderBy(h => h.SelectMany(t => track.TileObjects.TryGetValue(t, out var o) ? o.Values : Enumerable.Empty<RouteObject>()).Where(o => o.Kind == ObjectKind.Structure).Select(o => o.Model).Distinct().Count()).ToArray();
        var layouts = track.TileObjects.Values.SelectMany(o => o.Values).Where(o => o.Kind == ObjectKind.Crossing)
            .Select(o => Crossings.Lay(o, track.SegmentsNear, track.ProfileOf, (_, _) => track.SegmentsNear((o.X, o.Z), 40.0) is [var s, ..] ? track.ProfileOf(s).HeightAt(0.0) : 0.0))
            .OfType<CrossingLayout>().ToList();
        Console.WriteLine($"{tiles.Count} tiles, {layouts.Count} crossings");

        var (slowest, at) = (0.0, "");
        void Timed(string what, Action act)
        {
            var from = Stopwatch.GetTimestamp();
            act();
            var took = Stopwatch.GetElapsedTime(from).TotalMilliseconds;
            if (took > slowest)
                (slowest, at) = (took, what);
        }

        void Show(HashSet<Tile> shown)
        {
            var only = tiles.ToHashSet();
            var here = shown.SelectMany(t => track.TileObjects.TryGetValue(t, out var filed) ? filed.Values : Enumerable.Empty<RouteObject>()).ToList();
            buildings.Set(here, only);
            signs.Set(here, only);
            objects.Set(here, track.Spans(shown), only);
            signals.Set(track.SignalPlacements(shown), track.BridgePlacements(shown), track.HousePlacements(shown), only);
            crossings.Set(layouts.Where(l => shown.Contains(l.Crossing.Tile)).Select(l => (l, CentreLine.Dashed, CentreLine.Dashed)), only);
        }

        // (What's to be uploaded thrown away, and what's let go freed: there are no frames to do either.)
        var deferred = typeof(Gpu).GetMethod("RunDeferred", Any)!;
        void Frame()
        {
            Timed("buildings", buildings.TakeIn);
            Timed("signs", signs.TakeIn);
            Timed("signals", signals.TakeIn);
            Timed("lights and poles", objects.TakeIn);
            Timed("crossings", crossings.TakeIn);
            foreach (var name in new[] { "Pending", "PendingWork" })
            {
                var list = (IList)typeof(Buffers).GetField(name, Any)!.GetValue(null)!;
                foreach (var item in list)
                    ((IDisposable)item.GetType().GetField("Item1")!.GetValue(item)!).Dispose();
                list.Clear();
            }

            deferred.Invoke(null, null);
        }

        object[] owners = [Peek.Field<object>(buildings, "_placed"), Peek.Field<object>(signs, "_placed"), signals, objects, crossings];
        var kept = owners.Select(o => o.GetType().GetField("_textures", Any)!.GetValue(o)!).ToArray();
        int Waiting() => kept.Sum(k => ((ICollection)k.GetType().GetField("_waiting", Any)!.GetValue(k)!).Count)
            + owners.Where(o => o != (object)crossings).Sum(o => Peek.Field<object>(o, "_builds") is var b ? ((ICollection)b.GetType().GetField("_work", Any)!.GetValue(b)!).Count : 0);
        List<KeptTexture> Held() => [.. kept.SelectMany(k => ((IEnumerable)k.GetType().GetField("_kept", Any)!.GetValue(k)!).Cast<object>().Select(p => (KeptTexture)p.GetType().GetProperty("Value")!.GetValue(p)!))];
        long Megabytes() => MemoryUse.Read()!.Parts.Where(p => p.Name.StartsWith("models.") || p.Name.StartsWith("objects.")).Sum(p => p.Bytes) >> 20;

        void Settle(double seconds = 0.0)
        {
            var watch = Stopwatch.StartNew();
            while (Waiting() > 0 || watch.Elapsed.TotalSeconds < seconds)
            {
                Frame();
                Thread.Sleep(5);
            }

            Frame();
        }

        (long Mb, int Textures) Now(string what)
        {
            var now = (Megabytes(), Held().Count);
            Console.WriteLine($"{what}: {now.Item1} MB, {now.Count} textures; slowest step so far {slowest:0.0} ms ({at})");
            return now;
        }

        Show(halves[0]);
        Settle();
        var first = Now("one half in");
        Show([.. tiles]);
        Settle();
        var both = Now("both in");
        var had = Held().ToHashSet();
        run.Check(had.All(t => t.Ready), $"every texture made: {had.Count}");
        run.Check(both.Mb > first.Mb && both.Textures > first.Textures, $"the other half brought its own: {first.Mb} MB, {first.Textures} textures, then {both.Mb} MB, {both.Textures}");

        Show(halves[0]);
        Settle(3.0);
        Show([.. tiles]);
        Settle();
        run.Check(Held().ToHashSet().SetEquals(had), "gone for 3 s and back: the same textures, none read again");

        Show(halves[0]);
        Settle(24.0);
        // (A model's mesh goes first, then its textures as long again after.)
        Settle(22.0);
        var after = Now("the other half gone 46 s");
        run.Check(after.Textures == first.Textures && Math.Abs(after.Mb - first.Mb) <= 2, $"back to what one half takes: {after.Mb} MB of {first.Mb}, {after.Textures} textures of {first.Textures}");

        Show([.. tiles]);
        Settle();
        var back = Now("both in again");
        run.Check(back.Textures == both.Textures && Math.Abs(back.Mb - both.Mb) <= 2 && Held().All(t => t.Ready), $"back in: {back.Mb} MB of {both.Mb}, {back.Textures} textures of {both.Textures}, all made");

        Show([]);
        Settle(46.0);
        var none = Now("all gone");
        run.Check(none is { Textures: 0, Mb: <= 1 }, $"all gone: {none.Mb} MB, {none.Textures} textures");
        run.Write();
        return run.Passed ? 0 : 1;
    }
}
