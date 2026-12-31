using System.Text.Json;
using System.Text.Json.Serialization;
using Highball.Net;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// Men at work signs (Plans/HighStandAndWorkSign.md) on track built in memory, the game not started: put on the middle of a tie, on a slope,
/// a curve and concrete ties; where they can't go; kept with their track; an AI crew waiting at one; taken down and put up; run into from
/// both ways; and a save, a joined player's copy and the route's files.
public static class WorkSignRuns
{
    public const string Name = "work-signs";
    private const double Step = 0.05, Mph = 0.44704, Length = 1000.0;
    private static readonly Tile Home = new(500, 216);
    private static readonly double X0 = (Home.I + 0.5) * Tiles.Size - Length * 0.5, Z0 = -(Home.J + 0.5) * Tiles.Size;

    public static int Check()
    {
        var run = new Run(Name);
        foreach (var part in new Action[] { () => Placed(run), () => Followed(run), () => Worked(run), () => Hit(run), () => Crewed(run), () => Kept(run) })
            try
            {
                part();
            }
            catch (Exception e)
            {
                run.Fail($"Threw: {e}");
            }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static string FolderOf(Run run, string name) => Path.Combine(run.Folder, name);

    private static (TrackNetwork Net, TrackSegment Track) Fresh(Run run, string name, TrackPart? part = null, double rise = 0.0)
    {
        var folder = FolderOf(run, name);
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(Path.Combine(folder, "All"));
        File.WriteAllText(Path.Combine(folder, "Regions.xml"), "<Regions><Region Name=\"All\" Folder=\"All\" /></Regions>");
        File.WriteAllText(Path.Combine(folder, "All", "Region.xml"), "<Region><Outline><Ring>-9e6,-9e6 9e6,-9e6 9e6,9e6 -9e6,9e6 -9e6,-9e6</Ring></Outline></Region>");
        var net = new TrackNetwork(folder, Regions.Load(folder));
        net.Begin();
        var track = net.LayChain((x, _) => 100.0 + (x - X0) * rise, [part ?? TrackPart.Straight((X0, Z0), (X0 + Length, Z0))], null, null, "Main")[0];
        net.End();
        return (net, track);
    }

    private static RouteObject Sign(TrackNetwork net, TrackSegment track, double along, bool east, bool down = false)
    {
        var (sign, why) = net.PlanWorkSign(track, along / track.Part.Length, east, down);
        if (sign is null)
            throw new InvalidOperationException($"not placed: {why}");
        net.Begin();
        var placed = net.PlaceObject(sign);
        net.End();
        return placed;
    }

    private static string? Click(Simulation sim, RouteObject sign) => sim.Apply(new WorkSignCommand(sign.Id, sign.Tile), 0);

    /// A string of vehicles put down with its front so far along the track, facing east or west, its brakes off, moving.
    private static Train Put(Simulation sim, TrackSegment track, double front, bool east, double speed, int cars, bool engine = false)
    {
        var wagon = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads);
        List<CarSpec> specs = [.. Enumerable.Range(0, cars).Select(_ => new CarSpec(wagon.Id, 0, false, 0.0, "", ""))];
        if (engine)
            specs.Add(new CarSpec("es44ah", 0, false, 0.0, "", ""));
        var why = sim.Apply(new PlaceCommand(specs, track.Id, east, east ? front : Length - front, Hot: true), 0);
        if (why is not null)
            throw new InvalidOperationException($"not placed: {why}");
        var train = sim.Trains[^1];
        sim.Apply(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false), 0);
        foreach (var car in train.Cars)
            sim.Apply(new BleedCommand(train.Id, train.Cars.IndexOf(car), true), 0);
        for (var t = 0.0; t < 40.0; t += Step)
            sim.Advance(Step);
        Array.Fill(train.Velocity, speed);
        return train;
    }

    private static double Front(Simulation sim, Train train) => sim.Railway.Place(train.Path.FrontLeg, train.Path.Front).At.X - X0;

    private static void Till(Simulation sim, Func<bool> done)
    {
        for (var t = 0.0; t < 60.0 && !done(); t += Step)
            sim.Advance(Step);
    }

    /// How far off the middle of the nearest tie a sign is (metres), its ties laid as TrackMesh lays them.
    private static double OffTie(TrackNetwork net, TrackSegment track, RouteObject sign, bool cast = false) => OffTie(net, track, sign.X, sign.Z, cast);

    private static double OffTie(TrackNetwork net, TrackSegment track, double x, double z, bool cast)
    {
        var profile = net.ProfileOf(track);
        var (start, apart, _) = ((double, double, int))typeof(TrackMesh).GetMethod("TiesAlong", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [profile, cast])!;
        var along = profile.S0 + (profile.S1 - profile.S0) * track.Part.NearestShare((x, z)) - start;
        return Math.Abs(along / apart - 0.5 - Math.Round(along / apart - 0.5)) * apart;
    }

    private static void Placed(Run run)
    {
        foreach (var (what, part, rise) in new[] { ("straight", (TrackPart?)null, 0.0), ("on a 2% grade", null, 0.02), ("on a curve", TrackPart.Clothoid((X0, Z0), 0.3, 1.0 / 400.0, 1.0 / 400.0, 300.0), 0.0) })
        {
            var (net, track) = Fresh(run, "placed", part, rise);
            var (off, aside, turned, up) = (0.0, 0.0, 0.0, 0.0);
            foreach (var along in new[] { 3.0, 50.1, 120.33, 217.9, 296.0 })
                foreach (var east in new[] { true, false })
                {
                    var sign = net.PlanWorkSign(track, along / track.Part.Length, east).Sign!;
                    var t = track.Part.NearestShare((sign.X, sign.Z));
                    var (way, faces) = (track.Part.DirectionAt(t), TrackNetwork.WayOf(sign.Heading));
                    off = Math.Max(off, OffTie(net, track, sign));
                    aside = Math.Max(aside, track.Part.DistanceTo((sign.X, sign.Z)));
                    turned = Math.Max(turned, 1.0 - (way.X * faces.X + way.Z * faces.Z) * (east ? 1.0 : -1.0));
                    var drawn = net.PlaceOfSign(sign);
                    // (On a curve its rails' middle's raised by half its cant.)
                    var raised = Math.Abs(TrackCant.At(track, t)) * TrackCant.MetresPerInch * 0.5;
                    up = Math.Max(up, Math.Abs(drawn.Y - raised - net.ProfileOf(track).HeightAt(t) - TrackMesh.TieMiddle(false) * drawn.Turn.Up()));
                }

            run.Check(off < 0.002 && aside < 0.002 && turned < 1e-6, $"{what}: on the middle of a tie ({off * 1000:0.0} mm off), in the middle of the track ({aside * 1000:0.0} mm), facing along it");
            run.Check(up < 0.002, $"{what}: its foot at the tie's top ({up * 1000:0.0} mm off)");
        }

        var (one, on) = Fresh(run, "placed");
        Sign(one, on, 500.0, true);
        run.Check(one.PlanWorkSign(on, 0.5005, false).Sign is null && one.PlanWorkSign(on, 0.51, false).Sign is not null, "None where there's one already; one 10 m on");
        run.Check(one.PlanDerail(on, 0.5005, true, true).Derail is not null, "A derail can go beside one");
        one.Begin();
        var turnout = one.Place(one.PlanTurnout(on, (X0 + 300.0, Z0), (1.0, 0.0), 15, Hand.Left, Hand.Left, 4.572)!, (_, _) => 100.0);
        one.End();
        run.Check(one.PlanWorkSign(one.Segments[turnout.Legs[0]], 0.5, true).Sign is null, "None in a turnout");
        // (Its ties changed for concrete ones under it: other ones, further apart.)
        var (cast, under) = Fresh(run, "placed");
        var signs = Enumerable.Range(1, 8).Select(k => Sign(cast, under, k * 100.0 + k * 0.07, true)).ToList();
        under.Ties = TieKind.Concrete;
        var worst = signs.Max(s => cast.PlaceOfSign(s) is var at ? OffTie(cast, under, at.X, at.Z, true) : 9.0);
        run.Check(signs.Max(s => OffTie(cast, under, s, true)) > 0.05 && worst < 0.002, $"Its ties changed: drawn on the one nearest it ({worst * 1000:0.0} mm off)");
        run.Check(TrackMesh.TieMiddle(true) < TrackMesh.TieMiddle(false) - 0.03, "Lower on a concrete tie's waist");
    }

    /// The upright part of a turn: how much of a metre up it a metre is.
    private static double Up(this System.Numerics.Quaternion turn) => System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitY, turn).Y;

    private static void Followed(Run run)
    {
        var (net, track) = Fresh(run, "followed");
        var (a, b) = (Sign(net, track, 500.0, true), Sign(net, track, 700.0, false, down: true));
        net.Flush();
        var again = new TrackNetwork(FolderOf(run, "followed"), Regions.Load(FolderOf(run, "followed")));
        again.Open();
        again.SegmentsNear(a.Tile);
        again.SegmentsNear(b.Tile);
        run.Check(again.WorkSigns.TryGetValue(a.Id, out var read) && read.Model == a.Model && Math.Abs(read.X - a.X) < 0.002 && Math.Abs(read.Heading - a.Heading) < 0.1 && !read.StartsOff && again.WorkSigns.TryGetValue(b.Id, out var lying) && lying.StartsOff,
            "Read back from the route's files");
        net.Begin();
        net.SplitHere(track, (X0 + 600.0, Z0));
        net.End();
        run.Check(net.WorkSigns.Count == 2 && net.WorkSignTrack(net.WorkSigns[a.Id]) is var (_, _, forward) && forward && net.WorkSignTrack(net.WorkSigns[b.Id]) is var (_, _, back) && !back,
            "Both there with the track split, still facing the same way");
        run.Check(!net.WorkSigns[a.Id].StartsOff && net.WorkSigns[b.Id].StartsOff, "The one that starts down still does");
        run.Check(net.WorkSigns.Values.All(s => OffTie(net, net.WorkSignTrack(s)!.Value.Segment, s) < 0.002), "Still each on a tie");
        net.Begin();
        foreach (var segment in net.Segments.Values.ToList())
            net.RemoveSegment(segment);
        net.End();
        run.Check(net.WorkSigns.Count == 0, "Gone with their track");
    }

    private static void Worked(Run run)
    {
        var (net, track) = Fresh(run, "worked");
        var sign = Sign(net, track, 500.0, true);
        var sim = new Simulation(net);
        SignStands Now() => sim.Railway.WorkSigns.Stands(sign.Id);
        run.Check(Now() == SignStands.Up && Click(sim, sign) is null && Now() == SignStands.Back && Click(sim, sign) is null && Now() == SignStands.Up, "Taken down, and put up");
        Click(sim, sign);
        var train = Put(sim, track, 508.0, true, 0.0, 1);
        run.Check(Click(sim, sign) is not null && Now() == SignStands.Back, "Not put up under a car");
        Array.Fill(train.Velocity, 4.0);
        Till(sim, () => Front(sim, train) - train.Path.Length > 505.0);
        run.Check(Click(sim, sign) is null && Now() == SignStands.Up, "Put up once it's past");
        var second = Sign(net, track, 700.0, true, down: true);
        var other = new Simulation(net);
        run.Check(other.Railway.WorkSigns.Stands(second.Id) == SignStands.Back && Click(other, second) is null && other.Railway.WorkSigns.Stands(second.Id) == SignStands.Up, "Starts down where it's set to, and put up");
        var save = WorldSaves.Take(other, "test");
        var back = new Simulation(net);
        run.Check(WorldSaves.Put(back, save) == 0 && back.Railway.WorkSigns.Stands(second.Id) == SignStands.Up && back.Railway.WorkSigns.Stands(sign.Id) == SignStands.Up, "Put up, it's up from a save");
    }

    private static void Hit(Run run)
    {
        foreach (var faces in new[] { true, false })
            foreach (var east in new[] { true, false })
                foreach (var backing in new[] { false, true })
                {
                    var (net, track) = Fresh(run, "hit");
                    var sign = Sign(net, track, 500.0, faces);
                    var sim = new Simulation(net);
                    var length = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads).Length;
                    // (Its leading end 20 m short of it.)
                    var front = east ? backing ? 480.0 - 2 * length : 480.0 : backing ? 520.0 + 2 * length : 520.0;
                    var train = Put(sim, track, front, east != backing, (backing ? -10.0 : 10.0) * Mph, 2);
                    var speed = Math.Abs(train.Velocity[0]);
                    var start = train.Odometer;
                    Till(sim, () => Math.Abs(train.Odometer - start) > 14.0);
                    var before = sim.Railway.WorkSigns.Stands(sign.Id);
                    Till(sim, () => Math.Abs(train.Odometer - start) > 70.0);
                    var stands = sim.Railway.WorkSigns.Stands(sign.Id);
                    run.Check(before == SignStands.Up && stands == (faces == east ? SignStands.Front : SignStands.Back),
                        $"Facing {(faces ? "east" : "west")}, a train going {(east ? "east" : "west")}{(backing ? " backing" : "")}: up till it's there, then flat the way it's going ({stands})");
                    run.Check(sim.Trains.Contains(train) && sim.Wrecks.Shown.Count == 0 && Math.Abs(train.Velocity[0]) > speed * 0.7, "The train runs on");
                }
    }

    private static void Crewed(Run run)
    {
        foreach (var faces in new[] { true, false })
        {
            var (net, track) = Fresh(run, "crewed");
            var sign = Sign(net, track, 600.0, faces);
            var sim = new Simulation(net);
            var train = Put(sim, track, 300.0, true, 0.0, 0, engine: true);
            run.Check(sim.Crew(train, new CrewOrder(true, CrewHow.Distance, Distance: 500.0)) is null, "An AI crew sent forward");
            for (var t = 0.0; t < 170.0; t += Step)
                sim.Advance(Step);
            var short_ = 600.0 - Front(sim, train);
            run.Check(short_ is > 6.0 and < 40.0 && train.Speed == 0.0 && sim.Railway.WorkSigns.Stands(sign.Id) == SignStands.Up, $"Stopped {short_ / 0.3048:0} ft short of it, held by {train.Crew.HeldBy}, going {train.Speed:0.00} m/s");
            run.Check(Click(sim, sign) is null, "Taken down for it");
            for (var t = 0.0; t < 90.0; t += Step)
                sim.Advance(Step);
            run.Check(Front(sim, train) > 640.0 && sim.Railway.WorkSigns.Stands(sign.Id) == SignStands.Back, $"It runs on through by itself ({Front(sim, train):0} m along)");
        }
    }

    private static void Kept(Run run)
    {
        var (net, track) = Fresh(run, "kept");
        var (sign, up) = (Sign(net, track, 500.0, true), Sign(net, track, 600.0, true));
        var sim = new Simulation(net);
        foreach (var stands in new[] { SignStands.Back, SignStands.Front })
        {
            sim.Railway.WorkSigns.Take([(sign.Id, stands)]);
            var copy = new Simulation(net, true);
            copy.Railway.WorkSigns.Take([(up.Id, SignStands.Back)]);
            var w = new MessageWriter();
            Protocol.WriteSnapshot(w, sim, _ => true, _ => false);
            var r = new MessageReader(w.Bytes);
            Protocol.ReadSnapshot(ref r, copy, [], 1, new HostClock(), 0.0, [], true);
            run.Check(copy.Railway.WorkSigns.Stands(sign.Id) == stands && copy.Railway.WorkSigns.Stands(up.Id) == SignStands.Up, $"{stands}: the same for a joined player");
            var json = new JsonSerializerOptions { IncludeFields = true, Converters = { new JsonStringEnumConverter() } };
            var save = JsonSerializer.Deserialize<WorldSave>(JsonSerializer.Serialize(WorldSaves.Take(sim, "test"), json), json)!;
            var back = new Simulation(net);
            run.Check(WorldSaves.Put(back, save) == 0 && back.Railway.WorkSigns.Stands(sign.Id) == stands, "The same from a save");
            run.Check(WorldSaves.Put(back, save with { WorkSigns = null }) == 0 && back.Railway.WorkSigns.Stands(sign.Id) == SignStands.Up, "A save from before signs opens, with it up");
        }

        var sent = new MessageWriter();
        Protocol.Write(sent, new WorkSignCommand(sign.Id, sign.Tile));
        var read = new MessageReader(sent.Bytes);
        run.Check(Protocol.ReadCommand(ref read) == new WorkSignCommand(sign.Id, sign.Tile), "The command read as sent");
    }
}
