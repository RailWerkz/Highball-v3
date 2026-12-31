using Brutal.Numerics;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The curbed roads (RoadMeshes.Curbs): "road-curbs" lays streets and their junctions in a network of its own and looks for the ground coming
/// up through their pavement or sidewalks, or standing clear of them; "road-curbs look" takes pictures of them on shaped ground, off screen.
public static class RoadCurbs
{
    public const string Name = "road-curbs";

    private static readonly Tile Home = new(500, 216);
    private static readonly double MidX = (Home.I + 0.5) * Tiles.Size, MidZ = -(Home.J + 0.5) * Tiles.Size;
    private const double Level = 100.0;

    private readonly record struct Laid(RoadType Type, (double X, double Z)[] Way, RoadEdges Edges = default, int Lanes = 0, double Width = 0.0, bool Against = false);

    private static readonly (double, double)[] Through = [(-90.0, 0.0), (0.0, 0.0), (90.0, 0.0)], Cross = [(0.0, -90.0), (0.0, 0.0), (0.0, 90.0)], Off = [(0.0, 0.0), (0.0, 90.0)];

    private static readonly (string Name, Laid[] Roads)[] Scenes =
    [
        ("neighborhood", [new(RoadType.Neighborhood, [(-90, 0), (-50, 0), (-30, 0), (0, 0), (30, 0), (90, 0)]), new(RoadType.Neighborhood, Cross),
            new(RoadType.Driveway, [(-50, 0), (-50, 16)], Width: 2.59), new(RoadType.Driveway, [(-30, 0), (-30, -16)], Width: 5.0), new(RoadType.Driveway, [(30, 0), (30, 16)])]),
        ("short-drive", [new(RoadType.Neighborhood, [(-90, 0), (-50, 0), (-30, 0), (90, 0)]), new(RoadType.Driveway, [(-50, 0), (-50, 7)], Width: 2.59),
            new(RoadType.Driveway, [(-30, 0), (-30, -7)], Width: 5.0)]),
        ("city", [new(RoadType.CityStreet, [(-90, 0), (-40, 0), (0, 0), (90, 0)]), new(RoadType.CityStreet, Cross), new(RoadType.Alley, [(-40, 0), (-40, 40)])]),
        ("boulevard", [new(RoadType.Boulevard, [(-90, 0), (-45, 0), (0, 0), (90, 0)]), new(RoadType.Neighborhood, Cross), new(RoadType.Driveway, [(-45, 0), (-45, 25)], Width: 6.0)]),
        ("wide", [new(RoadType.WideBoulevard, Through), new(RoadType.CityStreet, Cross)]),
        ("boulevards", [new(RoadType.Boulevard, Through), new(RoadType.Boulevard, Cross)]),
        ("turn", [new(RoadType.TurnLane, Through), new(RoadType.Neighborhood, Off)]),
        ("one-way", [new(RoadType.OneWayStreet, Through), new(RoadType.OneWayStreet, Cross, Against: true)]),
        ("skew", [new(RoadType.CityStreet, Through), new(RoadType.Neighborhood, [(-60, -70), (0, 0), (60, 70)])]),
        ("old-local", [new(RoadType.Boulevard, Through), new(RoadType.Local, Cross)]),
        ("one-walk", [new(RoadType.Neighborhood, Through, new RoadEdges(Walk: RoadSides.Left)), new(RoadType.Neighborhood, Off, new RoadEdges(Walk: RoadSides.None))]),
        ("curbs-only", [new(RoadType.Collector, Through, new RoadEdges(Curbs: true)), new(RoadType.Local, Off, new RoadEdges(Curbs: true, Walk: RoadSides.Both, Strip: false))]),
        ("paved-median", [new(RoadType.Boulevard, Through, new RoadEdges(Paved: true)), new(RoadType.Neighborhood, Off)]),
        ("changes", [new(RoadType.Boulevard, [(-90, 0), (-30, 0)]), new(RoadType.CityStreet, [(-30, 0), (30, 0)]), new(RoadType.Collector, [(30, 0), (90, 0)])]),
        ("bend", [new(RoadType.Neighborhood, [(-60, 40), (-20, 5), (20, 0), (70, 20)])]),
    ];

    /// Roads without curbs, only for pictures: their broken edges (RoadLips).
    private static readonly (string Name, Laid[] Roads)[] Open =
    [
        ("country", [new(RoadType.Collector, [(-90, 0), (-20, 0), (20, 0), (90, 0)]), new(RoadType.Local, [(20, 0), (20, 45)]), new(RoadType.Driveway, [(-20, 0), (-20, -14)])]),
        ("divided", [new(RoadType.DividedHighway, Through)]),
        ("three", [new(RoadType.Collector, [(-90, 0), (0, 0)], new RoadEdges(Condition: RoadCondition.New)), new(RoadType.Collector, [(0, 0), (25, 0)], new RoadEdges(Condition: RoadCondition.Worn)),
            new(RoadType.Collector, [(25, 0), (90, 0)], new RoadEdges(Condition: RoadCondition.Old))]),
        ("straight", [new(RoadType.Arterial, [.. Enumerable.Range(0, 9).Select(k => (-720.0 + k * 180.0, 0.0))])]),
    ];

    /// A road over a track or a few (by itself, its approaches 45 m), each with its own panels, for a picture: its track's pieces, its layout, and the bed under both.
    private static (List<Trackbed.Piece> Track, CrossingLayout Layout, Trackbed.Road Bed) Crossed(double level, string[] pads, RoadType preset, RoadCondition condition = RoadCondition.Usual)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"highball-road-curbs-{Interlocked.Increment(ref _folders)}");
        Directory.CreateDirectory(folder);
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Begin();
        // (A track to each pad given, 4.5 m apart; none given, one.)
        var laid = Enumerable.Range(0, Math.Max(pads.Length, 1)).Select(k => (k - (Math.Max(pads.Length, 1) - 1) * 0.5) * 4.5)
            .SelectMany(o => network.LayChain((_, _) => level, [TrackPart.Straight((MidX - 20.0 + o, MidZ - 150.0), (MidX + 20.0 + o, MidZ + 150.0))], null, null, "Main")).ToList();
        var crossing = new RouteObject
        {
            Kind = ObjectKind.Crossing, Model = "crossing", X = MidX, Y = level, Z = MidZ, Heading = 90.0, Approach = 45.0, Surface = "Concrete", RoadSurface = "Asphalt",
            Preset = preset, Tile = Home, Pads = pads, Condition = condition,
        };
        var layout = Crossings.Lay(crossing, network.SegmentsNear, network.ProfileOf, (_, _) => level)!;
        return (laid.ConvertAll(p => new Trackbed.Piece(p.Part, network.ProfileOf(p), Cant: default)), layout, Crossings.RoadBed(layout, false, false));
    }

    private static int _folders;

    private static RoadNetwork Lay(Laid[] laid, Func<double, double, double> ground)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"highball-road-curbs-{Interlocked.Increment(ref _folders)}");
        Directory.CreateDirectory(folder);
        var roads = new RoadNetwork(folder, Regions.Load(folder));
        roads.Open();
        foreach (var road in laid)
            for (var k = 0; k + 1 < road.Way.Length; k++)
            {
                var (a, b) = ((X: MidX + road.Way[k].X, Z: MidZ + road.Way[k].Z), (X: MidX + road.Way[k + 1].X, Z: MidZ + road.Way[k + 1].Z));
                RoadNode NodeAt((double X, double Z) p) => roads.Nodes.Values.FirstOrDefault(n => Math.Abs(n.X - p.X) + Math.Abs(n.Z - p.Z) < 0.01) ?? roads.NewNode(p.X, ground(p.X, p.Z), p.Z);
                var piece = roads.AddSegment(NodeAt(a), NodeAt(b), TrackPart.Straight(a, b), road.Type, RoadSection.Of(road.Type).Surface);
                roads.SetLook(piece, road.Type, piece.Surface, width: road.Width, lanes: road.Lanes, against: road.Against, edges: road.Edges);
            }

        roads.Regrade([.. roads.Segments.Values], ground, _ => null);
        return roads;
    }

    private static List<Trackbed.Road> BedsOf(RoadNetwork roads) =>
        [.. roads.Segments.Values.Select(s => RoadMeshes.BedOf(s, _ => null)), .. roads.Nodes.Values.Where(n => n.Segments.Count >= 3).SelectMany(n => RoadMeshes.JunctionBeds(n, _ => null))];

    public static int Check()
    {
        var run = new Run(Name);
        PadsKept(run);
        ConditionsKept(run);
        // (Side by side, each scene's findings kept till all are in.)
        _ = MaterialLibrary.LookOf("Verge", "Road.Dirt");
        foreach (var found in Scenes.SelectMany(q => new[] { (q.Name, q.Roads, false), (q.Name + " on a slope", q.Roads, true) }).AsParallel().AsOrdered().WithDegreeOfParallelism(6)
            .Select(q => Look(q.Item1, q.Item2, q.Item3)).ToList())
            foreach (var (passed, text) in found)
                if (passed is { } ok)
                    run.Check(ok, text);
                else
                    run.Note(text);

        static List<(bool? Passed, string Text)> Look(string name, Laid[] laid, bool sloped)
        {
            double Land(double x, double z) => sloped ? Level + (x - MidX) * 0.04 + (z - MidZ) * 0.025 : Level;
            var roads = Lay(laid, Land);
            var meshes = new RoadMeshes();
            meshes.Set(roads.TileSegments, roads.TileAreas, _ => null, (_, _) => true);
            var made = Peek.Field<Task<List<(Tile Tile, int Signature, TrackVertex[] Vertices, uint[] Indices, GroundCuts Cuts, Dictionary<(int I, int J), LipPiece[]> Lips)>>>(meshes, "_work").Result;
            var beds = BedsOf(roads);
            var grids = made.ToDictionary(m => m.Tile, m => Trackbed.Build(m.Tile, [], beds, []));
            var (through, worst, looked, high, bad) = (0, (Deep: 0.0, X: 0.0, Z: 0.0, What: 0f), 0, 0, 0);
            var (clear, stood) = (0, (High: 0.0, X: 0.0, Z: 0.0));
            var (open, hole) = (0, (X: 0.0, Z: 0.0));
            var (cracks, crack) = (0, (Wide: 0.0, X: 0.0, Z: 0.0));
            var (short_, most, along) = (0, (Gap: 0.0, X: 0.0, Z: 0.0), 0);
            foreach (var (tile, _, vertices, indices, cuts, _) in made)
            {
                bad += vertices.Count(v => !float.IsFinite(v.Position.X + v.Position.Y + v.Position.Z + v.Normal.X + v.Uv.X + v.Uv.Y));
                var grid = grids[tile];
                // (The ground as it's drawn near by: its patches cut along the curbs.)
                const int Quads = 64;
                var local = cuts.Moved(-tile.I * Tiles.Size, (tile.J + 1) * Tiles.Size);
                var patches = new Dictionary<(int, int), (TerrainVertex[] Vertices, TerrainCuts.Cuts? Cuts)>();
                (TerrainVertex[] Vertices, TerrainCuts.Cuts? Cuts) PatchAt(int px, int pz)
                {
                    if (patches.TryGetValue((px, pz), out var had))
                        return had;
                    var corners = new TerrainVertex[(Quads + 1) * (Quads + 1)];
                    for (var sz = 0; sz <= Quads; sz++)
                        for (var sx = 0; sx <= Quads; sx++)
                        {
                            var (gx, gz) = (px * Quads + sx, pz * Quads + sz);
                            var land = (float)Land(gx + tile.I * Tiles.Size, gz - (tile.J + 1) * Tiles.Size) - 0.3f;
                            corners[sz * (Quads + 1) + sx] = new TerrainVertex(new float3(sx, grid.Get(gx, gz) is { On: > 0 } s ? Trackbed.Apply(s, land) : land, sz), new float3(0f, 1f, 0f));
                        }
                    var near = local.All.Where(c => c.Bounds is var b && b.X1 >= px * Quads - 2 && b.X0 <= (px + 1) * Quads + 2 && b.Z1 >= pz * Quads - 2 && b.Z0 <= (pz + 1) * Quads + 2).ToArray();
                    return patches[(px, pz)] = (corners, GroundCuts.Open(corners, null, Quads, px * Quads, pz * Quads, near, null));
                }

                // (Not a number where it's taken away.)
                double Ground(double x, double z)
                {
                    var (gx, gz) = (x, z + Tiles.Size);
                    if (gx < 0 || gz < 0 || gx >= (int)Tiles.Size || gz >= (int)Tiles.Size)
                        return double.NaN;
                    var (px, pz) = ((int)gx / Quads, (int)gz / Quads);
                    var (corners, opened) = PatchAt(px, pz);
                    var (lx, lz) = (gx - px * Quads, gz - pz * Quads);
                    var (x0, z0) = ((int)lx, (int)lz);
                    uint At(int cx, int cz) => (uint)(cz * (Quads + 1) + cx);
                    var (from, all, places) = opened is not null && opened.Ranges.TryGetValue(z0 * Quads + x0, out var range) ? (opened.Vertices, opened.Triangles.AsSpan(range.From, range.Count).ToArray(), true)
                        : (corners, new[] { At(x0, z0), At(x0, z0 + 1), At(x0 + 1, z0), At(x0 + 1, z0), At(x0, z0 + 1), At(x0 + 1, z0 + 1) }, false);
                    for (var t = 0; t < all.Length; t += 3)
                    {
                        var (a, b, c) = (from[all[t]].Position, from[all[t + 1]].Position, from[all[t + 2]].Position);
                        var det = (b.X - a.X) * (double)(c.Z - a.Z) - (c.X - a.X) * (double)(b.Z - a.Z);
                        if (Math.Abs(det) < 1e-9)
                            continue;
                        var u = ((lx - a.X) * (c.Z - a.Z) - (c.X - a.X) * (lz - a.Z)) / det;
                        var v = ((b.X - a.X) * (lz - a.Z) - (lx - a.X) * (b.Z - a.Z)) / det;
                        if (u >= -1e-6 && v >= -1e-6 && u + v <= 1.0 + 1e-6)
                            return a.Y + (b.Y - a.Y) * u + (c.Y - a.Y) * v;
                    }

                    return double.NaN;
                }

                // (Whether a sidewalk, a median's concrete or a pavement lies over a place, higher than so high.)
                bool Covered(double x, double z, double over = double.MinValue)
                {
                    for (var t = 0; t < indices.Length; t += 3)
                    {
                        var (a, b, c) = (vertices[indices[t]], vertices[indices[t + 1]], vertices[indices[t + 2]]);
                        if (a.Normal.Y < 0.5f || a.Material.X == MaterialLibrary.Code(6, MaterialLibrary.LookOf("Verge", "Road.Dirt")))
                            continue;
                        var (p, q, r) = (a.Position, b.Position, c.Position);
                        var det = (q.X - p.X) * (double)(r.Z - p.Z) - (r.X - p.X) * (double)(q.Z - p.Z);
                        var u = ((x - p.X) * (r.Z - p.Z) - (r.X - p.X) * (z - p.Z)) / det;
                        var v = ((q.X - p.X) * (z - p.Z) - (x - p.X) * (q.Z - p.Z)) / det;
                        if (Math.Abs(det) > 1e-9 && u >= -0.001 && v >= -0.001 && u + v <= 1.001 && p.Y + (q.Y - p.Y) * u + (r.Y - p.Y) * v > over)
                            return true;
                    }

                    return false;
                }

                // (Nowhere it's taken away left open to the sky.)
                foreach (var cut in cuts.All.Where(c => c.C != c.B))
                    foreach (var (u, v) in new[] { (0.5, 0.5), (0.03, 0.03), (0.97, 0.03), (0.03, 0.97), (0.97, 0.97), (0.5, 0.03), (0.5, 0.97) })
                    {
                        double Of(double p, double q, double r, double s) => (p * (1 - u) + q * u) * (1 - v) + (s * (1 - u) + r * u) * v;
                        var (x, z) = (Of(cut.A.X, cut.B.X, cut.C.X, cut.D.X) - tile.I * Tiles.Size, Of(cut.A.Z, cut.B.Z, cut.C.Z, cut.D.Z) + tile.J * Tiles.Size);
                        if (double.IsNaN(Ground(x, z)) && z < 0 && x >= 0 && x < Tiles.Size && z >= -Tiles.Size && !Covered(x, z))
                            (open, hole) = (open + 1, (x + tile.I * Tiles.Size - MidX, z - tile.J * Tiles.Size - MidZ));
                    }

                // (Every side two squares share the same height from either.)
                foreach (var (at, (corners, opened)) in patches.ToList())
                    if (opened is not null)
                        for (var z = 1; z < Quads - 1; z++)
                            for (var x = 1; x < Quads - 1; x++)
                                foreach (var (ox, oz) in new[] { (1, 0), (0, 1) })
                                {
                                    if (!opened.Squares[z * Quads + x] && !opened.Squares[(z + oz) * Quads + x + ox])
                                        continue;
                                    foreach (var t in new[] { 0.05, 0.25, 0.4, 0.5, 0.6, 0.75, 0.95 })
                                    {
                                        const double In = 1e-5;
                                        var (wx, wz) = (at.Item1 * Quads + x + (ox == 1 ? 1.0 : t), at.Item2 * Quads + z + (oz == 1 ? 1.0 : t) - Tiles.Size);
                                        var (one, two) = (Ground(wx - ox * In, wz - oz * In), Ground(wx + ox * In, wz + oz * In));
                                        if (Math.Abs(one - two) > 0.004)
                                        {
                                            cracks++;
                                            if (Math.Abs(one - two) > crack.Wide)
                                                crack = (Math.Abs(one - two), wx + tile.I * Tiles.Size - MidX, wz - tile.J * Tiles.Size - MidZ);
                                        }
                                    }
                                }

                // (And inside a square that's cut: no piece's corner part way along another's edge at another height.)
                foreach (var (at, (_, opened)) in patches)
                    if (opened is not null)
                        foreach (var (first, count) in opened.Ranges.Values)
                        {
                            var its = opened.Triangles.AsSpan(first, count).ToArray().Select(v => opened.Vertices[v].Position).ToArray();
                            foreach (var v in its.Distinct())
                                for (var e = 0; e < its.Length; e++)
                                {
                                    var (a, b) = (its[e], its[e % 3 == 2 ? e - 2 : e + 1]);
                                    var (ex, ez) = ((double)b.X - a.X, (double)b.Z - a.Z);
                                    var length = Math.Sqrt(ex * ex + ez * ez);
                                    if (length < 0.002)
                                        continue;
                                    var along0 = ((v.X - a.X) * ex + (v.Z - a.Z) * ez) / length;
                                    if (along0 < 0.001 || along0 > length - 0.001 || Math.Abs((v.X - a.X) * ez - (v.Z - a.Z) * ex) / length > 2e-5)
                                        continue;
                                    var gap = Math.Abs(a.Y + (b.Y - a.Y) * along0 / length - v.Y);
                                    if (gap <= 0.004)
                                        continue;
                                    cracks++;
                                    if (gap > crack.Wide)
                                        crack = (gap, at.Item1 * Quads + v.X + tile.I * Tiles.Size - MidX, at.Item2 * Quads + v.Z - Tiles.Size - tile.J * Tiles.Size - MidZ);
                                }
                        }

                // (Just behind each curb, and half a metre: no lower than a hand under its back.)
                foreach (var cut in cuts.All.Where(c => !c.IsHole && c.C != c.B))
                    foreach (var past in new[] { 0.01, 0.5 })
                    {
                        var (mx, mz) = ((cut.A.X + cut.B.X) * 0.5, (cut.A.Z + cut.B.Z) * 0.5);
                        var (ix, iz) = ((cut.C.X + cut.D.X) * 0.5 - mx, (cut.C.Z + cut.D.Z) * 0.5 - mz);
                        var length = Math.Sqrt(ix * ix + iz * iz);
                        var (x, z) = (mx - ix / length * past, mz - iz / length * past);
                        if (cuts.All.Any(c => c.Contains(x, z)))
                            continue;
                        along++;
                        var gap = (cut.YA + cut.YB) * 0.5 - Ground(x - tile.I * Tiles.Size, z + tile.J * Tiles.Size);
                        if (!(gap < (past < 0.1 ? 0.03 : 0.11)) && !Covered(x - tile.I * Tiles.Size, z + tile.J * Tiles.Size))
                        {
                            short_++;
                            if (double.IsNaN(gap) || gap > most.Gap)
                                most = (gap, x - MidX, z - MidZ);
                        }
                    }

                for (var t = 0; t < indices.Length; t += 3)
                {
                    var (a, b, c) = (vertices[indices[t]], vertices[indices[t + 1]], vertices[indices[t + 2]]);
                    // (The pavement and the sidewalks: not the fill behind the curbs, which the ground comes up through, nor the paint.)
                    if (a.Normal.Y < 0.95f || a.Material.X == 9f || a.Material.X == MaterialLibrary.Code(6, MaterialLibrary.LookOf("Verge", "Road.Dirt")))
                        continue;
                    foreach (var (u, v) in new[] { (0.34, 0.33), (0.1, 0.1), (0.8, 0.1), (0.1, 0.8), (0.48, 0.03), (0.03, 0.48), (0.48, 0.48) })
                    {
                        double Of(Func<TrackVertex, double> f) => f(a) * (1 - u - v) + f(b) * u + f(c) * v;
                        var (x, y, z) = (Of(p => p.Position.X), Of(p => p.Position.Y), Of(p => p.Position.Z));
                        if (Ground(x, z) is var ground && double.IsNaN(ground))
                            continue;
                        looked++;
                        // (A centimetre: where grass meets the end of a median's concrete it's level with it; three, on a slope.)
                        if (ground > y + (sloped ? 0.03 : 0.012) && !Covered(x, z, ground))
                        {
                            through++;
                            if (ground - y > worst.Deep)
                                worst = (ground - y, x + tile.I * Tiles.Size - MidX, z - tile.J * Tiles.Size - MidZ, a.Material.Y);
                        }

                        if (y > Land(x + tile.I * Tiles.Size, z - tile.J * Tiles.Size) + 0.05)
                        {
                            high++;
                            if (y - ground > 0.95)
                                (clear, stood) = (clear + 1, (y - ground, x + tile.I * Tiles.Size - MidX, z - tile.J * Tiles.Size - MidZ));
                        }
                    }
                }
            }

            List<(bool?, string)> results = [(bad == 0, $"{name}: every vertex a number")];
            results.Add((short_ == 0, $"{name}: the ground's up to its curbs' backs, not at {short_} of {along} places{(short_ > 0 ? $", worst {most.Gap:0.000} m at ({most.X:0.0}, {most.Z:0.0})" : "")}"));
            results.Add((open == 0, $"{name}: {open} holes in the ground{(open > 0 ? $", one at ({hole.X:0.00}, {hole.Z:0.00})" : "")}"));
            results.Add((cracks == 0, $"{name}: {cracks} cracks in the ground{(cracks > 0 ? $", worst {crack.Wide:0.000} m at ({crack.X:0.00}, {crack.Z:0.00})" : "")}"));
            results.Add((through == 0, $"{name}: the ground's through at {through} of {looked} places{(through > 0 ? $", worst {worst.Deep:0.000} m at ({worst.X:0.0}, {worst.Z:0.0}), {worst.What:0.0}" : "")}"));
            results.Add((clear == 0, $"{name}: {clear} of {high} raised places stand clear of the ground{(clear > 0 ? $", one {stood.High:0.00} m at ({stood.X:0.0}, {stood.Z:0.0})" : "")}"));
            results.Add((null, $"NOTE  {name}: {made.Sum(m => m.Indices.Length) / 3} triangles"));
            return results;
        }

        // (On a bridge: no grass, its strips and median paved.)
        foreach (var (type, side) in new[] { (RoadType.Boulevard, RoadSides.Both), (RoadType.Neighborhood, RoadSides.Left) })
        {
            var roads = Lay([new(type, Through, new RoadEdges(Walk: side))], (_, _) => Level);
            var meshes = new RoadMeshes();
            meshes.Set(roads.TileSegments, roads.TileAreas, _ => null, (_, _) => true, bridged: _ => [(0.0, 1.0)]);
            var made = Peek.Field<Task<List<(Tile Tile, int Signature, TrackVertex[] Vertices, uint[] Indices, GroundCuts Cuts, Dictionary<(int I, int J), LipPiece[]> Lips)>>>(meshes, "_work").Result;
            var grass = MaterialLibrary.Code(6, MaterialLibrary.LookOf("Verge", "Road.Dirt"));
            run.Check(made.All(m => m.Vertices.All(v => v.Material.X != grass)), $"{type} on a bridge: no grass on it");
        }

        // (How long it all takes: a grid of streets, 60 junctions.)
        {
            var streets = Enumerable.Range(0, 10).Select(i => new Laid(RoadType.Boulevard, [.. Enumerable.Range(-1, 8).Select(j => (i * 80.0 - 360.0, j * 80.0 - 240.0))]))
                .Concat(Enumerable.Range(0, 6).Select(j => new Laid(RoadType.Neighborhood, [.. Enumerable.Range(-1, 12).Select(i => (i * 80.0 - 360.0, j * 80.0 - 240.0))]))).ToArray();
            var roads = Lay(streets, (_, _) => Level);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var meshes = new RoadMeshes();
            meshes.Set(roads.TileSegments, roads.TileAreas, _ => null, (_, _) => true);
            var main = clock.Elapsed.TotalMilliseconds;
            _ = Peek.Field<Task<List<(Tile Tile, int Signature, TrackVertex[] Vertices, uint[] Indices, GroundCuts Cuts, Dictionary<(int I, int J), LipPiece[]> Lips)>>>(meshes, "_work").Result;
            var built = clock.Elapsed.TotalMilliseconds;
            var beds = BedsOf(roads);
            var bedded = clock.Elapsed.TotalMilliseconds;
            Trackbed.Build(Home, [], beds, []);
            run.Note($"NOTE  {roads.Segments.Count} pieces, 60 junctions: {main:0.0} ms worked out, {built - main:0.0} ms built off the main thread, {bedded - built:0.0} ms their beds, {clock.Elapsed.TotalMilliseconds - bedded:0} ms the tile's ground off it");
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    /// A crossing's tracks' own panels: as set, saved and read back; the crossing's own where a track has none.
    private static void PadsKept(Run run)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"highball-road-curbs-{Interlocked.Increment(ref _folders)}-pads");
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Begin();
        network.PlaceObject(new RouteObject { Kind = ObjectKind.Crossing, Model = "crossing", X = MidX, Z = MidZ, Surface = "Concrete", Pads = ["Timber", "Strips"], Condition = RoadCondition.New, Tile = Home });
        network.PlaceObject(new RouteObject { Kind = ObjectKind.Crossing, Model = "crossing", X = MidX + 50.0, Z = MidZ, Surface = "Timber", Tile = Home });
        network.End();
        string? file = null;
        for (var k = 0; k < 100 && (file = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).FirstOrDefault(f => File.ReadAllText(f).Contains("<Object "))) is null; k++)
            Thread.Sleep(50);
        var read = file is null ? [] : ((List<RouteObject>)typeof(TrackNetwork).GetMethod("ReadObjects", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.Invoke(null, [Home, file])!).OrderBy(o => o.X).ToList();
        run.Check(read.Count == 2 && Enumerable.Range(0, 3).Select(k => Crossings.PadOf(read[0], k)).SequenceEqual(["Timber", "Strips", "Concrete"]) &&
            read[1].Pads.Length == 0 && Crossings.PadOf(read[1], 1) == "Timber", "each track's own panels saved and read back; the crossing's where a track has none");
        run.Check(read.Count == 2 && read[0].Condition == RoadCondition.New && read[1].Condition == RoadCondition.Usual && Crossings.WearOf(read[0]) == 1 &&
            Crossings.WearOf(read[1]) == RoadSection.Of(read[1].Preset).Wear, "a crossing's condition saved and read back; its preset's where none's set");
    }

    /// A road's and a surface's condition: as set, saved, read back, and kept as the road's type changes.
    private static void ConditionsKept(Run run)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"highball-road-curbs-{Interlocked.Increment(ref _folders)}-conditions");
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        var regions = Regions.Load(folder);
        var roads = new RoadNetwork(folder, regions);
        roads.Open();
        roads.Begin();
        RoadSegment Piece(double z, RoadType type) => roads.AddSegment(roads.NewNode(MidX - 20.0, 100.0, MidZ + z), roads.NewNode(MidX + 20.0, 100.0, MidZ + z), TrackPart.Straight((MidX - 20.0, MidZ + z), (MidX + 20.0, MidZ + z)), type, "Asphalt");
        var (usual, set) = (Piece(0.0, RoadType.Local), Piece(30.0, RoadType.Collector));
        var lot = roads.AddArea([(MidX, 100.0, MidZ + 50.0), (MidX + 20.0, 100.0, MidZ + 50.0), (MidX + 20.0, 100.0, MidZ + 70.0)], "Asphalt", RoadCondition.Old);
        roads.End();
        run.Check(usual.Section.Wear == 3 && set.Section.Wear == 2, "a small road's old as it comes, a bigger one worn");
        roads.Begin();
        roads.SetLook(set, set.Type, set.Surface, edges: set.Edges with { Condition = RoadCondition.New });
        roads.End();
        var plain = RoadSection.Of(RoadType.Collector);
        run.Check(set.Section with { Condition = RoadCondition.Usual } == plain, "nothing but its condition changed");
        Peek.Field<Task>(roads, "_io").Wait();
        var again = new RoadNetwork(folder, regions);
        again.Open();
        Peek.Field<Dictionary<Tile, string>>(again, "_files")[set.Tile] = Directory.EnumerateFiles(folder, "Tile_*.xml", SearchOption.AllDirectories).Single();
        again.EnsureLoaded(set.Tile);
        run.Check(again.Segments[set.Id].Section.Wear == 1 && again.Segments[usual.Id].Edges.Condition == RoadCondition.Usual && again.Areas[lot.Id].Wear == 3, "conditions saved and read back");
        roads.Begin();
        roads.SetLook(set, RoadType.Arterial, set.Surface);
        roads.End();
        run.Check(set.Section.Wear == 1, "kept as the road's type changes");
    }

    /// The pictures: a scene, where from (metres east, up and south of its junction), which way (radians on from east, and up).
    private static readonly (string Name, string Scene, double X, double Up, double Z, float Yaw, float Pitch)[] Views =
    [
        ("neighborhood-high", "neighborhood", -70, 22, 14, -0.12f, -0.4f), ("neighborhood-corner", "neighborhood", -16, 2.6, 11, -0.5f, -0.28f), ("neighborhood-drive", "neighborhood", -58, 1.8, 0, 0.55f, -0.2f),
        ("short-drive-side", "short-drive", -58, 1.8, 0, 0.55f, -0.2f), ("short-drive-high", "short-drive", -58, 9, 0, 0.0f, -0.4f),
        ("neighborhood-curb", "neighborhood", -24, 1.4, 1.5, 0.45f, -0.3f), ("city-high", "city", -60, 18, 12, -0.1f, -0.35f), ("city-corner", "city", -17, 2.4, 14, -0.6f, -0.25f), ("city-walk", "city", -60, 1.7, 7.5, 0.0f, -0.12f),
        ("boulevard-high", "boulevard", -60, 20, 4, 0.0f, -0.4f), ("boulevard-driving", "boulevard", -60, 1.5, 4.5, 0.0f, -0.05f), ("boulevard-nose", "boulevard", -20, 2.4, 5, -0.3f, -0.25f),
        ("wide-high", "wide", -90, 34, 0, 0.0f, -0.4f), ("boulevards-high", "boulevards", -45, 28, 0, 0.0f, -0.55f), ("turn-high", "turn", -50, 14, 4, 0.0f, -0.35f), ("one-way-high", "one-way", -45, 14, 4, 0.0f, -0.35f),
        ("drive-opening", "neighborhood", -57, 2.2, -3, 0.85f, -0.25f), ("street-end", "neighborhood", -72, 1.8, 1, MathF.PI, -0.12f), ("city-alley", "city", -48, 2.2, -4, 0.85f, -0.22f),
        ("edge-along", "country", -16, 1.7, 0.6, 0.42f, -0.28f), ("edge-close", "country", -8, 0.9, 3.6, 0.5f, -0.45f), ("edge-high", "country", -30, 9, 9, -0.1f, -0.4f),
        ("edge-corner", "country", 8, 2.2, 7, 0.0f, -0.25f), ("edge-end", "country", 20, 2.5, 34, MathF.PI / 2f, -0.3f), ("edge-divided", "divided", -30, 5, 0, 0.1f, -0.3f),
        ("edge-crossing", "crossing", -20, 1.7, 0.4, 0.30f, -0.2f), ("edge-crossing-near", "crossing", -9, 2.2, 6.5, 0.5f, -0.35f),
        ("paint-cab", "straight", -700, 4.0, 1.5, 0f, -0.03f), ("paint-air", "straight", -700, 60, 60, 0.05f, -0.18f), ("paint-walk", "straight", -700, 1.8, 1.5, 0f, -0.02f),
        ("wear-stop", "crossing", -15, 1.9, -1.2, 0.18f, -0.22f), ("wear-high", "crossing", -26, 7, 10, -0.35f, -0.42f), ("wear-old", "old-local", 1, 6, 45, -1.571f, -0.45f),
        ("wear-pads", "pads", -16, 5, 5, -0.25f, -0.35f), ("wear-timber", "pads", -10, 1.6, 0.5, 0f, -0.5f), ("wear-concrete", "pads", -5.6, 1.6, 0.5, 0f, -0.5f), ("wear-strips", "pads", -1.0, 1.6, 0.5, 0f, -0.5f),
        ("wear-join", "country", 6, 5, 10, 0.35f, -0.4f), ("wear-far", "crossing", -44, 2.4, 1.5, 0f, -0.1f),
        ("cond-new", "cond-New", -24, 3.5, 5.5, -0.15f, -0.33f), ("cond-worn", "cond-Worn", -24, 3.5, 5.5, -0.15f, -0.33f), ("cond-old", "cond-Old", -24, 3.5, 5.5, -0.15f, -0.33f), ("cond-three", "three", -14, 6, 4, 0f, -0.35f),
        ("skew-high", "skew", -45, 22, 0, 0.0f, -0.45f), ("old-local-high", "old-local", -45, 18, 6, 0.0f, -0.4f), ("changes-high", "changes", -70, 14, 0, 0.0f, -0.25f), ("one-walk-high", "one-walk", -35, 14, 4, 0.0f, -0.4f),
    ];

    public static int Look(string[] only)
    {
        var run = new Run(Name + "-look");
        RailWerkz.Core.IO.ContentPath.AppName = "Highball";
        var size = new int2(1720, 860);
        var s = Settings.Current;
        (s.GrassDensity, s.TreeDensity, s.TreeDistance, s.AntiAliasing, s.Upscaling, s.FrameGenerator, s.FieldOfView, s.ViewDistance) = (3, -1, 0, 0, 0, 0, 50f, 8000f);
        (s.ShadowDistance, s.Quality, s.AmbientOcclusion, s.AutoExposure, s.Exposure, s.Bloom, s.GodRays, s.LensFlare, s.Clouds) = (3000f, 2, 1, false, 1.25f, false, false, false, "Clear");
        (s.SkyYear, s.WeatherMode, s.Temperature, s.Humidity, s.WindSpeed, s.Precipitation, s.SnowCover, s.Fog) = (2028, "Fixed", 15f, 0.3f, 1f, "None", 0f, 0f);
        (s.SkyMonth, s.SkyDay, s.SkyHour) = (6, 20, 15f);
        OffScreen.Start(size);
        var source = TerrainSource.Open(TileFiles.Known()).Result;
        var terrain = new Terrain(source) { ViewLimit = 3000.0, DetailFactor = Quality.TerrainDetail };
        var renderer = new WorldRenderer();
        renderer.Sky.SetViewLimit(40000f);
        var (lat, lon) = Tiles.Inverse((Home.I + 0.5) * Tiles.Size, (Home.J + 0.5) * Tiles.Size);
        LocalTime.UseRoute(lat, lon);
        var lighting = new Lighting(renderer, lat, lon, Tiles.Convergence(lon));
        var camera = new Camera();
        var (cx, cz) = source.FromRoute((MidX, MidZ));
        byte[]? Draw(double x, double y, double z, float yaw, float pitch, int frames, bool picture)
        {
            (camera.X, camera.Y, camera.Z, camera.Yaw, camera.Pitch) = (x, y, z, yaw, pitch);
            byte[]? made = null;
            for (var k = 0; k < frames; k++)
            {
                lighting.Apply();
                renderer.Roads.TakeIn();
                var forward = camera.Forward;
                terrain.Facing = (forward.X, forward.Z);
                terrain.Update(camera.X, camera.Y, camera.Z);
                made = OffScreen.Frame(renderer, camera, terrain, size, picture && k == frames - 1);
            }

            return made;
        }

        void Settle(double x, double y, double z, float yaw, float pitch, double least, double most)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (var calm = 0; clock.Elapsed.TotalSeconds < most && (calm < 30 || clock.Elapsed.TotalSeconds < least); Thread.Sleep(2))
            {
                Draw(x, y, z, yaw, pitch, 1, false);
                calm = terrain.Settled && renderer.PaintPacking == 0 && Peek.Field<GroundTextures>(renderer, "_ground").Binding is not null && Peek.Field<MaterialTextures>(renderer, "_materials").Ready && Peek.Field<int>(Peek.Field<Vegetation>(renderer, "_vegetation"), "_building") == 0 ? calm + 1 : 0;
            }
        }

        Settle(cx, source.HeightAt(cx, cz) + 10.0, cz, 0f, -0.3f, 1.0, 40.0);
        var level = Enumerable.Range(-20, 41).Average(k => Enumerable.Range(-8, 17).Average(j => source.HeightAt(cx + k * 5.0, cz + j * 5.0)));
        run.Note($"NOTE  the ground at {level:0.0} m");
        string? shown = null;
        foreach (var v in Views.Where(v => only.Length == 0 || only.Any(o => v.Name.StartsWith(o, StringComparison.Ordinal))))
        {
            if (shown != v.Scene)
            {
                shown = v.Scene;
                var crossed = v.Scene == "crossing" ? Crossed(level, [], RoadType.Collector) : v.Scene.StartsWith("cond-") ? Crossed(level, [], RoadType.Collector, Enum.Parse<RoadCondition>(v.Scene[5..])) : v.Scene == "pads" ? Crossed(level, ["Timber", "Concrete", "Strips", "Asphalt"], RoadType.Local) : default;
                var roads = Lay(v.Scene is "crossing" or "pads" || v.Scene.StartsWith("cond-") ? [] : Scenes.Concat(Open).Single(q => q.Name == v.Scene).Roads, (_, _) => level);
                var pieces = crossed.Track ?? [];
                renderer.Crossings.Set(crossed.Layout is { } layout ? [(layout, CentreLine.Double, CentreLine.Double)] : [], new HashSet<Tile> { Home });
                renderer.Track.Set(Home, TrackMesh.Build(Home, pieces, [], [], 0.5f));
                renderer.Roads.Set(roads.TileSegments, roads.TileAreas, _ => null, (_, _) => true);
                Peek.Field<Task>(renderer.Roads, "_work")?.Wait();
                var beds = BedsOf(roads);
                if (crossed.Bed is { } under)
                    beds.Add(under);
                for (var j = -1; j <= 1; j++)
                    for (var i = -1; i <= 1; i++)
                    {
                        var tile = new Tile(Home.I + i, Home.J + j);
                        if (!Directory.Exists(TileFiles.FolderOf(tile)))
                            continue;
                        var local = new Tile(tile.I - source.Origin.I, tile.J - source.Origin.J);
                        TerrainSource.Edits.Open(tile).Trackbed = Trackbed.Build(tile, pieces, beds, []);
                        TerrainSource.Edits.Open(tile).Painted(0, TileEdits.GroundCells - 1);
                        source.EditsOf(local);
                        source.HeightsEdited(local.I * source.Quads - 1, -(local.J + 1) * source.Quads - 1, (local.I + 1) * source.Quads + 1, -local.J * source.Quads + 1);
                    }

                source.GroundEdited();
                TerrainSource.Edits.PaintChanged();
            }

            const float East = MathF.PI / 2f;
            Settle(cx + v.X, level + v.Up, cz + v.Z, East + v.Yaw, v.Pitch, 2.0, 15.0);
            var pixels = Draw(cx + v.X, level + v.Up, cz + v.Z, East + v.Yaw, v.Pitch, 6, true)!;
            // (How long the roads take the graphics card, of a few dozen frames: the middle one.)
            if (v.Name.StartsWith("paint", StringComparison.Ordinal))
            {
                OffScreen.Timed();
                Draw(cx + v.X, level + v.Up, cz + v.Z, East + v.Yaw, v.Pitch, 60, false);
                var took = OffScreen.Timed().Where(t => t.Owner is "Grade crossings").Select(t => t.Milliseconds).Order().ToList();
                run.Note($"NOTE  {v.Name}: roads {(took.Count > 0 ? took[took.Count / 2] : float.NaN):0.000} ms on the graphics card, {took.Count} frames");
            }

            // (What the broken edges round here come to, and what keeping them costs the main thread a frame.)
            if (v.Name.StartsWith("edge", StringComparison.Ordinal))
            {
                var lips = Peek.Field<RoadLips>(renderer, "_lips");
                var cells = Peek.Field<System.Collections.IDictionary>(lips, "_cells").Values.Cast<object>().Select(h => (RailWerkz.Vulkan.Mesh?)h.GetType().GetField("Mesh")!.GetValue(h)).OfType<RailWerkz.Vulkan.Mesh>().ToList();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                for (var k = 0; k < 200; k++)
                    lips.Update(source, MidX + v.X, MidZ + v.Z, renderer.Roads.Lips, renderer.Crossings.Lips);
                run.Note($"NOTE  {v.Name}: {cells.Count} cells of broken edge, {clock.Elapsed.TotalMilliseconds / 200.0:0.000} ms a frame looking after them");
            }

            File.WriteAllBytes(Path.Combine(run.Folder, v.Name + ".png"), WorldPicture.Png((OffScreen.PictureSize, false, pixels)));
        }

        run.Write();
        Environment.Exit(run.Passed ? 0 : 1);
        return 0;
    }
}
