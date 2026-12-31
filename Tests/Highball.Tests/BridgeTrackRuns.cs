using System.Numerics;
using System.Text.Json;
using Brutal.Numerics;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The route's own track on a moving bridge (BridgeTrack). `bridge-track`: measured, with nothing drawn. `bridge-look [small] [best] [views…]
/// [timed]`: the bridge over a flat tile of the real route (only read) with track laid on to it, pictured shut, part open and open, with no
/// window; and what the GPU took.
public static class BridgeTrackRuns
{
    public const string Name = "bridge-track", Look = "bridge-look";
    private static readonly Tile Home = new(500, 216);
    private static readonly string[] Models = ["rw_bridge_conrail", "rw_bridge_ns", "rw_bridge_zug", "rw_turntable"];

    /// The route's own (TrackMesh): its rails' tops over its grade, their middles from the track's, and its ties' tops under the rails' (metres).
    private const float RailTop = (float)Crossings.RailTop, RailCentre = 0.7548f, TieDown = 0.2017f;

    public static int Check()
    {
        var run = new Run(Name);
        foreach (var model in Models)
            Measure(run, model);
        foreach (var model in Models)
            Reopened(run, model);
        run.Write();
        return run.Passed ? 0 : 1;
    }

    /// How far each end of a model's own rails is from the route's track laid on there, put down facing any old way, saved and read again: as the
    /// files are now, and as they were (headings to a tenth of a degree).
    private static void Reopened(Run run, string model)
    {
        using var buildings = new BuildingMeshes();
        var tracks = buildings.TracksOf(model);
        foreach (var rounded in new[] { false, true })
        {
            var (worst, before) = (0.0, 0.0);
            foreach (var heading in new[] { 39.75955, 0.0, 114.349, 203.4512, 335.4499 })
            {
                var folder = Path.Combine(run.Folder, "reopened");
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);
                Directory.CreateDirectory(Path.Combine(folder, "All"));
                File.WriteAllText(Path.Combine(folder, "Regions.xml"), "<Regions><Region Name=\"All\" Folder=\"All\" /></Regions>");
                File.WriteAllText(Path.Combine(folder, "All", "Region.xml"), "<Region><Outline><Ring>-9e6,-9e6 9e6,-9e6 9e6,9e6 -9e6,9e6 -9e6,-9e6</Ring></Outline></Region>");
                var net = new TrackNetwork(folder, Regions.Load(folder));
                net.Begin();
                // (Near a tile's corner, so its track's in more than one.)
                var placed = net.PlaceBuilding(new RouteObject { Kind = ObjectKind.Structure, Model = model, X = Home.I * Tiles.Size + 8.0, Y = 100.0, Z = -Home.J * Tiles.Size - 8.0, Heading = heading }, tracks);
                foreach (var node in net.Nodes.Values.Where(TrackNetwork.TakesTrack).ToList())
                {
                    var (at, way) = TrackNetwork.EndOf(node);
                    net.LayChain((_, _) => 100.0, [TrackPart.Straight(at, (at.X + way.X * 90.0, at.Z + way.Z * 90.0))], node, null, "Main");
                }

                net.End();
                net.Flush();
                foreach (var file in rounded ? Directory.GetFiles(folder, "Tile_*.xml", SearchOption.AllDirectories) : [])
                    File.WriteAllText(file, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(file), "Heading=\"([0-9.]+)\"",
                        m => $"Heading=\"{double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}\""));
                var again = new TrackNetwork(folder, Regions.Load(folder));
                again.Open();
                again.SegmentsNear(placed.Tile);
                var read = again.ObjectsAround(placed.Tile).First(o => o.Id == placed.Id);
                double Off(double h)
                {
                    var front = TrackNetwork.WayOf(h);
                    return tracks.SelectMany(t => t.At((read.X, read.Z), front)).SelectMany(p => new[] { p.From, p.To })
                        .Max(e => again.TrackOf(read).SelectMany(s => new[] { s.From, s.To }).Min(n => Math.Sqrt((n.X - e.X) * (n.X - e.X) + (n.Z - e.Z) * (n.Z - e.Z))));
                }

                worst = Math.Max(worst, Off(read.Heading));
                before = Math.Max(before, Off(Math.Round(heading, 1)));
            }

            run.Check(worst < 0.003, $"{model}, saved {(rounded ? "as it used to be" : "and read again")}: its rails meet the track laid on to {worst * 1000:0.0} mm ({before * 1000:0} mm before)");
        }
    }

    private static Vector3 V(float3 p) => new(p.X, p.Y, p.Z);

    private static void Measure(Run run, string model)
    {
        var path = PlacedFiles.Find(model)!;
        var runs = BridgeTrack.Read(path);
        var built = BridgeTrack.Build(runs);
        var moving = MovingModels.Of(model)!;
        using var buildings = new BuildingMeshes();
        var tracks = buildings.TracksOf(model);
        run.Check(runs.Length > 0 && built.All(b => b.Part == "" || moving.Parts.Any(p => p.Name == b.Part)), $"{model}: {runs.Length} runs of track, on {string.Join(" and ", built.Select(b => b.Part == "" ? "what stands still" : b.Part))}");

        // A part's run where it is shut, in the model's axes.
        Vector3 Hung(string part) => part == "" ? Vector3.Zero : moving.Parts.First(p => p.Name == part).PoseAt(0.0).At;
        var rails = runs.Where(r => r.Kind == "rails").Select(r => (Run: r, At: Hung(r.Part))).ToList();
        run.Check(rails.All(r => Math.Abs(r.Run.Top + r.At.Y - RailTop) < 0.001), $"{model}: its rails' tops {RailTop:0.0000} m up, as the route's");
        foreach (var t in tracks)
        {
            var own = rails.Where(r => Math.Abs(r.Run.Across + r.At.X - t.X) < 0.001).OrderBy(r => r.Run.From + r.At.Z).ToList();
            var gaps = own.Zip(own.Skip(1), (a, b) => (b.Run.From + b.At.Z - a.Run.To - a.At.Z, b.Run.RakeFrom - a.Run.RakeTo)).ToList();
            run.Check(own.Count > 0 && Math.Abs(own[0].Run.From + own[0].At.Z - t.Z0) < 0.001 && Math.Abs(own[^1].Run.To + own[^1].At.Z - t.Z1) < 0.001, $"{model}: the track at {t.X:0.00} runs from end to end of it");
            run.Check(gaps.All(g => g.Item1 is > 0.003f and < 0.06f && Math.Abs(g.Item2) < 0.001), $"{model}: its joints open {string.Join(", ", gaps.Select(g => $"{g.Item1 * 1000:0} mm"))}, their rakes alike");
        }

        foreach (var b in built)
        {
            var name = b.Part == "" ? "still" : b.Part;
            var wrong = 0;
            foreach (var (vertices, indices) in new[] { b.Rails, b.Casters })
                for (var i = 0; i < indices.Length; i += 3)
                {
                    var (p, q, r) = (V(vertices[indices[i]].Position), V(vertices[indices[i + 1]].Position), V(vertices[indices[i + 2]].Position));
                    var n = Vector3.Cross(q - p, r - p);
                    if (n.Length() > 1e-7f && Vector3.Dot(Vector3.Normalize(n), V(vertices[indices[i]].Normal)) < 0f)
                        wrong++;
                }

            run.Check(wrong == 0, $"{model}, {name}: {b.Rails.Indices.Length / 3} triangles of rail, {b.Casters.Indices.Length / 3} to cast shadows, {wrong} facing inward");
            var ties = Of(b, BridgeTrack.Kind.Tie);
            var plates = Of(b, BridgeTrack.Kind.Plate);
            var spikes = Of(b, BridgeTrack.Kind.Spikes);
            // (Zug's rails lie in its road, with no ties; the pit's rail stands on its ledge.)
            if (ties.Count == 0)
            {
                run.Check(plates.Count == 0 && runs.All(r => r.Part != b.Part || r.Kind is "rails" or "ring"), $"{model}, {name}: rails alone");
                continue;
            }

            var top = ties.Max(t => t.TopSeed.Y);
            // (A plate's own tie, or a long one: under all of it.)
            bool Under(TieInstance t, TieInstance p) => Math.Abs(t.TopSeed.Z - p.TopSeed.Z) < 1e-3 && Math.Abs(t.TopSeed.Y - p.TopSeed.Y) < 1e-3 && Math.Abs(p.TopSeed.X - t.TopSeed.X) + 0.2 < t.Stretch.X * 1.295;
            var held = runs.Where(r => r.Part == b.Part && r.Kind == "rails").Select(r => r.Across).Distinct().ToList();
            var seats = runs.Where(r => r.Part == b.Part && r.Kind == "ties").Sum(r => r.Count);
            var longs = ties.Count(t => t.Shape < 0f);
            run.Check(plates.Count == seats * 2 && plates.All(p => ties.Count(t => Under(t, p)) == 1 && held.Any(x => Math.Abs(Math.Abs(p.TopSeed.X - x) - RailCentre) < 1e-3 && MathF.Sign(p.TopSeed.X - x) == p.Direction.Y)),
                $"{model}, {name}: {ties.Count} ties, {longs} of them long, a plate under each rail on each, its field side out; {spikes.Count} pairs of guard rail spikes");
            // (What's over the ties in a flange's way: from the head's inner face to 60 mm in from it, and not deeper than 45 mm.)
            var railTop = top + TieDown;
            var near = b.Rails.Vertices.Where(v => v.Position.Y > railTop - 0.045f).SelectMany(v => held.Select(x => 0.7175f - Math.Abs(v.Position.X - x))).Where(d => d > 0.002f).DefaultIfEmpty(9f).Min();
            run.Check(near > 0.07f, $"{model}, {name}: {near * 1000:0} mm clear for the wheels' flanges between the rails and the guard rails");
            run.Check(b.Rails.Vertices.Max(v => v.Position.Y) < railTop + 0.001f, $"{model}, {name}: nothing over the rails' tops");
        }

        // What its track goes through as it opens: the leaf's against the still track and all the steel but its own part's (and the still track against what moves).
        var looks = ModelFile.ReadNodes(path, n => n.StartsWith(MovingModels.Prefix, StringComparison.Ordinal), []);
        List<Vector3> Corners(IEnumerable<(ModelFile.Shape Shape, ModelFile.Look Look)> of) => [.. of.SelectMany(s => s.Shape.Indices.Select(i => V(s.Shape.Positions[i])))];
        var steel = moving.Parts.ToDictionary(p => p.Name, p => Corners(looks.GetValueOrDefault(p.Name) ?? []));
        steel[""] = Corners(ModelFile.ReadLooks(path, n => n.StartsWith(MovingModels.Prefix, StringComparison.Ordinal)));
        var track = built.ToDictionary(b => b.Part, b => b.Casters.Indices.Select(i => V(b.Casters.Vertices[i].Position)).ToList());
        var hits = new System.Collections.Concurrent.ConcurrentBag<(double Open, string What, Vector3 At)>();
        Parallel.For(0, 21, k =>
        {
            var open = k / 20.0;
            List<Vector3> Posed(string part, List<Vector3> of)
            {
                if (part == "")
                    return of;
                var (at, turn) = MovingBridgeMeshes.PoseOf(moving, moving.Parts.First(p => p.Name == part), moving.Turntable ? open * 180.0 : open);
                return of.ConvertAll(p => Vector3.Transform(p, turn) + at);
            }

            var laid = track.ToDictionary(t => t.Key, t => Posed(t.Key, t.Value));
            foreach (var (part, of) in laid)
            {
                foreach (var (other, its) in steel)
                    if (other != part)
                        if (Meet(of, Posed(other, its)) is { } at)
                            hits.Add((open, $"track on {(part == "" ? "the shore" : part)} and {(other == "" ? "the shore's steel" : other)}", at));
                foreach (var (other, its) in laid)
                    if (string.CompareOrdinal(other, part) > 0 && Meet(of, its) is { } at)
                        hits.Add((open, "the two tracks", at));
            }
        });
        run.Check(hits.IsEmpty, $"{model}: its track clear of all else at 21 steps of opening" + string.Concat(hits.OrderBy(h => h.Open).Take(8).Select(h => $"; {h.Open:0.00} open: {h.What} at {h.At.X:0.00} {h.At.Y:0.00} {h.At.Z:0.00}")));
    }

    private static List<TieInstance> Of(BuiltBridgeTrack b, BridgeTrack.Kind kind) => [.. b.Runs.Where(r => r.Kind == kind).SelectMany(r => b.Copies.Skip(r.First).Take(r.Count))];

    /// Where an edge of one lot of triangles goes through a face of the other, if any does.
    private static Vector3? Meet(List<Vector3> a, List<Vector3> b)
    {
        const float Cell = 1.5f;
        static (int, int, int) At(Vector3 p) => ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell), (int)MathF.Floor(p.Z / Cell));
        var (lo, hi) = (a.Aggregate(Vector3.Min), a.Aggregate(Vector3.Max));
        var grid = new Dictionary<(int, int, int), List<int>>();
        for (var i = 0; i < b.Count; i += 3)
        {
            var (min, max) = (Vector3.Max(Vector3.Min(b[i], Vector3.Min(b[i + 1], b[i + 2])), lo), Vector3.Min(Vector3.Max(b[i], Vector3.Max(b[i + 1], b[i + 2])), hi));
            if (min.X > max.X || min.Y > max.Y || min.Z > max.Z)
                continue;
            var ((x0, y0, z0), (x1, y1, z1)) = (At(min), At(max));
            for (var x = x0; x <= x1; x++)
                for (var y = y0; y <= y1; y++)
                    for (var z = z0; z <= z1; z++)
                        (grid.TryGetValue((x, y, z), out var list) ? list : grid[(x, y, z)] = []).Add(i);
        }

        if (grid.Count == 0)
            return null;
        for (var i = 0; i < a.Count; i += 3)
        {
            var (min, max) = (Vector3.Min(a[i], Vector3.Min(a[i + 1], a[i + 2])), Vector3.Max(a[i], Vector3.Max(a[i + 1], a[i + 2])));
            var ((x0, y0, z0), (x1, y1, z1)) = (At(min), At(max));
            for (var x = x0; x <= x1; x++)
                for (var y = y0; y <= y1; y++)
                    for (var z = z0; z <= z1; z++)
                        if (grid.TryGetValue((x, y, z), out var list))
                            foreach (var j in list)
                                for (var e = 0; e < 3; e++)
                                    if (Through(a[i + e], a[i + (e + 1) % 3], b[j], b[j + 1], b[j + 2]) is { } p || Through(b[j + e], b[j + (e + 1) % 3], a[i], a[i + 1], a[i + 2]) is { } q && (p = q) == q)
                                        return p;
        }

        return null;
    }

    private static Vector3? Through(Vector3 p, Vector3 q, Vector3 a, Vector3 b, Vector3 c)
    {
        var (d, u, v) = (q - p, b - a, c - a);
        var h = Vector3.Cross(d, v);
        var det = Vector3.Dot(u, h);
        // (Along the face, or as good as: not through it.)
        if (MathF.Abs(det) < 1e-4f * d.Length() * Vector3.Cross(u, v).Length() + 1e-12f)
            return null;
        var s = p - a;
        var x = Vector3.Dot(s, h) / det;
        var k = Vector3.Cross(s, u);
        var y = Vector3.Dot(d, k) / det;
        var t = Vector3.Dot(v, k) / det;
        return x > 0f && y > 0f && x + y < 1f && t is > 0f and < 1f ? p + d * t : null;
    }

    public static int Pictures(string[] only)
    {
        // ("before": a copy of the model with its old track, put beside it as rw_bridge_before for the time being.)
        var model = only.Contains("before") ? "rw_bridge_before" : Models.FirstOrDefault(m => only.Contains(m)) ?? Models[0];
        var small = only.Contains("small");
        var size = small ? new int2(1720, 720) : new int2(3440, 1440);
        var run = new Run(Look + (small ? "-small" : only.Contains("before") ? "-before" : "") + (model == Models[0] || only.Contains("before") ? "" : model[2..].Replace('_', '-')));
        RailWerkz.Core.IO.ContentPath.AppName = "Highball";
        var s = Settings.Current;
        (s.GrassDensity, s.TreeDensity, s.TreeDistance, s.AntiAliasing, s.Upscaling, s.FrameGenerator, s.FieldOfView, s.ViewDistance) = (-1, -1, 0, 0, 0, 0, 45f, 8000f);
        (s.ShadowDistance, s.Quality, s.AmbientOcclusion, s.AutoExposure, s.Exposure, s.Bloom, s.GodRays, s.LensFlare, s.Clouds, s.Skybox) = (3000f, 0, 0, false, 1.25f, false, false, false, "Clear", "Procedural");
        (s.SkyYear, s.WeatherMode, s.Temperature, s.Humidity, s.WindSpeed, s.WindDirection, s.Precipitation, s.SnowCover, s.Fog, s.Tonemapper) = (2028, "Fixed", 15f, 0.3f, 4f, 180f, "None", 0f, 0f, "Hable");
        s.Quality = only.Contains("best") ? 3 : 0;
        OffScreen.Start(size);
        var source = TerrainSource.Open(TileFiles.Known()).Result;
        var terrain = new Terrain(source) { ViewLimit = 3000.0, DetailFactor = Quality.TerrainDetail };
        var renderer = new WorldRenderer();
        renderer.Sky.SetViewLimit(40000f);
        var (lat, lon) = Tiles.Inverse((Home.I + 0.5) * Tiles.Size, (Home.J + 0.5) * Tiles.Size);
        LocalTime.UseRoute(lat, lon);
        var lighting = new Lighting(renderer, lat, lon, Tiles.Convergence(lon));
        var camera = new Camera();
        var (rx, rz) = ((Home.I + 0.5) * Tiles.Size, -(Home.J + 0.5) * Tiles.Size);
        var (cx, cz) = source.FromRoute((rx, rz));
        var open = 0.0;
        renderer.MovingBridges.MovedBy = _ => open;

        byte[]? Draw(double x, double y, double z, float yaw, float pitch, int frames, bool picture = true)
        {
            (camera.X, camera.Y, camera.Z, camera.Yaw, camera.Pitch) = (x, y, z, yaw, pitch);
            byte[]? made = null;
            for (var k = 0; k < frames; k++)
            {
                lighting.Apply();
                var forward = camera.Forward;
                terrain.Facing = (forward.X, forward.Z);
                terrain.Update(camera.X, camera.Y, camera.Z);
                renderer.Buildings.TakeIn();
                renderer.MovingBridges.TakeIn();
                made = OffScreen.Frame(renderer, camera, terrain, size, picture && k == frames - 1);
            }

            return made;
        }

        (s.SkyMonth, s.SkyDay, s.SkyHour) = (6, 20, 13.5f);
        // (High over the ground, as over a river: 8 m.)
        var level = Enumerable.Range(-90, 181).Max(k => Enumerable.Range(-20, 41).Max(j => source.HeightAt(cx + j, cz + k))) + 8.0;
        var folder = Path.Combine(run.Folder, "route");
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(Path.Combine(folder, "All"));
        File.WriteAllText(Path.Combine(folder, "Regions.xml"), "<Regions><Region Name=\"All\" Folder=\"All\" /></Regions>");
        File.WriteAllText(Path.Combine(folder, "All", "Region.xml"), "<Region><Outline><Ring>-9e6,-9e6 9e6,-9e6 9e6,9e6 -9e6,9e6 -9e6,-9e6</Ring></Outline></Region>");
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Begin();
        // (Its +z faces south at 180: its own axes the route's.)
        var placed = network.PlaceBuilding(new RouteObject { Kind = ObjectKind.Structure, Model = model, X = rx, Y = level, Z = rz, Heading = 180.0 }, renderer.Buildings.TracksOf(model));
        var laid = new List<TrackSegment>();
        foreach (var node in network.Nodes.Values.Where(TrackNetwork.TakesTrack).ToList())
            laid.AddRange(network.LayChain((_, _) => level, [TrackPart.Straight((node.X, node.Z), (node.X, node.Z + (node.Z > rz + 10.0 ? 80.0 : -80.0)))], node, null, "Main"));
        network.End();
        renderer.Track.Set(Home, TrackMesh.Build(Home, [.. laid.Select(p => new Trackbed.Piece(p.Part, network.ProfileOf(p), Cant: default))], [], [], 0.5f));
        renderer.Buildings.Set([placed], new HashSet<Tile> { Home });
        renderer.MovingBridges.Set([placed], new HashSet<Tile> { Home });

        // (Everything read: the ground, the materials, the bridge and its textures.)
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var calm = 0; calm < 60 && clock.Elapsed.TotalSeconds < 45; Thread.Sleep(4))
        {
            Draw(cx, level + 4.0, cz - 20.0, MathF.PI, -0.1f, 1, false);
            calm = terrain.Settled && Peek.Field<GroundTextures>(renderer, "_ground").Binding is not null && Peek.Field<MaterialTextures>(renderer, "_materials").Ready &&
                Peek.Field<System.Collections.IDictionary>(renderer.MovingBridges, "_models").Count > 0 ? calm + 1 : 0;
        }

        run.Note($"      settled after {clock.Elapsed.TotalSeconds:0.0} s");
        // (Facing south, along it to its tip: yaw pi; x east.)
        const float South = MathF.PI;
        (string Name, double Open, double X, double Up, double Z, float Yaw, float Pitch)[] places =
        [
            ("approach", 0.0, -1.98, 3.6, -34.0, South, -0.16f),
            ("standing", 0.0, 0.0, 2.6, 4.0, South - 0.35f, -0.35f),
            ("down", 0.0, -1.98, 2.3, 12.0, South, -0.8f),
            ("guard", 0.0, -1.98, 1.45, 14.0, South + 0.55f, -0.5f),
            ("plate", 0.0, -1.98, 1.35, 14.0, South - 0.75f, -0.75f),
            ("joint", 0.0, -1.98, 1.6, 0.6, South + 0.45f, -0.6f),
            ("point", 0.0, -1.98, 2.0, -23.0, South, -0.45f),
            ("tip", 0.0, -1.98, 2.0, 39.6, South + 0.25f, -0.5f),
            ("beside", 0.0, -14.0, 3.0, 10.0, South - 1.2f, -0.12f),
            ("under", 0.0, -9.0, -4.5, 16.0, South - 1.0f, 0.35f),
            ("far", 0.0, -60.0, 14.0, -50.0, South - 0.85f, -0.08f),
            ("half", 0.45, -1.98, 3.2, -9.0, South, 0.1f),
            ("half-joint", 0.12, -1.98, 2.2, -0.8, South + 0.3f, -0.35f),
            ("low-tip", 0.0, -1.98, 2.0, 39.6, South + 0.25f, -0.5f),
            ("low-point", 0.0, -1.98, 2.0, -23.0, South, -0.45f),
            ("open", 1.0, -30.0, 6.0, -32.0, South - 0.6f, 0.2f),
            ("open-under", 1.0, -16.0, 5.0, 45.0, 0.35f, 0.25f),
        ];
        places = model switch
        {
            // (Two tracks 2.08 m out, their leaf from 0.9 to 49.6 m along, a still span past it.)
            "rw_bridge_ns" =>
            [
                ("approach", 0.0, -2.08, 3.6, -38.0, South, -0.16f), ("standing", 0.0, 0.0, 2.6, 8.0, South - 0.35f, -0.35f), ("down", 0.0, -2.08, 2.3, 16.0, South, -0.8f),
                ("walkway", 0.0, -3.3, 1.7, 18.0, South - 0.5f, -0.6f), ("joint", 0.0, -2.08, 1.8, -0.8, South + 0.4f, -0.6f), ("point", 0.0, -2.08, 2.0, -28.0, South, -0.4f),
                ("tip", 0.0, -2.08, 2.0, 47.6, South + 0.25f, -0.5f), ("beside", 0.0, -13.0, 3.0, 14.0, South - 1.2f, -0.12f), ("under", 0.0, -7.0, -4.0, 18.0, South - 1.0f, 0.35f),
                ("far", 0.0, -60.0, 14.0, -50.0, South - 0.85f, -0.08f), ("half", 0.45, -2.08, 3.2, -9.0, South, 0.1f), ("open", 1.0, -34.0, 6.0, -30.0, South - 0.7f, 0.2f),
            ],
            "rw_bridge_zug" =>
            [
                ("approach", 0.0, 0.0, 3.6, -24.0, South, -0.16f), ("standing", 0.0, 0.0, 2.6, 8.0, South - 0.25f, -0.35f), ("down", 0.0, 0.0, 1.9, 14.0, South, -0.8f),
                ("rail", 0.0, 0.1, 1.2, 14.0, South - 0.6f, -0.75f), ("joint", 0.0, 0.0, 1.7, -0.6, South + 0.3f, -0.6f), ("tip", 0.0, 0.0, 1.9, 41.3, South + 0.25f, -0.5f),
                ("end", 0.0, 0.0, 1.9, 47.8, South + 0.2f, -0.6f), ("beside", 0.0, -13.0, 3.0, 14.0, South - 1.2f, -0.12f), ("far", 0.0, -50.0, 14.0, -40.0, South - 0.85f, -0.08f),
                ("half", 0.45, 0.0, 3.2, -9.0, South, 0.1f), ("open", 1.0, -34.0, 6.0, -30.0, South - 0.7f, 0.2f),
            ],
            // (Its deck's middle at 0; the pit's rail 12.6 m out. Degrees round.)
            "rw_turntable" =>
            [
                ("standing", 0.0, 0.0, 2.6, -8.0, South - 0.2f, -0.3f), ("down", 0.0, 0.0, 2.1, 2.0, South, -0.8f), ("end", 0.0, 0.0, 2.0, 11.4, South + 0.3f, -0.6f),
                ("beside", 0.0, -13.0, 3.5, 4.0, South - 1.2f, -0.2f), ("ring", 0.0, -13.0, 1.2, 3.0, South + 0.75f, -0.55f), ("ring-near", 0.0, -11.6, 0.4, 5.2, South + 0.35f, -0.85f),
                ("far", 0.0, -40.0, 12.0, -30.0, South - 0.9f, -0.18f), ("turned", 30.0, 0.0, 6.0, -19.0, South, -0.3f), ("turned-near", 30.0, 0.0, 2.6, 0.0, South - 0.5f, -0.6f),
            ],
            _ => places,
        };
        // (The steel and concrete in the afternoon sun, from the side it's on: from beside it, close to, from below and far off.)
        var foot = places.First(p => p.Name == "beside");
        places = [.. places, .. places.Where(p => p.Name is "beside" or "far" or "under").Select(p => p with { Name = "lit-" + p.Name }),
            ("lit-near", 0.0, -8.6, 1.4, foot.Z + 1.0, South - 1.35f, -0.05f), ("lit-pier", 0.0, -17.0, -1.5, -4.0, South - 1.1f, -0.12f), ("lit-half", 0.45, -30.0, 5.0, -14.0, South - 0.9f, 0.1f)];
        if (only.Any(o => places.Any(p => p.Name == o)))
            places = [.. places.Where(p => only.Contains(p.Name))];
        foreach (var p in places)
        {
            open = p.Open;
            s.SkyHour = p.Name.StartsWith("low") ? 18.6f : p.Name.StartsWith("lit") ? 17.0f : 13.5f;
            var pixels = Draw(cx + p.X, level + p.Up, cz + p.Z, p.Yaw, p.Pitch, 6)!;
            File.WriteAllBytes(Path.Combine(run.Folder, $"{p.Name}.png"), WorldPicture.Png((OffScreen.PictureSize, false, pixels)));
        }

        foreach (var p in only.Contains("timed") ? places : [])
        {
            open = p.Open;
            Draw(cx + p.X, level + p.Up, cz + p.Z, p.Yaw, p.Pitch, 6, false);
            OffScreen.Timed();
            Draw(cx + p.X, level + p.Up, cz + p.Z, p.Yaw, p.Pitch, 40, false);
            Report(p.Name);
            // (And on the move: the leaf a little further every frame.)
            if (p.Name is "standing" or "half")
            {
                for (var k = 0; k < 40; k++)
                {
                    open = p.Open + k * 0.0002;
                    Draw(cx + p.X, level + p.Up, cz + p.Z, p.Yaw, p.Pitch, 1, false);
                }

                Report(p.Name + ", moving");
            }

            void Report(string name)
            {
                var times = OffScreen.Timed().GroupBy(t => t.Owner.ToString()).Select(g => (g.Key, Ms: g.Select(t => t.Milliseconds).Order().ElementAt(g.Count() / 2))).ToList();
                run.Note($"      GPU {size.X}x{size.Y}, {name}: all {times.Sum(t => t.Ms):0.00}; " + string.Join(", ", times.Where(t => t.Ms > 0.03f).Select(t => $"{t.Key} {t.Ms:0.00}")));
            }
        }

        // ("parts": what each kind of piece costs: each left out in turn, over and over, so nothing else that changes is taken for it.)
        if (only.Contains("parts"))
        {
            var track = Peek.Field<System.Collections.IDictionary>(renderer.MovingBridges, "_track");
            var parts = track.Values.Cast<IEnumerable<BridgeTrackPart>>().SelectMany(v => v).ToList();
            var runs = parts.ConvertAll(q => q.Runs);
            (string Name, Func<BridgeTrack.Run, bool> Keep)[] kinds = [("all", _ => true), ("no spikes", r => r.Kind != BridgeTrack.Kind.Spikes), ("no plates", r => r.Kind != BridgeTrack.Kind.Plate),
                ("ties only", r => r.Kind == BridgeTrack.Kind.Tie), ("rails only", _ => false)];
            foreach (var p in places)
            {
                open = p.Open;
                var took = kinds.Select(_ => new List<float>()).ToArray();
                for (var round = 0; round < 8; round++)
                    for (var k = 0; k < kinds.Length; k++)
                    {
                        for (var q = 0; q < parts.Count; q++)
                            Peek.Set(parts[q], "<Runs>k__BackingField", runs[q].Where(kinds[k].Keep).ToArray());
                        Draw(cx + p.X, level + p.Up, cz + p.Z, p.Yaw, p.Pitch, 4, false);
                        OffScreen.Timed();
                        Draw(cx + p.X, level + p.Up, cz + p.Z, p.Yaw, p.Pitch, 12, false);
                        took[k].AddRange(OffScreen.Timed().GroupBy(t => t.Owner.ToString()).SelectMany(g => g.Select((t, n) => (n, t.Milliseconds))).GroupBy(t => t.n).Select(g => g.Sum(t => t.Milliseconds)));
                    }

                run.Note($"      GPU {p.Name}: " + string.Join(", ", kinds.Select((k, n) => $"{k.Name} {took[n].Order().ElementAt(took[n].Count / 2):0.00}")));
            }
        }

        // ("against": against rw_bridge_before, a copy of the model with its old track, the two put in turn in the same place over and over.)
        if (only.Contains("against"))
        {
            var old = new RouteObject { Kind = ObjectKind.Structure, Model = "rw_bridge_before", X = placed.X, Y = placed.Y, Z = placed.Z, Heading = placed.Heading, Id = placed.Id, Tile = placed.Tile };
            var took = places.Select(_ => new[] { new List<float>(), new List<float>() }).ToArray();
            var owners = new Dictionary<(int, int, string), List<float>>();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (var round = 0; watch.Elapsed.TotalSeconds < 32; round++)
            {
                var which = round % 2;
                renderer.Buildings.Set([which == 0 ? placed : old], new HashSet<Tile> { Home });
                renderer.MovingBridges.Set([which == 0 ? placed : old], new HashSet<Tile> { Home });
                for (var k = 0; k < (round < 2 ? 200 : 30); k++, Thread.Sleep(2))
                    Draw(cx, level + 4.0, cz - 20.0, MathF.PI, -0.1f, 1, false);
                for (var k = 0; k < places.Length; k++)
                {
                    var p = places[k];
                    open = p.Open;
                    Draw(cx + p.X, level + p.Up, cz + p.Z, p.Yaw, p.Pitch, 5, false);
                    OffScreen.Timed();
                    Draw(cx + p.X, level + p.Up, cz + p.Z, p.Yaw, p.Pitch, 12, false);
                    var timed = OffScreen.Timed().ToList();
                    if (round >= 2)
                        foreach (var g in timed.GroupBy(t => t.Owner.ToString()))
                            (owners.TryGetValue((k, which, g.Key!), out var list) ? list : owners[(k, which, g.Key!)] = []).Add(g.Select(t => t.Milliseconds).Order().ElementAt(g.Count() / 2));
                    if (round >= 2)
                        took[k][which].Add(timed.GroupBy(t => t.Owner.ToString()).Sum(g => g.Select(t => t.Milliseconds).Order().ElementAt(g.Count() / 2)));
                }
            }

            run.Check(Peek.Field<System.Collections.IDictionary>(renderer.MovingBridges, "_models").Contains("rw_bridge_before") && owners.Where(o => o.Key.Item2 == 1 && o.Key.Item3 == "Signs and buildings").Any(o => o.Value.Max() > 0.05f), "the old one drawn too");
            for (var k = 0; k < places.Length; k++)
            {
                var pairs = took[k][0].Zip(took[k][1], (a, b) => a - b).Order().ToList();
                run.Note($"      GPU {places[k].Name}: new {took[k][0].Order().ElementAt(took[k][0].Count / 2):0.00}, old {took[k][1].Order().ElementAt(took[k][1].Count / 2):0.00}; apart {pairs[pairs.Count / 2]:0.00} (middle half {pairs[pairs.Count / 4]:0.00} to {pairs[pairs.Count * 3 / 4]:0.00}, {pairs.Count} pairs)");
                float Of(int which, string owner) => owners.TryGetValue((k, which, owner), out var list) ? list.Order().ElementAt(list.Count / 2) : 0f;
                run.Note("        " + string.Join(", ", owners.Keys.Where(o => o.Item1 == k).Select(o => o.Item3).Distinct().Where(o => Math.Abs(Of(0, o) - Of(1, o)) > 0.05f).Select(o => $"{o} {Of(0, o):0.00} / {Of(1, o):0.00}")));
            }
        }

        run.Check(laid.Count == 0 || renderer.Track.TilesDrawn > 0, "drawn");
        run.Write();
        Environment.Exit(run.Passed ? 0 : 1);
        return 0;
    }
}
