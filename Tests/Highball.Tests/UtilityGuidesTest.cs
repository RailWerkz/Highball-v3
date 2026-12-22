using System.Reflection;
using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;

namespace Highball.Tests;

/// The utility guides on one 1 m tile (500_216, south of Plymouth yard; HIGHBALL_TEST_TILE "i,j" another), on a copy of a route (its
/// folder in HIGHBALL_TEST_ROUTE; never the route itself): its utility lines fetched from OpenStreetMap as the Tiles window does, what's
/// in them counted by the model each pole would be, the guides baked and shot in the Objects tool's Lights / Utility, and two poles
/// side by side on a line placed at their markers as a click there does (in the copy), checked wired together and kept to the track
/// only when near it.
public sealed class UtilityGuidesTest : ITest
{
    public string Name => "utility-guides";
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

        var tile = Environment.GetEnvironmentVariable("HIGHBALL_TEST_TILE")?.Split(',') is [var i, var j] ? new Tile(int.Parse(i), int.Parse(j)) : new Tile(500, 216);
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        typeof(TileFiles).GetMethod("Use", Any)!.Invoke(null, [copy]);
        if (!Path.GetFullPath(TileFiles.RouteFolder).Equals(Path.GetFullPath(copy), StringComparison.OrdinalIgnoreCase))
        {
            run.Fail($"The route's {TileFiles.RouteFolder}");
            yield break;
        }

        // The fetch.
        var fetch = new UtilityFetch([tile]);
        yield return Step.Until(() => fetch.Finished, 300, "the utility lines");
        var path = Path.Combine(TileFiles.FolderOf(tile), UtilityTile.FileName);
        run.Check(fetch.Error is null && File.Exists(path), $"Fetched {fetch.Done} of {fetch.Total} tiles, {fetch.Bytes / 1024.0:0} KB ({fetch.Error ?? "no error"})");
        if (!File.Exists(path))
            yield break;
        var utilities = UtilityTile.Read(path);
        bool In(UtilityPole p) => Tiles.Under(p.X, p.Z) == tile;
        var markers = utilities.Lines.SelectMany(l => l.Poles.Where(In).Select(p => UtilityTile.ModelFor(l, p)))
            .Concat(utilities.Loose.Where(In).Select(p => UtilityTile.ModelFor(null, p))).Where(m => m is not null).ToList();
        run.Note($"NOTE  {utilities.Lines.Count} line stretches ({string.Join(", ", utilities.Lines.GroupBy(l => $"{l.Kind} {l.Voltage / 1000.0:0.#} kV {l.Operator}").Select(g => $"{g.Key} x{g.Count()}"))})");
        run.Note($"NOTE  {utilities.Loose.Count} loose; markers: {string.Join(", ", markers.GroupBy(m => m).Select(g => $"{g.Key} x{g.Count()}"))}");
        run.Check(markers.Count > 0, $"{markers.Count} markers in the tile");

        // The editor, in Lights / Utility, over a stretch of 40 kV line by the track.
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
        tool.SetValue(editor, Enum.Parse(tool.FieldType, "Lineside"));
        var camera = Peek.Field<Camera>(editor, "_camera");
        var fly = Peek.Field<FlyCamera>(editor, "_fly");
        var network = world.Track;
        network.ReadAll();

        // (Two poles side by side on the line with the most, nearest the track.)
        var pairs = (from line in utilities.Lines
                     let poles = line.Poles.Select((p, k) => (Pole: p, K: k)).Where(p => p.Pole.Kind != UtilityPoleKind.Bend && In(p.Pole)).ToList()
                     from n in Enumerable.Range(0, Math.Max(poles.Count - 1, 0))
                     let a = poles[n]
                     let b = poles[n + 1]
                     let off = network.SegmentsNear((a.Pole.X, a.Pole.Z), 60.0).Select(s => s.Part.DistanceTo((a.Pole.X, a.Pole.Z))).DefaultIfEmpty(999.0).Min()
                     orderby off
                     select (Line: line, A: a, B: b, Near: off)).ToList();
        if (pairs.Count == 0)
        {
            run.Fail("no two poles side by side on a line");
            yield break;
        }

        var (pick, first, second, trackOff) = pairs[0];
        run.Note($"NOTE  line {pick.Id} ({pick.Kind}, {pick.Voltage} V, {pick.Operator}): poles {first.Pole.Id} and {second.Pole.Id}, {trackOff:0.0} m from track");
        var middle = source.FromRoute(((first.Pole.X + second.Pole.X) * 0.5, (first.Pole.Z + second.Pole.Z) * 0.5));
        camera.Pitch = -1.2f;
        (camera.X, camera.Y, camera.Z) = (middle.X, 800.0, middle.Z);
        yield return Step.For(2.0);
        yield return Step.Until(() => world.Ready, 240, "the tile to be read in");
        // (Low over its south-east corner, so its full heights and those of the tiles its edges touch are read: the guides are draped
        // on them.)
        var corner = source.FromRoute(((tile.I + 1) * Tiles.Size - 50.0, -tile.J * Tiles.Size + 50.0));
        (camera.X, camera.Y, camera.Z) = (corner.X, source.HeightAt(corner.X, corner.Z) + 80.0, corner.Z);
        yield return Step.Until(() => world.Ready, 240, "the full heights");
        var guides = Path.Combine(TileFiles.FolderOf(tile), UtilityTile.GuidesFileName);
        for (var wait = 0; wait < 24 && !File.Exists(guides); wait++)
            yield return Step.For(5.0);
        {
            var due = Peek.Field<HashSet<Tile>>(world, "_guidesDue");
            var looked = Peek.Field<HashSet<Tile>>(world, "_utilityGuidesLooked");
            var local = new Tile(tile.I - source.Origin.I, tile.J - source.Origin.J);
            run.Note($"NOTE  due {string.Join(" ", due)}; looked {looked.Contains(tile)} of {looked.Count}; held {source.TilesHeld.ContainsKey(local)}; origin {source.Origin}; work {Peek.Field<object?>(world, "_guidesWork")}");
        }
        run.Check(File.Exists(guides), $"{UtilityTile.GuidesFileName} baked");

        double Ground(double x, double z) => source.HeightAt(x, z);
        void Look((double X, double Z) at, double back, double up, float pitch, (double X, double Z) toward)
        {
            var (dx, dz) = (toward.X - at.X, toward.Z - at.Z);
            var length = Math.Max(Math.Sqrt(dx * dx + dz * dz), 1e-3);
            (dx, dz) = (dx / length, dz / length);
            var (x, z) = (at.X - dx * back, at.Z - dz * back);
            (camera.X, camera.Y, camera.Z) = (x, Ground(x, z) + up, z);
            fly.Look(MathF.Atan2((float)dx, (float)-dz), pitch, 1f, fly.Speed);
            fly.Stop();
        }

        var (wa, wb) = (source.FromRoute((first.Pole.X, first.Pole.Z)), source.FromRoute((second.Pole.X, second.Pole.Z)));
        Look((middle.X, middle.Z), 0.0, 300.0, -1.45f, (wb.X, wb.Z));
        yield return Step.For(4.0);
        run.Shot("overview");
        Look((wa.X, wa.Z), 60.0, 25.0, -0.35f, (wb.X, wb.Z));
        yield return Step.For(3.0);
        run.Shot("markers");

        // (What's under the pointer at each, and each placed as a click there puts it down.)
        var near = typeof(EditorScreen).GetMethod("UtilityNear", Any)!;
        var input = typeof(EditorScreen).GetMethod("UtilityInput", Any)!;
        var placed = new List<RouteObject>();
        // (What's placed is the model picked in the window, as a user would pick it.)
        typeof(EditorScreen).GetField("_linesideModel", Any)!.SetValue(editor, "pole_40kv");
        foreach (var (pole, at) in new[] { (first.Pole, wa), (second.Pole, wb) })
        {
            var found = near.Invoke(editor, [(pole.X + 0.5, pole.Z + 0.5), 3.0]);
            run.Check(found is not null, $"Marker under the pointer at pole {pole.Id}: {found}");
            var ground = (at.X, Ground(at.X, at.Z), at.Z);
            var before = network.Objects.Count;
            input.Invoke(editor, [(pole.X, pole.Z), ground, source, true]);
            run.Check(network.Objects.Count == before + 1, $"Pole {pole.Id} placed");
            placed.Add(network.Objects.Values.OrderByDescending(o => o.Id).First());
        }

        var (pa, pb) = (network.Objects[placed[0].Id], network.Objects[placed[1].Id]);
        run.Note($"NOTE  placed {pa.Model} heading {pa.Heading:0} offset {pa.Offset:0.00}, {pb.Model} heading {pb.Heading:0} offset {pb.Offset:0.00}");
        run.Check(TrackNetwork.Wired(pa, pb), "The two placed are wired together");
        run.Check(pa.ByTrack == trackOff < 20.0, $"Kept to the track only within 20 m ({trackOff:0.0} m off: ByTrack {pa.ByTrack})");
        var again = network.Objects.Count;
        input.Invoke(editor, [(first.Pole.X, first.Pole.Z), (wa.X, Ground(wa.X, wa.Z), wa.Z), source, true]);
        run.Check(network.Objects.Count == again, "A click at a marker with one there already places no other");
        yield return Step.For(4.0);
        // (From beside the span, so its wires show.)
        var (sx, sz) = ((wb.Z - wa.Z) * 0.8, -(wb.X - wa.X) * 0.8);
        Look((middle.X + sx, middle.Z + sz), 0.0, 6.0, 0.12f, (middle.X, middle.Z));
        yield return Step.For(4.0);
        run.Shot("placed");
        run.Pass("Utility guides");
    }
}
