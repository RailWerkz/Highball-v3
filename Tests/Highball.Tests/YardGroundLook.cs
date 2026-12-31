using System.Collections.Concurrent;
using Brutal.Numerics;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// A yard's worked ground as the game draws it (yard_ground.glsl), with no window (OffScreen): the test patch (Tools/Buildings/yard_patch.py) laid on the
/// real route's land (only read), pictures of it from above and from beside it, and what it costs beside the same frame without it.
public static class YardGroundLook
{
    public const string Name = "yard-ground";
    private const string Patch = "yard_patch";
    private const double X = 1055218.44, Z = -436530.53;
    private const string From = "D:/Github/RailWerkz/SubstanceWork/Game/Buildings";

    /// Where from and what at, in the patch's metres (its map's), and up; the hour.
    private static readonly (string Name, double U, double V, double Up, double AtU, double AtV, double AtUp, float Hour)[] Views =
    [
        ("photo", 58, 112, 40, 43, 47, 1, 15f), ("above", 40, 135, 62, 47, 50, 0, 14f), ("far", 90, 230, 60, 48, 50, 3, 14f), ("eye", 74, 76, 2.5, 44, 42, 3.2, 15f), ("foot", 57, 66, 2.6, 47, 52, 1.6, 15f), ("ruts", 38, 82, 2.6, 66, 70, 0.7, 17f),
        ("edge", 52, 104, 4, 40, 90, 0, 15f), ("puddle", 80, 92, 2.8, 68, 82, 0.4, 16f),
    ];

    /// The same round the whole yard as the power plant has it ("plant"), in its plan's metres (power_plant.py's u and v), at its place on the route, the land
    /// levelled for it there.
    private static readonly (string Name, double U, double V, double Up, double AtU, double AtV, double AtUp, float Hour)[] Yard =
    [
        ("overhead", 25, -130, 330, 25, -215, 0, 14f), ("real", 70, -400, 75, 72, -210, 0, 14f), ("west", -75, -290, 38, 40, -190, 2, 15f), ("game", 175, -20, 45, 30, -190, 5, 15f), ("pile", -34, -300, 9, 14, -368, 6, 15f),
        ("stand", 26, -186, 1.9, 62, -178, 5, 15f), ("feet", 101, -222, 2.2, 80, -176, 4, 15f), ("ash", 22, -300, 9, -10, -326, 1, 16f), ("edge", -121, -170, 4, -80, -150, 0, 15f), ("south", 62, -12, 4, 45, -60, 1, 15f),
        ("walls", 131, -300, 3.5, 137, -250, 3, 15f), ("way", 52, -262, 2, 64, -330, 1, 17f), ("river", 92, -412, 7, 60, -372, 3, 9f), ("east", 166, -330, 5, 120, -330, 1, 15f),
        ("inside", 21.71, 7.24, 2.6, 4.17, -1.27, 2.6, 14f), ("drive", 19.16, 3.11, 2.1, 16.38, -0.79, 1.0, 14f), ("clamp", 3.59, -1.22, 1.8, 9.16, 4.49, 4.0, 14f), ("cab", 11.12, 0.44, 1.8, -2.79, 0.47, 5.3, 14f), ("catwalk", 14.77, 10.1, 2.6, 7.3, 6.03, 4.6, 14f),
        ("long", 45, -112, 5, 62, -116, 9, 15f), ("gaps", 58, -138, 21, 76, -145, 12, 15f), ("tower", 104, -194, 13, 86, -166, 10, 15f), ("white", 122, -170, 14, 139, -150, 8, 15f), ("boom", 46, -196, 8, 60, -180, 10, 15f), ("shed", 50, -36, 5, 38, -64, 3, 15f),
        ("yard", 75, -10, 95, 85, -150, 0, 14f), ("breaker", 185, -500, 70, 135, -385, 8, 9f), ("rollers", 14.87, 6.92, 1.7, 10.98, 7.37, 0.9, 14f), ("above-dump", 2.93, 3.58, 6.2, 15.35, -1.4, 1.5, 14f), ("pivot", 66, -70, 13, 60, -82, 11, 15f), ("night", 8.63, 5.57, 6.9, -3.22, 1.37, 5, 23f), ("merge", 66, -128, 20, 84, -153, 9, 15f), ("photo158", 17, -8, 78, 74, -118, 4, 14f), ("station", 262, -190, 4, 274, -176, 5, 15f), ("sets", 422, -118, 5, 440, -134, 2, 15f), ("set", 430, -120.5, 3.2, 437, -128.6, 2.4, 13f), ("propane", 432, -106, 3, 438.5, -115, 1.2, 15f), ("back", 451, -153, 4.5, 440, -138, 2, 10f), ("start", 104, -138, 9, 89, -157, 8, 15f), ("gantry", 62, -58, 7, 41, -72, 4, 15f), ("under", 72, -108, 1.8, 70, -132, 9, 15f),
    ];

    /// The same round the intermodal yard ("moterm"), in its plan's metres (intermodal_yard_shape.py's u and v, turned to its model's x and z).
    private static readonly (string Name, double U, double V, double Up, double AtU, double AtV, double AtUp, float Hour)[] Moterm =
    [
        Plan("overhead", 300, 39, 520, 300, 40, 14f), Plan("tracks", 520, -95, 95, 440, 25, 14f), Plan("garage", 8, 6, 62, -12, 25, 14f), Plan("gate", -190, -150, 95, -228, -92, 14f), Plan("lot", -250, -160, 100, -300, -50, 14f),
        Plan("lane", 300, 13, 1.8, 250, 9, 16f), Plan("feet", 250, 18, 1.7, 246, 14, 15f), Plan("grease", 12, 12, 2.2, -14, 24, 15f), Plan("paint", -252, -86, 5, -222, -72, 15f), Plan("slabs", -290, -115, 2, -262, -98, 16f),
        Plan("rails", 330, 8, 1.8, 300, 1, 15f), Plan("edge", 120, -50, 5, 90, -34, 15f), Plan("verge", -290, -98, 6, -262, -78, 15f), Plan("crane", 300, 78, 3, 250, 92, 15f), Plan("dusk", 60, 14, 2.2, 0, 22, 20.2f), Plan("seam", -52, -20, 6, -72, -16, 15f),
    ];

    private static (string, double, double, double, double, double, double, float) Plan(string name, double u, double v, double up, double atU, double atV, float hour) =>
        (name, v - 40.0, 357.5 - u, up, atV - 40.0, 357.5 - atU, 0.0, hour);

    /// The same round the lumber yard ("lumber"), in its model's metres (x and z).
    private static readonly (string Name, double U, double V, double Up, double AtU, double AtV, double AtUp, float Hour)[] Lumber =
    [
        ("overhead", -60, 21, 260, -60, 20, 0, 14f), ("west", -215, 150, 45, -190, 60, 0, 14f), ("line", -196, 82, 18, -187, 62, 0, 14f), ("slabs", -212, 72, 1.8, -202, 40, 0, 16f), ("rust", -224, 30, 6, -216, 3, 0, 15f), ("yard", -175, 100, 22, -70, 50, 0, 15f),
        ("lane", -130, 57, 1.8, -190, 58, 0, 16f), ("track", -75, 114, 2, -115, 105, 0, 15f), ("house", -140, 118, 7, -165, 108, 1, 15f), ("docks", 0, -80, 6, 40, -40, 0, 11f), ("pads", 5, 72, 7, 32, 34, 0, 14f), ("ramp", -110, -50, 5, -60, -32, 0, 13f), ("edge", 107, 122, 4, 90, 105, 0, 15f),
    ];

    /// The same round the auto ramp ("ramp"), in its plan's metres (auto_ramp_shape.py's u and v, turned to its model's x and z).
    private static readonly (string Name, double U, double V, double Up, double AtU, double AtV, double AtUp, float Hour)[] Ramp =
    [
        On("overhead", 350, 241, 420, 351, 240, 0, 14f), On("yard", 235, 80, 60, 340, 160, 0, 14f), On("lot", 330, 420, 70, 330, 280, 0, 14f), On("office", 292, 224, 7, 274, 248, 1.5, 11f), On("west", 246, 272, 7, 272, 252, 1.5, 16f), On("fuel", 304, 266, 6, 288, 250, 1, 15f),
        On("ramps", 256, 134, 5, 284, 145, 1.5, 11f), On("middle", 362, 128, 5, 388, 142, 1.5, 15f), On("boxes", 372, 118, 4, 356, 110, 0, 15f), On("rails", 420, 116, 1.8, 380, 110, 0, 15f), On("stalls", 300, 330, 1.8, 314, 318, 0, 16f), On("gravel", 398, 152, 3, 430, 141, 0, 15f),
        On("stops", 530, 96, 3.5, 505, 122, .5, 10f), On("fence", 360, 174, 2, 385, 182, 1, 15f), On("edge", 240, 92, 3, 256, 110, 0, 15f), On("south", 425, 300, 5, 460, 290, 0, 15f), On("shop", 282, 226, 2.2, 285, 246, 2, 9f), On("night", 246, 130, 9, 330, 160, 0, 23f),
        On("coolers", 272.6, 260.2, 1.9, 275.3, 255.1, 1.0, 16f), On("cooler", 278.6, 257.4, 1.7, 276.9, 255.4, 0.85, 16f),
    ];

    private static (string, double, double, double, double, double, double, float) On(string name, double u, double v, double up, double atU, double atV, double atUp, float hour) =>
        (name, v - 200.0, 420.0 - u, up, atV - 200.0, 420.0 - atU, atUp, hour);

    /// The same round the Pontiac station ("station"), in its plan's feet (station_shape.py's u and v, up from its track's foot), with its own track laid.
    private static readonly (string Name, double U, double V, double Up, double AtU, double AtV, double AtUp, float Hour)[] Station =
    [
        By("overhead", 0, 160, 170, 0, -10, 0, 14f), By("road", 150, 60, 14, 55, -10, 8, 15f), By("front", 62, 45, 6.5, 60, -20, 8, 15f), By("glass", 30, 8, 6.2, 45, -25, 5, 15f), By("inside", 8, -46, 6.4, 48, -14, 4, 14f), By("through", 20, 6, 6, 24, -30, 4, 15f), By("out", 26, -20, 6, 26, 40, 5, 15f),
        By("platform", 100, -58, 6.8, 0, -66, 3, 10f), By("track", 90, -78, 5, 40, -68, 1, 10f), By("rails", 60, -71.6, 5.5, 0, -71.6, 0, 10f), By("switch", 10, -76, 9, 110, -75, 0, 10f), By("second", 295, -80, 14, 120, -73, 0, 10f), By("over", 150, -125, 130, 145, -70, 0, 14f), By("night", 62, 40, 6.5, 55, -20, 7, 22.5f), By("cover", -85, 48, 6, -150, 8, 8, 15f), By("sign", 84, 66, 5, 58, 65.6, 4, 9f), By("photo", 74.6, 60, 7.3, -60, 0, 3.2, 10f), By("coverNight", -70, 55, 8, -150, 8, 7, 22.5f), By("platformNight", 105, -58, 6.8, 0, -56, 4, 22.5f), By("roadNight", -20, 62, 9, 60, -10, 6, 22.5f), By("insideNight", 6, -8, 5.5, 30, -44, 7, 22.5f), By("lamp", 27, 50, 7, 21, 43.5, 15, 15f), By("lampNight", 38, 62, 7, 21, 43.5, 11, 22.5f), By("heads", -66, 22, 8, -80, 4, 24, 15f), By("headsNight", -40, 45, 9, -80, 4, 14, 22.5f),
    ];

    private static (string, double, double, double, double, double, double, float) By(string name, double u, double v, double up, double atU, double atV, double atUp, float hour) =>
        (name, (v + 30.0) * 0.3048, u * 0.3048, up * 0.3048, (atV + 30.0) * 0.3048, atU * 0.3048, atUp * 0.3048, hour);

    public static int Check(string[] only)
    {
        var (timing, moterm, lumber, ramp) = (only.Contains("cost"), only.Contains("moterm"), only.Contains("lumber"), only.Contains("ramp"));
        var station = only.Contains("station") && !only.Contains("plant");
        var whole = moterm || lumber || ramp || station || only.Contains("plant");
        only = [.. only.Where(o => o is not ("cost" or "plant" or "moterm" or "lumber" or "ramp") && !(station && o == "station"))];
        var (model, heading, midU, midV) = moterm ? ("rw_intermodal_yard", 192.56, 0.0, 0.0) : lumber ? ("rw_lumberyard", 192.56, 0.0, 0.0) : ramp ? ("rw_auto_ramp", 192.56, 0.0, 0.0) : station ? ("rw_station_pontiac", 192.56, 0.0, 0.0) : whole ? ("rw_power_plant", 192.56, 150.0, -80.0) : (Patch, 180.0, 50.0, 50.0);
        var size = timing ? new int2(3440, 1440) : new int2(1720, 900);
        var run = new Run(Name + (moterm ? "-moterm" : lumber ? "-lumber" : ramp ? "-ramp" : station ? "-station" : whole ? "-plant" : "") + (timing ? "-cost" : "") + (only.Length > 0 ? "-" + only[0] : ""));
        RailWerkz.Core.IO.ContentPath.AppName = "Highball";
        var s = Settings.Current;
        (s.GrassDensity, s.TreeDensity, s.AntiAliasing, s.Upscaling, s.FrameGenerator, s.FieldOfView, s.ViewDistance) = (-1, -1, 0, 0, 0, 55f, 40233.6f);
        (s.SkyYear, s.SkyMonth, s.SkyDay, s.WeatherMode, s.Temperature, s.Humidity, s.Precipitation, s.SnowCover, s.Fog, s.Clouds) = (2028, 6, 20, "Fixed", 15f, 0.5f, "None", 0f, 0f, "Clear");
        (s.SkyHour, s.WindSpeed) = (14f, 3f);
        OffScreen.Start(size);
        var source = TerrainSource.Open(TileFiles.Known()).Result;
        var terrain = new Terrain(source) { ViewLimit = 12000.0, DetailFactor = Quality.TerrainDetail };
        var renderer = new WorldRenderer();
        renderer.Sky.SetViewLimit(40000f);
        var (lat, lon) = Tiles.Inverse(X, -Z);
        LocalTime.UseRoute(lat, lon);
        var lighting = new Lighting(renderer, lat, lon, Tiles.Convergence(lon));
        var camera = new Camera();
        var (px, pz) = source.FromRoute((X, Z));
        // (The nearest of these places that's level and dry.)
        var tried = 9;
        (px, pz) = source.FromRoute((X + Math.Cos(tried * 2.4) * tried * 260.0, Z + Math.Sin(tried * 2.4) * tried * 260.0));
        var views = moterm ? Moterm : lumber ? Lumber : ramp ? Ramp : station ? Station : whole ? Yard : Views;
        var level = double.NaN;
        var models = (ConcurrentDictionary<string, Lazy<List<(ModelFile.Shape Shape, ModelFile.Look Look)>?>>)Peek.Field<object>(renderer.Buildings, "_models");
        var placed = new RouteObject { Id = 900001, Kind = ObjectKind.Structure, Model = model, X = X, Z = Z, Heading = heading, Tile = Tiles.Under((X, Z)) };
        var tiles = new HashSet<Tile> { placed.Tile };

        // (Heading 180: its model's x and z are the world's, less its middle.)
        void Look((string Name, double U, double V, double Up, double AtU, double AtV, double AtUp, float Hour) v)
        {
            s.SkyHour = v.Hour;
            var way = TrackNetwork.WayOf(heading);
            (double X, double Z) Of(double u, double w) => (px + way.Z * (u - midU) + way.X * (w - midV), pz - way.X * (u - midU) + way.Z * (w - midV));
            var ((x, z), (tx, tz)) = (Of(v.U, v.V), Of(v.AtU, v.AtV));
            var (at, to) = ((double.IsNaN(level) ? 0.0 : Ground(x, z)) + v.Up, (double.IsNaN(level) ? 0.0 : Ground(tx, tz)) + v.AtUp);
            (camera.X, camera.Y, camera.Z) = (x, at, z);
            (camera.Yaw, camera.Pitch) = ((float)Math.Atan2(tx - x, -(tz - z)), (float)Math.Atan2(to - at, Math.Sqrt((tx - x) * (tx - x) + (tz - z) * (tz - z))));
        }

        double Ground(double x, double z) => source.TryHeightAt(x, z, out var h) ? h : level;

        byte[]? Frames(int frames, bool picture)
        {
            byte[]? made = null;
            for (var k = 0; k < frames; k++)
            {
                lighting.Apply();
                var f = camera.Forward;
                terrain.Facing = (f.X, f.Z);
                terrain.Update(camera.X, camera.Y, camera.Z);
                renderer.Buildings.TakeIn();
                renderer.Objects.TakeIn();
                made = OffScreen.Frame(renderer, camera, terrain, size, picture && k == frames - 1);
            }

            return made;
        }

        // (The land levelled for its surfaces as the editor does it, here in memory only: never saved.)
        void Level((double X, double Z) way, float h)
        {
            var pieces = new List<Trackbed.Piece>();
            if (station)
            {
                var network = SteelCenterTrack.Fresh(run, "route");
                network.Begin();
                var own = network.TrackOf(network.PlaceBuilding(placed, renderer.Buildings.TracksOf(model))).ToList();
                network.End();
                pieces = [.. own.Select(p => new Trackbed.Piece(p.Part, network.ProfileOf(p), Cant: TrackCant.Along(p), RailsOnly: !p.Bedded, Ends: (network.EndsAt(p.From), network.EndsAt(p.To))))];
                var points = network.TurnoutEnds(network.Junctions.Values.Single()).Single();
                List<Trackbed.Piece> Of(IEnumerable<TrackSegment> its) => [.. its.Select(p => pieces[own.IndexOf(p)])];
                // (The switch's in its points' tile.)
                foreach (var tile in own.Select(p => p.Tile).Distinct())
                    renderer.Track.Set(tile, TrackMesh.Build(tile, Of(own.Where(p => p.Tile == tile && !points.Normal.Contains(p) && !points.Reverse.Contains(p))),
                        tile == Tiles.Under((points.Points.X, points.Points.Z)) ? [new TurnoutPlan(11, 1, Hand.Right, false, Of(points.Normal), Of(points.Reverse))] : [], [], 0.5f));
            }

            var beds = renderer.Buildings.SurfacesOf(model).Select((q, k) => RoadMeshes.BedOf(new RoadArea
            {
                Id = k + 1, Tile = placed.Tile, Look = new AreaLook([.. q.Corners.Select(c => (placed.X + way.Z * c.X + way.X * c.Z, h + c.Y, placed.Z - way.X * c.X + way.Z * c.Z))], q.Surface, []),
            })).ToList();
            for (var j = -1; j <= 1; j++)
                for (var i = -1; i <= 1; i++)
                {
                    var tile = new Tile(placed.Tile.I + i, placed.Tile.J + j);
                    if (!Directory.Exists(TileFiles.FolderOf(tile)))
                        continue;
                    var local = new Tile(tile.I - source.Origin.I, tile.J - source.Origin.J);
                    TerrainSource.Edits.Open(tile).Trackbed = Trackbed.Build(tile, pieces, [], beds);
                    source.EditsOf(local);
                    source.HeightsEdited(local.I * source.Quads - 1, -(local.J + 1) * source.Quads - 1, (local.I + 1) * source.Quads + 1, -local.J * source.Quads + 1);
                }

            source.GroundEdited();
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var calm = 0;
        while (clock.Elapsed.TotalSeconds < 60 && (calm < 60 || whole && clock.Elapsed.TotalSeconds < 14))
        {
            Look(views[1]);
            Frames(1, false);
            if (double.IsNaN(level) && terrain.Settled && source.TryHeightAt(px, pz, out var h))
            {
                var land = Enumerable.Range(0, 169).Select(k => (X: px + (k % 13 - 6) * 12.0, Z: pz + (k / 13 - 6) * 12.0)).ToList();
                var heights = land.Select(p => source.TryHeightAt(p.X, p.Z, out var y) ? y : 0f).ToList();
                if (!whole && tried < 24 && (land.Any(p => source.WaterAt(p.X, p.Z)) || heights.Max() - heights.Min() > 1.5f))
                {
                    tried++;
                    (px, pz) = source.FromRoute((X + Math.Cos(tried * 2.4) * tried * 260.0, Z + Math.Sin(tried * 2.4) * tried * 260.0));
                    continue;
                }

                var (rx, rz) = (X + Math.Cos(tried * 2.4) * tried * 260.0, Z + Math.Sin(tried * 2.4) * tried * 260.0);
                placed = placed with { X = rx, Z = rz, Tile = Tiles.Under((rx, rz)) };
                tiles = [placed.Tile];
                level = h;
                // (Draped over the land there, as it's not graded for it.)
                var way = TrackNetwork.WayOf(heading);
                var looks = ModelFile.ReadLooks((station ? PlacedFiles.Find(model)! : Path.Combine(From, model + ".glb"))).Select(l => (
                    l.Shape with { Positions = [.. l.Shape.Positions.Select(p => whole ? p : new float3(p.X, (float)(p.Y + 0.06 + Ground(px + way.Z * p.X + way.X * p.Z, pz - way.X * p.X + way.Z * p.Z) - h), p.Z))] },
                    l.Look with { Name = whole ? l.Look.Name.Replace("410|", "410|" + From + "/power_tex/").Replace("|intermodal_ground", "|" + From + "/yard_tex/intermodal_ground").Replace("|lumber_yard_ground", "|" + From + "/yard_tex/lumber_yard_ground").Replace("|auto_ramp_ground", "|" + From + "/yard_tex/auto_ramp_ground").Replace("|yard_paint", "|" + From + "/yard_tex/yard_paint") : l.Look.Name.Replace("|", "|" + From + "/") })).ToList();
                models[model] = new Lazy<List<(ModelFile.Shape Shape, ModelFile.Look Look)>?>(() => looks);
                // (Its lamps, which the game reads with a model.)
                Peek.Field<System.Collections.IDictionary>(renderer.Buildings, "_lamps")[model] = renderer.Buildings.GetType().GetMethod("ReadLamps", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.Invoke(null, [(station ? PlacedFiles.Find(model)! : Path.Combine(From, model + ".glb"))]);
                if (whole)
                    Peek.Field<System.Collections.IDictionary>(renderer.Buildings, "_rooms")[model] = IndoorRooms.Read(PlacedFiles.Find(model)!);
                placed = placed with { Y = h };
                if (whole)
                    Level(way, h);
                renderer.Buildings.Set([placed], tiles);
                run.Note($"      {looks.Sum(l => l.Item1.Indices.Length) / 3} triangles, at {h:0.0} m, place {tried}, {heights.Max() - heights.Min():0.0} m of fall");
            }

            calm = !double.IsNaN(level) && terrain.Settled && renderer.PaintPacking == 0 && Peek.Field<object?>(Peek.Field<object>(renderer, "_materials"), "_baking") is null ? calm + 1 : 0;
            Thread.Sleep(2);
        }

        run.Check(calm >= 60, $"settled in {clock.Elapsed.TotalSeconds:0} s");
        foreach (var v in views)
        {
            if (only.Length > 0 && !only.Contains(v.Name))
                continue;
            Look(v);
            if (!timing)
            {
                Frames(whole ? 40 : 1, false);
                var seen = Frames(25, true)!;
                File.WriteAllBytes(Path.Combine(run.Folder, $"{v.Name}.png"), WorldPicture.Png((OffScreen.PictureSize, false, seen)));
                continue;
            }

            var with = Cost();
            renderer.Buildings.Set([], tiles);
            var without = Cost();
            renderer.Buildings.Set([placed], tiles);
            Frames(60, false);
            run.Note($"      {v.Name} at {size.X}x{size.Y}: whole frame GPU {with:0.00} ms with it, {without:0.00} without");
        }

        float Cost()
        {
            Frames(60, false);
            OffScreen.Timed();
            Frames(120, false);
            var all = OffScreen.Timed();
            run.Note("        " + string.Join(", ", all.GroupBy(t => t.Owner).Select(g => (g.Key, Ms: g.Select(t => t.Milliseconds).Order().ElementAt(g.Count() / 2))).OrderByDescending(g => g.Ms).Take(5).Select(g => $"{g.Key} {g.Ms:0.00}")));
            return all.GroupBy(t => t.Owner).Sum(g => g.Select(t => t.Milliseconds).Order().ElementAt(g.Count() / 2));
        }

        run.Write();
        Environment.Exit(run.Passed ? 0 : 1);
        return 0;
    }
}
