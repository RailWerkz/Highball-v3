using System.Reflection;
using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;

namespace Highball.Tests;

/// The Cajon join that turns 6510 into a bridge, on a copy of a route (its folder in HIGHBALL_TEST_ROUTE; never the route itself): the
/// ends of 6510 (node 4084) and 6513 (node 4028) joined as the editor's Join does, the grading worker let run, and the run they're on
/// written out: each segment's track height against the ground along it, its gaps, tunnels and bridges, and what it's carried over.
public sealed class JoinCajon : ITest
{
    public string Name => "join";
    public TimeSpan Longest => TimeSpan.FromMinutes(10);

    private static readonly BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    public IEnumerable<Step> Run(Run run)
    {
        var copy = Environment.GetEnvironmentVariable("HIGHBALL_TEST_ROUTE");
        if (copy is null || !Directory.Exists(copy) || Path.GetFullPath(copy).StartsWith(Path.GetFullPath(RailWerkz.Core.IO.ContentPath.SourceRoot), StringComparison.OrdinalIgnoreCase))
        {
            run.Fail("HIGHBALL_TEST_ROUTE isn't a copy of a route");
            yield break;
        }

        var ends = (Environment.GetEnvironmentVariable("HIGHBALL_TEST_JOIN") ?? "4084,4028").Split(',').Select(int.Parse).ToArray();
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        typeof(TileFiles).GetMethod("Use", Any)!.Invoke(null, [copy]);
        Game.Instance.Push(new EditorScreen());
        yield return Step.Until(() => Game.Instance.Top is EditorScreen, 10, "the editor");
        var editor = (EditorScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld>(editor, "_world");
        yield return Step.For(1.0);
        if (!Peek.Field<bool>(editor, "_world3D"))
            typeof(EditorScreen).GetMethod("SetWorld3D", Any)!.Invoke(editor, [true]);
        yield return Step.Until(() => world.Terrain is not null, 240, "the editor's 3D view");
        var source = world.Terrain!.Source;
        var camera = Peek.Field<Camera>(editor, "_camera");
        var network = world.Track;
        network.ReadAll();
        var (a, b) = (network.Nodes[ends[0]], network.Nodes[ends[1]]);
        var middle = source.FromRoute(((a.X + b.X) * 0.5, (a.Z + b.Z) * 0.5));
        camera.Pitch = -1.2f;
        (camera.X, camera.Y, camera.Z) = (middle.Item1, 600.0, middle.Item2);
        yield return Step.For(3.0);
        yield return Step.Until(() => world.Ready, 240, "the tiles round the join to be read in");
        yield return Step.For(10.0);

        var groundAt = source.LoadedGroundAtRoute();
        var gapsOf = typeof(TrackNetwork).GetMethod("GapsOf", Any)!;
        var carried = typeof(TrackNetwork).GetMethods(Any).First(m => m.Name == "CarriedOver" && m.GetParameters()[0].ParameterType == typeof(TrackSegment));
        var highest = network.Segments.Keys.Max();
        List<TrackSegment> Watched() => [.. network.Segments.Values.Where(s => s.Id is 6510 or 6513 or 6516 || s.Id > highest).OrderBy(s => s.Id)];
        void Report(string when)
        {
            run.Note($"NOTE  --- {when} ---");
            foreach (var segment in Watched())
            {
                var profile = network.ProfileOf(segment);
                var line = string.Join(' ', Enumerable.Range(0, 11).Select(k =>
                {
                    var p = segment.Part.At(k / 10.0);
                    return $"{profile.HeightAt(k / 10.0) - groundAt(p.X, p.Z):+0.0;-0.0}";
                }));
                var found = gapsOf.Invoke(network, [segment, groundAt])!;
                var gaps = (IEnumerable<TrackNetwork.Gap>)found.GetType().GetProperty("Gaps")!.GetValue(found)!;
                var over = ((System.Collections.IEnumerable)carried.Invoke(network, [segment])!).Cast<object>().ToList();
                var bores = network.TunnelsOf(segment) ?? [];
                var pieces = network.RunPieces(segment);
                run.Note($"NOTE  {segment.Id} {segment.From.Id}->{segment.To.Id} ({segment.From.Kind}/{segment.To.Kind}), {segment.Part.Length:0} m, run of {pieces.Count} [{string.Join(' ', pieces.Select(p => p.Segment.Id))}], height {profile.HeightAt(0):0.0}->{profile.HeightAt(1):0.0}; above ground every tenth: {line}");
                run.Note($"NOTE      gaps [{string.Join(' ', gaps.Select(g => g.Text))}] tunnels [{string.Join(' ', bores.Select(t => $"{t.From:0.00}-{t.To:0.00}"))}] carried over [{string.Join(' ', over)}]");
                foreach (var bridge in network.BridgesOf(segment, groundAt))
                    run.Note($"NOTE      own bridge {bridge.From:0.0}-{bridge.To:0.0} m along the run, set {bridge.Set}");
                foreach (var bridge in network.BridgesOn(segment, groundAt))
                    run.Note($"NOTE      drawn bridge {bridge.From:0.0}-{bridge.To:0.0} m along the run, set {bridge.Set}");
            }
        }

        Report("before");

        var joinEnds = Peek.Field<List<TrackNode>>(editor, "_joinEnds");
        joinEnds.Clear();
        joinEnds.AddRange([a, b]);
        typeof(EditorScreen).GetMethod("AcceptJoin", Any)!.Invoke(editor, [source]);
        yield return Step.For(2.0);
        Report("joined");
        for (var k = 0; k < 4; k++)
        {
            yield return Step.For(8.0);
            yield return Step.Until(() => world.Ready, 120, "the world to settle");
            Report($"settled {k + 1}");
        }

        camera.Pitch = -0.5f;
        var near = source.FromRoute((a.X, a.Z));
        (camera.X, camera.Y, camera.Z) = (near.Item1 - 120.0, a.Y + 80.0, near.Item2 - 120.0);
        yield return Step.For(6.0);
        run.Shot("join");
        run.Pass("joined");
    }
}
