using System.Reflection;
using Highball.World;

namespace Highball.Tests;

/// The steel service center's own track (rw_steelcenter_open: one end closed inside it), on an empty route of its own: placed on its
/// own and on from a track's end (set to face either way), moved, undone and redone, saved and read back, its closed end taking no
/// track; the car shop's, with none closed, as before; the lumber yard's, curved and in concrete (Yard); and a tile's reach (PlacedModels) covering the building at a tile's corner.
public static class SteelCenterTrack
{
    public const string Name = "steel-center-track";
    private const string Model = "rw_steelcenter_open";
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    private static readonly Tile Home = new(500, 216);
    private static readonly double MidX = (Home.I + 0.5) * Tiles.Size, MidZ = -(Home.J + 0.5) * Tiles.Size;

    public static int Check()
    {
        var run = new Run(Name);
        try
        {
            Checks(run);
        }
        catch (Exception e)
        {
            run.Fail($"Threw: {e}");
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    internal static TrackNetwork Fresh(Run run, string name)
    {
        var folder = Path.Combine(run.Folder, name);
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        // (One region, over all of it: a route's files are found by its regions.)
        Directory.CreateDirectory(Path.Combine(folder, "All"));
        File.WriteAllText(Path.Combine(folder, "Regions.xml"), "<Regions><Region Name=\"All\" Folder=\"All\" /></Regions>");
        File.WriteAllText(Path.Combine(folder, "All", "Region.xml"), "<Region><Outline><Ring>-9e6,-9e6 9e6,-9e6 9e6,9e6 -9e6,9e6 -9e6,-9e6</Ring></Outline></Region>");
        return new TrackNetwork(folder, Regions.Load(folder));
    }

    private static RouteObject At(string model, double x, double z, double heading) => new() { Kind = ObjectKind.Structure, Model = model, X = x, Y = 100.0, Z = z, Heading = heading };

    private static void Checks(Run run)
    {
        using var buildings = new BuildingMeshes();
        var tracks = buildings.TracksOf(Model);
        run.Check(tracks is [{ Closed0: true, Closed1: false } only] && Math.Abs(only.Z1 - only.Z0 - 81.085) < 0.01, $"the model's track: {string.Join("; ", tracks)}");
        var shop = buildings.TracksOf("rw_carshop_open");
        run.Check(shop.Count == 2 && shop.All(t => !t.Closed0 && !t.Closed1), $"the car shop's: {shop.Count}, none closed");
        var warehouse = buildings.TracksOf("rw_warehouse_open");
        run.Check(warehouse is [{ } spur] && spur.Closed0 != spur.Closed1, $"the boxcar warehouse's, one end closed: {string.Join("; ", warehouse)}");
        var spurs = Fresh(run, "warehouse");
        spurs.Begin();
        var stood = spurs.PlaceBuilding(At("rw_warehouse_open", MidX, MidZ, 0.0), warehouse);
        spurs.End();
        run.Check(spurs.TrackOf(stood).Count > 0 && spurs.Nodes.Values.Count(n => n.Closed) == 1 && spurs.Nodes.Values.Count(TrackNetwork.TakesTrack) == 1,
            $"the warehouse placed: {spurs.TrackOf(stood).Count} pieces of track, one end to lay on from");

        // The dumper house, its track right through it: an end to lay on from each side; the power plant's other pieces bring none.
        var dumper = buildings.TracksOf("rw_dumper_house");
        var dumps = Fresh(run, "dumper");
        dumps.Begin();
        var dumped = dumps.PlaceBuilding(At("rw_dumper_house", MidX, MidZ, 0.0), dumper);
        dumps.End();
        run.Check(dumper is [{ Closed0: false, Closed1: false }] && dumps.TrackOf(dumped).Count > 0 && dumps.Nodes.Values.Count(TrackNetwork.TakesTrack) == 2,
            $"the dumper house placed: {string.Join("; ", dumper)}, an end each side to lay on from");
        string[] trackless = ["stacker_blue", "stacker_rust", "plant_shop", "long_shed", "relay_house", "oil_tanks", "ash_silo", "transformer", "generator_set", "substation", "intermodal_garage", "intermodal_canopy"];
        run.Check(trackless.All(n => buildings.FootprintOf($"rw_{n}") is not null && buildings.TracksOf($"rw_{n}").Count == 0), "the plant's and intermodal yard's other pieces: a footprint each, no track");

        // On its own, across a tile's edge: saved, read back.
        var network = Fresh(run, "alone");
        network.Begin();
        var edge = (Home.I + 1) * Tiles.Size;
        var placed = network.PlaceBuilding(At(Model, edge - 140.0, MidZ, 90.0), tracks);
        network.End();
        var own = network.TrackOf(placed);
        var closed = network.Nodes.Values.Where(n => n.Closed).ToList();
        run.Check(own.Count == 2 && closed.Count == 1 && network.Nodes.Values.Count(TrackNetwork.TakesTrack) == 1, $"across a tile's edge: {own.Count} pieces, {closed.Count} end closed, one open");
        run.Check(Math.Abs(closed[0].X - (placed.X + tracks[0].Z0)) < 0.01, "the closed end is the one inside");
        run.Check(!TrackNetwork.TakesBuilding(closed[0]) && !TrackNetwork.TakesBufferStop(closed[0]) && network.PlanTurnoutAt(closed[0], 9, Hand.Left, Hand.Left, 4.0) is null,
            "nothing's offered at it: no building, buffer stop or turnout");
        network.Flush();
        var again = new TrackNetwork(Path.Combine(run.Folder, "alone"), Regions.Load(Path.Combine(run.Folder, "alone")));
        again.Open();
        again.ReadAll();
        run.Check(again.Nodes.Values.Count(n => n.Closed) == 1 && again.Nodes.TryGetValue(closed[0].Id, out var kept) && kept.Closed && again.Nodes.Count == network.Nodes.Count, "read back: the same end closed");

        // Moved and turned, undone, redone.
        network.Begin();
        network.Replace(placed, placed with { X = MidX, Heading = 37.0, Tile = Home });
        var change = network.End()!;
        var way = TrackNetwork.WayOf(37.0);
        bool There() => network.Nodes.Values.Where(n => n.Closed).ToList() is [var n] && TrackNetwork.IsFreeEnd(n) &&
                        Math.Abs((n.X - MidX) * way.X + (n.Z - MidZ) * way.Z - tracks[0].Z0) < 0.01;
        run.Check(There(), "moved and turned: closed end still the one inside");
        network.Undo(change);
        run.Check(network.Nodes.Values.Count(n => n.Closed) == 1 && !There(), "undone: back where it was, closed");
        network.Redo(change);
        run.Check(There(), "redone: closed");

        // On from a track's end, set to face each way: joined at its open end both times.
        foreach (var round in new[] { false, true })
        {
            network = Fresh(run, $"joined-{round}");
            network.Begin();
            var laid = network.LayChain((_, _) => 100.0, [TrackPart.Straight((MidX - 300.0, MidZ), (MidX - 100.0, MidZ))], null, null, "Yard");
            var end = laid[^1].To;
            var (at, y, heading) = network.BuildingAtEnd(end, tracks, round ? 270.0 : 90.0);
            var there = network.PlaceBuilding(At(Model, at.X, at.Z, heading) with { Y = y!.Value }, tracks);
            network.End();
            run.Check(end.Segments.Count == 2 && !end.Closed && network.Nodes.Values.Count(n => n.Closed) == 1 && network.IsJoined(there), $"on from a track's end (round {round}): joined at its open end");
        }

        network = Fresh(run, "shop");
        network.Begin();
        network.PlaceBuilding(At("rw_carshop_open", MidX, MidZ, 0.0), shop);
        network.End();
        run.Check(network.Nodes.Values.Count(TrackNetwork.TakesTrack) == 4 && network.Nodes.Values.All(n => !n.Closed), "the car shop: four open ends, as before");

        Yard(run, buildings.TracksOf("rw_lumberyard"));
        Shed(run, buildings.TracksOf("rw_engine_shed"));
        Plant(run, buildings);
        Edges(run, buildings);
        Surfaces(run, buildings);
        Under(run, buildings);

        // At a tile's corner: what the tile's taken to reach covers every point of it.
        var models = typeof(BuildingMeshes).GetField("_placed", Any)!.GetValue(buildings)!;
        var corner = At(Model, Home.I * Tiles.Size + 1.0, -Home.J * Tiles.Size - 1.0, 45.0) with { Tile = Home, Id = 1 };
        foreach (var (o, far) in new[] { (corner, true), (corner with { X = MidX, Z = MidZ }, false) })
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var built = typeof(PlacedModels).GetMethod("Build", Any)!.Invoke(models, [Home, new List<RouteObject> { o }, 0])!;
            var radius = (float)built.GetType().GetProperty("Radius")!.GetValue(built)!;
            run.Check(far ? radius is > 1600f and < 1700f : Math.Abs(radius - 1536f) < 0.1f, $"a tile's reach, the building {(far ? "at its corner" : "in its middle")}: {radius:0} m (built in {watch.ElapsedMilliseconds} ms)");
        }
    }

    /// The engine shed's two tracks, straight and in concrete: a node at each end, and joined on from a track's end, set to face either way.
    private static void Shed(Run run, IReadOnlyList<BuildingTrack> tracks)
    {
        run.Check(tracks.Count == 2 && tracks.All(t => t.Paved && !t.Closed0 && !t.Closed1 && Math.Abs(t.Z1 - t.Z0 - 59.706) < 0.01), $"the engine shed's: {string.Join("; ", tracks)}");
        var network = Fresh(run, "shed");
        network.Begin();
        network.PlaceBuilding(At("rw_engine_shed", MidX, MidZ, 0.0), tracks);
        network.End();
        run.Check(network.Nodes.Values.Count(TrackNetwork.TakesTrack) == 4, "the engine shed placed: four open ends");
        foreach (var round in new[] { false, true })
        {
            network = Fresh(run, $"shed-{round}");
            network.Begin();
            // (Two tracks, as far apart as the shed's: both joined.)
            var apart = Math.Abs(tracks[1].X - tracks[0].X);
            var ends = new[] { 0.0, apart }.Select(z => network.LayChain((_, _) => 100.0, [TrackPart.Straight((MidX - 300.0, MidZ + z), (MidX - 100.0, MidZ + z))], null, null, "Yard")[^1].To).ToList();
            var (at, _, heading) = network.BuildingAtEnd(ends[0], tracks, round ? 270.0 : 90.0);
            network.PlaceBuilding(At("rw_engine_shed", at.X, at.Z, heading), tracks);
            network.End();
            run.Check(ends.All(e => e.Segments.Count == 2), $"the engine shed on from two tracks' ends (round {round}): both joined");
        }
        var guide = TrackNetwork.BuildingOnGuide((q, reach) => Math.Abs(q.Z - MidZ) <= reach ? ((q.X, MidZ), (1.0, 0.0)) : null, (MidX, MidZ + 1.0), 5.0, tracks, 90.0);
        run.Check(guide is var (on, way) && tracks.Any(t => Math.Abs(t.At(on, TrackNetwork.WayOf(way))[0].From.Z - MidZ) < 0.01), "the engine shed along a track guide: a track of its on it");
    }

    /// The passenger station's track: a No. 11 switch in it, the second track off it running on beside the first, on ties and ballast, three open ends;
    /// placed turned several ways, and joined on from a track's end, an engine run through the switch each way.
    private static void Station(Run run, BuildingMeshes buildings)
    {
        const string station = "rw_station_pontiac";
        var tracks = buildings.TracksOf(station);
        run.Check(tracks.Count == 3 && tracks.All(t => t.Bedded && !t.Paved && t.Rise == 0.0) && tracks[2].Switch is { Number: 11, Hand: Hand.Right, Stand: Hand.Right }, "the station's: three pieces, on ballast, the third off a No. 11 to the right");
        foreach (var t in tracks)
            foreach (var (a, b) in t.Parts.Zip(t.Parts.Skip(1)))
                if (a.DirectionAt(1.0) is var p && b.DirectionAt(0.0) is var q && p.X * q.X + p.Z * q.Z < 0.9999999)
                    run.Fail($"a kink in {t}");
        var (first, second) = (tracks[1].End(true), tracks[2].End(true));
        run.Check(Math.Abs(first.At.X - second.At.X - 13.0 * 0.3048) < 0.01 && Math.Abs(first.At.Z - second.At.Z) < 0.01 && Math.Abs(second.In.X) < 0.0005, $"the second ends beside the first, {(first.At.X - second.At.X) / 0.3048:0.00} ft off it, going the same way");
        foreach (var heading in new[] { 0.0, 37.0, 200.0 })
        {
            var net = Fresh(run, $"station-{heading:0}");
            net.Begin();
            var placed = net.PlaceBuilding(At(station, (Home.I + 1) * Tiles.Size + 20.0, MidZ, heading), tracks);
            net.End();
            run.Check(net.Nodes.Values.Count(TrackNetwork.TakesTrack) == 3 && net.TrackOf(placed).All(s => s.Bedded) && net.Junctions.Values.ToList() is [{ Number: 11 } j] && net.Whole(j), $"the station placed at {heading}: three open ends, its switch whole");
        }

        var on = Fresh(run, "station-joined");
        on.Begin();
        var west = on.LayChain((_, _) => 100.0, [TrackPart.Straight((MidX - 300.0, MidZ), (MidX - 100.0, MidZ))], null, null, "Yard")[^1];
        var (at, y, way) = on.BuildingAtEnd(west.To, [tracks[0]], 90.0);
        var its = on.PlaceBuilding(At(station, at.X, at.Z, way) with { Y = y!.Value }, tracks);
        on.End();
        run.Check(west.To.Segments.Count == 2 && on.IsJoined(its), "the station joined on from a track's end");
        var points = on.TurnoutEnds(on.Junctions.Values.Single()).Single();
        foreach (var (name, set, last) in new[] { ("straight", 0, points.Normal[^1]), ("off to the second track", 1, points.Reverse[^1]) })
        {
            var sim = new Highball.Sim.Simulation(on);
            var derailed = "";
            sim.Derailed += (_, _, how, speed) => derailed = $"{how} at {speed:0.0} m/s";
            if (set != sim.Railway.SetOf(on.Junctions.Keys.Single()) && sim.Apply(new Highball.Sim.ThrowCommand(on.Junctions.Keys.Single()), 0) is { } why)
                run.Fail($"not thrown: {why}");
            var placing = sim.Apply(new Highball.Sim.PlaceCommand([new("es44ah", 0, false, 0.0, "", "")], west.Id, true, 100.0), 0);
            for (var t = 0.0; t < 0.3; t += 0.05)
                sim.Advance(0.05);
            if (!run.Check(placing is null && sim.Trains.Count == 1, $"an engine placed {placing}"))
                return;
            var train = sim.Trains[0];
            sim.Apply(new Highball.Sim.HandbrakesCommand(train.Id, Highball.Sim.HandbrakesCommand.AllCars, false), 0);
            var there = false;
            for (var t = 0.0; t < 60.0 && derailed.Length == 0 && !there; t += 0.05)
            {
                Array.Fill(train.Velocity, 5.0);
                sim.Advance(0.05);
                there = train.Path.Legs.Any(l => l.Segment == last);
            }

            run.Check(there && derailed.Length == 0, $"an engine through the station, {name} {derailed}");
        }
    }

    /// The bulk plant's two tracks, each in two halves, straight, on ties and ballast, along its x: a node at each end, as high as the route's own track; joined on from two
    /// tracks' ends, by either end; its one surface.
    private static void Plant(Run run, BuildingMeshes buildings)
    {
        const string plant = "rw_bulk_plant";
        var tracks = buildings.TracksOf(plant);
        run.Check(tracks.Count == 4 && tracks.All(t => t.Bedded && !t.Paved && t.Rise == 0.0 && t.Open(false) != t.Open(true) && t.Parts is [{ IsStraight: true } p] && Math.Abs(p.Length - 56.388) < 0.01), "the bulk plant's: two tracks in halves, on ballast, open at their far ends");
        run.Check(buildings.SurfacesOf(plant) is [{ Corners.Length: 4 }], "the bulk plant's yard: one surface, four corners");
        Station(run, buildings);
        foreach (var heading in new[] { 0.0, 37.0, 200.0 })
        {
            var network = Fresh(run, $"plant-{heading:0}");
            network.Begin();
            var placed = network.PlaceBuilding(At(plant, (Home.I + 1) * Tiles.Size + 20.0, MidZ, heading), tracks);
            network.End();
            var own = network.TrackOf(placed);
            run.Check(network.Nodes.Values.Count(TrackNetwork.TakesTrack) == 4 && Math.Abs(own.Sum(s => s.Part.Length) - 2 * 112.776) < 0.05 && own.All(s => s.Paved == Paving.None && s.Bedded) &&
                network.Nodes.Values.All(n => Math.Abs(n.Y - placed.Y) < 0.002), $"the bulk plant placed at {heading}: four open ends, {own.Sum(s => s.Part.Length):0.0} m of track, level with the route's");
        }

        foreach (var round in new[] { false, true })
        {
            var network = Fresh(run, $"plant-joined-{round}");
            network.Begin();
            var apart = Math.Abs(tracks[2].Parts[0].From.Z - tracks[0].Parts[0].From.Z);
            // (The other track's on the side its second is, whichever end's joined.)
            var joined = new[] { -apart, apart }.Select((side, k) =>
            {
                var z = MidZ + 400.0 * k;
                var ends = new[] { 0.0, side }.Select(d => network.LayChain((_, _) => 100.0, [TrackPart.Straight((MidX - 300.0, z + d), (MidX - 100.0, z + d))], null, null, "Yard")[^1].To).ToList();
                var (at, _, heading) = network.BuildingAtEnd(ends[0], tracks, round ? 180.0 : 0.0);
                network.PlaceBuilding(At(plant, at.X, at.Z, heading), tracks);
                return ends.Count(e => e.Segments.Count == 2);
            }).ToList();
            network.End();
            run.Check(joined.TrueForAll(n => n >= 1) && joined.Contains(2), $"the bulk plant on from two tracks' ends (round {round}): {string.Join(" and ", joined)} joined, the tracks to either side");
        }
    }

    /// A slab's sloped edge where track in concrete ends on it, or goes on out past it, whichever way it's turned: left to the track's own,
    /// as wide as it is and no more.
    private static void Edges(Run run, BuildingMeshes buildings)
    {
        foreach (var model in new[] { "rw_engine_shed", "rw_lumberyard" })
            foreach (var on in new[] { false, true })
            {
                var (across, wrong) = (0, new List<string>());
                foreach (var heading in new[] { 0.0, 17.3, 37.0, 88.7, 122.4, 200.0, 251.9, 333.3 })
                {
                    var name = $"edges-{model}-{on}-{heading:0}";
                    var network = Fresh(run, name);
                    var roads = new RoadNetwork(Path.Combine(run.Folder, name), Regions.Load(Path.Combine(run.Folder, name)));
                    network.Begin();
                    var placed = network.PlaceBuilding(At(model, MidX + heading * 0.137, MidZ - heading * 0.071, heading), buildings.TracksOf(model));
                    var ends = network.Nodes.Values.Where(TrackNetwork.TakesTrack).Select(n => (X: n.X, Z: n.Z, Way: TrackNetwork.EndOf(n).Out)).ToList();
                    var change = network.End()!;
                    roads.Begin();
                    roads.FollowBuildings(change, buildings.SurfacesOf);
                    roads.End();
                    var pieces = network.TrackOf(placed).Select(s => new Trackbed.Piece(s.Part, network.ProfileOf(s), RailsOnly: true, Paved: s.Paved, Beyond: network.BeyondOf(s))).ToList();
                    // (On past each end, paved too: 40 m of it as high.)
                    if (on)
                        pieces.AddRange(ends.Select(e => pieces[0] with { Part = TrackPart.Straight((e.X, e.Z), (e.X + e.Way.X * 40.0, e.Z + e.Way.Z * 40.0)) }).ToList());
                    var strips = pieces.Select(p => new PavedStrip(p)).ToList();
                    foreach (var area in roads.Areas.Values)
                    {
                        var ring = area.Corners;
                        if (PavedStrip.Cut(ring, Outline.Triangles(ring), strips) is not { } cut)
                            continue;
                        for (var k = 0; k < ring.Length; k++)
                        {
                            var (a, b) = (ring[k], ring[(k + 1) % ring.Length]);
                            var length = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));
                            var off = Outline.Off(ring, k);
                            // (Those along the track's middle aren't its end's.)
                            var its = ends.Where(e => Math.Abs((e.X - a.X) * off.X + (e.Z - a.Z) * off.Z) < 0.02 && Math.Abs(e.Way.X * off.X + e.Way.Z * off.Z) > 0.9)
                                .Select(e => ((e.X - a.X) * (b.X - a.X) + (e.Z - a.Z) * (b.Z - a.Z)) / length)
                                .Select(s => Math.Min(s + PavedStrip.Half, length) - Math.Max(s - PavedStrip.Half, 0.0)).Where(w => w > 0.0).ToList();
                            if (its.Count == 0)
                                continue;
                            across += its.Count;
                            var drawn = cut.Clear(a, b, off).Sum(c => c.To - c.From) * length;
                            if (Math.Abs(drawn - (length - its.Sum())) > 0.05)
                                wrong.Add($"{heading}: {drawn:0.00} of {length:0.00} m");
                        }
                    }
                }

                run.Check(across > 0 && wrong.Count == 0, $"{model}'s slab where its track {(on ? "goes on past" : "ends on")} its edge, {across} ends, 8 ways round: {(wrong.Count == 0 ? "right" : string.Join("; ", wrong))}");
            }
    }

    /// The lumber yard's track: a straight, a curve, a straight and a curve, in concrete, its rails level with its slab.
    private static void Yard(Run run, IReadOnlyList<BuildingTrack> tracks)
    {
        const string yard = "rw_lumberyard";
        run.Check(tracks is [{ Paved: true, Closed0: false, Closed1: false, Shape.Count: 4 } t] && Math.Abs(t.RailTop!.Value - 0.044) < 1e-4, "the yard's track: four parts, in concrete, open both ends");
        var parts = tracks[0].Parts;
        run.Check(parts[0].IsStraight && parts[1].Curve && parts[2].IsStraight && parts[3].Curve && Math.Abs(parts[1].Radius - 124.3) < 0.1 && Math.Abs(parts[3].Radius - 193.9) < 0.1,
            $"its curves' radii: {parts[1].Radius:0.00}, {parts[3].Radius:0.00}");
        run.Check(parts.Zip(parts.Skip(1)).All(p => p.First.DirectionAt(1.0) is var a && p.Second.DirectionAt(0.0) is var b && a.X * b.X + a.Z * b.Z > 0.9999999), "each goes on from the last with no kink");
        var length = parts.Sum(p => p.Length);

        // Everything of it where the building has it: its places along it, from the building's height and way.
        bool Right(TrackNetwork network, RouteObject b)
        {
            var own = network.TrackOf(b);
            var lines = tracks[0].At((b.X, b.Z), TrackNetwork.WayOf(b.Heading));
            double Off((double X, double Z) p) => lines.Min(l => Enumerable.Range(0, 2001).Min(k => l.At(k / 2000.0) is var q ? Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Z - p.Z) * (q.Z - p.Z)) : 0.0));
            return own.Count >= 4 && Math.Abs(own.Sum(s => s.Part.Length) - length) < 0.05 && own.All(s => s.Paved == Paving.Concrete && network.IsFixed(s) && Off(s.Part.At(0.5)) < 0.06) &&
                own.SelectMany(s => (TrackNode[])[s.From, s.To]).All(n => n.Held && Math.Abs(n.Y + Crossings.RailTop - b.Y - 0.044) < 0.002) &&
                own.SelectMany(s => (TrackNode[])[s.From, s.To]).Distinct().Count(n => n.Segments.Count == 1 && TrackNetwork.TakesTrack(n) && n.Kind == NodeKind.Placed) == 2;
        }

        // Across a tile's edge: placed, saved, read back, moved and turned (twice), undone, redone.
        var network = Fresh(run, "yard");
        network.Begin();
        var placed = network.PlaceBuilding(At(yard, (Home.I + 1) * Tiles.Size + 60.0, MidZ, 180.0), tracks);
        network.End();
        run.Check(Right(network, placed), $"placed over a tile's edge: {network.TrackOf(placed).Count} pieces, {length:0.0} m, two open ends");
        network.Flush();
        var again = new TrackNetwork(Path.Combine(run.Folder, "yard"), Regions.Load(Path.Combine(run.Folder, "yard")));
        again.Open();
        again.ReadAll();
        run.Check(Right(again, placed) && again.AnyPaved, "saved and read back the same");
        var there = placed;
        foreach (var (x, heading) in new[] { (MidX, 33.0), ((Home.I + 1) * Tiles.Size - 20.0, 251.0) })
        {
            var next = there with { X = x, Y = 104.0, Heading = heading, Tile = Tiles.Under((x, MidZ)) };
            again.Begin();
            again.Replace(there, next);
            var change = again.End()!;
            run.Check(Right(again, next), $"moved and turned to {heading}: {again.TrackOf(next).Count} pieces");
            again.Undo(change);
            run.Check(Right(again, there), "undone");
            again.Redo(change);
            run.Check(Right(again, next), "redone");
            there = next;
        }

        again.Begin();
        again.DeleteObject(there);
        again.End();
        run.Check(again.Segments.Count == 0 && again.Nodes.Count == 0 && !again.AnyPaved, "taken away: its track with it");

        // On from a track's end, each of its ends to it; and the track graded down to it.
        foreach (var facing in new[] { 0.0, 180.0 })
        {
            network = Fresh(run, $"yard-joined-{facing:0}");
            network.Begin();
            var laid = network.LayChain((_, _) => 100.0, [TrackPart.Straight((MidX - 900.0, MidZ), (MidX - 100.0, MidZ))], null, null, "Yard");
            var end = laid[^1].To;
            var (at, y, heading) = network.BuildingAtEnd(end, tracks, facing);
            var b = network.PlaceBuilding(At(yard, at.X, at.Z, heading) with { Y = y ?? 100.0 }, tracks);
            network.End();
            run.Check(y is null && end.Segments.Count == 2 && network.IsJoined(b) && Math.Abs(end.Y + Crossings.RailTop - 100.044) < 1e-6 && Math.Cos((heading - facing) * Math.PI / 180.0) > 0.0,
                $"on from a track's end, set to face {facing:0}: joined, faces {heading:0.0}");
            for (var sweep = 0; sweep < 3; sweep++)
                foreach (var tile in network.Segments.Values.Select(s => s.Tile).Distinct().ToList())
                {
                    var window = network.GradeWindowAt(tile, (_, _) => 100.0, null);
                    network.TakeGrades(window, GradeSolver.Solve(window));
                }

            var level = network.TrackOf(b).Max(s => Enumerable.Range(0, 21).Max(k => Math.Abs(network.ProfileOf(s).HeightAt(k / 20.0) + Crossings.RailTop - 100.044)));
            var far = laid[0].Part.Length > 500 ? network.ProfileOf(laid[0]).HeightAt(0.2) : double.NaN;
            run.Check(level < 0.01 && Math.Abs(network.NodeHeight(end) - end.Y) < 0.005, $"graded: the yard's rails within {level * 1000:0.0} mm of its slab's top; the track there {network.NodeHeight(end):0.000}, 640 m off {far:0.000}");
        }

        // Its rails and strip drawn.
        var pieces = network.TrackOf(network.Objects.Values.Single()).Select(s => new Trackbed.Piece(s.Part, network.ProfileOf(s), RailsOnly: true, Paved: s.Paved, Beyond: network.BeyondOf(s))).ToList();
        var edges = pieces.SelectMany(p => new PavedStrip(p).Rings).Max(r => Math.Abs(r.Y + PavedStrip.Under - 100.044));
        run.Check(edges < 0.005, $"its strip's top level with the slab: {edges * 1000:0.0} mm");

    }

    /// The yard's own surfaces: whole outlines, level, meeting the track; laid where it's placed, saved, moved, undone and taken away with it.
    /// The squares of ground a building stands over (what grows is cleared from them as it's put down): all under its hall however it's
    /// turned, none past it, and not the yard in the corner it only reaches round.
    private static void Under(Run run, BuildingMeshes buildings)
    {
        const string yard = "rw_lumberyard";
        const double Square = TileEdits.VegetationCell;
        var foot = buildings.FootprintOf(yard)!.Value;
        foreach (var heading in new[] { 0.0, 37.0, 200.0 })
        {
            var placed = At(yard, MidX + 3.0, MidZ - 5.0, heading);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var over = buildings.StandsOver(placed, Square);
            var took = watch.Elapsed.TotalMilliseconds;
            var (x, z) = TrackNetwork.WayOf(heading);
            (int, int) Of(double a, double b) => ((int)Math.Floor((placed.X + z * a + x * b) / Square), (int)Math.Floor((placed.Z - x * a + z * b) / Square));
            var missed = 0;
            for (var a = -85.0; a <= 85.0; a += 1.0)
                for (var b = -27.5; b <= 27.5; b += 1.0)
                    missed += over.Contains(Of(a, b)) ? 0 : 1;
            var reach = Square * Math.Sqrt(2.0);
            var past = over.Count(c =>
            {
                var (dx, dz) = ((c.X + 0.5) * Square - placed.X, (c.Z + 0.5) * Square - placed.Z);
                var (a, b) = (dx * z - dz * x, dx * x + dz * z);
                return a < foot.MinX - reach || a > foot.MaxX + reach || b < foot.MinZ - reach || b > foot.MaxZ + reach;
            });
            run.Check(missed == 0 && past == 0 && !over.Contains(Of(-160.0, -30.0)), $"turned {heading:0}: {over.Count} squares under the yard's models, {missed} places in the hall missed, {past} past it, in {took:0.0} ms");
        }
    }

    private static void Surfaces(Run run, BuildingMeshes buildings)
    {
        const string yard = "rw_lumberyard";
        static double Size((double X, double Y, double Z)[] c) => Math.Abs(Enumerable.Range(0, c.Length).Sum(k => c[k].X * c[(k + 1) % c.Length].Z - c[(k + 1) % c.Length].X * c[k].Z)) / 2;
        var its = buildings.SurfacesOf(yard);
        run.Check(buildings.SurfacesOf(Model).Count == 0 && its.Count == 10 && its.All(s => s.Surface == Crossings.Levelled), $"the yard's surfaces: {string.Join(", ", its.Select(s => $"{s.Surface} {Size(s.Corners):0} m2"))}");
        foreach (var s in its)
        {
            var triangles = Outline.Triangles(s.Corners);
            var covered = triangles.Sum(t => Size([s.Corners[t.A], s.Corners[t.B], s.Corners[t.C]]));
            run.Check(triangles.Count == s.Corners.Length - 2 && Math.Abs(covered - Size(s.Corners)) < 0.5, $"{s.Surface}, {s.Corners.Length} corners: filled, {covered:0.0} of {Size(s.Corners):0.0} m2");
        }

        run.Check(its.SelectMany(s => s.Corners).All(c => Math.Abs(c.Y - 0.04) < 1e-4 || Math.Abs(c.Y + 1.16) < 1e-4), "level with the hall's floor, or the truck lot 1.2 m under it");

        var network = Fresh(run, "surfaces");
        var folder = Path.Combine(run.Folder, "surfaces");
        var roads = new RoadNetwork(folder, Regions.Load(folder));
        (TrackChange, RoadChange?) Change(Action<TrackNetwork> make)
        {
            network.Begin();
            roads.Begin();
            make(network);
            var change = network.End()!;
            roads.FollowBuildings(change, buildings.SurfacesOf);
            return (change, roads.End());
        }

        bool Right(RoadNetwork r, RouteObject b)
        {
            var (x, z) = TrackNetwork.WayOf(b.Heading);
            var at = its.SelectMany(s => s.Corners.Select(c => (b.X + z * c.X + x * c.Z, b.Y + c.Y, b.Z - x * c.X + z * c.Z))).ToList();
            var now = r.Areas.Values.OrderBy(a => a.Id).ToList();
            return now.Count == its.Count && now.All(a => a.Building == b.Id) && now.Select(a => a.Surface).SequenceEqual(its.Select(s => s.Surface)) &&
                now.SelectMany(a => a.Corners).Zip(at).All(p => Math.Abs(p.First.X - p.Second.Item1) < 2e-3 && Math.Abs(p.First.Y - p.Second.Item2) < 2e-3 && Math.Abs(p.First.Z - p.Second.Item3) < 2e-3);
        }

        // One laid by hand close by stays as it is through it all.
        roads.Begin();
        var own = roads.AddArea([(MidX + 600.0, 100.0, MidZ), (MidX + 620.0, 100.0, MidZ), (MidX + 620.0, 100.0, MidZ + 20.0)], "Asphalt");
        roads.End();
        RouteObject placed = null!;
        var tracks = buildings.TracksOf(yard);
        Change(n => placed = n.PlaceBuilding(At(yard, (Home.I + 1) * Tiles.Size + 60.0, MidZ, 200.0), tracks));
        bool Kept() => roads.Areas.ContainsKey(own.Id) && own.Building == 0;
        bool Yards(RouteObject b)
        {
            // (Only the yard's looked at.)
            roads.Begin();
            roads.RemoveArea(own);
            var right = Right(roads, b);
            roads.Undo(roads.End()!);
            return right && Kept();
        }

        run.Check(Yards(placed), "laid with the yard, over a tile's edge");
        var again = new RoadNetwork(folder, Regions.Load(folder));
        again.Open();
        foreach (var tile in roads.Areas.Values.Select(a => a.Tile).Distinct())
            again.EnsureLoaded(tile);
        run.Check(again.Areas.Count == its.Count + 1 && again.Areas.Values.Count(a => a.Building == placed.Id) == its.Count && again.Areas.Values.Count(a => a.Building == 0) == 1, "saved and read back, each still the yard's own");
        var next = placed with { X = MidX, Y = 103.0, Heading = 77.0, Tile = Tiles.Under((MidX, MidZ)) };
        var (_, moved) = Change(n => n.Replace(placed, next));
        run.Check(Yards(next), "moved and turned with it");
        roads.Undo(moved!);
        run.Check(Yards(placed), "undone");
        roads.Redo(moved!);
        run.Check(Yards(next), "redone");

        // The strip cut out of those the track runs through, level with them.
        var strips = network.TrackOf(next).Select(s => new PavedStrip(new Trackbed.Piece(s.Part, network.ProfileOf(s), RailsOnly: true, Paved: s.Paved, Beyond: network.BeyondOf(s)))).ToList();
        var cut = roads.Areas.Values.Where(a => a.Building != 0).OrderBy(a => a.Id).Select(a => PavedStrip.Cut(a.Corners, Outline.Triangles(a.Corners), strips)).ToList();
        run.Check(cut[0] is not null && cut[1] is not null && cut[2] is not null && cut.Skip(3).All(c => c is null), "the strip cut out of the west's concrete, the asphalt and the slab, and no other");
        Change(n => n.DeleteObject(next));
        run.Check(roads.Areas.Count == 1 && Kept(), "taken away with it");
    }
}
