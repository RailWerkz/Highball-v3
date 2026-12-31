using System.Reflection;
using Brutal.Numerics;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// Track as the game draws it, with no window (OffScreen): two straights side by side and an end, laid over a flat tile of the real route
/// (only read), pictured close by and standing, under a high sun and a low one; and what the GPU took for it at a wide screen's size.
public static class TrackLook
{
    public const string Name = "track-look";
    private const double DiamondsAt = -45.0;
    private static readonly Tile Home = new(500, 216);

    /// "small": at half a wide screen's size each way. A view's name: only the ones named, untimed ("timed": timed too).
    public static int Check(string[] only)
    {
        var small = only.Contains("small");
        var size = small ? new int2(1720, 720) : new int2(3440, 1440);
        var run = new Run(Name + (small ? "-small" : ""));
        RailWerkz.Core.IO.ContentPath.AppName = "Highball";
        var s = Settings.Current;
        (s.GrassDensity, s.TreeDensity, s.TreeDistance, s.AntiAliasing, s.Upscaling, s.FrameGenerator, s.FieldOfView, s.ViewDistance) = (-1, -1, 0, 0, 0, 0, 45f, 8000f);
        (s.ShadowDistance, s.Quality, s.AmbientOcclusion, s.AutoExposure, s.Exposure, s.Bloom, s.GodRays, s.LensFlare, s.Clouds, s.Skybox) = (3000f, 0, 0, false, 1.25f, false, false, false, "Clear", "Procedural");
        (s.SkyYear, s.WeatherMode, s.Temperature, s.Humidity, s.WindSpeed, s.WindDirection, s.Precipitation, s.SnowCover, s.Fog, s.Tonemapper) = (2028, "Fixed", 15f, 0.3f, 4f, 180f, "None", 0f, 0f, "Hable");
        // ("best": at the best quality, the shadow maps' size with it.)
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

        TrackNetwork? grounds = null;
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
                renderer.Switches.TakeIn();
                renderer.WorkSigns.TakeIn();
                renderer.Buildings.TakeIn();
                if (grounds is { } laidOn)
                    renderer.Buildings.Loose.Update(source, laidOn, rx, rz);
                made = OffScreen.Frame(renderer, camera, terrain, size, picture && k == frames - 1);
            }

            return made;
        }

        (s.SkyMonth, s.SkyDay, s.SkyHour) = (6, 20, 14f);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var calm = 0; calm < 30 && clock.Elapsed.TotalSeconds < 40; Thread.Sleep(2))
        {
            Draw(cx, source.HeightAt(cx, cz) + 10.0, cz, 0f, -0.3f, 1, false);
            calm = terrain.Settled && Peek.Field<GroundTextures>(renderer, "_ground").Binding is not null && Peek.Field<MaterialTextures>(renderer, "_materials").Ready ? calm + 1 : 0;
        }

        // (Level, clear of the ground all along it; "grounded": right down on it at the turnout's stand, as track is once its ground's shaped.)
        var level = Enumerable.Range(-110, 221).Max(k => Enumerable.Range(-30, 40).Max(j => source.HeightAt(cx + k, cz + j * 2))) + 0.05;
        if (only.Contains("grounded"))
            level = Enumerable.Range(-3, 7).Average(k => source.HeightAt(cx - 29.5 + k, cz - 11.7)) + 0.03;
        var folder = Path.Combine(run.Folder, "route");
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(Path.Combine(folder, "All"));
        File.WriteAllText(Path.Combine(folder, "Regions.xml"), "<Regions><Region Name=\"All\" Folder=\"All\" /></Regions>");
        File.WriteAllText(Path.Combine(folder, "All", "Region.xml"), "<Region><Outline><Ring>-9e6,-9e6 9e6,-9e6 9e6,9e6 -9e6,9e6 -9e6,-9e6</Ring></Outline></Region>");
        var network = new TrackNetwork(folder, Regions.Load(folder));
        grounds = network;
        var matted = new List<Trackbed.Piece>();
        network.Begin();
        var laid = network.LayChain((_, _) => level, [TrackPart.Straight((rx - 60.0, rz), (rx + 60.0, rz))], null, null, "Industry")
            .Concat(network.LayChain((_, _) => level, [TrackPart.Straight((rx - 60.0, rz + 4.3), (rx + 6.0, rz + 4.3))], null, null, "Industry")).ToList();
        // (And one of concrete ties on the other side, wood ones past its end.)
        var cast = network.LayChain((_, _) => level, [TrackPart.Straight((rx - 60.0, rz + 13.0), (rx + 20.0, rz + 13.0)), TrackPart.Straight((rx + 20.0, rz + 13.0), (rx + 60.0, rz + 13.0))], null, null, "Main");
        // (And a turnout off to one side, for its timbers: No. 10, to the right.)
        var leg = JunctionGeometry.TurnoutLegOn((rx - 30.0, rz - 14.0), (1.0, 0.0), 10, Hand.Right, 4.3, 0.0);
        var straight = network.LayChain((_, _) => level, [TrackPart.Straight((rx - 30.0, rz - 14.0), (rx + 30.0, rz - 14.0))], null, null, "Industry");
        var reverse = network.LayChain((_, _) => level, leg!, straight[0].From, null, "Industry");
        var before = network.LayChain((_, _) => level, [TrackPart.Straight((rx - 50.0, rz - 14.0), (rx - 30.0, rz - 14.0))], null, null, "Industry");
        // (And diamonds further off, west to east: square, at 45 degrees, shallow (18), and two tracks over one.)
        var groups = new List<List<List<TrackSegment>>>();
        List<TrackSegment> Across(double x, double degrees, double half) => network.LayChain((_, _) => level, [TrackPart.Straight(
            (x - half * Math.Cos(degrees * Math.PI / 180.0), rz + DiamondsAt - half * Math.Sin(degrees * Math.PI / 180.0)),
            (x + half * Math.Cos(degrees * Math.PI / 180.0), rz + DiamondsAt + half * Math.Sin(degrees * Math.PI / 180.0)))], null, null, "Industry");
        foreach (var (x, degrees) in new[] { (-90.0, 90.0), (-45.0, 45.0), (10.0, 18.0) })
            groups.Add([Across(rx + x, 0.0, 20.0), Across(rx + x, degrees, 20.0)]);
        groups.Add([Across(rx + 70.0, 0.0, 20.0), Across(rx + 67.85, 70.0, 20.0), Across(rx + 72.4, 70.0, 20.0)]);
        // ("yard": twelve long tracks side by side, beyond the rest.)
        var yard = new List<TrackSegment>();
        for (var k = 0; k < 12 && only.Contains("yard"); k++)
            yard.AddRange(network.LayChain((_, _) => level, [TrackPart.Straight((rx - 60.0, rz + 30.0 + k * 4.6), (rx + 440.0, rz + 30.0 + k * 4.6))], null, null, "Yard"));
        // (And three with oil mats ("bare": without them, to time): between the rails with none on, full width with a little, and full width soaked.)
        List<TrackSegment> Mat(double z, OilMat mat, Grime? oil, bool concrete = false)
        {
            var track = network.LayChain((_, _) => level, [TrackPart.Straight((rx - 60.0, rz + z), (rx + 20.0, rz + z))], null, null, "Yard");
            matted.AddRange(track.Select(p => new Trackbed.Piece(p.Part, network.ProfileOf(p), Cant: TrackCant.Along(p), Look: new TrackMaterials(Oil: oil, Mat: only.Contains("bare") ? null : mat), Ends: (true, true), Concrete: concrete)));
            return track;
        }

        Mat(-80.0, OilMat.Between, null);
        Mat(-85.0, OilMat.Full, Grime.Light);
        Mat(-90.0, OilMat.Full, Grime.Heavy);
        Mat(-95.0, OilMat.Full, Grime.Light, true);
        Mat(-100.0, OilMat.Between, Grime.Heavy, true);
        network.End();
        Trackbed.Piece PieceOf(TrackSegment p) => new(p.Part, network.ProfileOf(p), Cant: default);
        // (Its ties for the high stand where that's all that's looked at; else the low one's, the track's last before the points among them.)
        var tall = only.Length > 0 && only.All(o => o.Contains("high"));
        var plan = new TurnoutPlan(10, 1, Hand.Right, false, [.. straight.Select(PieceOf)], [.. reverse.Select(PieceOf)]) { High = tall, TieBefore = !tall };
        // (Each group's plan, and its tracks as the game lays them: what the group lays of its own left out.)
        var (diamonds, crossed) = (new List<DiamondPlan>(), new List<Trackbed.Piece>());
        foreach (var group in groups)
        {
            var tracks = group.ConvertAll(t => t.ConvertAll(PieceOf));
            var crossings = new List<(int, int, double, double)>();
            for (var b = 1; b < tracks.Count; b++)
            {
                var (p, q, d, e) = (tracks[0][0].Part.At(0.0), tracks[b][0].Part.At(0.0), tracks[0][0].Part.DirectionAt(0.0), tracks[b][0].Part.DirectionAt(0.0));
                var turn = d.X * e.Z - d.Z * e.X;
                crossings.Add((0, b, ((q.X - p.X) * e.Z - (q.Z - p.Z) * e.X) / turn, ((q.X - p.X) * d.Z - (q.Z - p.Z) * d.X) / turn));
            }

            diamonds.Add(new DiamondPlan(tracks, crossings));
            var layout = DiamondMesh.Layout(diamonds[^1]);
            for (var t = 0; t < tracks.Count; t++)
            {
                var length = tracks[t][0].Part.Length;
                Trackbed.Clip Clip(double from, double to, float rail) => new(Math.Clamp(from / length, 0.0, 1.0), Math.Clamp(to / length, 0.0, 1.0), rail);
                crossed.Add(tracks[t][0] with { Clips = [.. layout.Rails.Where(r => r.Track == t).SelectMany(r => new[] { Clip(r.From, r.To, 1f), Clip(r.From, r.To, -1f) }),
                    .. layout.Ties.Where(r => r.Track == t).Select(r => Clip(r.From, r.To, 0f))] });
            }
        }

        renderer.Track.Set(Home, TrackMesh.Build(Home, [.. laid.Select(p => new Trackbed.Piece(p.Part, network.ProfileOf(p), Cant: TrackCant.Along(p),
            Ends: (network.EndsAt(p.From), network.EndsAt(p.To)), Jointed: true)), .. cast.Select(p => new Trackbed.Piece(p.Part, network.ProfileOf(p), Cant: TrackCant.Along(p), Concrete: p.Part.At(0.5).X < rx + 20.0)),
            // (The turnout's routes' own outer rails, and the track up to it.)
            .. straight.Select(p => PieceOf(p) with { RailsOnly = true, Clips = [new(0.0, 1.0, 1f)] }), .. reverse.Select(p => PieceOf(p) with { RailsOnly = true, Clips = [new(0.0, 1.0, -1f)] }), .. before.Select(p => PieceOf(p) with { Clips = tall || p != before[^1] ? null : [new(1.0 - 0.4953 / p.Part.Length, 1.0)], Look = new TrackMaterials(Oil: Grime.Light, Mat: only.Contains("mat-turnout") ? OilMat.Full : null) }), .. crossed, .. matted, .. yard.Select(PieceOf)], [plan], diamonds, 0.5f));

        foreach (var piece in cast.Where(p => p.Part.At(0.5).X < rx + 20.0))
            piece.Ties = TieKind.Concrete;
        // (Men at work signs: one up, facing the views, one lying on its back and one on its front beside it; and one up on the concrete ties.)
        network.Begin();
        RouteObject SignAt(TrackSegment track, double x, bool forward) => network.PlaceObject(network.PlanWorkSign(track, track.Part.NearestShare((rx + x, track.Part.At(0.0).Z)), forward).Sign!);
        SignAt(laid[0], 4.0, false);
        var (onBack, onFront) = (SignAt(laid[^1], -6.0, false).Id, SignAt(laid[^1], -2.0, false).Id);
        SignAt(cast[0], 4.0, false);
        network.End();
        renderer.WorkSigns.StandsOf = id => id == onBack ? Sim.SignStands.Back : id == onFront ? Sim.SignStands.Front : Sim.SignStands.Up;
        var signed = network.WorkSigns.Values.Select(o => o.Tile).ToHashSet();
        renderer.WorkSigns.Set(network.WorkSignPlacements(signed), signed);
        renderer.WorkSigns.Turn(0f, _ => false);
        // (Loose parts lying about, each on what's under it.)
        RouteObject Loose(int id, string model, string options, double x, double z, double heading) =>
            new() { Id = id, Kind = ObjectKind.Structure, Model = model, Options = options, X = rx + x, Y = level, Z = rz + z, Heading = heading, Tile = Tiles.Under((rx + x, rz + z)) };
        List<RouteObject> loose = [Loose(910001, "rw_prop_track_scatter", "", -48.0, 0.6, 0.0), Loose(910002, "rw_prop_track_scatter", "Parts:Spikes", -40.0, 2.2, 10.0),
            Loose(910003, "rw_prop_track_scatter", "Parts:JointBars", -32.0, -2.6, 0.0), Loose(910004, "rw_prop_track_heap", "", -24.0, -2.9, 40.0), Loose(910005, "rw_prop_track_heap", "Parts:Spikes", -21.0, -2.4, 0.0),
            Loose(910006, "rw_prop_track_heap", "Parts:Anchors", -18.0, -2.4, 0.0), Loose(910007, "rw_prop_track_heap", "Parts:Plates", -14.5, -2.6, 0.0), Loose(910008, "rw_prop_track_heap", "Parts:JointBars", -10.5, -2.7, 80.0),
            Loose(910009, "rw_prop_track_scatter", "Parts:Wood", -40.0, -3.2, 0.0), Loose(910010, "rw_prop_track_scatter", "Parts:Plates Amount:Few", -5.0, -2.4, 0.0), Loose(910011, "rw_prop_track_scatter", "Parts:Anchors", 1.0, -2.0, 180.0),
            .. new[] { ("rw_prop_track_scatter", "", -45.0, -50.0), ("rw_prop_track_heap", "Parts:Spikes", -42.0, -53.0), ("rw_prop_track_heap", "", -40.0, -50.0), ("rw_prop_track_scatter", "Parts:Wood", -36.0, -51.0) }
                .Select((q, k) => Loose(910020 + k, q.Item1, q.Item2, q.Item3, q.Item4, 0.0) with { Y = source.HeightAt(cx + q.Item3, cz + q.Item4) }),
            // (Rails: across the track, along its ballast, between its rails, and on the grass.)
            Loose(910030, "rw_prop_rail", "Length:13", 28.0, 0.3, 60.0), Loose(910031, "rw_prop_rail", "Lying:OnSide", 34.0, -2.2, 0.0), Loose(910032, "rw_prop_rail", "Length:3", 25.0, 0.0, 15.0),
            Loose(910033, "rw_prop_rail", "", 34.0, 0.3, 0.0),
            .. new[] { ("", -25.0, -50.0, 5.0), ("Lying:OnSide", -25.0, -51.0, -3.0), ("Length:13 Lying:OnSide", -27.0, -52.3, 20.0), ("Length:3", -29.0, -52.6, 60.0), ("Length:3 Lying:OnSide", -29.4, -51.6, 110.0) }
                .Select((q, k) => Loose(910040 + k, "rw_prop_rail", q.Item1, q.Item2, q.Item3, q.Item4) with { Y = source.HeightAt(cx + q.Item2, cz + q.Item3) })];
        var strewn = loose.Select(o => o.Tile).ToHashSet();
        renderer.Buildings.Set(loose, strewn);

        // (Its points, set straight; one whose name says so set reverse.)
        void Throw(int to, bool machine = false, bool high = false)
        {
            renderer.Switches.Set([], _ => 0);
            renderer.Switches.Set([new SwitchPlan(1, 0, plan with { Controlled = machine, High = high })], _ => to);
            renderer.Switches.Update(0f, _ => to);
        }

        Throw(0, true);
        for (var k = 0; k < 40; k++, Thread.Sleep(25))
            Draw(cx - 30.0, level + 2.0, cz - 13.0, 0f, -0.3f, 1, false);
        Throw(0, false, true);
        for (var k = 0; k < 40; k++, Thread.Sleep(25))
            Draw(cx - 30.0, level + 2.0, cz - 13.0, 0f, -0.3f, 1, false);
        Throw(0);
        // (Its stand's texture's read in the background: a moment for it.)
        for (var k = 0; k < 40; k++, Thread.Sleep(25))
            Draw(cx - 30.0, level + 2.0, cz - 13.0, 0f, -0.3f, 1, false);
        const float East = MathF.PI / 2f;
        (string Name, double X, double Up, double Z, float Yaw, float Pitch)[] places =
        [
            ("standing", 0.0, 2.2, -2.6, East + 0.18f, -0.22f),
            ("down", 0.0, 2.2, -1.9, East + 0.9f, -0.85f),
            ("beside", 0.0, 0.85, -2.1, East + 0.45f, -0.25f),
            ("sign", 0.0, 1.9, -0.9, East + 0.2f, -0.16f),
            ("sign-near", 2.9, 1.5, -0.25, East + 0.2f, -0.1f),
            ("sign-behind", 5.5, 1.7, -0.9, East + MathF.PI - 0.5f, -0.2f),
            ("sign-foot", 3.3, 0.85, -0.35, East + 0.45f, -0.45f),
            ("sign-down", -8.0, 1.7, 3.3, East + 0.4f, -0.45f),
            ("sign-down-near", -4.9, 0.9, 3.75, East + 0.65f, -0.4f),
            ("sign-cast", 2.6, 1.0, 12.2, East + 0.55f, -0.25f),
            ("end", 1.0, 2.0, 7.4, East - 0.75f, -0.35f),
            ("plate", 0.0, 1.0, -1.45, East + 0.75f, -0.62f),
            ("inside", 0.0, 1.0, 0.0, East + 0.7f, -0.6f),
            ("joint", -1.2, 1.15, -1.75, East + 0.9f, -0.5f),
            ("marks", 7.36, 0.66, 1.45, 0f, -0.16f),
            ("stamp", -1.12, 0.62, 1.2, 0f, -0.16f),
            ("spike", 0.14, 0.72, 1.22, 0f, -0.62f),
            ("cast-standing", 0.0, 2.2, 10.4, East + 0.18f, -0.22f),
            ("cast-down", 0.0, 2.2, 11.1, East + 0.9f, -0.85f),
            ("cast-clip", 0.0, 1.0, 11.6, East + 0.75f, -0.62f),
            ("cast-inside", 0.0, 1.0, 13.0, East + 0.7f, -0.6f),
            ("cast-join", 17.5, 1.9, 11.4, East + 0.5f, -0.5f),
            ("cast-above", -14.0, 9.0, 6.0, East + 0.4f, -0.4f),
            ("turnout", -12.0, 2.6, -18.5, East + 0.6f, -0.45f),
            ("frog", -6.4, 1.8, -14.5, East + 0.42f, -0.45f),
            ("frog-back", 0.6, 1.7, -12.6, East + MathF.PI + 0.02f, -0.38f),
            ("frog-point", -4.3, 1.45, -13.75, East + 0.45f, -0.85f),
            ("frog-heel", -1.6, 1.35, -12.5, East + MathF.PI + 0.35f, -0.7f),
            ("switch", -32.2, 1.9, -14.9, East + 0.22f, -0.45f),
            ("switch-tip", -30.6, 1.35, -14.0, East + 0.55f, -0.85f),
            ("switch-low", -31.0, 0.95, -13.9, East + 0.12f, -0.2f),
            ("switch-brace", -28.3, 1.2, -12.2, East - 0.9f, -0.75f),
            ("switch-close", -29.4, 1.0, -13.55, East + 0.75f, -0.75f),
            ("switch-stand", -30.9, 1.35, -13.0, East + 0.12f, -0.6f),
            ("switch-stand-reverse", -30.9, 1.35, -13.0, East + 0.12f, -0.6f),
            ("switch-machine", -30.7, 1.3, -12.8, East + 0.05f, -0.65f),
            ("switch-machine-reverse", -30.7, 1.3, -12.8, East + 0.05f, -0.65f),
            ("switch-high-stand", -33.0, 1.9, -14.6, East + 0.35f, -0.12f),
            ("switch-high-stand-reverse", -33.0, 1.9, -14.6, East + 0.35f, -0.12f),
            ("switch-high-stand-near", -30.9, 1.35, -13.0, East + 0.12f, -0.6f),
            ("switch-high-stand-far", -52.0, 2.6, -15.0, East + 0.05f, -0.03f),
            ("switch-high-stand-ends", -29.5, 0.95, -10.3, East - 1.5708f, -0.62f),
            ("switch-heel", -23.4, 1.5, -13.8, East + 0.5f, -0.8f),
            ("switch-reverse", -30.6, 1.5, -14.3, East + 0.35f, -0.7f),
            ("guard", -5.9, 1.45, -13.9, East - 0.3f, -0.6f),
            ("diamond", -92.6, 2.0, DiamondsAt + 2.7, East - 0.75f, -0.62f),
            ("diamond-corner", -91.6, 1.25, DiamondsAt + 1.5, East - 0.8f, -0.75f),
            ("diamond-above", -95.0, 6.0, DiamondsAt + 5.0, East - 0.75f, -0.75f),
            ("diamond-45", -49.0, 2.4, DiamondsAt + 1.0, East - 0.12f, -0.5f),
            ("diamond-45-above", -50.0, 6.0, DiamondsAt + 4.0, East - 0.6f, -0.75f),
            ("diamond-shallow", 2.5, 2.2, DiamondsAt + 0.2, East - 0.05f, -0.4f),
            ("diamond-shallow-above", 2.0, 6.5, DiamondsAt + 5.5, East - 0.6f, -0.65f),
            ("diamond-double", 64.0, 5.0, DiamondsAt + 5.5, East - 0.8f, -0.6f),
            ("mat", 0.0, 2.2, -87.6, East + 0.10f, -0.35f),
            ("loose-mixed", -51.5, 1.5, 0.6, East + 0.05f, -0.45f),
            ("loose-grass", -49.0, source.HeightAt(cx - 49.0, cz - 50.0) - level + 1.6, -51.0, East + 0.12f, -0.42f),
            ("rail-grass", -33.0, source.HeightAt(cx - 33.0, cz - 53.0) - level + 1.6, -54.0, East + 0.45f, -0.35f),
            ("rail-low", -30.5, source.HeightAt(cx - 30.5, cz - 54.0) - level + 0.45, -54.0, East + 0.6f, -0.12f),
            ("floor-rails", -30.2, source.HeightAt(cx - 30.2, cz - 53.4) - level + 0.12, -53.4, East + 0.75f, -0.08f),
            ("floor-long", -26.0, source.HeightAt(cx - 26.0, cz - 52.6) - level + 0.12, -52.6, East + 0.5f, -0.08f),
            ("floor-parts", -47.5, source.HeightAt(cx - 47.5, cz - 50.6) - level + 0.12, -50.6, East + 0.2f, -0.08f),
            ("floor-heap", -42.5, source.HeightAt(cx - 42.5, cz - 50.9) - level + 0.12, -50.9, East + 0.3f, -0.08f),
            ("rail-track", 22.5, 2.0, -2.0, East + 0.35f, -0.32f),
            ("rail-side", 26.0, 1.5, -4.0, East + 0.3f, -0.35f),
            ("loose-near", -23.0, 1.15, -3.9, East + 0.75f, -0.6f),
            ("loose-spikes", -42.5, 1.4, 4.6, East - 0.7f, -0.55f),
            ("loose-bars", -36.0, 1.6, -4.6, East + 0.5f, -0.45f),
            ("loose-wood", -43.5, 1.7, -4.8, East + 0.45f, -0.5f),
            ("loose-heaps", -27.0, 1.7, -5.6, East + 0.5f, -0.4f),
            ("loose-heaps-on", -17.0, 1.6, -5.4, East + 0.55f, -0.42f),
            ("loose-anchors", -1.5, 1.4, -4.2, East + 0.7f, -0.5f),
            ("mat-low", 0.0, 1.35, -86.7, East + 0.55f, -0.45f),
            ("mat-down", 0.0, 1.7, -85.0, East + 0.02f, -1.0f),
            ("mat-soaked", 0.0, 1.7, -90.0, East + 0.02f, -0.8f),
            ("mat-bolt", 0.0, 0.85, -84.6, East + 0.4f, -0.9f),
            ("mat-rail", 0.0, 0.95, -83.6, East - 0.75f, -0.6f),
            ("mat-between", 0.0, 1.5, -81.9, East + 0.5f, -0.55f),
            ("mat-end", 21.8, 1.5, -86.2, East + 3.5f, -0.5f),
            ("mat-cast", 0.0, 2.0, -97.4, East + 0.10f, -0.38f),
            ("mat-cast-down", 0.0, 1.7, -95.0, East + 0.02f, -0.9f),
            ("mat-cast-low", 0.0, 0.95, -93.4, East - 0.6f, -0.45f),
            ("mat-cast-between", 0.0, 1.4, -98.2, East - 0.6f, -0.5f),
            ("mat-lap", -45.6, 1.5, -85.0, East + 0.3f, -0.9f),
            ("mat-lap-low", -45.7, 0.95, -84.7, East + 0.2f, -0.5f),
            ("mat-turnout", -52.5, 1.9, -15.2, East + 0.25f, -0.4f),
            ("mat-above", -14.0, 7.0, -76.0, East - 0.5f, -0.45f),
            ("shadows", -58.0, 3.2, -16.6, East + 0.02f, -0.12f),
            ("shadows-across", -92.4, 4.5, DiamondsAt + 19.0, East - 1.5f, -0.25f),
            ("shadows-high", -40.0, 9.0, -20.0, East + 0.25f, -0.3f),
            ("yard", -40.0, 7.0, 51.0, East + 0.12f, -0.3f),
            ("yard-moving", -40.0, 7.0, 51.0, East + 0.12f, -0.3f),
            ("above", -14.0, 7.0, -5.0, East + 0.3f, -0.35f),
        ];
        if (only.Any(o => places.Any(p => p.Name == o)))
            places = [.. places.Where(p => only.Contains(p.Name))];
        foreach (var (time, hour) in only.Contains("mid") ? [("mid", 16.2f), ("late", 18.0f)] : new[] { ("noon", 13.5f), ("low", 19.2f) })
        {
            s.SkyHour = hour;
            lighting.Apply();
            run.Note($"      {time}: the sun {MathF.Asin(renderer.Sun.Y) * 57.3f:0} degrees up");
            foreach (var p in places)
            {
                Throw(p.Name.EndsWith("reverse") ? 1 : 0, p.Name.Contains("machine"), p.Name.Contains("high-stand"));
                var pixels = Draw(cx + p.X, level + p.Up, cz + p.Z, p.Yaw, p.Pitch, 6)!;
                File.WriteAllBytes(Path.Combine(run.Folder, $"{time}-{p.Name}.png"), WorldPicture.Png((OffScreen.PictureSize, false, pixels)));
            }
        }

        // (Every loose thing laid, but what would be on a rail.)
        var strewnNow = Peek.Field<System.Collections.IList>(renderer.Buildings.Loose, "_built");
        var drawnNow = strewnNow.Cast<object>().Count(h => h.GetType().GetField("Mesh")?.GetValue(h) is not null);
        run.Check(drawnNow == loose.Count, $"{drawnNow} of {loose.Count} props of loose parts laid");
        foreach (var p in only.Length > (small ? 1 : 0) && !only.Contains("timed") ? [] : places)
        {
            OffScreen.Timed();
            // (Moving: 5 m a frame, so the shadow maps are drawn again nearly every one.)
            for (var k = 0; k < 40 && p.Name.EndsWith("moving"); k++)
                Draw(cx + p.X + k * 5.0, level + p.Up, cz + p.Z, p.Yaw, p.Pitch, 1, false);
            if (!p.Name.EndsWith("moving"))
                Draw(cx + p.X, level + p.Up, cz + p.Z, p.Yaw, p.Pitch, 40, false);
            run.Note($"      GPU {size.X}x{size.Y}, {p.Name}: " + string.Join(", ", OffScreen.Timed().GroupBy(t => t.Owner.ToString()).Select(g => (g.Key, Ms: g.Select(t => t.Milliseconds).Order().ElementAt(g.Count() / 2)))
                .Where(t => t.Ms > 0.03f).Select(t => $"{t.Key} {t.Ms:0.00}")));
        }

        run.Check(renderer.Track.TilesDrawn > 0, "the track was drawn");
        run.Write();
        Environment.Exit(run.Passed ? 0 : 1);
        return 0;
    }
}
