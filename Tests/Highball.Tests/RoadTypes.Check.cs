using Brutal.Numerics;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// "road-types": the older types' meshes the same as before the new ones (Before), and each new type's own: its width, its lines, its
/// divider, its gravel, its joints, and all of it saved and read back. "road-types look": pictures of them, with no window (OffScreen).
public static partial class RoadTypes
{
    /// The older types' numbers, as the game made them before the new types (2026-12-30).
    private static readonly Dictionary<string, string> Were = new()
    {
        ["Freeway Asphalt"] = "EFA5625B65E8B7D3",
        ["Freeway Concrete"] = "7F28B1A72A31E7FD",
        ["Freeway Dirt"] = "BE1F3372392E406D",
        ["DividedHighway Asphalt"] = "7B71D2683681B2C9",
        ["DividedHighway Concrete"] = "29A224DB67422F73",
        ["DividedHighway Dirt"] = "09840729728D1892",
        ["Arterial Asphalt"] = "CA0AAD2692E9E1B9",
        ["Arterial Concrete"] = "EF4C05B45FE0FB47",
        ["Arterial Dirt"] = "0557C985F6BC68A3",
        ["TwoLaneHighway Asphalt"] = "FF476D4151199B55",
        ["TwoLaneHighway Concrete"] = "735E19327F135F8A",
        ["TwoLaneHighway Dirt"] = "6B0260563A02FC99",
        ["Collector Asphalt"] = "AC72448798C2C6B0",
        ["Collector Concrete"] = "5F7B8844C77B5192",
        ["Collector Dirt"] = "DBEF0E9BFC00B4C4",
        ["Local Asphalt"] = "85283A9CA0E9DE03",
        ["Local Concrete"] = "E855B578A4582B8C",
        ["Local Dirt"] = "E855B578A4582B8C",
        ["Service Asphalt"] = "5FA38B023E3D4AC6",
        ["Service Concrete"] = "CCBFCB02AF0D8084",
        ["Service Dirt"] = "CCBFCB02AF0D8084",
        ["Dirt Asphalt"] = "1F667887102DAF37",
        ["Dirt Concrete"] = "B4B489CFB8EAD4C4",
        ["Dirt Dirt"] = "B4B489CFB8EAD4C4",
        ["Driveway Asphalt"] = "C5E1A10486589B28",
        ["Driveway Concrete"] = "605CA65462328176",
        ["Driveway Dirt"] = "605CA65462328176",
        ["OneWay Asphalt"] = "CEEB3FC879B6FB48",
        ["OneWay Concrete"] = "DC13B2098EEF9D58",
        ["OneWay Dirt"] = "EC373C83AD30ADBE",
    };

    public static int Check()
    {
        var run = new Run(Name);
        var now = OlderMeshes();
        var differ = Were.Where(w => now[w.Key] != w.Value).Select(w => w.Key).ToList();
        run.Check(Were.Count == 30 && differ.Count == 0, $"the ten older types on three surfaces the same as before: {Were.Count - differ.Count} of {Were.Count}{(differ.Count > 0 ? $"; not {string.Join(", ", differ)}" : "")}");

        run.Check(RoadSection.Listed.Length == Enum.GetValues<RoadType>().Length && RoadSection.Listed.Distinct().Count() == RoadSection.Listed.Length, "every type's listed once");
        var groups = RoadSection.Listed.Select(t => RoadSection.Of(t).Group).ToList();
        run.Check(groups.All(g => g.Length > 0) && groups.Where((g, k) => k == 0 || groups[k - 1] != g).Count() == groups.Distinct().Count(), $"each group listed together: {string.Join(", ", groups.Distinct())}");

        foreach (var type in Enum.GetValues<RoadType>().Where(t => t > RoadType.OneWay))
        {
            var section = RoadSection.Of(type);
            foreach (var n in section.LanesVary ? Enumerable.Range(section.Fewest, section.Most - section.Fewest + 1) : [0])
            {
                var its = RoadSection.Of(type, 0.0, n);
                var (vertices, _) = One(type, section.Surface, n, false);
                var lines = LinesOf(vertices);
                var widest = vertices.Where(v => v.Material.X % 16f != 9f && Math.Abs(v.Normal.Y) > 0.9f).Max(v => Math.Abs(Across(v)));
                run.Check(vertices.All(v => float.IsFinite(v.Position.X + v.Position.Y + v.Position.Z + v.Normal.X + v.Normal.Y + v.Normal.Z)), $"{section.Name} {n}: every vertex a number");
                run.Note($"NOTE  {section.Name}{(n > 0 ? $", {its.LanesName(n)} lanes" : "")}: {its.Width:0.0} m wide, lines {string.Join(" ", lines.Select(l => $"{(l.Yellow ? "Y" : "W")}{l.At:0.00}"))}");
                run.Check(widest >= its.Outer - 0.01, $"{section.Name} {n}: paved to its edge");
                var (yellow, white) = (lines.Count(l => l.Yellow), lines.Count(l => !l.Yellow));
                var each = its.LanesEach;
                var want = type switch
                {
                    RoadType.FreewayDivider => (2, 2 * each), RoadType.TurnLane => (4, 2 * each), RoadType.Ramp => (1, each),
                    // (A curbed road: no edge lines but by its parked cars; the one-way street's by its left.)
                    RoadType.OneWayStreet => (0, each), RoadType.CityStreet => (1, 2 * each), RoadType.Boulevard or RoadType.WideBoulevard => (0, 2 * (each - 1)),
                    RoadType.Industrial => (2, 0), _ => (0, 0),
                };
                // (The arrows and the parked cars' marks are paint too: the types with them are counted without the lines they fall between.)
                if (type is not (RoadType.TurnLane or RoadType.OneWayStreet or RoadType.CityStreet))
                    run.Check((yellow, white) == want, $"{section.Name} {n}: {yellow} yellow and {white} white lines (wanted {want.Item1} and {want.Item2})");
                else
                    run.Check(yellow == want.Item1, $"{section.Name} {n}: {yellow} yellow lines (wanted {want.Item1})");
            }
        }

        var barrier = One(RoadType.FreewayDivider, "Concrete", 0, false).Vertices;
        var top = barrier.Where(v => Math.Abs(Across(v)) < 0.13).Max(v => v.Position.Y) - 100.0;
        run.Check(Math.Abs(top - 0.813) < 0.01, $"the freeway's divider {top:0.000} m tall");
        var end = barrier.Where(v => Math.Abs(Across(v)) < 0.13 && v.Position.X < barrier.Min(b => b.Position.X) + 0.05).Max(v => v.Position.Y) - 100.0;
        run.Check(end < 0.2, $"its end sloped down to {end:0.000} m");
        foreach (var against in new[] { false, true })
        {
            var side = One(RoadType.OneWay, "Asphalt", 3, true, against).Vertices.Where(v => v.Position.Y > 100.7).ToList();
            run.Check(side.Count > 0 && side.All(v => Across(v) > 0.0 != against), $"a one-way road's divider on its traffic's left ({(against ? "against" : "along")} its part): {(side.Count > 0 ? side.Average(Across) : double.NaN):0.00} m");
        }

        var gravel = Crossings.RoadCode("Gravel");
        run.Check(One(RoadType.Industrial, "Concrete", 0, false).Vertices.Where(v => v.Material.X == gravel).All(v => Math.Abs(Across(v)) > 3.9) &&
            One(RoadType.Industrial, "Concrete", 0, false).Vertices.Any(v => v.Material.X == gravel), "the industrial road's edges gravel, its lanes not");
        run.Check(barrier.Any(v => v.Material.X == Crossings.RoadCode("Concrete") && v.Material.Y >= 1f) &&
            One(RoadType.FreewayDivider, "Asphalt", 0, false).Vertices.Where(v => MathF.Round(v.Material.X) == Crossings.RoadCode("Asphalt")).All(v => v.Material.Y >= 1000f), "joints in concrete, wear in asphalt");

        // (Saved and read back.)
        var folder = Path.Combine(run.Folder, "route");
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        var regions = Regions.Load(folder);
        var saved = new RoadNetwork(folder, regions);
        saved.Open();
        saved.Begin();
        var laid = Lay(saved, RoadType.Ramp, "Concrete", 2, true, true);
        saved.SetLook(laid, laid.Type, laid.Surface, edges: new RoadEdges(true, RoadSides.Left, false, RoadSides.Both, true));
        saved.End();
        Peek.Field<Task>(saved, "_io").Wait();
        var read = new RoadNetwork(folder, regions);
        read.Open();
        Peek.Field<Dictionary<Tile, string>>(read, "_files")[laid.Tile] = Directory.EnumerateFiles(folder, "Tile_*.xml", SearchOption.AllDirectories).Single();
        read.EnsureLoaded(laid.Tile);
        run.Check(read.Segments.Values.Single().Look == laid.Look, $"saved and read back the same: {read.Segments.Values.Single().Look}");
        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static RoadSegment Lay(RoadNetwork roads, RoadType type, string surface, int lanes, bool divider, bool against = false)
    {
        var (a, b) = ((MidX - 100.0, MidZ), (MidX + 100.0, MidZ));
        var laid = roads.AddSegment(roads.NewNode(a.Item1, 100.0, a.Item2), roads.NewNode(b.Item1, 100.0, b.Item2), TrackPart.Straight(a, b), type, surface);
        roads.SetLook(laid, type, surface, lanes: lanes, against: against, divider: divider);
        return laid;
    }

    private static (TrackVertex[] Vertices, uint[] Indices) One(RoadType type, string surface, int lanes, bool divider, bool against = false)
    {
        var roads = NewNetwork();
        Lay(roads, type, surface, lanes, divider, against);
        return MeshesOf(roads).Single();
    }

    /// How far left of a road laid east through the middle of the tile a vertex is.
    private static double Across(TrackVertex v) => -(v.Position.Z - Home.J * Tiles.Size - MidZ);

    /// The lines painted along it, left to right: their colour and place across it (vertices that are at it all along; the arrows' are few).
    private static List<(bool Yellow, double At)> LinesOf(TrackVertex[] vertices)
    {
        var lines = new List<(bool Yellow, double At)>();
        var edges = vertices.Where(v => v.Material.X == 9f).GroupBy(v => Math.Round(Across(v), 2)).Where(g => g.Max(v => v.Position.X) - g.Min(v => v.Position.X) > 150.0)
            .Select(g => (At: g.Key, Yellow: g.First().Material.Y % 1f * 16f >= 8f)).OrderByDescending(e => e.At).ToList();
        for (var k = 0; k + 1 < edges.Count; k += 2)
            lines.Add((edges[k].Yellow, (edges[k].At + edges[k + 1].At) * 0.5));
        return lines;
    }

    public static int Look()
    {
        var run = new Run(Name + "-look");
        RailWerkz.Core.IO.ContentPath.AppName = "Highball";
        var size = new int2(1720, 860);
        var s = Settings.Current;
        (s.GrassDensity, s.TreeDensity, s.TreeDistance, s.AntiAliasing, s.Upscaling, s.FrameGenerator, s.FieldOfView, s.ViewDistance) = (-1, -1, 0, 0, 0, 0, 50f, 8000f);
        (s.ShadowDistance, s.Quality, s.AmbientOcclusion, s.AutoExposure, s.Exposure, s.Bloom, s.GodRays, s.LensFlare, s.Clouds) = (3000f, 0, 0, false, 1.25f, false, false, false, "Clear");
        (s.SkyYear, s.WeatherMode, s.Temperature, s.Humidity, s.WindSpeed, s.Precipitation, s.SnowCover, s.Fog) = (2028, "Fixed", 15f, 0.3f, 4f, "None", 0f, 0f);
        (s.SkyMonth, s.SkyDay, s.SkyHour) = (6, 20, 15f);
        OffScreen.Start(size);
        var source = TerrainSource.Open(TileFiles.Known()).Result;
        var terrain = new Terrain(source) { ViewLimit = 3000.0, DetailFactor = Quality.TerrainDetail };
        var renderer = new WorldRenderer();
        renderer.Sky.SetViewLimit(40000f);
        var (lat, lon) = Tiles.Inverse((Home.I + 0.5) * Tiles.Size, (Home.J + 0.5) * Tiles.Size);
        LocalTime.UseRoute(lat, lon);
        var lighting = new Lighting(renderer, lat, lon, Tiles.Convergence(lon));
        var camera = new Camera();
        var (cx, cz) = source.FromRoute((MidX, MidZ));

        byte[]? Draw(double x, double y, double z, float yaw, float pitch, int frames, bool picture = true)
        {
            (camera.X, camera.Y, camera.Z, camera.Yaw, camera.Pitch) = (x, y, z, yaw, pitch);
            byte[]? made = null;
            for (var k = 0; k < frames; k++)
            {
                lighting.Apply();
                renderer.Roads.TakeIn();
                var forward = camera.Forward;
                terrain.Facing = (forward.X, forward.Z);
                terrain.Update(camera.X, camera.Y, camera.Z);
                made = OffScreen.Frame(renderer, camera, terrain, size, picture && k == frames - 1);
            }

            return made;
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var calm = 0; calm < 30 && clock.Elapsed.TotalSeconds < 40; Thread.Sleep(2))
        {
            Draw(cx, source.HeightAt(cx, cz) + 10.0, cz, 0f, -0.3f, 1, false);
            calm = terrain.Settled && Peek.Field<GroundTextures>(renderer, "_ground").Binding is not null && Peek.Field<MaterialTextures>(renderer, "_materials").Ready ? calm + 1 : 0;
        }

        // (Level, clear of the ground all under it.)
        var level = Enumerable.Range(-20, 41).Max(k => Enumerable.Range(-8, 17).Max(j => source.HeightAt(cx + k * 5.0, cz + j * 5.0))) + 0.1;
        const float East = MathF.PI / 2f;
        void Take(string name, RoadNetwork roads, double x, double up, double z, float yaw, float pitch)
        {
            renderer.Roads.Set(roads.TileSegments, roads.TileAreas, _ => null, (_, _) => false);
            Peek.Field<Task>(renderer.Roads, "_work")?.Wait();
            var pixels = Draw(cx + x, level + up, cz + z, East + yaw, pitch, 6)!;
            File.WriteAllBytes(Path.Combine(run.Folder, name + ".png"), WorldPicture.Png((OffScreen.PictureSize, false, pixels)));
        }

        RoadNetwork Roads(params (RoadType Type, string? Surface, int Lanes, bool Divider, (double X, double Z)[] Way)[] laid)
        {
            var roads = NewNetwork();
            foreach (var (type, surface, lanes, divider, way) in laid)
                for (var k = 0; k + 1 < way.Length; k++)
                {
                    var (a, b) = ((X: MidX + way[k].X, Z: MidZ + way[k].Z), (X: MidX + way[k + 1].X, Z: MidZ + way[k + 1].Z));
                    RoadNode NodeAt((double X, double Z) p) => roads.Nodes.Values.FirstOrDefault(n => Math.Abs(n.X - p.X) + Math.Abs(n.Z - p.Z) < 0.01) ?? roads.NewNode(p.X, level, p.Z);
                    var piece = roads.AddSegment(NodeAt(a), NodeAt(b), TrackPart.Straight(a, b), type, surface ?? RoadSection.Of(type).Surface);
                    roads.SetLook(piece, type, piece.Surface, lanes: lanes, divider: divider);
                }

            return roads;
        }

        (double, double)[] through = [(-95.0, 0.0), (0.0, 0.0), (95.0, 0.0)];
        (double, double)[] off = [(0.0, 0.0), (0.0, 38.0)];
        var freeway = Roads((RoadType.FreewayDivider, null, 0, false, through));
        Take("freeway-high", freeway, -60.0, 14.0, 0.0, 0.0f, -0.3f);
        Take("freeway-driving", freeway, -30.0, 1.6, 7.0, 0.0f, -0.06f);
        Take("freeway-divider", freeway, -10.0, 1.5, 3.0, -0.6f, -0.3f);
        Take("freeway-asphalt", Roads((RoadType.FreewayDivider, "Asphalt", 2, false, through)), -90.0, 6.0, 9.0, -0.15f, -0.2f);
        var turn = Roads((RoadType.TurnLane, null, 0, false, through), (RoadType.Local, null, 0, false, off));
        Take("turn-lane-high", turn, -50.0, 14.0, 6.0, -0.05f, -0.35f);
        Take("turn-lane-arrows", turn, -88.0, 2.6, 2.5, -0.2f, -0.25f);
        Take("turn-lane-runs-in", Roads((RoadType.TurnLane, null, 1, false, [(-95.0, 0.0), (0.0, 0.0)]), (RoadType.Collector, null, 0, false, [(0.0, 0.0), (95.0, 0.0)])), -60.0, 10.0, 0.0, 0.0f, -0.25f);
        Take("one-way-street", Roads((RoadType.OneWayStreet, null, 3, false, through)), -92.0, 4.0, 0.0, 0.0f, -0.25f);
        Take("one-way-divider", Roads((RoadType.OneWay, null, 3, true, through)), -60.0, 5.0, 3.0, 0.0f, -0.2f);
        Take("ramp", Roads((RoadType.Ramp, null, 0, false, through)), -60.0, 4.0, 0.0, 0.0f, -0.2f);
        Take("industrial", Roads((RoadType.Industrial, null, 0, false, through), (RoadType.Service, null, 0, false, off)), -28.0, 6.0, 2.0, 0.1f, -0.25f);
        Take("alley", Roads((RoadType.Alley, null, 0, false, through)), -20.0, 1.8, 0.0, 0.0f, -0.2f);
        Take("gravel", Roads((RoadType.Gravel, null, 0, false, through)), -20.0, 1.8, 0.0, 0.0f, -0.2f);
        run.Write();
        Environment.Exit(run.Passed ? 0 : 1);
        return 0;
    }
}
