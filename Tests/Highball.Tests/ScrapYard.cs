using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The scrap yard (rw_scrap_yard: Plans/Buildings-ScrapYard.md), a building that brings a switch and a spur sunk in its dirt: on an empty
/// route, built in memory, the game not started. Placed turned several ways, saved and read back, moved, undone and taken away; joined to a
/// track's end by either of its nodes; its dirt cut round its rails; an engine run straight on past it, and down the spur.
public static class ScrapYard
{
    public const string Name = "scrap-yard";
    private const string Model = "rw_scrap_yard";
    private const double Step = 0.05;
    private static readonly Tile Home = new(500, 216);
    private static readonly double MidX = (Home.I + 0.5) * Tiles.Size, MidZ = -(Home.J + 0.5) * Tiles.Size;

    public static int Check()
    {
        var run = new Run(Name);
        try
        {
            using var buildings = new BuildingMeshes();
            var tracks = buildings.TracksOf(Model);
            run.Check(tracks.Count == 5 && tracks.Count(t => t.Switch is { Number: 8 }) == 1 && tracks.Count(t => t.Paving == Paving.Dirt) == 1 && tracks.Sum(t => (t.Open(false) ? 1 : 0) + (t.Open(true) ? 1 : 0)) == 2,
                $"its {tracks.Count} pieces of track: a No. 8 switch, one in dirt, 2 ends open");
            foreach (var t in tracks)
                foreach (var (a, b) in t.Parts.Zip(t.Parts.Skip(1)))
                    if (a.DirectionAt(1.0) is var p && b.DirectionAt(0.0) is var q && p.X * q.X + p.Z * q.Z < 0.999999)
                        run.Fail($"a kink in {t}: {p.X * q.X + p.Z * q.Z}");
            Kept(run, tracks);
            Dirt(run, buildings, tracks);
            foreach (var facing in new[] { 0.0, 180.0 })
                Trains(run, tracks, facing);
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
        if (own.Exists(s => s.Bedded != (s.Paved == Paving.None)) || !own.Exists(s => s.Paved == Paving.Dirt) || own.Exists(s => s.Paved is Paving.Concrete or Paving.Asphalt))
            return "ballast or dirt";
        if (own.SelectMany(s => (TrackNode[])[s.From, s.To]).FirstOrDefault(n => !n.Held || Math.Abs(n.Y + Crossings.RailTop - b.Y - 0.044) > 0.002) is { } off)
            return $"a node at {off.Y:0.000}";
        var its = net.Junctions.Values.Where(net.IsBuildings).ToList();
        if (its.Count != 1 || !net.Whole(its[0]))
            return $"{its.Count} switches";
        return its[0].Hand == tracks.Single(t => t.Switch is not null).Switch!.Value.Hand ? null : "its hand";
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
            run.Check(Wrong(net, placed, tracks) is null && Open(net) == 2, $"placed at {heading}: {Wrong(net, placed, tracks) ?? "right"}, {Open(net)} ends open");
            net.Flush();
            var again = new TrackNetwork(Path.Combine(run.Folder, name), Regions.Load(Path.Combine(run.Folder, name)));
            again.Open();
            again.ReadAll();
            run.Check(Wrong(again, placed, tracks) is null && Open(again) == 2, $"  saved and read back: {Wrong(again, placed, tracks) ?? "right"}");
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

    private static void Dirt(Run run, BuildingMeshes buildings, IReadOnlyList<BuildingTrack> tracks)
    {
        var net = Fresh(run, "dirt");
        var roads = new RoadNetwork(Path.Combine(run.Folder, "dirt"), Regions.Load(Path.Combine(run.Folder, "dirt")));
        net.Begin();
        var placed = net.PlaceBuilding(At(MidX, MidZ, 37.0), tracks);
        roads.Begin();
        roads.FollowBuildings(net.End()!, buildings.SurfacesOf);
        roads.End();
        var areas = roads.Areas.Values.ToList();
        double Size((double X, double Y, double Z)[] r) => Math.Abs(Enumerable.Range(0, r.Length).Sum(k => (r[k].X - MidX) * (r[(k + 1) % r.Length].Z - MidZ) - (r[(k + 1) % r.Length].X - MidX) * (r[k].Z - MidZ))) / 2;
        var bad = areas.Count(a => Math.Abs(Outline.Triangles(a.Corners).Sum(t => Size([a.Corners[t.Item1], a.Corners[t.Item2], a.Corners[t.Item3]])) - Size(a.Corners)) > 0.5);
        run.Check(areas.Count == 2 && bad == 0, $"{areas.Count} surfaces, {areas.Sum(a => Size(a.Corners)):0} m2, {bad} badly shaped");
        int Over((double X, double Z) p) => areas.Count(a => Outline.Contains(a.Corners, p));
        var spots = Enumerable.Range(-80, 160).SelectMany(x => Enumerable.Range(-80, 160).Select(z => (X: MidX + x * 1.13, Z: MidZ + z * 1.13))).Count(p => Over(p) > 1);
        run.Check(spots == 0, $"no ground over other ground ({spots})");
        var own = net.TrackOf(placed);
        (double X, double Z)[] Along(TrackSegment s) => [.. Enumerable.Range(0, (int)s.Part.Length + 1).Select(k => s.Part.At(k / Math.Max(s.Part.Length, 1.0)))];
        var (on, out_) = (own.Where(s => s.Paved == Paving.Dirt).SelectMany(Along).ToList(), own.Where(s => s.Bedded).SelectMany(Along).ToList());
        run.Check(on.Count(p => Over(p) == 0) <= 2 && out_.Count(p => Over(p) > 0) <= 2, $"the spur in the dirt all along ({on.Count(p => Over(p) == 0)} m not), the ballast out of it ({out_.Count(p => Over(p) > 0)} m not)");
        var strips = own.Where(s => s.Paved != Paving.None).Select(s => new PavedStrip(new Trackbed.Piece(s.Part, net.ProfileOf(s), RailsOnly: true, Paved: s.Paved, Beyond: net.BeyondOf(s)))).ToList();
        run.Check(areas.Count(a => PavedStrip.Cut(a.Corners, Outline.Triangles(a.Corners), strips) is not null) == 1, "its rails' strip cut out of the dirt, not the concrete");
    }

    private static void Trains(Run run, IReadOnlyList<BuildingTrack> tracks, double facing)
    {
        var net = Fresh(run, $"trains-{facing:0}");
        net.Begin();
        var lead = net.LayChain((_, _) => 100.0, [TrackPart.Straight((MidX - 900.0, MidZ), (MidX - 700.0, MidZ))], null, null, "Yard")[^1];
        var (at, y, heading) = net.BuildingAtEnd(lead.To, tracks, facing);
        var placed = net.PlaceBuilding(At(at.X, at.Z, heading) with { Y = y!.Value }, tracks);
        var end = net.Nodes.Values.Single(n => TrackNetwork.TakesBuilding(n) && n.Segments[0].Building != 0);
        var (p, way) = TrackNetwork.EndOf(end);
        var on = net.LayChain((_, _) => 100.0, [TrackPart.Straight(p, (p.X + way.X * 200.0, p.Z + way.Z * 200.0))], end, null, "Yard")[0];
        net.End();
        run.Check(lead.To.Segments.Count == 2 && net.IsJoined(placed) && Wrong(net, placed, tracks) is null, $"joined on to a track's end, facing {facing}: {Wrong(net, placed, tracks) ?? "right"}");
        var sim = new Simulation(net);
        var j = net.Junctions.Values.Single();
        var e = net.TurnoutEnds(j).Single();
        // (Which end of it the switch's points are toward: from there it's straight on, or down the spur to its last piece.)
        var spur = net.TrackOf(placed).Where(s => s.Paved == Paving.Dirt).MaxBy(s => Math.Min(s.From.Segments.Count, s.To.Segments.Count) == 1 ? 1 : 0)!;
        var ways = new List<List<TrackSegment>>();
        void Go(Leg leg, List<TrackSegment> gone)
        {
            gone = [.. gone, leg.Segment];
            if (leg.Segment == on || leg.Segment == spur)
                ways.Add(gone);
            else
                foreach (var next in sim.Railway.Branches(leg))
                    Go(next, gone);
        }

        var from = new[] { new Leg(lead, true), new Leg(on, true) };
        foreach (var start in from)
        {
            ways.Clear();
            var first = start.Segment;
            if (first == on)
            {
                // (Back the other way, from the far track.)
                void Back(Leg leg, List<TrackSegment> gone)
                {
                    gone = [.. gone, leg.Segment];
                    if (leg.Segment == lead || leg.Segment == spur)
                        ways.Add(gone);
                    else
                        foreach (var next in sim.Railway.Branches(leg))
                            Back(next, gone);
                }

                Back(new Leg(on, false), []);
            }
            else
                Go(start, []);
            foreach (var route in ways)
            {
                var (over, last) = (new HashSet<TrackSegment>(), route[^1]);
                var set = route.Contains(e.Reverse[0]) ? 1 : 0;
                if (sim.Railway.SetOf(j.Id) != set && sim.Apply(new ThrowCommand(j.Id), 0) is { } why)
                    run.Fail($"switch not thrown: {why}");
                var derailed = "";
                sim.Derailed += (_, _, how, speed) => derailed = $"{how} at {speed:0.0} m/s";
                var placing = sim.Apply(new PlaceCommand([new("es44ah", 0, false, 0.0, "", "")], first.Id, first == lead, 100.0), 0);
                for (var t = 0.0; t < 0.3; t += Step)
                    sim.Advance(Step);
                if (!run.Check(placing is null && sim.Trains.Count == 1, $"an engine placed {placing}"))
                    return;
                var train = sim.Trains[0];
                sim.Apply(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false), 0);
                for (var t = 0.0; t < 200.0 && derailed.Length == 0 && !over.Contains(last); t += Step)
                {
                    Array.Fill(train.Velocity, 4.0);
                    sim.Advance(Step);
                    over.UnionWith(train.Path.Legs.Select(l => l.Segment));
                }

                run.Check(derailed.Length == 0 && over.SetEquals(route), $"run {(last == spur ? "down the spur" : "straight on")}: {over.Count} of {route.Count} pieces, {(derailed.Length == 0 ? "on the rails" : derailed)}");
                sim.Trains.Clear();
            }
        }

        run.Check(net.TrackOf(placed).Contains(spur) && spur.Paved == Paving.Dirt, "the spur's last piece in the dirt");
    }
}
