using System.Globalization;
using System.Reflection;
using System.Text;
using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;

namespace Highball.Tests;

/// How the Cajon Subdivision's track is graded against the ground under it, on a copy of a route (its folder in HIGHBALL_TEST_ROUTE;
/// never the route itself): its heights as saved, and as GradeSolver works them out under the game's rules and under others (steeper
/// most grades, softer bending, nodes not held to where they were laid), each window round the line's tiles solved a few times over as
/// the grading worker does. Every station's place, ground and heights written to grading.csv beside the result, for plotting.
/// HIGHBALL_TEST_LINE names another line (its segments' Name) to look at instead.
public sealed class GradingCajon : ITest
{
    public string Name => "grading";
    public TimeSpan Longest => TimeSpan.FromMinutes(15);

    private static readonly BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    public IEnumerable<Step> Run(Run run)
    {
        var copy = Environment.GetEnvironmentVariable("HIGHBALL_TEST_ROUTE");
        if (copy is null || !Directory.Exists(copy) || Path.GetFullPath(copy).StartsWith(Path.GetFullPath(RailWerkz.Core.IO.ContentPath.SourceRoot), StringComparison.OrdinalIgnoreCase))
        {
            run.Fail("HIGHBALL_TEST_ROUTE isn't a copy of a route");
            yield break;
        }

        var line = Environment.GetEnvironmentVariable("HIGHBALL_TEST_LINE") ?? "Cajon Subdivision";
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
        var camera = Peek.Field<Camera>(editor, "_camera");
        var network = world.Track;
        network.ReadAll();
        var mine = network.Segments.Values.Where(s => s.Name == line).ToList();
        if (mine.Count == 0)
        {
            run.Fail($"no track named {line}");
            yield break;
        }

        var tiles = mine.Select(s => s.Tile).Distinct().OrderBy(t => t.I).ThenBy(t => t.J).ToList();
        run.Note($"NOTE  {line}: {mine.Count} segments in {tiles.Count} tiles ({string.Join(' ', tiles.Select(t => $"{t.I},{t.J}"))})");

        // (The ground under every one of the line's tiles and those round them read in: the camera over each in turn.)
        var groundAt = source.LoadedGroundAtRoute();
        bool AllIn() => mine.All(s => Enumerable.Range(0, 9).All(k => !double.IsNaN(groundAt(s.Part.At(k / 8.0).X, s.Part.At(k / 8.0).Z))));
        foreach (var tile in tiles)
        {
            var middle = source.FromRoute(((tile.I + 0.5) * Tiles.Size, -(tile.J + 0.5) * Tiles.Size));
            camera.Pitch = -1.2f;
            (camera.X, camera.Y, camera.Z) = (middle.X, 3000.0, middle.Z);
            yield return Step.For(2.0);
            yield return Step.Until(() => world.Ready, 240, $"tile {tile.I},{tile.J} to be read in");
        }

        yield return Step.Until(AllIn, 120, "the ground under the line");

        // The variants: the game's rules, and others; the nodes as laid or let go (not pulling to where they were put).
        var game = GradeRules.Track;
        var variants = new List<(string Name, GradeRules Rules, bool FreeNodes)>
        {
            ("game", game, false),
            ("max2.5", game with { MaxGrade = 0.025 }, false),
            ("max3.5", game with { MaxGrade = 0.035 }, false),
            ("max3.5-free", game with { MaxGrade = 0.035 }, true),
            ("max3.5-bend100", game with { MaxGrade = 0.035, Bend = 1e8 }, false),
        };

        var csv = new StringBuilder("variant,segment,k,x,z,ground,height\n");
        var c = CultureInfo.InvariantCulture;
        var ids = mine.Select(s => s.Id).ToHashSet();

        // (As saved: each window's heights now.)
        var saved = new Dictionary<int, (GradeWindow.Segment Segment, double[] Heights)>();
        foreach (var tile in tiles)
            foreach (var seg in network.GradeWindowAt(tile, groundAt).Segments)
                if (seg.Inner && ids.Contains(seg.Id))
                    saved[seg.Id] = (seg, seg.Now);
        Write("saved", saved);

        foreach (var (name, rules, free) in variants)
        {
            var solved = new Dictionary<int, double[]>();
            var segs = new Dictionary<int, GradeWindow.Segment>();
            for (var sweep = 0; sweep < 4; sweep++)
                foreach (var tile in tiles)
                {
                    var window = network.GradeWindowAt(tile, groundAt);
                    window = window with
                    {
                        Rules = rules,
                        Segments = [.. window.Segments.Select(s => solved.TryGetValue(s.Id, out var h) && h.Length == s.Now.Length ? s with { Now = h, Solved = true } : s)],
                        Nodes = free ? window.Nodes.ToDictionary(n => n.Key, n => n.Value with { Placed = false }) : window.Nodes,
                    };
                    foreach (var (id, heights) in GradeSolver.Solve(window))
                        solved[id] = heights;
                    foreach (var s in window.Segments.Where(s => s.Inner))
                        segs[s.Id] = s;
                }

            Write(name, segs.Where(p => ids.Contains(p.Key) && solved.ContainsKey(p.Key)).ToDictionary(p => p.Key, p => (p.Value, solved[p.Key])));
            yield return Step.For(0.1);
        }

        void Write(string variant, Dictionary<int, (GradeWindow.Segment Segment, double[] Heights)> got)
        {
            double cut = 0.0, fill = 0.0, sum = 0.0, steepest = 0.0;
            var count = 0;
            foreach (var (id, (seg, heights)) in got.OrderBy(p => p.Key))
            {
                var step = seg.Part.Length / (heights.Length - 1);
                for (var k = 0; k < heights.Length; k++)
                {
                    var (x, z) = seg.Points[k];
                    var g = seg.Ground[k];
                    csv.Append(c, $"{variant},{id},{k},{x:0.00},{z:0.00},{g:0.000},{heights[k]:0.000}\n");
                    cut = Math.Max(cut, g - heights[k]);
                    fill = Math.Max(fill, heights[k] - g);
                    sum += Math.Abs(heights[k] - g);
                    count++;
                    if (k > 0)
                        steepest = Math.Max(steepest, Math.Abs(heights[k] - heights[k - 1]) / step);
                }
            }

            run.Note($"NOTE  {variant}: {got.Count} segments, deepest cut {cut:0.0} m, highest fill {fill:0.0} m, mean off the ground {sum / Math.Max(count, 1):0.00} m, steepest {steepest * 100:0.00}%");
        }

        File.WriteAllText(Path.Combine(run.Folder, "grading.csv"), csv.ToString());
        run.Pass($"{variants.Count + 1} gradings written");
    }
}
