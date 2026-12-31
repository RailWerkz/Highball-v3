using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The power plant (rw_power_plant: Plans/Buildings-PowerPlant.md), a building that brings a yard of sixteen switches and three spurs: on an empty route,
/// built in memory, the game not started. Placed turned several ways, saved and read back, moved, undone and taken away; its ground clear of
/// its ballast; joined to a track's end by any of its nodes, an engine run every way through it, from both.
public static class PowerPlant
{
    public const string Name = "power-plant";
    private const string Model = "rw_power_plant";
    private const int Switches = 16, Pieces = 47, Sunk = 3, Ends = 3;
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
            Poles(run, buildings, tracks);
            foreach (var model in (string[])[Model, "rw_substation"])
                AutoRamp.Fenced(run, buildings, model, 7, 1, 8);
            Ground(run, buildings, tracks);
            // (The end that goes on the track is the one that turns its front nearest the way asked: each of its ends in turn, the track running east.)
            var facings = tracks.SelectMany(t => new[] { false, true }.Where(t.Open).Select(last => t.End(last).In)).OfType<(double X, double Z)>().Select(w => TrackNetwork.BearingOf((w.Z, w.X))).ToList();
            foreach (var facing in facings)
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
        if (own.Exists(s => s.Bedded != (s.Paved == Paving.None)) || own.Count(s => s.Paved == Paving.Concrete) != tracks.Where(t => t.Paving == Paving.Concrete).Sum(t => t.Parts.Count) || own.Exists(s => s.Paved is Paving.Dirt or Paving.Asphalt))
            return "ballast or concrete";
        if (own.SelectMany(s => (TrackNode[])[s.From, s.To]).FirstOrDefault(n => !n.Held || Math.Abs(n.Y + Crossings.RailTop - b.Y - 0.044) > 0.002) is { } off)
            return $"a node at {off.Y:0.000}";
        var its = net.Junctions.Values.Where(net.IsBuildings).ToList();
        if (its.Count != Switches || !its.TrueForAll(net.Whole))
            return $"{its.Count(net.Whole)} of {its.Count} switches whole";
        var hands = tracks.Where(t => t.Switch is not null).Select(t => t.Switch!.Value.Hand).Order();
        return its.Select(j => j.Hand).Order().SequenceEqual(hands) ? null : "a switch's hand";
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

    /// Its lattice towers: poles of the game's own, wired to one outside it, saved and read back, moved with it, undone and taken away.
    private static void Poles(Run run, BuildingMeshes buildings, IReadOnlyList<BuildingTrack> tracks)
    {
        var its = buildings.PolesOf(Model);
        run.Check(its.Count == 2 && its.All(p => p.Model == "pole_lattice"), $"brings {its.Count} poles: {string.Join(", ", its.Select(p => p.Model))}");
        var net = Fresh(run, "poles");
        net.Begin();
        var placed = net.PlaceBuilding(At(MidX, MidZ, 37.0), tracks, its);
        var outside = net.PlaceObject(new RouteObject { Kind = ObjectKind.Pole, Model = "pole_lattice", X = MidX + 700.0, Y = 100.0, Z = MidZ + 300.0 });
        net.End();
        var own = net.PolesOf(placed);
        string? Off(TrackNetwork n, RouteObject b)
        {
            var (f, poles) = (TrackNetwork.WayOf(b.Heading), n.PolesOf(b).OrderBy(p => p.Id).ToList());
            if (poles.Count != its.Count)
                return $"{poles.Count} poles";
            for (var k = 0; k < its.Count; k++)
                if (Math.Abs(poles[k].X - b.X - f.Z * its[k].X - f.X * its[k].Z) > 0.002 || Math.Abs(poles[k].Z - b.Z + f.X * its[k].X - f.Z * its[k].Z) > 0.002 ||
                    Math.Abs(poles[k].Y - b.Y - its[k].Y) > 0.002 || Math.Abs(Math.IEEERemainder(poles[k].Heading - b.Heading, 360.0)) > 0.06 || poles[k].Tile != Tiles.Under((poles[k].X, poles[k].Z)))
                    return $"pole {k + 1} at {poles[k].X - b.X:0.000}, {poles[k].Y - b.Y:0.000}, {poles[k].Z - b.Z:0.000}, facing {poles[k].Heading:0.0}";
            return null;
        }

        run.Check(Off(net, placed) is null && !net.PolesOf(placed).Contains(outside), $"its poles stand where its model has them: {Off(net, placed) ?? "right"}");
        // (One span kept by the plant's tower, one by the tower outside.)
        net.Begin();
        run.Check(own.TrueForAll(p => net.CanWire(p, outside)), "its towers take a wire from outside");
        net.Wire(own[0], outside);
        net.Wire(outside, net.Objects[own[1].Id]);
        net.End();
        bool Strung(TrackNetwork n) => own.TrueForAll(p => TrackNetwork.Wired(n.Objects[p.Id], n.Objects[outside.Id])) && n.Spans(n.Objects.Values.Select(o => o.Tile).Distinct()).Count() == 2;
        net.Flush();
        var again = new TrackNetwork(Path.Combine(run.Folder, "poles"), Regions.Load(Path.Combine(run.Folder, "poles")));
        again.Open();
        again.ReadAll();
        run.Check(Off(again, placed) is null && Strung(again), $"  saved and read back: {Off(again, placed) ?? "right"}, {(Strung(again) ? "wired" : "not wired")}");
        var next = again.Objects[placed.Id] with { X = MidX + 900.0, Y = 104.0, Heading = 338.0, Tile = Tiles.Under((MidX + 900.0, MidZ)) };
        again.Begin();
        again.Replace(again.Objects[placed.Id], next);
        var moved = again.End()!;
        run.Check(Off(again, next) is null && Strung(again), $"  moved and turned: {Off(again, next) ?? "right"}, {(Strung(again) ? "wired" : "not wired")}");
        again.Undo(moved);
        run.Check(Off(again, placed) is null && Strung(again), $"  undone: {Off(again, placed) ?? "right"}, {(Strung(again) ? "wired" : "not wired")}");
        again.Begin();
        again.DeleteObject(again.Objects[placed.Id]);
        again.End();
        run.Check(again.Objects.Count == 1 && again.Objects[outside.Id].Wires.Length == 0, "  taken away: its poles and their wires with it, the one outside left");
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
        run.Check(areas.Count == 5 && bad == 0, $"{areas.Count} surfaces, {areas.Sum(a => Size(a.Corners)):0} m2, {bad} badly shaped");
        var on = net.TrackOf(placed).Where(s => s.Bedded).SelectMany(s => Enumerable.Range(0, (int)s.Part.Length + 1).Select(k => s.Part.At(k / Math.Max(s.Part.Length, 1.0)))).Count(p => areas.Exists(a => Outline.Contains(a.Corners, p)));
        run.Check(on == 0, $"no ballasted track over its ground ({on} m)");
    }

    /// Every way through it from each of its nodes, to the other one or its end of track.
    private static void Trains(Run run, IReadOnlyList<BuildingTrack> tracks, double facing)
    {
        var net = Fresh(run, $"trains-{facing:0}");
        net.Begin();
        var lead = net.LayChain((_, _) => 100.0, [TrackPart.Straight((MidX - 900.0, MidZ), (MidX - 700.0, MidZ))], null, null, "Yard")[^1];
        var (at, y, heading) = net.BuildingAtEnd(lead.To, tracks, facing);
        var placed = net.PlaceBuilding(At(at.X, at.Z, heading) with { Y = y!.Value }, tracks);
        net.End();
        run.Check(lead.To.Segments.Count == 2 && net.IsJoined(placed) && Wrong(net, placed, tracks) is null, $"joined on to a track's end, facing {facing:0}: {Wrong(net, placed, tracks) ?? "right"}");
        var sim = new Simulation(net);
        var turnouts = net.Junctions.Values.Select(j => (j.Id, Reverse: net.TurnoutEnds(j).Single().Reverse[0])).ToList();
        var ways = new List<List<TrackSegment>>();
        void Go(Leg leg, List<TrackSegment> gone)
        {
            gone = [.. gone, leg.Segment];
            var next = sim.Railway.Branches(leg).ToList();
            if (next.Count == 0)
                ways.Add(gone);
            foreach (var n in next)
                Go(n, gone);
        }

        Go(new Leg(lead, true), []);
        var (over, thrown) = (new HashSet<TrackSegment>(), new HashSet<TrackSegment>());
        var derailed = "";
        sim.Derailed += (_, _, how, speed) => derailed = $"{how} at {speed:0.0} m/s";
        foreach (var route in ways)
        {
            foreach (var (id, reverse) in turnouts)
            {
                var set = route.Contains(reverse) ? 1 : 0;
                if (set == 1)
                    thrown.Add(reverse);
                if (sim.Railway.SetOf(id) != set && sim.Apply(new ThrowCommand(id), 0) is { } why)
                    run.Fail($"switch not thrown: {why}");
            }

            derailed = "";
            var placing = sim.Apply(new PlaceCommand([new("es44ah", 0, false, 0.0, "", "")], lead.Id, true, 100.0), 0);
            for (var t = 0.0; t < 0.3; t += Step)
                sim.Advance(Step);
            if (placing is not null || sim.Trains.Count != 1)
            {
                run.Fail($"no engine placed: {placing}");
                return;
            }

            var (train, gone) = (sim.Trains[0], new HashSet<TrackSegment>());
            sim.Apply(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false), 0);
            for (var t = 0.0; t < 600.0 && derailed.Length == 0 && !gone.Contains(route[^1]); t += Step)
            {
                Array.Fill(train.Velocity, Speed);
                sim.Advance(Step);
                gone.UnionWith(train.Path.Legs.Select(l => l.Segment));
            }

            over.UnionWith(gone);
            run.Check(derailed.Length == 0 && gone.SetEquals(route), $"  a way {route.Sum(s => s.Part.Length):0} m long: {gone.Count} of {route.Count} pieces, {(derailed.Length == 0 ? "on the rails" : derailed)}");
            sim.Trains.Clear();
        }

        run.Note($"  {ways.Count} ways from there: {net.TrackOf(placed).Count(over.Contains)} of its {net.TrackOf(placed).Count} pieces run over, {thrown.Count} switches run set over");
    }
}
