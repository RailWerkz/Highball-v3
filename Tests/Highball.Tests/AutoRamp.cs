using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The auto ramp (rw_auto_ramp: Plans/Buildings-AutoRamp.md), a building that brings nine straight loading tracks, a node to each: on an empty route,
/// built in memory, the game not started. Placed turned several ways, saved and read back, moved, undone and taken away; its pavement whole;
/// lined up on track guides; joined to a track's end; track laid on from every node, an engine and an autorack run down it.
public static class AutoRamp
{
    public const string Name = "auto-ramp";
    private const string Model = "rw_auto_ramp", Rack = "autorack_89_trilevel";
    private const int Switches = 0, Pieces = 9, Sunk = 9, Ends = 9;
    private const double Step = 0.05, Speed = 5.0;
    private static readonly Tile Home = new(500, 216);
    private static readonly double MidX = (Home.I + 0.5) * Tiles.Size, MidZ = -(Home.J + 0.5) * Tiles.Size;

    public static int Check()
    {
        var run = new Run(Name);
        try
        {
            using var buildings = new BuildingMeshes();
            var tracks = buildings.TracksOf(Model);
            run.Check(tracks.Count == Pieces && tracks.Count(t => t.Switch is { Number: 8 }) == Switches && tracks.Count(t => t.Paving == Paving.Concrete) == Sunk && tracks.Sum(t => (t.Open(false) ? 1 : 0) + (t.Open(true) ? 1 : 0)) == Ends,
                $"its {tracks.Count} pieces of track: {tracks.Count(t => t.Switch is { Number: 8 })} No. 8 switches, {tracks.Count(t => t.Paving == Paving.Concrete)} in concrete, {tracks.Sum(t => (t.Open(false) ? 1 : 0) + (t.Open(true) ? 1 : 0))} ends open");
            foreach (var t in tracks)
                foreach (var (a, b) in t.Parts.Zip(t.Parts.Skip(1)))
                    if (a.DirectionAt(1.0) is var p && b.DirectionAt(0.0) is var q && p.X * q.X + p.Z * q.Z < 0.999999)
                        run.Fail($"a kink in {t}: {p.X * q.X + p.Z * q.Z}");
            Kept(run, tracks);
            Fenced(run, buildings, Model, 8, 2, 6);
            Ground(run, buildings, tracks);
            Guided(run, tracks);
            Joined(run, tracks);
            Trains(run, tracks);
        }
        catch (Exception e)
        {
            run.Fail($"Threw: {e}");
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static TrackNetwork Fresh(Run run, string name)
    {
        var folder = Path.Combine(run.Folder, name);
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(Path.Combine(folder, "All"));
        File.WriteAllText(Path.Combine(folder, "Regions.xml"), "<Regions><Region Name=\"All\" Folder=\"All\" /></Regions>");
        File.WriteAllText(Path.Combine(folder, "All", "Region.xml"), "<Region><Outline><Ring>-9e6,-9e6 9e6,-9e6 9e6,9e6 -9e6,9e6 -9e6,-9e6</Ring></Outline></Region>");
        return new TrackNetwork(folder, Regions.Load(folder));
    }

    private static RouteObject At(double x, double z, double heading) => new() { Kind = ObjectKind.Structure, Model = Model, X = x, Y = 100.0, Z = z, Heading = heading };

    private static int Open(TrackNetwork net) => net.Nodes.Values.Count(TrackNetwork.TakesBuilding);

    /// What's wrong with it where it's placed; none where it's all as the model has it.
    private static string? Wrong(TrackNetwork net, RouteObject b, IReadOnlyList<BuildingTrack> tracks)
    {
        var own = net.TrackOf(b);
        if (Math.Abs(own.Sum(s => s.Part.Length) - tracks.Sum(t => t.Parts.Sum(p => p.Length))) > 0.1)
            return $"{own.Sum(s => s.Part.Length):0.0} m of track";
        if (own.Exists(s => s.Bedded != (s.Paved == Paving.None)) || Math.Abs(own.Where(s => s.Paved == Paving.Concrete).Sum(s => s.Part.Length) - tracks.Where(t => t.Paving == Paving.Concrete).Sum(t => t.Parts.Sum(p => p.Length))) > 0.1 || own.Exists(s => s.Paved is Paving.Dirt or Paving.Asphalt))
            return "ballast or concrete";
        if (own.SelectMany(s => (TrackNode[])[s.From, s.To]).FirstOrDefault(n => !n.Held || Math.Abs(n.Y + Crossings.RailTop - b.Y - 0.044) > 0.002) is { } off)
            return $"a node at {off.Y:0.000}";
        var its = net.Junctions.Values.Where(net.IsBuildings).ToList();
        if (its.Count != Switches || !its.TrueForAll(net.Whole))
            return $"{its.Count(net.Whole)} of {its.Count} switches whole";
        var hands = tracks.Where(t => t.Switch is not null).Select(t => t.Switch!.Value.Hand).Order();
        return its.Select(j => j.Hand).Order().SequenceEqual(hands) ? null : "a switch's hand";
    }

    /// Its fence, the game's own: laid with it, its gates over the ways to the lot, moved with it as it's been changed since, undone, taken away.
    internal static void Fenced(Run run, BuildingMeshes buildings, string model, int points, int gates, int feet)
    {
        var (its, tracks) = (buildings.FencesOf(model), buildings.TracksOf(model));
        run.Check(its is [var one] && one.Points.Length == points && one.Gates.Length == gates && one.Gates.All(g => g is { Kind: GateKind.Road, Open: true }) && one.Height == feet,
            $"{model}: its {its.Count} fence, {its[0].Height} ft, {its.Sum(f => f.Gates.Length)} road gates, open");
        foreach (var heading in new[] { 0.0, 37.0, 251.0 })
        {
            var name = $"fenced-{model}-{heading:0}";
            var net = Fresh(run, name);
            var folder = Path.Combine(run.Folder, name);
            var fences = new FenceNetwork(folder, Regions.Load(folder));
            fences.Open();
            // (Every point where it is in the yard, however that's turned.)
            double Off(RouteObject b, IReadOnlyList<(double X, double Z)> points, int but = -1)
            {
                var way = TrackNetwork.WayOf(b.Heading);
                return points.Select((p, k) => k == but ? 0.0 : Math.Sqrt(Math.Pow(p.X - (b.X + way.Z * its[0].Points[k].X + way.X * its[0].Points[k].Z), 2) + Math.Pow(p.Z - (b.Z - way.X * its[0].Points[k].X + way.Z * its[0].Points[k].Z), 2))).Max();
            }

            (TrackChange Track, LaidChange<Fence, FenceLook>? Fences) Change(Action what)
            {
                net.Begin();
                fences.Begin();
                what();
                var track = net.End()!;
                fences.FollowBuildings(track, buildings.FencesOf);
                return (track, fences.End());
            }

            RouteObject placed = null!;
            Change(() => placed = net.PlaceBuilding(At(MidX, MidZ, heading) with { Model = model }, tracks));
            var fence = fences.Items.Values.Single();
            run.Check(Off(placed, fence.Look.Points) < 0.002 && fence.Look.Building == placed.Id && fence.Look.Height == feet, $"fenced at {heading}: {Off(placed, fence.Look.Points) * 1000.0:0.0} mm off");
            foreach (var g in fence.Look.Gates)
            {
                var (a, b) = (fence.Look.Points[g.Stretch], fence.Look.Points[g.Stretch + 1]);
                var wide = Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));
                run.Check(GateLine.Fits(wide, g.Leaves, fence.Look.Height), $"  gate {g.Number}: {wide:0.0} m fits");
            }

            net.Flush();
            var file = Path.Combine(folder, "All", "Fences", TileFiles.NameOf(fence.Tile) + ".xml");
            for (var k = 0; k < 100 && !File.Exists(file); k++)
                Thread.Sleep(20);
            Thread.Sleep(100);
            var again = new FenceNetwork(folder, Regions.Load(folder));
            again.Open();
            again.EnsureLoaded(fence.Tile);
            run.Check(again.Items.Values.SingleOrDefault() is { } read && read.Look.Building == placed.Id && read.Look.Height == feet && read.Look.Gates.SequenceEqual(fence.Look.Gates) && Off(placed, read.Look.Points) < 0.002, "  saved and read back");
            // (A point of it dragged, then the yard raised, then moved and turned.)
            fences.Begin();
            fences.Set(fence, fence.Look with { Points = [.. fence.Look.Points.Select((p, k) => k == points - 1 ? (p.X + 5.0, p.Z) : p)] });
            fences.End();
            var raised = placed with { Y = 104.0 };
            run.Check(Change(() => net.Replace(placed, raised)).Fences is null, "  raised: left as it is");
            var next = raised with { X = MidX + 40.0, Heading = heading + 101.0, Tile = Tiles.Under((MidX + 40.0, raised.Z)) };
            var before = fence.Look.Points;
            var moved = Change(() => net.Replace(raised, next));
            run.Check(fences.Items.Count == 1 && Off(next, fence.Look.Points, points - 1) < 0.004 && Off(next, fence.Look.Points) is > 4.9 and < 5.1, "  moved and turned: with it, as it was changed");
            net.Undo(moved.Track);
            fences.Undo(moved.Fences!);
            run.Check(fence.Look.Points.SequenceEqual(before), "  undone");
            var gone = Change(() => net.DeleteObject(raised));
            run.Check(fences.Items.Count == 0, "  taken away with it");
            fences.Undo(gone.Fences!);
            run.Check(fences.Items.Count == 1, "  and back, undone");
        }
    }

    private static void Kept(Run run, IReadOnlyList<BuildingTrack> tracks)
    {
        foreach (var heading in new[] { 0.0, 37.0, 160.8, 251.0 })
        {
            var name = $"kept-{heading:0}";
            var net = Fresh(run, name);
            net.Begin();
            var placed = net.PlaceBuilding(At((Home.I + 1) * Tiles.Size + 60.0, MidZ, heading), tracks);
            net.End();
            run.Check(Wrong(net, placed, tracks) is null && Open(net) == Ends, $"placed at {heading}: {Wrong(net, placed, tracks) ?? "right"}, {Open(net)} ends open");
            net.Flush();
            var again = new TrackNetwork(Path.Combine(run.Folder, name), Regions.Load(Path.Combine(run.Folder, name)));
            again.Open();
            again.ReadAll();
            run.Check(Wrong(again, placed, tracks) is null && Open(again) == Ends, $"  saved and read back: {Wrong(again, placed, tracks) ?? "right"}");
            var next = placed with { X = MidX + 11.0, Y = 104.0, Heading = heading + 101.0, Tile = Tiles.Under((MidX + 11.0, placed.Z)) };
            again.Begin();
            again.Replace(placed, next);
            var moved = again.End()!;
            run.Check(Wrong(again, next, tracks) is null, $"  moved and turned: {Wrong(again, next, tracks) ?? "right"}");
            again.Undo(moved);
            run.Check(Wrong(again, placed, tracks) is null, $"  undone: {Wrong(again, placed, tracks) ?? "right"}");
            again.Begin();
            again.DeleteObject(placed);
            again.End();
            run.Check(again.Segments.Count == 0 && again.Nodes.Count == 0 && again.Junctions.Count == 0, "  taken away: its track and switch with it");
        }
    }

    private static void Ground(Run run, BuildingMeshes buildings, IReadOnlyList<BuildingTrack> tracks)
    {
        var net = Fresh(run, "ground");
        var roads = new RoadNetwork(Path.Combine(run.Folder, "ground"), Regions.Load(Path.Combine(run.Folder, "ground")));
        net.Begin();
        var placed = net.PlaceBuilding(At(MidX, MidZ, 37.0), tracks);
        roads.Begin();
        roads.FollowBuildings(net.End()!, buildings.SurfacesOf);
        roads.End();
        var areas = roads.Areas.Values.ToList();
        double Size((double X, double Y, double Z)[] r) => Math.Abs(Enumerable.Range(0, r.Length).Sum(k => (r[k].X - MidX) * (r[(k + 1) % r.Length].Z - MidZ) - (r[(k + 1) % r.Length].X - MidX) * (r[k].Z - MidZ))) / 2;
        var bad = areas.Count(a => Math.Abs(Outline.Triangles(a.Corners).Sum(t => Size([a.Corners[t.Item1], a.Corners[t.Item2], a.Corners[t.Item3]])) - Size(a.Corners)) > 0.5);
        run.Check(areas.Count == 9 && bad == 0, $"{areas.Count} surfaces, {areas.Sum(a => Size(a.Corners)):0} m2, {bad} badly shaped");
        var on = net.TrackOf(placed).Where(s => s.Bedded).SelectMany(s => Enumerable.Range(0, (int)s.Part.Length + 1).Select(k => s.Part.At(k / Math.Max(s.Part.Length, 1.0)))).Count(p => areas.Exists(a => Outline.Contains(a.Corners, p)));
        run.Check(on == 0, $"no ballasted track over its ground ({on} m)");
    }

    /// The real tracks (© OpenStreetMap contributors), curves and all: along, across (Tools/Buildings/auto_ramp_shape.py's plan).
    private static readonly (double U, double V)[][] Real =
    [
        [(169.1, 94.9), (200.0, 100.0), (260.0, 101.3), (327.7, 100.9), (504.3, 101.1)],
        [(169.1, 94.9), (181.0, 99.0), (196.6, 102.9), (220.3, 105.6), (323.5, 105.6), (376.9, 105.9), (426.6, 105.5), (472.0, 105.4), (507.4, 105.8)],
        [(137.2, 83.6), (158.8, 95.1), (180.6, 103.7), (197.5, 109.0), (219.3, 111.9), (246.6, 113.2), (323.3, 113.0), (511.9, 112.9)],
        [(158.8, 95.1), (187.1, 109.7), (202.0, 115.7), (220.0, 118.7), (244.1, 119.9), (364.8, 119.3), (511.9, 119.5)],
        [(128.3, 84.9), (148.1, 96.0), (169.7, 107.7), (188.3, 116.6), (210.7, 122.5), (240.9, 125.0), (318.8, 125.1), (511.9, 125.2)],
        [(128.3, 84.9), (153.9, 103.5), (172.4, 114.7), (196.2, 125.5), (217.5, 129.8), (246.2, 131.2), (385.9, 131.8), (512.5, 132.1)],
        [(138.8, 106.6), (164.8, 126.1), (184.6, 138.6), (210.2, 148.6), (238.1, 154.2), (282.1, 155.1), (391.0, 155.2), (522.7, 155.6)],
        [(138.8, 106.6), (159.3, 126.3), (179.9, 142.1), (204.8, 153.3), (226.7, 159.6), (247.2, 161.4), (522.1, 162.4)],
        [(149.1, 124.3), (172.2, 142.3), (196.1, 156.3), (216.2, 163.2), (244.7, 167.1), (303.9, 167.6), (378.8, 167.4), (432.0, 167.7), (523.8, 167.7)],
    ];

    /// On the real tracks' guides, whichever's pointed at: every track by its own from its node to its end, once it's as far along.
    private static void Guided(Run run, IReadOnlyList<BuildingTrack> tracks)
    {
        const double U0 = 420.0, V0 = 200.0;
        static (double X, double Z) On((double U, double V) p) => (MidX + p.V - V0, MidZ - (p.U - U0));
        ((double, double), (double, double))? Nearest((double X, double Z) p, double reach)
        {
            var near = Real.SelectMany(l => l.Zip(l.Skip(1), (a, b) => TrackPart.Straight(On(a), On(b)))).MinBy(s => s.DistanceTo(p));
            var t = near.NearestShare(p);
            return near.DistanceTo(p) <= reach ? (near.At(t), near.DirectionAt(t)) : null;
        }

        var (worst, ends) = (0.0, 0.0);
        foreach (var line in Real)
        {
            var (a, b) = line.Zip(line.Skip(1)).First(s => s.First.U <= U0 && s.Second.U >= U0);
            var v = a.V + (b.V - a.V) * (U0 - a.U) / (b.U - a.U);
            if (TrackNetwork.BuildingOnGuide(Nearest, On((U0, v + 1.0)), 8.0, tracks, 180.0) is not var (at, heading))
            {
                run.Fail("not lined up on a guide");
                return;
            }

            var front = TrackNetwork.WayOf(heading);
            foreach (var part in tracks.SelectMany(t => t.At(at, front)))
            {
                foreach (var share in (double[])[0.0, 0.25, 0.5, 0.75, 1.0])
                    worst = Math.Max(worst, Nearest(part.At(share), 50.0) is var ((x, z), _) ? Math.Sqrt(Math.Pow(x - part.At(share).X, 2) + Math.Pow(z - part.At(share).Z, 2)) : 50.0);
                // (Its southern end by a real one's.)
                var south = part.From.Z < part.To.Z == On((1.0, 0.0)).Z < On((0.0, 0.0)).Z ? part.From : part.To;
                ends = Math.Max(ends, Real.Min(l => On(l[^1]) is var (x, z) ? Math.Sqrt(Math.Pow(x - south.X, 2) + Math.Pow(z - south.Z, 2)) : 50.0));
            }
        }

        run.Check(worst < 1.3 && ends < 1.5, $"lined up on the real tracks by each of them: every track within {worst:0.00} m of a real one all along, its end within {ends:0.00} m of its end");
    }

    private static void Joined(Run run, IReadOnlyList<BuildingTrack> tracks)
    {
        var net = Fresh(run, "joined");
        net.Begin();
        var lead = net.LayChain((_, _) => 100.0, [TrackPart.Straight((MidX - 900.0, MidZ), (MidX - 700.0, MidZ))], null, null, "Yard")[^1];
        var (at, y, heading) = net.BuildingAtEnd(lead.To, tracks, 90.0);
        var placed = net.PlaceBuilding(At(at.X, at.Z, heading) with { Y = y ?? 100.0 }, tracks);
        net.End();
        run.Check(lead.To.Segments.Count == 2 && net.IsJoined(placed) && Wrong(net, placed, tracks) is null && Open(net) == Ends, $"put on a track's end: joined, {Wrong(net, placed, tracks) ?? "right"}, {Open(net)} ends open with that track's other");
    }

    /// Track laid on from each of its nodes, and a train run in from there to its stop's end.
    private static void Trains(Run run, IReadOnlyList<BuildingTrack> tracks)
    {
        var net = Fresh(run, "trains");
        net.Begin();
        var placed = net.PlaceBuilding(At(MidX, MidZ, 37.0), tracks);
        var leads = new List<TrackSegment>();
        foreach (var node in net.Nodes.Values.Where(TrackNetwork.TakesBuilding).ToList())
        {
            var (p, way) = TrackNetwork.EndOf(node);
            leads.Add(net.LayChain((_, _) => 100.0, [TrackPart.Straight(p, (p.X + way.X * 200.0, p.Z + way.Z * 200.0))], node, null, "Yard")[0]);
        }

        net.End();
        run.Check(leads.Count == Ends && leads.TrueForAll(l => l.From.Segments.Count == 2) && Wrong(net, placed, tracks) is null, $"track laid on from {leads.Count} nodes: {Wrong(net, placed, tracks) ?? "right"}");
        var sim = new Simulation(net);
        var derailed = "";
        sim.Derailed += (_, _, how, speed) => derailed = $"{how} at {speed:0.0} m/s";
        foreach (var lead in leads)
        {
            var route = new List<TrackSegment>();
            for (var leg = new Leg(lead, false); ;)
            {
                route.Add(leg.Segment);
                var next = sim.Railway.Branches(leg).ToList();
                if (next.Count != 1)
                    break;
                leg = next[0];
            }

            derailed = "";
            var placing = sim.Apply(new PlaceCommand([new("es44ah", 0, false, 0.0, "", ""), new(Rack, 0, false, 0.0, "", "")], lead.Id, false, 100.0), 0);
            for (var t = 0.0; t < 0.3; t += Step)
                sim.Advance(Step);
            if (placing is not null || sim.Trains.Count != 1 || sim.Trains[0].Cars.Count != 2 || sim.Trains[0].Cars[1].Def.Id != Rack)
            {
                run.Fail($"no engine and autorack placed: {placing}");
                return;
            }

            var (train, gone, length) = (sim.Trains[0], new HashSet<TrackSegment>(), route.Skip(1).Sum(s => s.Part.Length));
            sim.Apply(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false), 0);
            // (Till it's most of the way down the loading track.)
            var last = 0.0;
            for (var t = 0.0; t < 200.0 && derailed.Length == 0 && last < length - 60.0; t += Step)
            {
                Array.Fill(train.Velocity, Speed);
                sim.Advance(Step);
                gone.UnionWith(train.Path.Legs.Select(l => l.Segment));
                last += gone.Count > 1 ? Speed * Step : 0.0;
            }

            run.Check(derailed.Length == 0 && route.Count > 1 && gone.SetEquals(route), $"  a loading track {length:0} m long: {gone.Count} of {route.Count} pieces, {(derailed.Length == 0 ? "on the rails" : derailed)}");
            sim.Trains.Clear();
        }
    }
}
