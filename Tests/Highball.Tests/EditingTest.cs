using System.Diagnostics;
using System.Reflection;
using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;

namespace Highball.Tests;

/// How smoothly the editor edits track, on a copy of a route (its folder in HIGHBALL_TEST_ROUTE; never the route itself): signals,
/// joints, pieces made one, a turnout, track laid and undone, a sign, each with every frame timed after it; and the Outliner following.
public sealed class EditingTest : ITest
{
    public string Name => "editing";
    public TimeSpan Longest => TimeSpan.FromMinutes(12);

    private static long watchAt;

    /// The runtime's own stops of every thread (what for, how long).
    private sealed class Stops : System.Diagnostics.Tracing.EventListener
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<(long At, string What)> All = new();
        private long _began;
        private string _why = "";

        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime")
                EnableEvents(source, System.Diagnostics.Tracing.EventLevel.Informational, (System.Diagnostics.Tracing.EventKeywords)0x1);
        }

        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
        {
            if (e.EventName?.StartsWith("GCSuspendEEBegin") == true)
                (_began, _why) = (e.TimeStamp.Ticks, $"{e.Payload?[0]}");
            else if (e.EventName?.StartsWith("GCSuspendEEEnd") == true && e.TimeStamp.Ticks - _began > 100000)
                All?.Enqueue((e.TimeStamp.Ticks, $"suspending took {(e.TimeStamp.Ticks - _began) / 10000} ms (reason {_why})"));
            else if (e.EventName?.StartsWith("GCRestartEEEnd") == true && e.TimeStamp.Ticks - _began > 200000)
                All?.Enqueue((e.TimeStamp.Ticks, $"stopped {(e.TimeStamp.Ticks - _began) / 10000} ms (reason {_why})"));
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32")] private static extern nint GetCurrentThread();
    [System.Runtime.InteropServices.DllImport("kernel32")] private static extern bool GetThreadTimes(nint thread, out long made, out long gone, out long kernel, out long user);

    private static readonly BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    public IEnumerable<Step> Run(Run run)
    {
        var copy = Environment.GetEnvironmentVariable("HIGHBALL_TEST_ROUTE");
        if (copy is null || !Directory.Exists(copy) || Path.GetFullPath(copy).StartsWith(Path.GetFullPath(RailWerkz.Core.IO.ContentPath.SourceRoot), StringComparison.OrdinalIgnoreCase))
        {
            run.Fail("HIGHBALL_TEST_ROUTE isn't a copy of a route");
            yield break;
        }

        using var sampler = new StackSampler();
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        typeof(TileFiles).GetMethod("Use", Any)!.Invoke(null, [copy]);
        if (!Path.GetFullPath(TileFiles.RouteFolder).Equals(Path.GetFullPath(copy), StringComparison.OrdinalIgnoreCase))
        {
            run.Fail($"The route's {TileFiles.RouteFolder}");
            yield break;
        }

        Game.Instance.Push(new EditorScreen());
        yield return Step.Until(() => Game.Instance.Top is EditorScreen, 10, "the editor");
        var editor = (EditorScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld>(editor, "_world");
        yield return Step.For(1.0);
        if (!Peek.Field<bool>(editor, "_world3D"))
            typeof(EditorScreen).GetMethod("SetWorld3D", Any)!.Invoke(editor, [true]);
        yield return Step.Until(() => world.Terrain is not null, 240, "the editor's 3D view");
        var source = world.Terrain!.Source;
        var tool = typeof(EditorScreen).GetField("_tool", Any)!;
        tool.SetValue(editor, Enum.Parse(tool.FieldType, "Track"));
        var camera = Peek.Field<Camera>(editor, "_camera");
        // (The busiest tile.)
        var network = world.Track;
        network.ReadAll();
        var busiest = network.TileSegments.MaxBy(t => t.Value.Count).Value;
        var near = busiest.OrderBy(s => s.Id).ElementAt(busiest.Count / 2).Part.At(0.5);
        var target = source.FromRoute(near);
        camera.Pitch = -0.8f;
        (camera.X, camera.Y, camera.Z) = (target.X, 500.0, target.Z);
        yield return Step.Until(() => world.Ready, 240, "the route round it to be read in");
        var ground = source.HeightAt(target.X, target.Z);
        (camera.X, camera.Y, camera.Z) = (target.X, ground + 120.0, target.Z + 120.0);
        // (Till the background's quiet.)
        var quiet = Stopwatch.StartNew();
        bool Busy() => Workers.List.Any(w => w.Name is "Trackbed" or "Track meshes" or "Guides" or "Grading" && !w.IsStep && w.Running);
        yield return Step.Until(() =>
        {
            if (Busy())
                quiet.Restart();
            return quiet.Elapsed.TotalSeconds > 6.0;
        }, 200, "the background to go quiet");

        object? Call(string name, params object?[] args) => typeof(EditorScreen).GetMethod(name, Any, args.Select(a => a?.GetType() ?? typeof(object)).ToArray())?.Invoke(editor, args)
                                                             ?? typeof(EditorScreen).GetMethod(name, Any)!.Invoke(editor, args);
        void Change(Action edit)
        {
            Call("BeginChange");
            edit();
            Call("EndChange");
        }

        double Dist((double X, double Z) p) => Math.Abs(p.X - near.X) + Math.Abs(p.Z - near.Z);
        Func<double, double, double> flat = (x, z) => network.TrackHeightNear((x, z)) ?? ground;
        var joint = network.Nodes.Values.Where(n => n.CircuitJoint && n.Segments.Count == 2).MinBy(n => Dist((n.X, n.Z)))!;
        TrackSignal? signal = null;
        TrackNode? placed = null;
        TrackNode? free = network.Nodes.Values.Where(TrackNetwork.IsFreeEnd).MinBy(n => Dist((n.X, n.Z)));
        RouteObject? sign = null;
        var straight = network.Segments.Values.Where(s => s.Part.IsStraight && s.Part.Length > 90.0 && !network.IsLeg(s)).OrderBy(s => Dist(s.Part.At(0.5))).ToList();
        JunctionPlan? turnout = null;
        foreach (var s in straight)
            if ((turnout = network.PlanTurnout(s, s.Part.At(0.5), s.Part.DirectionAt(0.5), 10, Hand.Right, Hand.Right, 0.0)) is not null)
                break;
        var ops = new List<(string Name, Action Do)>
        {
            ("nothing", () => { }),
            ("sign placed", () => Change(() => sign = network.PlaceObject(new RouteObject { Kind = ObjectKind.Sign, Model = SignMeshes.Milepost, X = near.X + 3.0, Z = near.Z, Y = ground, Offset = 3.5, Text = "1" }))),
            ("sign deleted", () => Change(() => network.DeleteObject(sign!))),
            ("signal placed", () => Change(() => signal = network.PlaceSignal(joint, joint.Segments.First(g => network.SignalsAt(joint).All(x => network.FacingSegment(x) != g)), Hand.Right, SignalType.ColorLight))),
            ("signal deleted", () => Change(() => network.RemoveSignal(signal!))),
            ("joint placed", () => Change(() => placed = network.PlaceJoint(straight[0], straight[0].Part.At(0.4)))),
            ("joint removed", () => Change(() => network.RemoveJoint(placed!, flat))),
            ("turnout placed", () => Change(() => network.Place(turnout!, flat))),
            ("turnout undone", () => Call("Undo")),
            ("pieces made one", () =>
            {
                foreach (var node in network.Nodes.Values.Where(n => !n.Made && n.Segments.Count == 2).OrderBy(n => Dist((n.X, n.Z))).ToList())
                    if (network.PlanSimplify([.. node.Segments.SelectMany(s => TrackNetwork.RunOf(s).Segments).Distinct()]) is { Why: null } plan)
                    {
                        Change(() => network.Simplify(plan, flat));
                        return;
                    }
            }),
            ("pieces undone", () => Call("Undo")),
        };

        // (What's running whenever a frame's taking long.)
        var stuck = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        watchAt = Stopwatch.GetTimestamp();
        var watching = new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(15);
                if (Stopwatch.GetElapsedTime(Interlocked.Read(ref watchAt)).TotalMilliseconds > 60.0)
                    stuck.AddOrUpdate(sampler.Look(), 1, (_, n) => n + 1);
            }
        }) { IsBackground = true };
        watching.Start();
        using var stops = new Stops();

        foreach (var (name, act) in ops)
        {
            stuck.Clear();
            stops.All.Clear();
            GetThreadTimes(GetCurrentThread(), out _, out _, out var kernel0, out var user0);
            var frames = new List<(double Ms, double Main, string Steps)>();
            var clock = Stopwatch.StartNew();
            var pause = GC.GetTotalPauseDuration();
            var (g1, g2, alloc) = (GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalAllocatedBytes());
            var totals = new Dictionary<string, double>();
            var lastBusy = 0.0;
            var began = Stopwatch.GetTimestamp();
            var doing = Stopwatch.StartNew();
            Input.Front();
            act();
            var took = doing.Elapsed.TotalMilliseconds;
            run.Note($"      {name}: the edit {took:0.0} ms");
            quiet.Restart();
            yield return Step.Until(() =>
            {
                var now = Stopwatch.GetTimestamp();
                var ms = (now - began) * 1000.0 / Stopwatch.Frequency;
                began = now;
                Interlocked.Exchange(ref watchAt, now);
                foreach (var w in Workers.List)
                    if (!w.IsStep && w != Workers.Main && w.Current > 0.0)
                        totals[w.Name] = totals.GetValueOrDefault(w.Name) + w.Current;
                GetThreadTimes(GetCurrentThread(), out _, out _, out var kernel, out var user);
                var steps = Workers.List.Where(w => w.IsStep && w.Current > 1.0).OrderByDescending(w => w.Current).Take(5).Select(w => $"{(w.Within is { } i ? i.Name + "/" : "")}{w.Name} {w.Current:0}");
                frames.Add((ms, Workers.Main.Current, string.Join(", ", steps) + $" [kernel {(kernel - kernel0) / 10000} user {(user - user0) / 10000}]"));
                (kernel0, user0) = (kernel, user);
                if (Busy())
                {
                    quiet.Restart();
                    lastBusy = clock.Elapsed.TotalSeconds;
                }

                return clock.Elapsed.TotalSeconds > 3.0 && quiet.Elapsed.TotalSeconds > 2.0 || clock.Elapsed.TotalSeconds > 60.0;
            }, 90, "it to settle");
            frames.RemoveAt(0);
            var sorted = frames.Select(f => f.Ms).Order().ToList();
            run.Note($"        {frames.Count} frames, median {sorted[sorted.Count / 2]:0.0} ms, worst {sorted[^1]:0} ms; over 25 ms: {sorted.Count(m => m > 25.0)}, over 50 ms: {sorted.Count(m => m > 50.0)}; busy till {lastBusy:0.0} s; GC paused {(GC.GetTotalPauseDuration() - pause).TotalMilliseconds:0} ms (gen1 {GC.CollectionCount(1) - g1}, gen2 {GC.CollectionCount(2) - g2}), {(GC.GetTotalAllocatedBytes() - alloc) / 1e6:0} MB");
            run.Note($"        runtime stops: {string.Join("; ", stops.All.Select(x => x.What).Take(20))}");
            run.Note("        while stuck: " + string.Join(Environment.NewLine + "            ", stuck.OrderByDescending(x => x.Value).Take(12).Select(x => $"{x.Key} x{x.Value}")));
            run.Note($"        background: {string.Join(", ", totals.Where(t => t.Value > 20.0).OrderByDescending(t => t.Value).Select(t => $"{t.Key} {t.Value:0}"))}");
            foreach (var k in Enumerable.Range(0, frames.Count).OrderByDescending(k => frames[k].Ms).Take(3).Order().Where(k => frames[k].Ms > 20.0))
                for (var j = Math.Max(k - 2, 0); j <= Math.Min(k + 2, frames.Count - 1); j++)
                    run.Note($"        {(j == k ? ">" : " ")} frame {j}: {frames[j].Ms:0} ms (main {frames[j].Main:0}): {frames[j].Steps}");
        }

        // --- The ground under the track, the same as looking at every metre there is. ---
        foreach (var (tile, _) in network.TileSegments.OrderByDescending(t => t.Value.Count).Take(1))
        {
            var pieces = network.SegmentsNear(tile).Where(g => Trackbed.Near(g.Part, tile)).Select(g => (Trackbed.Piece)typeof(RouteWorld).GetMethod("PieceOf", Any)!.Invoke(world, [g])!).ToList();
            var watch = Stopwatch.StartNew();
            var grid = Trackbed.Build(tile, pieces, [], []);
            var took = watch.ElapsedMilliseconds;
            var all = new EditGrid<TrackbedSample>(TileEdits.HeightSamples);
            var (x0, z0) = (tile.I * Tiles.Size, -(tile.J + 1) * Tiles.Size);
            watch.Restart();
            var rows = new TrackbedSample[TileEdits.HeightSamples][];
            Parallel.For(0, TileEdits.HeightSamples / 8, row =>
            {
                var sz = row * 8;
                rows[sz] = new TrackbedSample[TileEdits.HeightSamples];
                foreach (var piece in pieces)
                {
                    var ends = Math.Sqrt(Math.Pow(piece.Part.To.X - piece.Part.From.X, 2) + Math.Pow(piece.Part.To.Z - piece.Part.From.Z, 2));
                    for (var sx = 0; sx < TileEdits.HeightSamples; sx++)
                    {
                        var p = (X: x0 + sx, Z: z0 + sz);
                        // (Further than its whole length and its reach from its start: not it.)
                        if (Math.Abs(p.X - piece.Part.From.X) > piece.Part.Length + 60.0 || Math.Abs(p.Z - piece.Part.From.Z) > piece.Part.Length + 60.0)
                            continue;
                        var t = piece.Part.NearestShare(p);
                        var (px, pz) = piece.Part.At(t);
                        var d = Math.Sqrt((p.X - px) * (p.X - px) + (p.Z - pz) * (p.Z - pz));
                        if (d > Trackbed.Reach || piece.Bridged is { } over && Array.Exists(over, b => t > b.From && t < b.To))
                            continue;
                        ref var was = ref rows[sz][sx];
                        if (was.On == 0 || d < was.Distance)
                            was = new TrackbedSample { Level = (float)piece.HeightAt(t), Distance = (float)d, On = 1 };
                    }
                }
            });
            var (shaped, differ) = (0, 0);
            for (var sz = 0; sz < TileEdits.HeightSamples - 8; sz += 8)
                for (var sx = 0; sx < TileEdits.HeightSamples; sx++)
                {
                    var (x, y) = (rows[sz][sx], grid.Get(sx, sz));
                    shaped += x.On;
                    differ += (x.On, x.Level, x.Distance) == (y.On, y.Level, y.Distance) ? 0 : 1;
                }

            run.Check(differ == 0 && shaped > 0, $"{TileFiles.NameOf(tile)}'s ground built ({pieces.Count} pieces, {took} ms) is the same as every metre looked at ({shaped} samples, {differ} differ)");
            yield return Step.Next;
        }

        // --- The Outliner made again, a slice at a time. ---
        {
            Change(() => sign = network.PlaceObject(new RouteObject { Kind = ObjectKind.Sign, Model = SignMeshes.Milepost, X = near.X + 3.0, Z = near.Z, Y = ground, Offset = 3.5, Text = "1" }));
            Change(() => network.DeleteObject(sign!));
            var slices = ((IEnumerable<bool>)Call("BuildOutline", 0)!).GetEnumerator();
            var times = new List<double>();
            for (var more = true; more;)
            {
                var watch = Stopwatch.StartNew();
                more = slices.MoveNext();
                times.Add(watch.Elapsed.TotalMilliseconds);
            }

            run.Note($"      The Outliner made again: {times.Count} slices, {times.Sum():0.0} ms, the longest {times.Max():0.0} ms");
        }

        // --- The Outliner, after a sign's put down and deleted. ---
        int Signs() => Peek.Field<System.Collections.IDictionary>(editor, "_outline").Values.Cast<System.Collections.IEnumerable>()
            .Sum(groups => groups.Cast<System.Collections.IEnumerable>().Sum(g => g.Cast<object>().Count(i => i.GetType().GetProperty("Object")!.GetValue(i) is RouteObject { Kind: ObjectKind.Sign })));
        yield return Step.For(2.0);
        var signs = Signs();
        Change(() => sign = network.PlaceObject(new RouteObject { Kind = ObjectKind.Sign, Model = SignMeshes.Milepost, X = near.X + 3.0, Z = near.Z, Y = ground, Offset = 3.5, Text = "1" }));
        yield return Step.For(2.0);
        run.Check(Signs() == signs + 1, $"The Outliner lists a sign put down ({signs}, then {Signs()})");
        Change(() => network.DeleteObject(sign!));
        yield return Step.For(2.0);
        run.Check(Signs() == signs, $"And drops it once it's deleted ({Signs()})");
        run.Pass("Editing");
    }
}
