using Brutal.Numerics;
using Highball.World;

namespace Highball.Tests;

/// Turnouts' frogs measured as they're built, each number and hand, on straights and curves: nothing where a wheel's flange runs on either
/// route; each wing rail a flangeway off the other route's rail all along till it flares; no two plates on a tie over each other; and every
/// face wound the way it's lit. And its switch points, set each way and halfway: nothing in a flange's way on the route they're set to, room
/// for it behind the open one, neither through its stock rail; and each rod with its jaw on the stand, a hand throw's and a machine's on either
/// side, low and high, one piece as it's thrown: no longer or shorter, its texture going with it, its inner end still in its housing. And how long a throw
/// takes: a power switch's points still while it unlocks and locks, a hand throw's moving at once. Opens nothing.
public static class Frogs
{
    public const string Name = "frogs";
    private const double Half = 0.7175, Flangeway = 0.0476, Top = 0.483 + 0.016 + 0.1857;
    private static readonly Tile Home = new(500, 216);

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(run.Folder, "route");
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(Path.Combine(folder, "All"));
        File.WriteAllText(Path.Combine(folder, "Regions.xml"), "<Regions><Region Name=\"All\" Folder=\"All\" /></Regions>");
        File.WriteAllText(Path.Combine(folder, "All", "Region.xml"), "<Region><Outline><Ring>-9e6,-9e6 9e6,-9e6 9e6,9e6 -9e6,9e6 -9e6,-9e6</Ring></Outline></Region>");
        var cases = (from number in new[] { 6, 8, 10, 12, 15, 20 } from hand in new[] { Hand.Left, Hand.Right } from radius in new[] { 0.0, 600.0, -600.0, 1500.0, -1500.0 } select (number, hand, radius)).ToList();
        var notes = new System.Collections.Concurrent.ConcurrentBag<(string What, List<string> Wrong, string Measured)>();
        // (Laid one after another, each on a network of its own; built and measured side by side.)
        var plans = cases.Select(c => (c, Plan: Laid(folder, c.number, c.hand, c.radius))).Where(p => p.Plan is not null).ToList();
        Parallel.ForEach(plans, new ParallelOptions { MaxDegreeOfParallelism = 6 }, p =>
        {
            var (wrong, measured) = Measure(p.Plan!);
            notes.Add(($"No. {p.c.number,-2} {p.c.hand,-5} {(p.c.radius == 0.0 ? "straight" : $"R {p.c.radius:0}")}", wrong, measured));
        });
        foreach (var (what, wrong, measured) in notes.OrderBy(n => n.What))
            run.Check(wrong.Count == 0, $"{what}: {measured}{(wrong.Count > 0 ? " WRONG: " + string.Join("; ", wrong) : "")}");
        foreach (var controlled in new[] { false, true })
            foreach (var to in new[] { 1, 0 })
                Throws(run, controlled, to);
        Kept(run, folder);
        TiesBefore(run, folder);
        StonesLie(run, folder);
        run.Check(notes.Count >= 24, $"{notes.Count} turnouts measured");
        run.Write();
        return run.Passed ? 0 : 1;
    }

    /// The ties round a turnout's points as the game lays them, with each stand: none over another or missing, and a low stand's lever's two
    /// keepers each on a long one under the track, the one before the points in place of the plain track's.
    private static void TiesBefore(Run run, string folder)
    {
        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance;
        var (gather, work) = (typeof(RouteWorld).GetMethod("GatherJunctions", Any)!, typeof(RouteWorld).GetMethod("JunctionTrack", Any)!);
        var (x, z) = ((Home.I + 0.5) * Tiles.Size, -(Home.J + 0.5) * Tiles.Size);
        foreach (var (what, turned, bend, before, hand) in new[] { ("straight", false, 0.0, 60.0, Hand.Left), ("turned", true, 0.0, 60.0, Hand.Right), ("on a curve", false, 500.0, 60.0, Hand.Left), ("odd length", false, 0.0, 7.31, Hand.Right), ("very short", false, 0.0, 0.4, Hand.Left), ("across tiles", false, 0.0, 60.0, Hand.Left), ("concrete", false, 0.0, 60.0, Hand.Left) })
            foreach (var stand in new[] { StandKind.Low, StandKind.High, StandKind.Machine })
                foreach (var side in new[] { Hand.Left, Hand.Right })
                {
                    // (Each on a route of its own.)
                    var own = $"{folder}-{what.Replace(' ', '-')}-{stand}-{side}";
                    if (Directory.Exists(own))
                        Directory.Delete(own, true);
                    Directory.CreateDirectory(Path.Combine(own, "All"));
                    File.Copy(Path.Combine(folder, "Regions.xml"), Path.Combine(own, "Regions.xml"));
                    File.Copy(Path.Combine(folder, "All", "Region.xml"), Path.Combine(own, "All", "Region.xml"));
                    using var world = new RouteWorld(own, false);
                    var net = world.Track;
                    var px = what == "across tiles" ? Home.I * Tiles.Size : x;
                    net.Begin();
                    var toe = bend == 0.0 ? TrackPart.Straight((px - before, z), (px, z))
                        : TrackGeometry.ArcTo((px, z), (-1.0, 0.0), (px - bend * Math.Sin(before / bend), z + bend * (1.0 - Math.Cos(before / bend)))).Reversed();
                    foreach (var laid in net.LayChain((_, _) => 0.0, [turned ? toe.Reversed() : toe], null, null, "Yard"))
                        if (what == "concrete")
                            net.SetRide(laid, new SegmentRide(null, null, TieKind.Concrete, null));
                    var node = net.Nodes.Values.MinBy(n => Math.Abs(n.X - px))!;
                    var plan = net.PlanTurnoutAt(node, 10, hand, side, 0.0);
                    var junction = plan is null ? null : net.Place(plan with { Controlled = stand == StandKind.Machine, HighStand = stand == StandKind.High }, (_, _) => 0.0);
                    net.End();
                    if (junction is null)
                    {
                        run.Check(false, $"{what}, {stand} on the {side}: not placed ({(plan is null ? "no plan" : "plan refused")})");
                        continue;
                    }

                    var points = net.Nodes[junction.Points[0]];
                    var near = new HashSet<Tile>(from i in Enumerable.Range(-2, 5) from j in Enumerable.Range(-2, 5) select new Tile(junction.Tile.I + i, junction.Tile.J + j));
                    var made = (System.Runtime.CompilerServices.ITuple)work.Invoke(null, [gather.Invoke(world, [near])])!;
                    var (turnouts, clipped) = ((List<(Tile Tile, TurnoutPlan Plan, SwitchPlan Switch)>)made[0]!, (Dictionary<int, Trackbed.Piece>)made[2]!);
                    var ties = new List<(double Along, double Low, double High)>();
                    var plates = 0;
                    foreach (var (tile, segments) in net.TileSegments)
                    {
                        var built = TrackMesh.Build(tile, [.. segments.Select(s => clipped.TryGetValue(s.Id, out var c) ? c : new Trackbed.Piece(s.Part, net.ProfileOf(s), Concrete: s.Ties == TieKind.Concrete))], [.. turnouts.Where(t => t.Tile == tile).Select(t => t.Plan)], [], 0.5f);
                        foreach (var t in built.Ties.Sorted.Concat(built.Timbers.Sorted))
                        {
                            var (dx, dz) = (tile.I * Tiles.Size + t.TopSeed.X - points.X, -tile.J * Tiles.Size + t.TopSeed.Z - points.Z);
                            ties.Add((dx, dz - 1.2954 * t.Stretch.X, dz + 1.2954 * t.Stretch.X));
                        }

                        plates += built.Plates.Sorted.Count(p => Math.Abs(tile.I * Tiles.Size + p.TopSeed.X - points.X + 0.2477) < 0.02);
                    }

                    var row = ties.Where(t => Math.Abs(t.Along) < 4.0).OrderBy(t => t.Along).ToList();
                    var least = row.Zip(row.Skip(1)).Min(p => p.Second.Along - p.First.Along);
                    var most = row.Zip(row.Skip(1)).Max(p => p.Second.Along - p.First.Along);
                    var first = row.MaxBy(t => -Math.Abs(t.Along + 0.2477));
                    var reach = side == Hand.Right ? first.High : -first.Low;
                    var good = what == "very short" || least > 0.24 && most < 0.75 && Math.Abs(first.High - first.Low - (stand == StandKind.Low ? 3.72 : 2.59)) < 0.05 && (stand != StandKind.Low || reach > 2.4 && plates == 2);
                    run.Check(good, $"{what}, {stand} on the {side}: ties {least:0.00} to {most:0.00} m apart, the one before the points {first.High - first.Low:0.00} m long at {first.Along:0.00}, {plates} plates, {turnouts.Count(t => t.Plan.TieBefore)} its own, in {net.TileSegments.Count(t => t.Value.Count > 0)} tiles");
                    if (!good)
                        Console.WriteLine("      " + string.Join("  ", row.Select(t => $"{t.Along:0.000}:{t.Low:0.00}..{t.High:0.00}")));
                }
    }

    /// Where the loose stones round turnouts' ties are put (stones.glsl, worked out the same) against the ballast as it's built: a turnout,
    /// a crossover between tracks near and far apart, two turnouts facing each other; each with each stand.
    private static void StonesLie(Run run, string folder)
    {
        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance;
        var (gather, work) = (typeof(RouteWorld).GetMethod("GatherJunctions", Any)!, typeof(RouteWorld).GetMethod("JunctionTrack", Any)!);
        var (x, z) = ((Home.I + 0.5) * Tiles.Size, -(Home.J + 0.5) * Tiles.Size);
        foreach (var (what, apart) in new[] { ("turnout", 0.0), ("crossover", 3.96), ("crossover", 6.0), ("facing", 58.0), ("facing", 64.0) })
            foreach (var (stand, hand) in new[] { (StandKind.Low, Hand.Left), (StandKind.High, Hand.Right), (StandKind.Machine, Hand.Left), (StandKind.Low, Hand.Right) })
            {
                var own = $"{folder}-stones-{what}-{apart:0}-{stand}-{hand}";
                if (Directory.Exists(own))
                    Directory.Delete(own, true);
                Directory.CreateDirectory(Path.Combine(own, "All"));
                File.Copy(Path.Combine(folder, "Regions.xml"), Path.Combine(own, "Regions.xml"));
                File.Copy(Path.Combine(folder, "All", "Region.xml"), Path.Combine(own, "All", "Region.xml"));
                using var world = new RouteWorld(own, false);
                var net = world.Track;
                net.Begin();
                TrackSegment Lay(double dz) => net.LayChain((_, _) => 0.0, [TrackPart.Straight((x - 150.0, z + dz), (x + 150.0, z + dz))], null, null, "Yard")[0];
                JunctionPlan With(JunctionPlan plan) => plan with { Controlled = stand == StandKind.Machine, HighStand = stand == StandKind.High };
                var first = Lay(0.0);
                var placed = 0;
                if (what == "crossover")
                    placed += net.PlanCrossover(first, Lay(hand == Hand.Left ? -apart : apart), (x - 40.0, z), (1.0, 0.0), 10, hand) is { } c && net.Place(With(c), (_, _) => 0.0) is not null ? 1 : 0;
                else
                {
                    placed += net.PlanTurnout(first, (x - 40.0, z), (1.0, 0.0), 10, hand, hand, 0.0) is { } p && net.Place(With(p), (_, _) => 0.0) is not null ? 1 : 0;
                    if (what == "facing")
                    {
                        var at = (x - 40.0 + apart, z);
                        var on = net.Segments.Values.Where(s => Math.Abs(s.Part.At(0.5).Z - z) < 0.01 && s.Part.IsStraight).MinBy(s => s.Part.DistanceTo((x - 40.0 + apart, z)))!;
                        placed += net.PlanTurnout(on, at, (-1.0, 0.0), 10, hand, hand, 0.0) is { } q && net.Place(With(q), (_, _) => 0.0) is not null ? 1 : 0;
                    }
                }

                net.End();
                var near = new HashSet<Tile>(from i in Enumerable.Range(-2, 5) from j in Enumerable.Range(-2, 5) select new Tile(Home.I + i, Home.J + j));
                var made = (System.Runtime.CompilerServices.ITuple)work.Invoke(null, [gather.Invoke(world, [near])])!;
                var (turnouts, clipped) = ((List<(Tile Tile, TurnoutPlan Plan, SwitchPlan Switch)>)made[0]!, (Dictionary<int, Trackbed.Piece>)made[2]!);
                var (checked_, worst, whole, over, under) = (0, 0.0, "", 0, 0);
                foreach (var (tile, segments) in net.TileSegments)
                {
                    var built = TrackMesh.Build(tile, [.. segments.Select(s => clipped.TryGetValue(s.Id, out var c) ? c : new Trackbed.Piece(s.Part, net.ProfileOf(s)))], [.. turnouts.Where(t => t.Tile == tile).Select(t => t.Plan)], [], 0.5f);
                    // (The bed's top at a place: the highest of the faces turned up under the ties' tops, with nothing above the crib.)
                    var faces = new Dictionary<(int, int), List<int>>();
                    for (var i = 0; i < built.Indices.Length; i += 3)
                    {
                        var (a, b, c) = (built.Vertices[built.Indices[i]], built.Vertices[built.Indices[i + 1]], built.Vertices[built.Indices[i + 2]]);
                        if (MathF.Min(a.Normal.Y, MathF.Min(b.Normal.Y, c.Normal.Y)) < 0.6f || MathF.Max(a.Position.Y, MathF.Max(b.Position.Y, c.Position.Y)) > 0.4585f)
                            continue;
                        for (var u = (int)MathF.Floor(MathF.Min(a.Position.X, MathF.Min(b.Position.X, c.Position.X)) / 2f); u <= (int)MathF.Floor(MathF.Max(a.Position.X, MathF.Max(b.Position.X, c.Position.X)) / 2f); u++)
                            for (var v = (int)MathF.Floor(MathF.Min(a.Position.Z, MathF.Min(b.Position.Z, c.Position.Z)) / 2f); v <= (int)MathF.Floor(MathF.Max(a.Position.Z, MathF.Max(b.Position.Z, c.Position.Z)) / 2f); v++)
                            {
                                if (!faces.TryGetValue((u, v), out var list))
                                    faces[(u, v)] = list = [];
                                list.Add(i);
                            }
                    }

                    double Bed(double px, double pz)
                    {
                        var best = double.NaN;
                        foreach (var i in faces.GetValueOrDefault(((int)Math.Floor(px / 2.0), (int)Math.Floor(pz / 2.0))) ?? [])
                        {
                            var (a, b, c) = (built.Vertices[built.Indices[i]].Position, built.Vertices[built.Indices[i + 1]].Position, built.Vertices[built.Indices[i + 2]].Position);
                            var area = (b.X - a.X) * (double)(c.Z - a.Z) - (b.Z - a.Z) * (double)(c.X - a.X);
                            if (Math.Abs(area) < 1e-9)
                                continue;
                            var s = ((px - a.X) * (c.Z - a.Z) - (pz - a.Z) * (c.X - a.X)) / area;
                            var t = ((b.X - a.X) * (pz - a.Z) - (b.Z - a.Z) * (px - a.X)) / area;
                            if (s >= -1e-6 && t >= -1e-6 && s + t <= 1.0 + 1e-6 && !(best >= a.Y + s * (b.Y - a.Y) + t * (c.Y - a.Y)))
                                best = a.Y + s * (b.Y - a.Y) + t * (c.Y - a.Y);
                        }

                        return best;
                    }

                    foreach (var timber in built.Timbers.Sorted)
                    {
                        var half = 1.2955 * timber.Stretch.X + 0.26;
                        for (var k = 0; k <= 40; k++)
                        {
                            var across = -half + 2.0 * half * k / 40.0;
                            var (px, pz) = (timber.TopSeed.X + timber.Direction.Y * across + timber.Direction.X * 0.2, timber.TopSeed.Z - timber.Direction.X * across + timber.Direction.Y * 0.2);
                            var past = Math.Max(across - timber.Shoulders.X, -across - timber.Shoulders.Y);
                            var lies = timber.TopSeed.Y - 0.483 + Math.Max(0.458 - Math.Max(past, 0.0) * 0.5, 0.0);
                            var bed = Bed(px, pz);
                            if (double.IsNaN(bed))
                                continue;
                            checked_++;
                            // (Under it, hidden, by a track beside it whose own bed's higher there: no harm.)
                            if (lies - bed < -0.04)
                                under++;
                            if (lies - bed > 0.04)
                                over++;
                            if (lies - bed > worst)
                                (worst, whole) = (lies - bed, $"{tile.I * Tiles.Size + px - x + 40.0:0.0} along, {-tile.J * Tiles.Size + pz - z:0.00} across");
                        }
                    }
                }

                run.Check(placed == (what == "facing" ? 2 : 1) && checked_ > 1000 && over == 0, $"{what}{(apart > 0 ? $" {apart:0.0} m" : "")}, {stand}, {hand}: {placed} placed, {checked_} places by its ties, the stones at most {worst * 1000.0:0} mm over the ballast ({whole}), {over} over 40 mm, {under} hidden in it");
            }
    }

    /// Which stand a turnout has kept: saved and read in again, and laid again with another number; put back by undo.
    private static void Kept(Run run, string folder)
    {
        var (x, z) = ((Home.I + 0.5) * Tiles.Size, -(Home.J + 0.5) * Tiles.Size);
        var net = new TrackNetwork(folder, Regions.Load(folder));
        net.Begin();
        var track = net.LayChain((_, _) => 0.0, [TrackPart.Straight((x - 150.0, z), (x + 150.0, z))], null, null, "Yard")[0];
        var plan = net.PlanTurnout(track, (x - 50.0, z), (1.0, 0.0), 10, Hand.Left, Hand.Right, 0.0);
        var placed = net.Place(plan!, (_, _) => 0.0)!;
        net.End();
        net.Begin();
        net.Replace(placed, placed with { HighStand = true });
        var change = net.End()!;
        net.Begin();
        var again = net.Rebuild(net.Junctions[placed.Id], 12, Hand.Left, 0.0, 0.0, (_, _) => 0.0);
        net.End();
        net.Flush();
        var read = new TrackNetwork(folder, Regions.Load(folder));
        read.Open();
        read.ReadAll();
        run.Check(!placed.HighStand && again is { HighStand: true, Number: 12 }, "a new turnout has the low stand; a high one laid again keeps it");
        run.Check(read.Junctions.Values.Single() is { HighStand: true, Number: 12, Controlled: false }, "the high stand's saved and read in again");
        net.Begin();
        net.Replace(net.Junctions[placed.Id], net.Junctions[placed.Id] with { HighStand = false });
        var low = net.End()!;
        var turned = !net.Junctions[placed.Id].HighStand;
        net.Undo(low);
        run.Check(turned && net.Junctions[placed.Id].HighStand && change is not null, "and undone, it's back");
        net.Flush();
    }

    /// A throw at 60 frames a second: when its points start and stop; and one thrown back half way, home again.
    private static void Throws(Run run, bool controlled, int to)
    {
        const float Frame = 1f / 60f;
        var (gone, first, last, was, still) = (SwitchMeshes.Home(1 - to, controlled), -1f, -1f, SwitchMeshes.Drawn(SwitchMeshes.Home(1 - to, controlled)), true);
        still &= SwitchMeshes.Gone(gone, 1 - to, Frame, controlled) == gone;
        for (var k = 1; k <= 600; k++)
        {
            gone = SwitchMeshes.Gone(gone, to, Frame, controlled);
            var now = SwitchMeshes.Drawn(gone);
            if (now != was)
                (first, last) = (first < 0f ? (k - 1) * Frame : first, k * Frame);
            was = now;
        }

        var over = was == to && gone == SwitchMeshes.Home(to, controlled);
        for (var k = 0; k < 120; k++)
            gone = SwitchMeshes.Gone(gone, 1 - to, Frame, controlled);
        var half = SwitchMeshes.Drawn(gone);
        for (var k = 0; k < 300; k++)
            gone = SwitchMeshes.Gone(gone, to, Frame, controlled);
        var back = SwitchMeshes.Drawn(gone) == to;
        var wait = controlled ? SwitchMeshes.LockSeconds : 0f;
        run.Check(still && over && back && half is > 0.05f and < 0.95f && Math.Abs(first - wait) < 0.04f && Math.Abs(last - first - SwitchMeshes.ThrowSeconds) < 0.06f,
            $"a {(controlled ? "power switch" : "hand throw")} set to {to}: its points move from {first:0.00} to {last:0.00} s; thrown back half way, home again");
    }

    private static TurnoutPlan? Laid(string folder, int number, Hand hand, double radius)
    {
        var (x, z) = ((Home.I + 0.5) * Tiles.Size, -(Home.J + 0.5) * Tiles.Size);
        var length = 6.0 * number;
        TrackPart through;
        var bend = 0.0;
        if (radius == 0.0)
            through = TrackPart.Straight((x, z), (x + length, z));
        else
        {
            var (r, side, angle) = (Math.Abs(radius), Math.Sign(radius), length / Math.Abs(radius));
            through = TrackGeometry.ArcTo((x, z), (1.0, 0.0), (x + r * Math.Sin(angle), z + side * r * (1.0 - Math.Cos(angle))));
            bend = JunctionGeometry.BendToward(through, (x, z), (1.0, 0.0), hand);
            if (bend > 0.0 && 1.0 / bend < JunctionGeometry.RadiusOf(number))
                return null;
        }

        if (JunctionGeometry.TurnoutLegOn((x, z), (1.0, 0.0), number, hand, 0.0, bend) is not { Count: > 0 } leg)
            return null;
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Begin();
        var normal = network.LayChain((_, _) => 0.0, [through], null, null, "Main");
        var reverse = network.LayChain((_, _) => 0.0, leg, normal[0].From, null, "Main");
        network.End();
        Trackbed.Piece Of(TrackSegment s) => new(s.Part, network.ProfileOf(s), Cant: default);
        return new TurnoutPlan(number, hand == Hand.Right ? 1 : -1, Hand.Right, false, [.. normal.Select(Of)], [.. reverse.Select(Of)]);
    }

    /// How far along a route a place is, and how far to its right.
    private static (double S, double Y) On(List<Trackbed.Piece> route, double x, double z)
    {
        var (best, start) = ((S: 0.0, Y: double.MaxValue), 0.0);
        foreach (var piece in route)
        {
            var (part, t) = (piece.Part, 0.5);
            for (var k = 0; k < 6; k++)
            {
                var (at, way) = (part.At(t), part.DirectionAt(t));
                t = Math.Clamp(t + ((x - at.X) * way.X + (z - at.Z) * way.Z) / part.Length, 0.0, 1.0);
            }

            var (p, d) = (part.At(t), part.DirectionAt(t));
            var y = (x - p.X) * -d.Z + (z - p.Z) * d.X;
            if (Math.Abs(y) < Math.Abs(best.Y) && Math.Abs((x - p.X) * d.X + (z - p.Z) * d.Z) < 0.01)
                best = (start + t * part.Length, y);
            start += part.Length;
        }

        return best;
    }

    private static (List<string> Wrong, string Measured) Measure(TurnoutPlan plan)
    {
        var wrong = new List<string>();
        var built = TrackMesh.Build(Home, [], [plan], [], 0.5f);
        var (x0, z0) = (Home.I * Tiles.Size, -Home.J * Tiles.Size);
        var v = built.Vertices;
        if (!v.All(q => float.IsFinite(q.Position.X + q.Position.Y + q.Position.Z + q.Normal.X + q.Normal.Y + q.Normal.Z)))
            wrong.Add("a corner isn't a number");
        var (h, blade) = (plan.Hand, 1.0 + Math.Clamp(Math.Sqrt(2.0 * JunctionGeometry.RadiusOf(plan.Number) * 0.14), 3.0, 16.0));

        // (Where the routes' inner rails' gauge lines cross, from the routes themselves.)
        var cross = plan.Spread.First(p => p.Out >= 2.0 * Half).Along;
        var (fouls, faces, against) = (0, 0, 0);
        var gaps = new Dictionary<(int Route, int At), double>();
        var routes = new[] { (Route: plan.Normal, Side: h), (Route: plan.Reverse, Side: -h) };
        var highest = v.Max(q => q.Position.Y);
        if (Math.Abs(highest - Top) > 0.002)
            wrong.Add($"its highest point is {(highest - Top) * 1000:0.0} mm off the rails' tops");
        var foul = "";
        for (var i = 0; i < built.Indices.Length; i += 3)
        {
            var c = new[] { v[built.Indices[i]], v[built.Indices[i + 1]], v[built.Indices[i + 2]] };
            var (a, b) = (c[1].Position - c[0].Position, c[2].Position - c[0].Position);
            var (nx, ny, nz) = (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
            if (nx * nx + ny * ny + nz * nz > 1e-12f)
            {
                faces++;
                if (nx * c[0].Normal.X + ny * c[0].Normal.Y + nz * c[0].Normal.Z < 0f)
                    against++;
            }

            // (Only what reaches up to where a flange runs, near the frog.)
            if (c.Max(q => q.Position.Y) < Top - 0.036)
                continue;
            for (var e = 0; e < 3; e++)
            {
                var (p, q) = (c[e].Position, c[(e + 1) % 3].Position);
                var long_ = Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Z - q.Z) * (p.Z - q.Z));
                var steps = Math.Max(1, (int)Math.Ceiling(long_ / 0.02));
                for (var k = 0; k <= steps; k++)
                {
                    var t = (float)k / steps;
                    var at = p + (q - p) * t;
                    if (at.Y < Top - 0.036)
                        continue;
                    for (var r = 0; r < 2; r++)
                    {
                        var (s, y) = On(routes[r].Route, at.X + x0, at.Z + z0);
                        if (s < blade || s > cross + 0.6 * plan.Number)
                            continue;
                        foreach (var side in new[] { -1, 1 })
                        {
                            var inside = Half - y * side; // (how far in from that rail's gauge line)
                            if (inside is > 0.0015 and < 0.043)
                            {
                                fouls++;
                                foul = $"route {r} at {s - cross:0.00} m from the crossing, {inside * 1000:0} mm in, {(at.Y - Top) * 1000:0} mm up";
                            }
                            else if (side == routes[r].Side && inside is >= 0.043 and < 0.2)
                            {
                                var key = (r, (int)Math.Floor((s - cross) / 0.05));
                                gaps[key] = Math.Min(gaps.GetValueOrDefault(key, 1.0), inside);
                            }
                        }
                    }
                }
            }
        }

        if (fouls > 0)
            wrong.Add($"{fouls} places in a flange's way, one {foul}");
        if (against > 0)
            wrong.Add($"{against} of {faces} faces wound against their normals");
        // (From past the point's tip to where the wing rail flares: the same flangeway all along.)
        var end = Math.Max(0.217 * plan.Number, 0.135 * plan.Number + 0.9) + 0.0127 * plan.Number;
        var along = gaps.Where(g => (g.Key.At + 0.5) * 0.05 is var s && s > 0.02 * plan.Number && s < end - 0.6).ToList();
        var (low, high) = along.Count == 0 ? (0.0, 0.0) : (along.Min(g => g.Value), along.Max(g => g.Value));
        var wanted = 2 * (int)((end - 0.6 - 0.02 * plan.Number) / 0.05);
        if (along.Count < wanted - 6 || low < Flangeway - 0.002 || high > Flangeway + 0.003)
            wrong.Add("the wing rails wander or are missing");

        // (Plates: the copies, and the long ones, whose tops are the mesh's own.)
        var over = 0;
        var plates = built.Plates.Sorted.Select(p => (P: On(plan.Normal, p.TopSeed.X + x0, p.TopSeed.Z + z0), Half: 0.17 * p.Stretch.X)).Select(p => (p.P.S, From: p.P.Y - p.Half, To: p.P.Y + p.Half)).ToList();
        var shared = 0;
        for (var i = 0; i + 3 < v.Length; i++)
            if (Math.Abs(v[i].Material.X - 2f) < 0.01f && v[i].Normal.Y > 0.99f && Math.Abs(v[i].Position.Y - 0.4985f) < 0.0005f)
            {
                var corners = Enumerable.Range(i, 4).Select(k => On(plan.Normal, v[k].Position.X + x0, v[k].Position.Z + z0)).ToList();
                plates.Add((corners.Average(q => q.S), corners.Min(q => q.Y), corners.Max(q => q.Y)));
                shared++;
                i += 3;
            }

        foreach (var tie in plates.Where(p => p.S < cross + plan.Number).GroupBy(p => (int)Math.Floor(p.S / 0.495)))
        {
            var row = tie.OrderBy(p => p.From).ToList();
            over += row.Zip(row.Skip(1)).Count(p => p.Second.From < p.First.To - 0.012);
        }

        if (over > 0)
            wrong.Add($"{over} plates over another: " + string.Join(", ", plates.Where(p => p.S < cross + plan.Number).GroupBy(p => (int)Math.Floor(p.S / 0.495)).SelectMany(g => g.OrderBy(p => p.From).ToList() is var row ? row.Zip(row.Skip(1)).Where(p => p.Second.From < p.First.To - 0.012) : []).Select(p => $"{p.First.S - cross:0.00} m on, {p.First.From:0.00} to {p.First.To:0.00} and {p.Second.From:0.00} to {p.Second.To:0.00}")));
        var (nuts, spikes) = (built.Joints.Sorted.Count(t => t.Shape == -1f), built.Joints.Sorted.Count(t => t.Shape == -2f));
        var (braces, blocks, heels) = (built.Joints.Sorted.Count(t => t.Shape == -3f), built.Joints.Sorted.Count(t => t.Shape == -4f), built.Joints.Sorted.Count(t => t.Shape == -5f));
        // (A pair of spikes each side of a long plate; a braced slide plate has none, one not braced only its outer side's.)
        if (nuts < 8 || spikes > 2 * shared - 2 * braces || spikes < 2 * shared - 2 * braces - 8 || braces < 8 || blocks != 10 || heels != 2)
            wrong.Add($"{nuts} bolts, {spikes} pairs of spikes on {shared} plates, {braces} braces, {blocks} blocks, {heels} heels");
        var behind = Points(plan, blade - 1.0, v, built.Indices, wrong);
        RodsMove(plan, wrong);
        return (wrong, $"flangeways {low * 1000:0.0} to {high * 1000:0.0} mm, {behind * 1000:0} mm behind an open point, {shared} long plates, {nuts} bolts, {braces} braces");
    }

    /// The rods and the stand, thrown over in steps.
    private static void RodsMove(TurnoutPlan plan, List<string> wrong)
    {
        var from = plan.Normal[0].Part.From;
        // (The low stand's lever's keepers have a short block of a tie of their own: the others none.)
        int Ties(bool controlled, bool high)
        {
            var timbers = new List<TieInstance>();
            TurnoutMesh.Build(plan with { Controlled = controlled, High = high }, from.X, from.Z, [], [], timbers, [], 0f);
            return timbers.Count;
        }

        if (Ties(false, false) - Ties(false, true) != 1 || Ties(true, false) != Ties(false, true))
            wrong.Add($"ties under a low stand {Ties(false, false)}, a high one {Ties(false, true)}, a machine {Ties(true, false)}");
        foreach (var (controlled, high) in new[] { (false, false), (false, true), (true, false) })
            foreach (var stand in new[] { Hand.Left, Hand.Right })
            {
                var with = plan with { Controlled = controlled, High = high, Stand = stand };
                (List<TrackVertex> Rods, List<TrackVertex> Stand) At(float opened)
                {
                    var (points, body) = (new List<TrackVertex>(), new List<TrackVertex>());
                    TurnoutMesh.Build(with, from.X, from.Z, points, [], [], [], 0f, TurnoutParts.Points, opened);
                    TurnoutMesh.Build(with, from.X, from.Z, body, [], [], [], 0f, TurnoutParts.Stand, opened);
                    return ([.. points.Where(p => MathF.Abs(p.Material.X - 2f) < 0.01f)], body);
                }

                var (_, outward) = TurnoutMesh.StandOf(with);
                var (shut, name) = (At(0f), $"{(controlled ? "machine" : high ? "high stand" : "hand throw")} on the {stand}");
                // (Away from the track, and along the way it faces.)
                double Away(float3 d) => -(d.X * outward.Z - d.Z * outward.X);
                foreach (var opened in new[] { 0.35f, 1f })
                {
                    var now = At(opened);
                    if (now.Rods.Count != shut.Rods.Count || now.Stand.Count != shut.Stand.Count)
                    {
                        wrong.Add($"{name}: built differently as it's thrown");
                        continue;
                    }

                    var slid = now.Rods.Zip(shut.Rods).Select(p => Away(p.First.Position - p.Second.Position)).ToList();
                    var skewed = now.Rods.Zip(shut.Rods).Max(p => Math.Abs(p.First.Uv.X - p.Second.Uv.X) + Math.Abs(p.First.Uv.Y - p.Second.Uv.Y));
                    // (Down where the rods are: not the mast turning over them.)
                    var foot = (float)TurnoutMesh.StandOf(with).At.Y + 0.15f;
                    var jaws = now.Stand.Zip(shut.Stand).Where(p => p.First.Position.Y < foot && Math.Abs(p.First.Position.Y - p.Second.Position.Y) < 1e-5f && Math.Abs((p.First.Position.X - p.Second.Position.X) * outward.X + (p.First.Position.Z - p.Second.Position.Z) * outward.Z) < 0.002)
                        .Select(p => Math.Abs(Away(p.First.Position - p.Second.Position))).Where(d => d > 0.01).ToList();
                    // (The second rod's nearer the heel: it goes up to a centimetre less.)
                    if (slid.Max() - slid.Min() > 0.013 || Math.Abs(slid.Average()) < 0.1 * opened)
                        wrong.Add($"{name}: its rods stretch, {slid.Min() * 1000:0} to {slid.Max() * 1000:0} mm, opened {opened}");
                    if (skewed > 0.01)
                        wrong.Add($"{name}: its rods' texture slides {skewed * 1000:0} mm, opened {opened}");
                    if (jaws.Count < 50 || Math.Abs(jaws.Max() - slid.Max(Math.Abs)) > 0.003 || jaws.Max() - jaws.Min() > 0.006)
                        wrong.Add($"{name}: its jaws go {(jaws.Count == 0 ? 0.0 : jaws.Min()) * 1000:0} to {(jaws.Count == 0 ? 0.0 : jaws.Max()) * 1000:0} mm ({jaws.Count}), its rods {slid.Average() * 1000:0}, opened {opened}");
                }
            }
    }

    /// The switch points as they're drawn, set each way and halfway. How much room there is behind the open one, the least.
    private static double Points(TurnoutPlan plan, double blade, TrackVertex[] track, uint[] trackIndices, List<string> wrong)
    {
        var from = plan.Normal[0].Part.From;
        var routes = new[] { (Route: plan.Normal, Side: plan.Hand), (Route: plan.Reverse, Side: -plan.Hand) };
        var least = 1.0;
        foreach (var opened in new[] { 0f, 0.5f, 1f })
        {
            var (points, indices) = (new List<TrackVertex>(), new List<uint>());
            TurnoutMesh.Build(plan, from.X, from.Z, points, indices, [], [], 0f, TurnoutParts.Points, opened);
            var (against, fouls, through, foul, inside_, turned) = (0, 0, 0, "", "", "");
            for (var i = 0; i < indices.Count; i += 3)
            {
                var c = new[] { points[(int)indices[i]], points[(int)indices[i + 1]], points[(int)indices[i + 2]] };
                var (a, b) = (c[1].Position - c[0].Position, c[2].Position - c[0].Position);
                var (nx, ny, nz) = (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
                if (nx * nx + ny * ny + nz * nz > 1e-12f && nx * c[0].Normal.X + ny * c[0].Normal.Y + nz * c[0].Normal.Z < 0f)
                {
                    against++;
                    turned = $"{On(plan.Normal, c[0].Position.X + from.X, c[0].Position.Z + from.Z)} {c[0].Position.Y - Top:0.0000} {c[1].Position.Y - Top:0.0000} {c[2].Position.Y - Top:0.0000} area {Math.Sqrt(nx * nx + ny * ny + nz * nz):0.0e0} facing {c[0].Normal}";
                }

                for (var e = 0; e < 3; e++)
                    for (var k = 0; k <= 4; k++)
                    {
                        var at = c[e].Position + (c[(e + 1) % 3].Position - c[e].Position) * (k / 4f);
                        var up = at.Y - (Top - 0.1857);
                        // (Against each stock rail, the other route's from each point: none of a point inside its section.)
                        var where = new[] { On(plan.Normal, at.X + from.X, at.Z + from.Z), On(plan.Reverse, at.X + from.X, at.Z + from.Z) };
                        for (var r = 0; r < 2; r++)
                        {
                            var (s, y) = where[r];
                            if (s < 0.02 || s > blade)
                                continue;
                            var off = Math.Abs(y + routes[r].Side * (Half + 0.0373));
                            var half = up switch { < 0.0 => -1.0, < 0.0107 => 0.0762, < 0.0302 => 0.0762 - (up - 0.0107) / 0.3235, < 0.127 => 0.0091, < 0.1463 => 0.0102 + (up - 0.127) * 1.29, < 0.171 => 0.0361, _ => 0.0 };
                            if (off < half - 0.0025)
                            {
                                through++;
                                inside_ = $"route {r}'s stock rail at {s:0.00} m, {off * 1000:0} mm from its middle, {up * 1000:0} mm up, opened {opened}";
                            }

                            if (up < 0.1857 - 0.036 || (opened == 0.5f) || r != (int)opened)
                                continue;
                            // (On the route they're set to: in from its own point's gauge line, as thick as its tip; and in from its other rail's.)
                            var own = Half - y * routes[r].Side;
                            var other = Half + y * routes[r].Side;
                            if (own is > 0.0045 and < 0.043 || other is > 0.0015 and < 0.050)
                            {
                                fouls++;
                                foul = $"route {r} at {s:0.00} m, {own * 1000:0} mm in from its point, {other * 1000:0} mm in from its stock rail";
                            }
                            else if (other is >= 0.050 and < 0.3)
                                least = Math.Min(least, other);
                        }
                    }
            }

            if (against > 0)
                wrong.Add($"{against} of the points' faces wound against their normals, opened {opened}, one {turned}");
            if (fouls > 0)
                wrong.Add($"{fouls} places on the points in a flange's way, one {foul}");
            if (through > 0)
                wrong.Add($"{through} places on the points inside a stock rail, one {inside_}");
            if (!points.TrueForAll(p => float.IsFinite(p.Position.X + p.Position.Y + p.Position.Z + p.Normal.X + p.Normal.Y + p.Normal.Z)))
                wrong.Add("a corner of the points isn't a number");
        }

        return least;
    }
}
