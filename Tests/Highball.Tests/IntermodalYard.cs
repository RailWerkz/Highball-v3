using System.Reflection;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The intermodal yard (rw_intermodal_yard: Plans/Intermodal-Yard.md), a building that brings switches: on an empty route, built in memory,
/// the game not started. Placed turned several ways over tiles' edges, joined at either end, saved and read back, moved, undone, redone and
/// taken away, its six switches with it each time; its pavement round its tracks; every way through it, and an engine run through each.
public static class IntermodalYard
{
    public const string Name = "intermodal-yard";
    private const string Model = "rw_intermodal_yard";
    private const double Step = 0.05;
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly Tile Home = new(500, 216);
    private static readonly double MidX = (Home.I + 0.5) * Tiles.Size, MidZ = -(Home.J + 0.5) * Tiles.Size;

    public static int Check()
    {
        var run = new Run(Name);
        try
        {
            using var buildings = new BuildingMeshes();
            var tracks = buildings.TracksOf(Model);
            run.Check(tracks.Count(t => t.Switch is not null) == 6 && tracks.Count(t => t.Paved) == 4 && tracks.Sum(t => (t.Open(false) ? 1 : 0) + (t.Open(true) ? 1 : 0)) == 2,
                $"its {tracks.Count} pieces of track: 6 switches, 4 tracks in concrete, 2 ends open");
            foreach (var t in tracks)
                foreach (var (a, b) in t.Parts.Zip(t.Parts.Skip(1)))
                    if (a.DirectionAt(1.0) is var p && b.DirectionAt(0.0) is var q && p.X * q.X + p.Z * q.Z < 0.9999999)
                        run.Fail($"a kink in {t}");
            Kept(run, tracks);
            Joined(run, tracks);
            Pavement(run, buildings, tracks);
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

    /// What's wrong with it where a building's placed; none where it's all as the model has it.
    private static string? Wrong(TrackNetwork net, RouteObject b, IReadOnlyList<BuildingTrack> tracks)
    {
        var own = net.TrackOf(b);
        var front = TrackNetwork.WayOf(b.Heading);
        if (Math.Abs(own.Sum(s => s.Part.Length) - tracks.Sum(t => t.Parts.Sum(p => p.Length))) > 0.1)
            return $"{own.Sum(s => s.Part.Length):0.0} m of track";
        if (own.Exists(s => s.Bedded != (s.Paved == Paving.None)))
            return "ballast";
        var nodes = own.SelectMany(s => (TrackNode[])[s.From, s.To]).Distinct().ToList();
        if (nodes.Find(n => !n.Held || Math.Abs(n.Y + Crossings.RailTop - b.Y - 0.044) > 0.002) is { } off)
            return $"a node at {off.Y:0.000}";
        var its = net.Junctions.Values.Where(net.IsBuildings).ToList();
        if (its.Count != 6 || !its.TrueForAll(net.Whole))
            return $"{its.Count} switches";
        foreach (var t in tracks.Where(t => t.Switch is not null))
        {
            var p = t.At((b.X, b.Z), front)[0];
            var j = its.Find(j => Math.Abs(net.WhereIs(j).X - p.From.X) + Math.Abs(net.WhereIs(j).Z - p.From.Z) < 0.02);
            if (j is null || j.Number != t.Switch!.Value.Number || j.Hand != t.Switch.Value.Hand)
                return $"no switch at {p.From}";
            // (Its route goes off to its hand, from a straight on that is.)
            var (points, normal, reverse, _) = net.TurnoutEnds(j).Single();
            var (toe, on, out_) = (points.Segments.Single(s => s != normal[0] && s != reverse[0]), TrackNetwork.Leaving(normal[0], points), reverse[0].Part.At(0.5));
            var back = TrackNetwork.Leaving(toe, points);
            var side = JunctionGeometry.SideOf(on, j.Hand);
            if (on.X * back.X + on.Z * back.Z > -0.99999 || (out_.X - points.X) * side.X + (out_.Z - points.Z) * side.Z < 0.05 || net.Relayable(j) || j.Tile != Tiles.Under((points.X, points.Z)))
                return $"switch {j.Id} is {j.Hand}, its route on another side, or its track not straight on";
        }

        return null;
    }

    private static int Open(TrackNetwork net) => net.Nodes.Values.Count(TrackNetwork.TakesBuilding);

    private static void Kept(Run run, IReadOnlyList<BuildingTrack> tracks)
    {
        foreach (var heading in new[] { 0.0, 37.0, 90.0, 148.85, 251.0 })
        {
            var name = $"kept-{heading:0}";
            var net = Fresh(run, name);
            net.Begin();
            var placed = net.PlaceBuilding(At((Home.I + 1) * Tiles.Size + 60.0, MidZ + 300.0, heading), tracks);
            var laid = net.End()!;
            run.Check(Wrong(net, placed, tracks) is not { } w && Open(net) == 2, $"placed at {heading}: {Wrong(net, placed, tracks) ?? "right"}, {Open(net)} ends open");
            net.Flush();
            var again = new TrackNetwork(Path.Combine(run.Folder, name), Regions.Load(Path.Combine(run.Folder, name)));
            again.Open();
            again.ReadAll();
            run.Check(Wrong(again, placed, tracks) is null && Open(again) == 2, $"  saved and read back: {Wrong(again, placed, tracks) ?? "right"}");
            var was = again.Junctions.Keys.Order().ToList();
            // (One thrown and named as it stands: kept as it's moved.)
            var one = again.Junctions[was[2]];
            again.Begin();
            again.Replace(one, one with { Set = 1, Name = "RAMP" });
            again.End();
            var next = placed with { X = MidX + 11.0, Y = 104.0, Heading = heading + 101.0, Tile = Tiles.Under((MidX + 11.0, placed.Z)) };
            again.Begin();
            again.Replace(placed, next);
            var moved = again.End()!;
            bool Same() => again.Junctions.Keys.Order().SequenceEqual(was) && again.Junctions[one.Id] is { Set: 1, Name: "RAMP" };
            run.Check(Wrong(again, next, tracks) is null && Open(again) == 2 && Same(), $"  moved and turned: {Wrong(again, next, tracks) ?? "right"}");
            again.Undo(moved);
            run.Check(Wrong(again, placed, tracks) is null && Same(), $"  undone: {Wrong(again, placed, tracks) ?? "right"}");
            again.Redo(moved);
            run.Check(Wrong(again, next, tracks) is null && Same(), $"  redone: {Wrong(again, next, tracks) ?? "right"}");
            again.Begin();
            again.DeleteObject(next);
            var gone = again.End()!;
            run.Check(again.Segments.Count == 0 && again.Nodes.Count == 0 && again.Junctions.Count == 0, "  taken away: its track and switches with it");
            again.Undo(gone);
            run.Check(Wrong(again, next, tracks) is null && Same(), $"  and back: {Wrong(again, next, tracks) ?? "right"}");
            net.Undo(laid);
            run.Check(net.Segments.Count == 0 && net.Junctions.Count == 0, "  placing it undone");
        }
    }

    /// The yard on from a track's end, by each of its ends; then track laid on from the other.
    private static TrackNetwork Through(Run run, string name, IReadOnlyList<BuildingTrack> tracks, double facing, out RouteObject placed, out TrackSegment west, out TrackSegment east)
    {
        var net = Fresh(run, name);
        net.Begin();
        west = net.LayChain((_, _) => 100.0, [TrackPart.Straight((MidX - 900.0, MidZ), (MidX - 700.0, MidZ))], null, null, "Yard")[^1];
        var (at, y, heading) = net.BuildingAtEnd(west.To, tracks, facing);
        placed = net.PlaceBuilding(At(at.X, at.Z, heading) with { Y = y!.Value }, tracks);
        var end = net.Nodes.Values.Single(n => TrackNetwork.TakesBuilding(n) && n.Segments[0].Building != 0);
        var (p, way) = TrackNetwork.EndOf(end);
        east = net.LayChain((_, _) => 100.0, [TrackPart.Straight(p, (p.X + way.X * 200.0, p.Z + way.Z * 200.0))], end, null, "Yard")[0];
        net.End();
        return net;
    }

    private static void Joined(Run run, IReadOnlyList<BuildingTrack> tracks)
    {
        foreach (var facing in new[] { 90.0, 270.0 })
        {
            var net = Through(run, $"joined-{facing:0}", tracks, facing, out var placed, out var west, out _);
            run.Check(west.To.Segments.Count == 2 && Math.Abs(net.NodeHeight(west.To) - 100.0) < 0.001 && net.IsJoined(placed) && Wrong(net, placed, tracks) is null && Open(net) == 2,
                $"on from a track's end, facing {facing}: joined, level, {Wrong(net, placed, tracks) ?? "right"}");
        }
    }

    private static void Pavement(Run run, BuildingMeshes buildings, IReadOnlyList<BuildingTrack> tracks)
    {
        var net = Fresh(run, "pavement");
        var roads = new RoadNetwork(Path.Combine(run.Folder, "pavement"), Regions.Load(Path.Combine(run.Folder, "pavement")));
        net.Begin();
        var placed = net.PlaceBuilding(At(MidX, MidZ, 148.85), tracks);
        roads.Begin();
        roads.FollowBuildings(net.End()!, buildings.SurfacesOf);
        roads.End();
        var areas = roads.Areas.Values.ToList();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double Size((double X, double Y, double Z)[] ring) => Math.Abs(Enumerable.Range(0, ring.Length).Sum(k => ring[k] is var a && ring[(k + 1) % ring.Length] is var b ? (a.X - MidX) * (b.Z - MidZ) - (b.X - MidX) * (a.Z - MidZ) : 0.0)) * 0.5;
        double Of((int A, int B, int C) t, (double X, double Y, double Z)[] r) => Size([r[t.A], r[t.B], r[t.C]]);
        var bad = areas.Where(a => Math.Abs(Outline.Triangles(a.Corners).Sum(t => Of((t.Item1, t.Item2, t.Item3), a.Corners)) - Size(a.Corners)) > 0.5).ToList();
        run.Check(areas.Count == buildings.SurfacesOf(Model).Count && bad.Count == 0, $"{areas.Count} surfaces, {areas.Sum(a => Size(a.Corners)):0} m2, {bad.Count} badly shaped");
        // (No spot under two of them; and no ballasted track's ties under any.)
        int Over((double X, double Z) p) => areas.Count(a => Outline.Contains(a.Corners, p));
        var (twice, bare) = (0, 0);
        var front = TrackNetwork.WayOf(placed.Heading);
        (double X, double Z) World(double x, double z) => (placed.X + front.Z * x + front.X * z, placed.Z - front.X * x + front.Z * z);
        for (var x = -230.3; x < 80.0; x += 4.1)
            for (var z = -420.7; z < 790.0; z += 4.3)
                if (Over(World(x, z)) is var n && n > 1)
                    twice++;
        for (var z = -340.0; z < 425.0; z += 3.7)
            if (Over(World(-15.0, z)) == 0)
                bare++;
        run.Check(twice == 0 && bare == 0, $"no pavement over other pavement ({twice}), no gap along the rows ({bare})");
        var worst = net.TrackOf(placed).Where(s => s.Bedded).SelectMany(s => Enumerable.Range(0, (int)s.Part.Length + 1).SelectMany(k =>
        {
            var t = k / Math.Max(s.Part.Length, 1.0);
            var (p, d) = (s.Part.At(t), s.Part.DirectionAt(t));
            return new[] { -2.0, 0.0, 2.0 }.Select(o => (X: p.X - d.Z * o, Z: p.Z + d.X * o));
        })).Count(p => Over(p) > 0);
        run.Check(worst <= 12, $"ballasted track clear of the pavement, but where it meets it ({worst} places)");
        var strips = net.TrackOf(placed).Where(s => s.Paved != Paving.None).Select(s => new PavedStrip(new Trackbed.Piece(s.Part, net.ProfileOf(s), RailsOnly: true, Paved: s.Paved, Beyond: net.BeyondOf(s)))).ToList();
        var cut = areas.Count(a => PavedStrip.Cut(a.Corners, Outline.Triangles(a.Corners), strips) is not null);
        run.Check(cut == 10, $"the tracks' strips cut out of {cut} surfaces (three tracks' worth, three sheets each, and the asphalt one's end crosses into), in {clock.ElapsedMilliseconds} ms with the rest");
    }

    private static void Trains(Run run, IReadOnlyList<BuildingTrack> tracks)
    {
        var net = Through(run, "trains", tracks, 90.0, out var placed, out var west, out var east);
        var sim = new Simulation(net);
        run.Check(net.Junctions.Values.All(net.Whole), "its switches whole with track laid on");
        // (Every way through from the west: at each switch met by its points, both ways.)
        var ways = new List<List<TrackSegment>>();
        void On(Leg leg, List<TrackSegment> gone)
        {
            gone = [.. gone, leg.Segment];
            if (leg.Segment == east)
            {
                ways.Add(gone);
                return;
            }

            foreach (var next in sim.Railway.Branches(leg))
                On(next, gone);
        }

        On(new Leg(west, true), []);
        run.Check(ways.Count == 4 && ways.TrueForAll(w => w.Count(s => s.Paved != Paving.None) > 0), $"{ways.Count} ways through from end to end: {string.Join(", ", ways.Select(w => $"{w.Sum(s => s.Part.Length):0} m"))}");

        foreach (var way in ways)
        {
            var on = way.ToHashSet();
            var thrown = 0;
            foreach (var j in net.Junctions.Values.ToList())
                if (net.TurnoutEnds(j).Single() is var e && (on.Contains(e.Normal[0]) || on.Contains(e.Reverse[0])) && sim.Railway.SetOf(j.Id) != (on.Contains(e.Reverse[0]) ? 1 : 0))
                    if (sim.Apply(new ThrowCommand(j.Id), 0) is { } why)
                        run.Fail($"switch {j.Id} not thrown: {why}");
                    else
                        thrown++;
            var derailed = "";
            sim.Derailed += (_, _, how, speed) => derailed = $"{how} at {speed:0.0} m/s";
            var placing = sim.Apply(new PlaceCommand([new("es44ah", 0, false, 0.0, "", "")], west.Id, true, 100.0), 0);
            for (var t = 0.0; t < 0.3; t += Step)
                sim.Advance(Step);
            if (!run.Check(placing is null && sim.Trains.Count == 1, $"an engine placed {placing}"))
                return;
            var train = sim.Trains[0];
            sim.Apply(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false), 0);
            var over = new HashSet<TrackSegment>();
            for (var t = 0.0; t < 400.0 && derailed.Length == 0 && !over.Contains(east); t += Step)
            {
                Array.Fill(train.Velocity, 6.0);
                sim.Advance(Step);
                over.UnionWith(train.Path.Legs.Select(l => l.Segment));
            }

            run.Check(derailed.Length == 0 && over.SetEquals(on), $"run through at 13 mph, {thrown} switches thrown, {over.Count} of {on.Count} pieces, {(derailed.Length == 0 ? "on the rails" : derailed)}");
            sim.Trains.Clear();
        }
    }
}
