using System.Reflection;
using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// How paved track looks (on a copy of a route, its folder in HIGHBALL_TEST_ROUTE: never the route itself): ordinary track either side of
/// a straight and a curve paved in concrete, part of it in a concrete surface with bays painted on it, on the flattest ground near a
/// place; by day, at night and in snow.
public sealed class PavedLook : ITest
{
    public string Name => "paved-look";
    public TimeSpan Longest => TimeSpan.FromMinutes(8);

    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    public IEnumerable<Step> Run(Run run)
    {
        var copy = Environment.GetEnvironmentVariable("HIGHBALL_TEST_ROUTE");
        if (copy is null || !Directory.Exists(copy) || Path.GetFullPath(copy).StartsWith(Path.GetFullPath(RailWerkz.Core.IO.ContentPath.SourceRoot), StringComparison.OrdinalIgnoreCase))
        {
            run.Fail("HIGHBALL_TEST_ROUTE isn't a copy of a route");
            yield break;
        }

        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        TileFiles.Use(copy);
        if (!Path.GetFullPath(TileFiles.RouteFolder).Equals(Path.GetFullPath(copy), StringComparison.OrdinalIgnoreCase))
        {
            run.Fail($"The route's {TileFiles.RouteFolder}");
            yield break;
        }

        var s = Settings.Current;
        (s.SkyMonth, s.SkyDay, s.SkyHour) = (6, 15, 14f);
        (s.WeatherMode, s.Temperature, s.SnowCover, s.Precipitation, s.PrecipitationRate, s.WindSpeed) = ("Fixed", 22f, 0f, "None", 0f, 0f);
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
        var track = world.Track;

        foreach (var guides in (string[])["_roadGuides", "_trackGuides"])
            typeof(EditorScreen).GetField(guides, Any)!.SetValue(editor, false);

        var here = (X: 1004371.5, Z: -431703.8);
        var over = source.FromRoute(here);
        (camera.X, camera.Y, camera.Z) = (over.Item1, 600.0, over.Item2);
        fly.Stop();
        yield return Step.For(2.0);
        yield return Step.Until(() => source.TryHeightAt(over.Item1, over.Item2, out _) && world.Ready, 200, "the ground there");
        yield return Step.For(3.0);
        double? Height(double x, double z) => source.FromRoute((x, z)) is var w && source.TryHeightAt(w.Item1, w.Item2, out var h) ? h : null;
        double Rough((double X, double Z) p)
        {
            var (low, high) = (double.MaxValue, double.MinValue);
            for (var a = -60.0; a <= 200.0; a += 20.0)
                for (var b = -40.0; b <= 80.0; b += 20.0)
                {
                    if (Height(p.X + a, p.Z + b) is not { } h)
                        return double.MaxValue;
                    (low, high) = (Math.Min(low, h), Math.Max(high, h));
                }

            return high - low;
        }

        var spots = from a in Enumerable.Range(-10, 21) from b in Enumerable.Range(-10, 21) select (X: here.X + a * 60.0, Z: here.Z + b * 60.0);
        var at = spots.Where(p => !track.SegmentsNear(p, 380.0).Any()).MinBy(Rough);
        run.Note($"NOTE  at {at.X:0}, {at.Z:0}: {Rough(at):0.0} m from flat");

        // (The surface level, at the ground's height in its middle.)
        var ground = source.LoadedGroundAtRoute();
        var level = ground(at.X + 60.0, at.Z);
        var turn = 0.6;
        (double X, double Z) b0 = at, c = (at.X + 100.0, at.Z), d = (c.X + 200.0 * Math.Sin(turn), c.Z + 200.0 * (1.0 - Math.Cos(turn)));
        track.Begin();
        var before = track.LayChain(ground, [TrackPart.Straight((at.X - 200.0, at.Z), b0)], null, null, "Industry");
        var paved = track.LayChain(ground, [TrackPart.Straight(b0, c), TrackGeometry.ArcTo(c, (1.0, 0.0), d)], before[^1].To, null, "Industry");
        track.LayChain(ground, [TrackPart.Straight(d, (d.X + 200.0 * Math.Cos(turn), d.Z + 200.0 * Math.Sin(turn)))], paved[^1].To, null, "Industry");
        foreach (var segment in paved)
            track.SetPaved(segment, segment.Part.Curve ? Paving.Asphalt : Paving.Concrete);
        var tiles = track.End()!.GroundTiles();
        world.Edited();
        world.TrackbedDue(tiles);
        world.GradeDue(tiles);
        world.Roads.Begin();
        (double X, double Y, double Z) P(double x, double z) => (at.X + x, level, at.Z + z);
        var area = world.Roads.AddArea([P(30, -14), P(150, -14), P(150, 30), P(30, 30)], "Concrete");
        world.Roads.SetArea(area, area.Look with { Bays = [new BayRow((at.X + 40, at.Z - 8), (at.X + 90, at.Z - 8), 90, false, false, 2.74, 12.0)] });
        var roads = world.Roads.End()!;
        world.TrackbedDue(roads.Tiles());
        world.SurfacesChanged(roads);
        yield return Step.For(12.0);
        yield return Step.Until(() => world.Ready, 200, "it to be built");

        run.Check(world.CanPave(paved), "Paved's offered on it");
        var middle = paved[0].Part.At(0.6);
        var rail = track.ProfileOf(track.Segments[paved[0].Id]).HeightAt(0.6) + 0.6847;
        run.Check(Math.Abs(rail - level) < 0.03, $"its rails are {(rail - level) * 1000.0:0} mm off the surface's height");
        run.Note("NOTE  drawn ground across it, from the surface: " + string.Join(" ", Enumerable.Range(-8, 17).Select(k => $"{Height(middle.X, middle.Z + k) - level:0.00}")));

        var end = d;
        foreach (var (name, hour, snow, from, up, to) in new (string, float, float, (double X, double Z), double, (double X, double Z))[]
        {
            ("1-overall", 14f, 0f, (-40, -45), 28, (90, 10)),
            ("2-in-surface", 14f, 0f, (45, -1.5), 1.9, (62, 1)),
            ("3-low-along", 14f, 0f, (20, 0.2), 1.2, (60, 0)),
            ("4-end-to-ordinary", 14f, 0f, (6, -5), 2.2, (-4, 0.5)),
            ("5-ordinary-to-paved", 14f, 0f, (-16, -2.5), 2.0, (6, 0)),
            ("6-climb", 14f, 0f, (-70, -6), 3.0, (0, 0)),
            ("7-curve", 14f, 0f, (end.X - at.X - 30, end.Z - at.Z - 26), 4.0, (end.X - at.X - 25, end.Z - at.Z - 14)),
            ("8-surface-edge", 14f, 0f, (158, 0), 3.0, (147, 7)),
            ("9-gap", 14f, 0f, (60, -0.2), 0.7, (60.8, 0.8)),
            ("9b-sunny-side", 14f, 0f, (5, 6), 2.0, (3, 1.7)),
            ("9c-joints", 14f, 0f, (8, -4), 3.0, (16, 0)),
            ("a-night", 22.5f, 0f, (45, -4), 2.5, (62, 1)),
            ("b-snow", 14f, 0.12f, (-10, -8), 4.0, (12, 0)),
            ("c-snow-surface", 14f, 0.12f, (20, -10), 4.0, (45, 0)),
        })
        {
            if (s.SkyHour != hour || s.SnowCover != snow)
            {
                (s.SkyHour, s.SnowCover, s.Temperature) = (hour, snow, snow > 0f ? -5f : 22f);
                yield return Step.For(6.0);
            }

            var (f, t) = (source.FromRoute((at.X + from.X, at.Z + from.Z)), source.FromRoute((at.X + to.X, at.Z + to.Z)));
            var stands = source.HeightAt(f.Item1, f.Item2);
            var (dx, dy, dz) = (t.Item1 - f.Item1, source.HeightAt(t.Item1, t.Item2) - stands - up, t.Item2 - f.Item2);
            (camera.X, camera.Y, camera.Z) = (f.Item1, stands + up, f.Item2);
            fly.Look(MathF.Atan2((float)dx, (float)-dz), (float)Math.Atan2(dy, Math.Sqrt(dx * dx + dz * dz)), 1f, fly.Speed);
            fly.Stop();
            yield return Step.For(0.5);
            yield return Step.Until(() => world.Ready, 120, $"the world round {name}");
            yield return Step.For(2.0);
            run.Shot(name);
            if (name != "9b-sunny-side")
                continue;
            typeof(EditorScreen).GetField("_selectedRun", Any)!.SetValue(editor, TrackNetwork.RunOf(track.Segments[paved[0].Id]).Segments);
            yield return Step.For(1.0);
            run.Shot("9d-inspector");
            typeof(EditorScreen).GetField("_selectedRun", Any)!.SetValue(editor, null);
        }
    }
}
