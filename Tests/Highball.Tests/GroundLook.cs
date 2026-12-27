using System.Reflection;
using Brutal.Numerics;
using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The ground from the air and from the trackside, at the same places each time, to compare one build with another, and what drawing it
/// costs the GPU there (a route copy: HIGHBALL_TEST_ROUTE). ground-look-paint: every material painted with the brush, a square each, and
/// looked at; undone after.
public sealed class GroundLook(bool painting) : ITest
{
    public string Name => painting ? "ground-look-paint" : "ground-look";
    public TimeSpan Longest => TimeSpan.FromMinutes(6);

    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;

    public IEnumerable<Step> Run(Run run)
    {
        var s = Settings.Current;
        var (generator, layer) = (s.FrameGenerator, 0);
        try
        {
            s.FrameGenerator = 0;
            foreach (var step in Look(run))
                yield return step;
        }
        finally
        {
            s.FrameGenerator = generator;
        }
    }

    private IEnumerable<Step> Look(Run run)
    {
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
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
        var fly = Peek.Field<FlyCamera>(editor, "_fly");
        var s = Settings.Current;
        run.Note($"      terrain textures {s.TerrainTextures}, grass {s.GrassDensity}, upscaling {s.Upscaling}");

        IEnumerable<Step> See(string name, (double X, double Z) from, double up, float yaw, float pitch)
        {
            var f = source.FromRoute(from);
            (camera.X, camera.Y, camera.Z) = (f.X, source.HeightAt(f.X, f.Z) + up, f.Z);
            fly.Look(yaw, pitch, 1f, fly.Speed);
            fly.Stop();
            yield return Step.For(1.0);
            yield return Step.Until(() => world.Ready, 240, "the ground there");
            yield return Step.For(3.0);
            camera.Y = source.HeightAt(camera.X, camera.Z) + up;
            yield return Step.For(1.0);
            var passes = new Dictionary<string, List<double>>();
            var began = DateTime.UtcNow;
            yield return Step.Until(() =>
            {
                foreach (var (pass, ms) in Game.Instance.GpuPasses)
                    (passes.TryGetValue(pass, out var list) ? list : passes[pass] = []).Add(ms);
                return (DateTime.UtcNow - began).TotalSeconds > 3.0;
            }, 20, name);
            run.Note($"      {name}: " + string.Join(", ", passes.Select(p => (p.Key, Ms: p.Value.Order().ElementAt(p.Value.Count / 2))).Where(p => p.Ms >= 0.1).OrderByDescending(p => p.Ms).Take(8).Select(p => $"{p.Key} {p.Ms:0.00}")));
            run.Shot(name);
        }

        // (The bridge at Plymouth the outline tests use, with painted ground round it.)
        (double X, double Z) here = (1024590.0, -445329.0);
        if (!painting)
        {
            foreach (var step in See("down-400", here, 400, 0f, -1.5f))
                yield return step;
            foreach (var step in See("over-60", (here.X + 60, here.Z + 60), 60, -0.8f, -0.6f))
                yield return step;
            foreach (var step in See("trackside", (here.X + 25, here.Z + 50), 2, 0.4f, -0.12f))
                yield return step;
            foreach (var step in See("ground-close", (here.X + 40, here.Z + 90), 1.7, 1.2f, -0.7f))
                yield return step;
            run.Pass("Seen");
            yield break;
        }

        // Open ground, a square of each material, brushed on by hand.
        var tool = typeof(EditorScreen).GetMethod("SetTool", Any)!;
        tool.Invoke(editor, [Enum.Parse(tool.GetParameters()[0].ParameterType, "Cover")]);
        void Put(string field, object value) => typeof(EditorScreen).GetField(field, Any)!.SetValue(editor, value);
        void Layer(string name) => Put("_coverLayer", Enum.Parse(typeof(EditorScreen).GetField("_coverLayer", Any)!.FieldType, name));
        var project = typeof(EditorScreen).GetMethod("Project", Any)!;
        void Point((double X, double Z) p)
        {
            var (min, max) = Peek.Field<(float2, float2)>(editor, "_viewport");
            var (x, z) = source.FromRoute(p);
            if (project.Invoke(editor, [(x, (double)source.HeightAt(x, z), z), min, max - min]) is float2 at)
                Input.Point(at.X, at.Y);
        }

        (double X, double Z) mid = (here.X + 150, here.Z + 110);
        foreach (var step in See("paint-0-before", (mid.X, mid.Z + 45), 60, 0f, -0.95f))
            yield return step;
        Input.Front();
        Put("_coverPaint", true);
        Put("_coverSize", 15f);
        Put("_coverStrength", 1f);
        var kinds = GroundTextures.Materials;
        (double X, double Z) Spot(int k) => (mid.X + (k % 4 - 1.5) * 17, mid.Z + (k / 4 - 1) * 17);
        // (Its grass first cleared: what's painted is what's looked at.)
        Layer("Vegetation");
        Put("_vegetationKind", "None");
        Put("_coverSize", 85f);
        Point(mid);
        yield return Step.For(0.3);
        Input.Down();
        yield return Step.For(1.5);
        Input.Up();
        yield return Step.For(0.5);
        Layer("Ground");
        Put("_coverSize", 15f);
        for (var k = 0; k < kinds.Length; k++)
        {
            Put("_groundMaterial", kinds[k]);
            Point(Spot(k));
            yield return Step.For(0.3);
            Input.Down();
            yield return Step.For(1.0);
            Input.Up();
            yield return Step.For(0.3);
        }

        for (var k = 0; k < kinds.Length; k++)
        {
            var (x, z) = source.FromRoute(Spot(k));
            var (tx, tz) = ((int)Math.Floor(Spot(k).X / 2048), (int)Math.Floor(-Spot(k).Z / 2048));
            var cell = TerrainSource.Edits.Find(new Tile(tx, tz))?.Ground.Get((int)((Spot(k).X - tx * 2048.0) / 2), (int)((Spot(k).Z + (tz + 1) * 2048.0) / 2));
            run.Check(cell?[k] > 240, $"{kinds[k]} painted: {cell?[k]}");
        }

        foreach (var step in See("paint-1-over", (mid.X, mid.Z + 38), 48, 0f, -0.95f))
            yield return step;
        for (var row = 0; row < 3; row++)
            foreach (var step in See($"paint-2-row{row}", (mid.X, Spot(row * 4).Z + 16), 6, 0f, -0.32f))
                yield return step;
        foreach (var step in See("paint-3-far", (mid.X, mid.Z + 300), 250, 0f, -0.75f))
            yield return step;
        for (var k = 0; k <= kinds.Length; k++)
        {
            typeof(EditorScreen).GetMethod("Undo", Any, [])!.Invoke(editor, []);
            yield return Step.For(0.2);
        }

        foreach (var step in See("paint-4-undone", (mid.X, mid.Z + 45), 60, 0f, -0.95f))
            yield return step;
    }
}
