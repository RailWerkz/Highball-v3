using System.Reflection;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// Chain link fences in the editor on a copy of a route (HIGHBALL_TEST_ROUTE; never the route itself). fence-edit: laid with the mouse,
/// picked, taken away and undone; joined to another, its points moved, added and deleted. fence-gates: gates put in one across a track with the mouse, resized, opened, taken away; looked at close up. fence-look: a long one beside a track, looked at close up, along it, across a yard's width, from far off, on the move
/// and at night, with each way of smoothing edges there is.
public sealed class FenceLookTest(bool edit = false, bool gates = false) : ITest
{
    public string Name => gates ? "fence-gates" : edit ? "fence-edit" : "fence-look";
    public TimeSpan Longest => TimeSpan.FromMinutes(8);

    private static readonly BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    public IEnumerable<Step> Run(Run run)
    {
        var copy = Environment.GetEnvironmentVariable("HIGHBALL_TEST_ROUTE");
        if (copy is null || !Directory.Exists(copy) || Path.GetFullPath(copy).StartsWith(Path.GetFullPath(RailWerkz.Core.IO.ContentPath.SourceRoot), StringComparison.OrdinalIgnoreCase))
        {
            run.Fail("HIGHBALL_TEST_ROUTE isn't a copy of a route");
            yield break;
        }

        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        typeof(TileFiles).GetMethod("Use", Any)!.Invoke(null, [copy]);
        if (!Path.GetFullPath(TileFiles.RouteFolder).Equals(Path.GetFullPath(copy), StringComparison.OrdinalIgnoreCase))
        {
            run.Fail($"The route's {TileFiles.RouteFolder}");
            yield break;
        }

        // (Fences an earlier run left in the copy.)
        foreach (var file in Directory.GetFiles(copy, "Tile_*.xml", SearchOption.AllDirectories).Where(f => Path.GetFileName(Path.GetDirectoryName(f)) == "Fences"))
            File.Delete(file);
        var s = Settings.Current;
        (s.SkyMonth, s.SkyDay, s.SkyHour) = (6, 15, 10f);
        (s.WeatherMode, s.Temperature, s.SnowCover, s.Precipitation, s.PrecipitationRate, s.WindSpeed) = ("Fixed", 22f, 0f, "None", 0f, 0f);
        Game.Instance.Push(new EditorScreen(v5: true));
        yield return Step.Until(() => Game.Instance.Top is EditorScreen, 10, "the editor");
        var editor = (EditorScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld>(editor, "_world");
        yield return Step.For(1.0);
        if (!Peek.Field<bool>(editor, "_world3D"))
            typeof(EditorScreen).GetMethod("SetWorld3D", Any)!.Invoke(editor, [true]);
        yield return Step.Until(() => world.Terrain is not null, 240, "the editor's 3D view");
        var source = world.Terrain!.Source;
        var camera = Peek.Field<Camera>(editor, "_camera");
        var fly = Peek.Field<FlyCamera>(editor, "_fly");

        (double X, double Z) near = (1025035.0, -444457.0);
        var start = source.FromRoute(near);
        (camera.X, camera.Y, camera.Z) = (start.X, 400.0, start.Z);
        fly.Stop();
        yield return Step.For(2.0);
        yield return Step.Until(() => world.Ready, 240, "the ground there");
        yield return Step.For(2.0);

        // (A long straight track near there with open ground on one side of it, out to 45 m; the fence 8 m off it on that side.)
        (double X, double Z) Off(TrackSegment t, double along, double off, int side) =>
            t.Part.At(0.5) is var m && t.Part.DirectionAt(0.5) is var d ? (m.X + d.X * along + d.Z * off * side, m.Z + d.Z * along - d.X * off * side) : default;
        bool Open(TrackSegment t, int side) => Enumerable.Range(-6, 13).All(k => Enumerable.Range(1, 9).All(n =>
            !world.Track.SegmentsNear(Off(t, k * 25, n * 5 + 2, side), 4.0).Any()));
        var found = world.Track.SegmentsNear(near, 1500.0).Where(t => t.Part.Length > 200.0).SelectMany(t => new[] { (Track: t, Side: 1), (Track: t, Side: -1) })
            .Where(t => Open(t.Track, t.Side)).OrderBy(t => t.Track.Id).FirstOrDefault();
        if (!run.Check(found.Track is not null, "A track with open ground beside it"))
            yield break;
        run.Note($"      track {found.Track!.Id}, {found.Track.Part.Length:0} m");
        (double X, double Z) At(double along, double off) => Off(found.Track, along, off, found.Side);

        void See((double X, double Z) from, double up, (double X, double Z) to, double toUp)
        {
            var (f, t) = (source.FromRoute(from), source.FromRoute(to));
            (camera.X, camera.Y, camera.Z) = (f.X, source.HeightAt(f.X, f.Z) + up, f.Z);
            var (dx, dz) = (t.X - f.X, t.Z - f.Z);
            fly.Look(MathF.Atan2((float)dx, (float)-dz), (float)Math.Atan2(source.HeightAt(t.X, t.Z) + toUp - camera.Y, Math.Sqrt(dx * dx + dz * dz)), 1f, fly.Speed);
            fly.Stop();
        }

        IEnumerable<Step> Look(string name, (double X, double Z) from, double up, (double X, double Z) to, double toUp, double wait = 2.0)
        {
            See(from, up, to, toUp);
            yield return Step.For(0.5);
            yield return Step.Until(() => world.Ready, 240, "the ground there");
            yield return Step.For(wait);
            run.Shot(name);
        }

        // Laid with the mouse, picked, taken away, undone.
        var setTool = typeof(EditorScreen).GetMethod("SetTool", Any)!;
        var tools = setTool.GetParameters()[0].ParameterType;
        void Tool(string name) => setTool.Invoke(editor, [Enum.Parse(tools, name)]);
        var project = typeof(EditorScreen).GetMethod("Project", Any)!;
        IEnumerable<Step> Click((double X, double Z) p, double up = 0.0)
        {
            var (min, max) = Peek.Field<(float2, float2)>(editor, "_viewport");
            var (x, z) = source.FromRoute(p);
            if (project.Invoke(editor, [(x, source.HeightAt(x, z) + up, z), min, max - min]) is float2 at)
                Input.Point(at.X, at.Y);
            yield return Step.For(0.2);
            Input.Click();
            yield return Step.For(0.5);
        }

        if (gates)
        {
            foreach (var step in Gates())
                yield return step;
            Input.LetGo();
            yield break;
        }

        if (!edit)
        {
            foreach (var step in Pictures())
                yield return step;
            yield break;
        }

        Input.Front();
        See(At(0, 40), 18, At(0, 12), 0);
        yield return Step.For(3.0);
        var workspace = typeof(EditorScreen).GetField("_workspace", Any)!;
        workspace.SetValue(editor, Enum.Parse(workspace.FieldType, "Scenery"));
        Tool("Fence");
        foreach (var p in new[] { At(-12, 10), At(8, 10), At(8, 20) })
            foreach (var step in Click(p))
                yield return step;
        run.Shot("0-laying");
        Input.Press(ImGuiKey.Enter);
        yield return Step.For(1.0);
        run.Check(world.Fences.Items.Count == 1 && world.Fences.Items.Values.First().Look.Points.Length == 3, $"{world.Fences.Items.Count} fence laid by three clicks and Enter");
        run.Shot("1-laid");
        Tool("Look");
        yield return Step.For(0.5);
        foreach (var step in Click(At(-2, 10), 1.0))
            yield return step;
        run.Check(Peek.Field<int?>(editor, "_fencePicked") is not null, "Picked by a click on its mesh");
        run.Shot("2-picked");
        Input.Press(ImGuiKey.Delete);
        yield return Step.For(0.7);
        run.Check(world.Fences.Items.Count == 0, "Taken away with Delete");
        var undo = typeof(EditorScreen).GetMethod("Undo", Any, [])!;
        undo.Invoke(editor, null);
        yield return Step.For(0.7);
        run.Check(world.Fences.Items.Count == 1, "Undone: back");
        undo.Invoke(editor, null);
        yield return Step.For(0.3);
        run.Check(world.Fences.Items.Count == 0, "Undone again: gone");

        // Joined to another's line post, in the middle of a stretch of it; the post they share moved, both going with it; undone.
        Fence[] All() => [.. world.Fences.Items.Values.OrderBy(f => f.Id)];
        double Gap((double X, double Z) p, (double X, double Z) q) => Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Z - q.Z) * (p.Z - q.Z));
        var verb = typeof(EditorScreen).GetMethod("SetVerb", Any)!;
        void Verb(string name) => verb.Invoke(editor, [Enum.Parse(verb.GetParameters()[0].ParameterType, name)]);
        IEnumerable<Step> Drag((double X, double Z) p, (double X, double Z) q)
        {
            var (min, max) = Peek.Field<(float2, float2)>(editor, "_viewport");
            float2 On((double X, double Z) r) => source.FromRoute(r) is var (x, z) ? (float2)project.Invoke(editor, [(x, (double)source.HeightAt(x, z), z), min, max - min])! : default;
            var (from, to) = (On(p), On(q));
            Input.Point(from.X, from.Y);
            yield return Step.For(0.2);
            Input.Down();
            yield return Step.For(0.1);
            for (var k = 1; k <= 8; k++)
            {
                var at = from + (to - from) * (k / 8f);
                Input.Point(at.X, at.Y);
                yield return Step.For(0.05);
            }

            yield return Step.For(0.2);
            Input.Up();
            yield return Step.For(0.6);
        }

        Tool("Look");
        Tool("Fence");
        foreach (var p in new[] { At(-10, 10), At(10, 10) })
            foreach (var step in Click(p))
                yield return step;
        Input.Press(ImGuiKey.Enter);
        yield return Step.For(1.0);
        var posts = FenceLine.Plan(All()[0].Look)[0].Posts;
        (double X, double Z) post = (posts[3].X, posts[3].Z);
        foreach (var p in new[] { At(0, 22), (post.X + (At(0, 10.12).X - At(0, 10).X), post.Z + (At(0, 10.12).Z - At(0, 10).Z)) })
            foreach (var step in Click(p))
                yield return step;
        Input.Press(ImGuiKey.Enter);
        yield return Step.For(1.0);
        run.Check(All() is [var one, var two] && one.Look.Points.Length == 3 && one.Look.Points[1] == two.Look.Points[^1] && Gap(two.Look.Points[^1], post) < 0.002, "A second fence goes on the first's post, and they share it");
        run.Check(FenceLine.Plan(All()[0].Look).SelectMany(p => p.Posts).Zip(posts).All(p => Gap((p.First.X, p.First.Z), (p.Second.X, p.Second.Z)) < 0.003), "The first's posts stay put");
        run.Shot("3-joined");
        Verb("Move");
        yield return Step.For(0.3);
        var there = At(-2, 14);
        foreach (var step in Drag(post, there))
            yield return step;
        run.Check(All() is [var a1, var b1] && a1.Look.Points.Length == 3 && a1.Look.Points[1] == b1.Look.Points[^1] && Gap(a1.Look.Points[1], there) < 0.5, "Their shared post dragged: both go with it");
        run.Shot("4-moved");
        undo.Invoke(editor, null);
        yield return Step.For(0.5);
        run.Check(Gap(All()[0].Look.Points[1], post) < 0.003 && Gap(All()[1].Look.Points[^1], post) < 0.003, "Both back with one undo");

        // Its end dragged on to the other's, near enough to go on it.
        foreach (var step in Drag(All()[1].Look.Points[0], All()[0].Look.Points[^1]))
            yield return step;
        run.Check(All()[1].Look.Points[0] == All()[0].Look.Points[^1], "An end dragged on to another's goes on it");
        undo.Invoke(editor, null);
        yield return Step.For(0.5);

        // A point added and deleted.
        Verb("Select");
        foreach (var step in Click(At(-10, 10)))
            yield return step;
        var picked = Peek.Field<int?>(editor, "_fencePicked") is { } id && world.Fences.Items.TryGetValue(id, out var it) ? it : null;
        run.Check(picked is not null && Peek.Field<int?>(editor, "_fencePoint") == 0, "A point picked");
        if (picked is null)
            yield break;
        run.Shot("5-point");
        var many = picked.Look.Points.Length;
        typeof(EditorScreen).GetMethod("AddFencePoint", Any)!.Invoke(editor, [picked]);
        yield return Step.For(0.5);
        run.Check(world.Fences.Items[picked.Id].Look.Points.Length == many + 1 && Peek.Field<int?>(editor, "_fencePoint") == 1, "A point added after it, and picked");
        Input.Press(ImGuiKey.Delete);
        yield return Step.For(0.5);
        run.Check(world.Fences.Items.Count == 2 && world.Fences.Items[picked.Id].Look.Points.Length == many, "Delete takes only the point away");

        // One closed on itself, and its first point deleted: still closed.
        while (world.Fences.Items.Count > 0)
        {
            undo.Invoke(editor, null);
            yield return Step.For(0.2);
        }

        Tool("Fence");
        foreach (var p in new[] { At(-10, 9), At(10, 9), At(10, 21), At(-10, 21), At(-10, 9.1) })
            foreach (var step in Click(p))
                yield return step;
        yield return Step.For(0.7);
        run.Check(All() is [var ring] && ring.Look.Points.Length == 5 && ring.Look.Points[0] == ring.Look.Points[^1], "Closed by a click on its first point, and laid");
        run.Shot("6-closed");
        Verb("Select");
        foreach (var step in Click(At(-10, 9)))
            yield return step;
        Input.Press(ImGuiKey.Delete);
        yield return Step.For(0.5);
        run.Check(All() is [var three] && three.Look.Points.Length == 4 && three.Look.Points[0] == three.Look.Points[^1], "Its first point deleted: closed still, on three");
        Input.LetGo();
        yield break;

        IEnumerable<Step> Gates()
        {
            Fence Its() => world.Fences.Items.Values.First();
            int Listed() => Peek.Field<System.Collections.IEnumerable>(editor, "_problems").Cast<object>().Count(p => (string)p.GetType().GetProperty("Check")!.GetValue(p)! == "Fence across track");
            var undone = typeof(EditorScreen).GetMethod("Undo", Any, [])!;
            var begin = typeof(EditorScreen).GetMethod("BeginChange", Any)!;
            var end = typeof(EditorScreen).GetMethod("EndChange", Any)!;
            var kind = typeof(EditorScreen).GetField("_gateKind", Any)!;
            Input.Front();
            var space = typeof(EditorScreen).GetField("_workspace", Any)!;
            space.SetValue(editor, Enum.Parse(space.FieldType, "Scenery"));
            begin.Invoke(editor, null);
            world.Fences.Add(new FenceLook([At(0, -16), At(0, 14), At(60, 14)]));
            end.Invoke(editor, null);
            var across = world.TracksAcross(At(0, -16), At(0, 14), source);
            run.Note($"      {across.Count} tracks across it, at {string.Join(", ", across.Select(t => $"{t.Along:0.00} m"))}");
            See(At(16, 26), 12, At(4, 4), 0);
            yield return Step.For(4.0);
            run.Check(Listed() == 1, $"Listed in Problems with no gate ({Listed()})");
            typeof(EditorScreen).GetMethod("SetFenceMode", Any)!.Invoke(editor, [true]);
            kind.SetValue(editor, GateKind.Track);
            foreach (var step in Click(At(30, 14), 1.0))
                yield return step;
            run.Check(Its().Look.Gates.Length == 0, "No track gate where there's no track");
            foreach (var step in Click(At(0, 1.5), 1.0))
                yield return step;
            yield return Step.For(1.0);
            run.Shot("0-track-placed");
            var gate = Its().Look.Gates.FirstOrDefault();
            if (!run.Check(gate is { Kind: GateKind.Track, Open: false }, "A track gate put in with a click"))
                yield break;
            double Wide() => Its().Look.GateAt(1) is { } g ? GateLine.Sized(Math.Sqrt(Math.Pow(Its().Look.Points[2].X - Its().Look.Points[1].X, 2) + Math.Pow(Its().Look.Points[2].Z - Its().Look.Points[1].Z, 2)), g.Leaves, 6).Width / 0.3048 : 0;
            run.Check(Wide() is > 15 and < 36.01, $"{Wide():0.00} ft wide");
            yield return Step.For(1.0);
            run.Check(Listed() == 0, "No longer in Problems");
            foreach (var (what, along) in new[] { (GateKind.Road, 20.0), (GateKind.Walk, 40.0) })
            {
                See(At(along, 30), 6, At(along, 14), 0);
                yield return Step.For(1.5);
                kind.SetValue(editor, what);
                foreach (var step in Click(At(along, 14), 1.0))
                    yield return step;
            }

            run.Check(string.Join(",", Its().Look.Gates.Select(g => $"{g.Number}{g.Kind}")) == "1Track,2Road,3Walk", "A road gate and a walk gate put in the same fence");
            run.Check(Its().Look.Gates[0].Stretch == 1 && Wide() > 15, "The track gate stays where it was");

            // Made wider and narrower with Move, no wider than it can be and no nearer the track.
            typeof(EditorScreen).GetMethod("SetVerb", Any)!.Invoke(editor, [Enum.Parse(typeof(EditorScreen).GetMethod("SetVerb", Any)!.GetParameters()[0].ParameterType, "Move")]);
            See(At(20, 34), 14, At(20, 14), 0);
            yield return Step.For(1.0);
            var road = Its().Look.GateOf(2)!;
            var (one, two) = (Its().Look.Points[road.Stretch], Its().Look.Points[road.Stretch + 1]);
            double Road() => Its().Look.GateOf(2) is { } g ? GateLine.Sized(Math.Sqrt(Math.Pow(Its().Look.Points[g.Stretch + 1].X - Its().Look.Points[g.Stretch].X, 2) + Math.Pow(Its().Look.Points[g.Stretch + 1].Z - Its().Look.Points[g.Stretch].Z, 2)), 2, 6).Width / 0.3048 : 0;
            run.Check(Math.Abs(Road() - 20) < 0.02, $"The road gate {Road():0.00} ft wide");
            foreach (var step in Pull(two, (two.X * 2 - (one.X + two.X) * 0.5, two.Z * 2 - (one.Z + two.Z) * 0.5)))
                yield return step;
            run.Check(Road() is > 25 and < 36.02, $"Dragged wider: {Road():0.00} ft");
            run.Shot("1-wider");
            undone.Invoke(editor, null);
            yield return Step.For(0.5);
            run.Check(Math.Abs(Road() - 20) < 0.02, "Undone");
            foreach (var step in Pull(two, one))
                yield return step;
            run.Check(Math.Abs(Road() - 6) < 0.02, $"Dragged as narrow as it goes: {Road():0.00} ft");
            undone.Invoke(editor, null);
            See(At(16, 22), 12, At(0, 4), 0);
            yield return Step.For(1.0);
            var (g0, g1) = (Its().Look.Points[1], Its().Look.Points[2]);
            foreach (var step in Pull(g1, ((g0.X + g1.X) * 0.5, (g0.Z + g1.Z) * 0.5)))
                yield return step;
            var near = world.Track.SegmentsNear(Its().Look.Points[2], 20).Min(t => t.Part.DistanceTo(Its().Look.Points[2]));
            run.Check(near >= GateLine.TrackClear - 0.002, $"The track gate's post dragged at the track stops {near / 0.3048:0.00} ft from it");
            undone.Invoke(editor, null);
            yield return Step.For(0.5);

            // Looked at, shut then open.
            var mid = across.Count == 0 ? 0.0 : (across[0].Along + across[^1].Along) * 0.5 - 16;
            void Stand(bool open)
            {
                begin.Invoke(editor, null);
                world.Fences.Set(Its(), Its().Look with { Gates = [.. Its().Look.Gates.Select(g => g with { Open = open })] });
                end.Invoke(editor, null);
            }

            typeof(EditorScreen).GetMethod("SetTool", Any)!.Invoke(editor, [Enum.Parse(tools, "Look")]);
            Peek.Field<object?>(editor, "_fencePicked");
            typeof(EditorScreen).GetField("_fencePicked", Any)!.SetValue(editor, null);
            foreach (var open in new[] { false, true })
            {
                if (open)
                    Stand(true);
                var n = open ? "open" : "shut";
                foreach (var step in Look($"a-track-{n}", At(-13, mid + 3), 1.7, At(0, mid), 1.2))
                    yield return step;
                foreach (var step in Look($"b-track-side-{n}", At(9, mid + 11), 3.5, At(0, mid), 1.0))
                    yield return step;
                foreach (var step in Look($"c-road-{n}", At(18, 24), 1.7, At(20, 14), 1.0))
                    yield return step;
                foreach (var step in Look($"d-walk-{n}", At(41, 18), 1.7, At(40, 14), 1.0))
                    yield return step;
                foreach (var step in Look($"e-latch-{n}", At(0.9, mid + 0.3), 2.0, At(0, mid), 1.75))
                    yield return step;
                foreach (var step in Look($"f-latch-back-{n}", At(-0.9, mid + 0.3), 2.0, At(0, mid), 1.75))
                    yield return step;
            }

            Stand(false);
            foreach (var (at, name, along, from, up) in new[] { (At(20 - 3.13, 14), "g-hinge-top", 0.35, 14.8, 2.1), (At(20 - 3.13, 14), "h-hinge-foot", 0.35, 14.8, 0.7), (At(20 - 3.13, 14), "h-hinge-back", 0.35, 13.2, 2.0), (At(20, 14), "i-rod", 0.3, 13.0, 1.0), (At(41, 14), "j-walk-latch", -0.3, 13.2, 1.5) })
                foreach (var step in Look(name, At((name.StartsWith("i") ? 20 : name.StartsWith("j") ? 40.7 : 16.9) + along, from), up, at, name.Contains("top") || name.Contains("back") ? 1.75 : name.Contains("foot") ? 0.3 : name.StartsWith("i") ? 0.5 : 1.1, 1.2))
                    yield return step;

            foreach (var step in Look("k-sign", At(20.9, 16.2), 1.9, At(21.6, 14), 1.4))
                yield return step;
            foreach (var step in Look("k-sign-track", At(-2.2, mid + 2.6), 1.9, At(0, mid + 2.6), 1.7))
                yield return step;
            foreach (var step in Look("k-steel", At(16.9 - 0.5, 14.5), 1.6, At(20 - 3.13, 14), 1.45))
                yield return step;

            // As they stand in the game: swinging, knocked open, pointed at.
            var fences = world.Renderer!.Fences;
            var stands = GateStands.Open;
            fences.StandsOf = (_, _) => stands;
            See(At(-9, mid + 5), 3.0, At(0, mid), 1.0);
            fences.Swing(0f);
            yield return Step.For(0.2);
            run.Shot("l-swinging");
            yield return Step.For(5.0);
            run.Shot("l-swung");
            stands = GateStands.Shut;
            yield return Step.For(5.0);
            stands = GateStands.KnockedRight;
            yield return Step.For(2.0);
            run.Shot("m-knocked");
            stands = GateStands.Shut;
            yield return Step.For(6.0);
            fences.Hovered = (Its().Id, 1);
            yield return Step.For(0.5);
            run.Shot("n-pointed-at");
            fences.Hovered = null;
            var to = source.FromRoute(At(0, mid + 1));
            (double X, double Y, double Z) ray = (to.X - camera.X, source.HeightAt(to.X, to.Z) + 1.0 - camera.Y, to.Z - camera.Z);
            var whole = Math.Sqrt(ray.X * ray.X + ray.Y * ray.Y + ray.Z * ray.Z);
            ray = (ray.X / whole, ray.Y / whole, ray.Z / whole);
            run.Check(fences.Under(source.Origin, camera.X, camera.Y, camera.Z, ray, 30.0) is var (_, under, off) && under == 1 && Math.Abs(off - whole) < 0.5, "Found under a ray to it");
            fences.StandsOf = null;

            // Each height, with barbed wire and in each colour, round a corner and with a gate.
            var was = Its().Look;
            void Set(FenceLook look)
            {
                begin.Invoke(editor, null);
                world.Fences.Set(Its(), look);
                end.Invoke(editor, null);
            }

            foreach (var (feet, barbed, color) in new[] { (4, false, FenceColor.Galvanized), (8, true, FenceColor.Galvanized), (10, true, FenceColor.Green), (6, true, FenceColor.Black) })
            {
                Set(was with { Height = feet, Barbed = barbed, Color = color });
                foreach (var step in Look($"o-{feet}ft-{color}", At(-8, mid + 9), 2.2, At(2, mid + 6), 1.6))
                    yield return step;
                foreach (var step in Look($"o-{feet}ft-{color}-road", At(27, 23), 2.2, At(18, 14), 1.4))
                    yield return step;
                if (!barbed)
                    continue;
                foreach (var step in Look($"p-{feet}ft-corner", At(-1.4, 12.2), feet * 0.3048 + 0.6, At(0, 14), feet * 0.3048 + 0.15))
                    yield return step;
                foreach (var step in Look($"p-{feet}ft-arm", At(9.0, 14.9), feet * 0.3048 + 0.5, At(9.5, 14), feet * 0.3048 + 0.2))
                    yield return step;
            }

            Set(was);
            yield return Step.For(1.0);

            // Taken away, with Delete: plain fence again.
            var before = Its().Look;
            See(At(20, 30), 6, At(20, 14), 0);
            yield return Step.For(1.0);
            typeof(EditorScreen).GetMethod("SetVerb", Any)!.Invoke(editor, [Enum.Parse(typeof(EditorScreen).GetMethod("SetVerb", Any)!.GetParameters()[0].ParameterType, "Select")]);
            foreach (var step in Click(At(20, 14), 1.0))
                yield return step;
            run.Check(Peek.Field<int?>(editor, "_gatePicked") == 2, "A gate picked with a click on it");
            run.Shot("2-picked");

            // Its height, barbed wire and side changed with their keys in Properties (from the window's top right), and undone.
            var its = world.Fences.Items.Values.MaxBy(f => f.Id)!;
            var first = its.Look.Points[0];
            foreach (var (left, down) in new[] { (111f, 448f), (76f, 506f), (216f, 594f) })
            {
                Input.Point(ImGui.GetMainViewport().Size.X - left, down);
                yield return Step.For(0.3);
                Input.Click();
                yield return Step.For(0.6);
            }

            run.Shot("2-options");
            run.Check(world.Fences.Items[its.Id].Look is { Height: 8, Barbed: true } changed && changed.Points[^1] == first, "8 ft, barbed wire and Flip clicked in Properties");
            for (var k = 0; k < 3; k++)
            {
                Input.Ctrl(ImGuiKey.Z);
                yield return Step.For(0.5);
            }

            run.Check(world.Fences.Items[its.Id].Look is { Height: 6, Barbed: false } back && back.Points[0] == first, "Each undone");
            Input.Press(ImGuiKey.Delete);
            yield return Step.For(0.7);
            run.Check(Its().Look.Gates.Length == 2 && Its().Look.Points.Length == before.Points.Length - 2, "Delete takes it away, and its points");
            undone.Invoke(editor, null);
            yield return Step.For(0.5);
            run.Check(Its().Look.Gates.Length == 3, "Undone: back");

            IEnumerable<Step> Pull((double X, double Z) p, (double X, double Z) q)
            {
                var (min, max) = Peek.Field<(float2, float2)>(editor, "_viewport");
                float2 On((double X, double Z) r) => source.FromRoute(r) is var (x, z) ? (float2)project.Invoke(editor, [(x, (double)source.HeightAt(x, z), z), min, max - min])! : default;
                var (from, to) = (On(p), On(q));
                Input.Point(from.X, from.Y);
                yield return Step.For(0.2);
                Input.Down();
                yield return Step.For(0.1);
                for (var k = 1; k <= 20; k++)
                {
                    var at = from + (to - from) * (k / 20f);
                    Input.Point(at.X, at.Y);
                    yield return Step.For(0.05);
                }

                yield return Step.For(0.2);
                Input.Up();
                yield return Step.For(0.6);
            }
        }

        IEnumerable<Step> Pictures()
        {
        // A long one, for looking at; and another joined on to it.
        world.Fences.Begin();
        world.Fences.Add(new FenceLook([At(-150, 8), At(150, 8), At(150, 48)]));
        var line = FenceLine.Plan(new FenceLook([At(-150, 8), At(150, 8)]))[0].Posts;
        world.Fences.Add(new FenceLook([(line[45].X, line[45].Z), At(-13.6, 20)]));
        world.Fences.End();
        yield return Step.For(1.0);
        var was = (s.AntiAliasing, s.Upscaling);
        foreach (var (mode, name) in new[] { (1, "taa"), (5, "msaa"), (0, "off"), (2, "fsr"), (3, "dlss") })
        {
            if (!AntiAliasing.Offered(mode))
            {
                run.Note($"NOTE  No {name} on this computer");
                continue;
            }

            (s.AntiAliasing, s.Upscaling) = (mode, mode is 2 or 3 ? 1 : 0);
            var all = mode == 1;
            foreach (var step in Look($"b-near-{name}", At(-6, 14), 1.7, At(4, 8), 1.0))
                yield return step;
            if (all)
            {
                foreach (var (shot, from, up, to, toUp) in new[]
                         {
                             ("a-linecap", At(1.2, 8.6), 2.0, At(1.515, 8), 1.8), ("a-linecap-back", At(1.2, 7.4), 2.0, At(1.515, 8), 1.8), ("a-ties", At(1.3, 7.5), 1.0, At(1.515, 8), 0.95),
                             ("a-endcap", At(149.3, 8.7), 2.05, At(150, 8), 1.75), ("a-bands", At(149.5, 8.6), 1.2, At(149.95, 8), 0.95), ("a-bands-out", At(150.5, 7.4), 1.4, At(150, 8), 1.0),
                             ("a-foot", At(149.2, 8.9), 0.6, At(149.9, 8), 0.15), ("a-brace", At(148.3, 11), 1.5, At(149, 8), 1.0), ("a-join", At(-15.5, 10), 1.8, At(-13.6, 8), 1.2),
                         })
                    foreach (var step in Look(shot, from, up, to, toUp, 1.2))
                        yield return step;
                foreach (var step in Look($"c-yard-{name}", At(-20, 40), 2.5, At(5, 8), 1.0))
                    yield return step;
                foreach (var step in Look("d-along", At(-60, 9.5), 1.7, At(0, 8), 1.3))
                    yield return step;
                foreach (var step in Look("e-far", At(-60, 220), 12, At(20, 8), 0))
                    yield return step;
                foreach (var step in Look("f-corner", At(142, 14), 1.8, At(150, 8), 1.0))
                    yield return step;
                foreach (var step in Look("g-above", At(130, 30), 25, At(150, 8), 0))
                    yield return step;
            }

            // (Past it at 30 mph, looking out of a window at it: shot on the move.)
            for (var k = 0; k < 60; k++)
            {
                See(At(-20 + k * 0.224, 1), 3.0, At(-14 + k * 0.224, 8), 1.0);
                yield return Step.For(0.0);
            }

            run.Shot($"h-moving-{name}");
        }

        (s.AntiAliasing, s.Upscaling) = was;
        s.SkyHour = 23f;
        foreach (var step in Look("i-night", At(-6, 14), 1.7, At(4, 8), 1.0, 4.0))
            yield return step;
        s.SkyHour = 19.5f;
        foreach (var step in Look("j-evening", At(-20, 40), 2.5, At(5, 8), 1.0, 4.0))
            yield return step;
        run.Pass("Fence shot");
        }
    }
}
