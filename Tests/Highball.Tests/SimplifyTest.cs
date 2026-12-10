using System.Reflection;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;

namespace Highball.Tests;

/// Simplify: on a copy of the route's track, every two and three pieces one after another planned, each that can be done done, undone
/// and done again, the ends and the rails checked to be where they should be, and the copy read back as it was saved. Then in the
/// editor two pieces picked with Ctrl and the mouse (never entered: the route isn't changed).
public sealed class SimplifyTest : ITest
{
    public string Name => "simplify";
    public TimeSpan Longest => TimeSpan.FromMinutes(8);

    private static readonly BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    private static double Angle((double X, double Z) a, (double X, double Z) b) => Math.Abs(Math.Atan2(a.X * b.Z - a.Z * b.X, a.X * b.X + a.Z * b.Z)) * 180.0 / Math.PI;

    public IEnumerable<Step> Run(Run run)
    {
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        Game.Instance.Push(new EditorScreen());
        yield return Step.Until(() => Game.Instance.Top is EditorScreen, 10, "the editor");
        var editor = (EditorScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld>(editor, "_world");
        // (Left in 2D last time: the 3D button.)
        yield return Step.For(1.0);
        if (!Peek.Field<bool>(editor, "_world3D"))
            typeof(EditorScreen).GetMethod("SetWorld3D", Any)!.Invoke(editor, [true]);
        yield return Step.Until(() => world.Terrain is not null, 240, "the editor's 3D view");

        // --- On a copy. ---
        var folder = Path.Combine(Path.GetTempPath(), $"highball-simplify-{Environment.ProcessId}");
        foreach (var file in Directory.EnumerateFiles(TileFiles.RouteFolder, "*.xml", SearchOption.AllDirectories))
        {
            var to = Path.Combine(folder, Path.GetRelativePath(TileFiles.RouteFolder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to, true);
        }

        TrackNetwork Read()
        {
            var network = new TrackNetwork(folder, world.Regions);
            network.Open();
            network.ReadAll();
            return network;
        }

        var track = Read();
        var (before, nodes) = (track.Segments.Count, track.Nodes.Count);
        var (tried, done, spots, worst) = (0, 0, 0, 0.0);
        var kinds = new Dictionary<string, int>();
        var whys = new Dictionary<string, int>();
        (double X, double Z)? where = null;
        var first = true;
        for (var again = true; again;)
        {
            again = false;
            foreach (var node in track.Nodes.Values.OrderBy(n => n.Id).ToList())
            {
                if (!track.Nodes.ContainsKey(node.Id) || node.Made || node.Segments.Count != 2)
                    continue;
                var picked = node.Segments.SelectMany(s => TrackNetwork.RunOf(s).Segments).Distinct().ToList();
                var plan = track.PlanSimplify(picked);
                tried++;
                if (plan.Why is { } why)
                {
                    var key = why.StartsWith("Would move") ? "Would move the rails too far" : why;
                    whys[key] = whys.GetValueOrDefault(key) + 1;
                    continue;
                }

                var (a, b) = (plan.A!, plan.B!);
                var (pa, pb) = ((a.X, a.Z), (b.X, b.Z));
                var was = plan.Segments.Select(s => s.Part).ToList();
                // (How far out of line a piece is at an end with the track beyond it.)
                static double Kink(TrackNode n, TrackSegment own) => n.Segments.Where(s => s != own)
                    .Select(s => 180.0 - Angle(TrackNetwork.Leaving(s, n), TrackNetwork.Leaving(own, n))).Append(180.0).Min();
                var (outA, outB) = (Kink(a, plan.Segments[0]), Kink(b, plan.Segments[^1]));
                track.Begin();
                track.Simplify(plan, (_, _) => 200.0);
                var change = track.End()!;
                if (first)
                {
                    first = false;
                    track.Undo(change);
                    run.Check(plan.Segments.All(s => track.Segments.ContainsKey(s.Id)) && track.Segments.Count == before, "Undo puts the pieces back");
                    track.Redo(change);
                    run.Check(!plan.Segments.Any(s => track.Segments.ContainsKey(s.Id)), "Redo makes them one again");
                }

                var nowA = change.Added.First(s => s.From == a || s.To == a);
                var nowB = change.Added.First(s => s.From == b || s.To == b);
                var (kinkA, kinkB) = (Math.Max(0.0, Kink(a, nowA) - outA), Math.Max(0.0, Kink(b, nowB) - outB));
                var off = was.SelectMany(p => Enumerable.Range(0, 41).Select(k => p.At(k / 40.0))).Max(p => change.Added.Min(s => s.Part.DistanceTo(p)));
                worst = Math.Max(worst, off);
                if (kinkA > 0.12 || kinkB > 0.12 || off > TrackNetwork.MostMoved + 0.05 || pa != (a.X, a.Z) || pb != (b.X, b.Z) ||
                    !TrackNetwork.RunOf(nowA).Segments.Contains(nowB))
                    run.Fail($"Node {node.Id}: kinks {kinkA:0.000} and {kinkB:0.000} degrees, rails {off:0.00} m off ({string.Join(" + ", was.Select(Kind))} to {string.Join(" + ", plan.Parts.Select(Kind))})");
                where ??= (node.X, node.Z);
                done++;
                again = true;
                var to = string.Join(" + ", plan.Parts.Select(Kind));
                kinds[to] = kinds.GetValueOrDefault(to) + 1;
            }

            spots++;
        }

        run.Note($"      {tried} tried in {spots} rounds, {done} done: {string.Join(", ", kinds.Select(k => $"{k.Key} x{k.Value}"))}");
        run.Note($"      Not done: {string.Join(", ", whys.Select(k => $"{k.Key} x{k.Value}"))}");
        run.Check(done > 0, $"{before} segments made {track.Segments.Count}, {nodes} nodes {track.Nodes.Count}; rails {worst:0.00} m off at most");
        var read = Read();
        run.Check(read.Segments.Count == track.Segments.Count && read.Nodes.Count == track.Nodes.Count,
            $"Read back as saved: {read.Segments.Count} segments, {read.Nodes.Count} nodes");
        var bent = read.Segments.Values.Max(s => Math.Max(Math.Abs(s.Part.At(1.0).X - track.Segments[s.Id].Part.At(1.0).X), Math.Abs(s.Part.At(0.5).Z - track.Segments[s.Id].Part.At(0.5).Z)));
        run.Check(bent < 0.1, $"Every piece the same shape read back (to {bent:0.000} m)");
        Directory.Delete(folder, true);

        // --- In the editor. ---
        if (where is not var (wx, wz))
            yield break;
        Input.Front();
        var source = world.Terrain!.Source;
        var camera = Peek.Field<Camera>(editor, "_camera");
        var fly = Peek.Field<FlyCamera>(editor, "_fly");
        var target = source.FromRoute((wx, wz));
        camera.Pitch = -1.2f;
        fly.Stop();
        (camera.X, camera.Y, camera.Z) = (target.X, 700.0, target.Z);
        yield return Step.Until(() => world.Ready, 240, "the route round it to be read in");
        yield return Step.For(4.0);
        var forward = camera.Forward;
        var ground = source.HeightAt(target.X, target.Z);
        (camera.X, camera.Y, camera.Z) = (target.X - forward.X * 120.0, ground - forward.Y * 120.0, target.Z - forward.Z * 120.0);
        fly.Stop();
        var tool = typeof(EditorScreen).GetField("_tool", Any)!;
        tool.SetValue(editor, Enum.Parse(tool.FieldType, "Track"));
        var mode = typeof(EditorScreen).GetField("_trackMode", Any)!;
        mode.SetValue(editor, Enum.Parse(mode.FieldType, "Join"));
        yield return Step.For(4.0);
        var middle = world.Track.Nodes.Values.Where(n => n.Segments.Count == 2 && !n.Made).MinBy(n => (n.X - wx) * (n.X - wx) + (n.Z - wz) * (n.Z - wz))!;
        var project = typeof(EditorScreen).GetMethod("Project", Any)!;
        var onGround = typeof(EditorScreen).GetMethod("Ground", Any)!;
        var (min, max) = Peek.Field<(float2, float2)>(editor, "_viewport");
        var io = ImGui.GetIO();
        var picks = new List<float2>();
        foreach (var segment in middle.Segments)
        {
            var t = segment.From == middle ? 0.0 : 1.0;
            var share = Math.Min(0.5, 12.0 / segment.Part.Length);
            var p = segment.Part.At(t == 0.0 ? share : 1.0 - share);
            if (project.Invoke(editor, [onGround.Invoke(null, [source, p]), min, max - min]) is float2 at)
                picks.Add(at);
        }

        run.Check(picks.Count == 2, "The two pieces are in view");
        io.AddKeyEvent(ImGuiKey.Mod_Ctrl, true);
        io.AddKeyEvent(ImGuiKey.LeftCtrl, true);
        foreach (var at in picks)
        {
            Input.Point(at.X, at.Y);
            yield return Step.For(0.4);
            Input.Click();
            yield return Step.For(0.4);
        }

        io.AddKeyEvent(ImGuiKey.LeftCtrl, false);
        io.AddKeyEvent(ImGuiKey.Mod_Ctrl, false);
        Input.Point(min.X + 300f, max.Y - 60f);
        yield return Step.For(0.5);
        var chosen = Peek.Field<List<TrackSegment>>(editor, "_simplify");
        run.Check(middle.Segments.All(chosen.Contains), $"Ctrl and a click picks both pieces ({chosen.Count} segments)");
        run.Shot("editor-simplify");
        Input.Press(ImGuiKey.Backspace);
        yield return Step.For(0.5);
        run.Check(chosen.Count == 0, "Backspace lets them go");
        run.Pass("Simplify");
    }

    private static string Kind(TrackPart part) => part.Spiral ? "spiral" : part.Curve ? "curve" : "straight";
}
