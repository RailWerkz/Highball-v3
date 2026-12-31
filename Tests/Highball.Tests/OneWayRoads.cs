using System.Globalization;
using System.Text;
using Highball.World;

namespace Highball.Tests;

/// The one-way highway (read only, in a route of its own): a piece laid, set to five lanes running against its part, saved and read
/// back as it was set; its width with each number of lanes (its lanes and both shoulders); and its mesh: its traffic's left edge painted
/// yellow, its right white, its lanes dashed white between, its surface falling from its traffic's left to its right. Its mesh written out
/// (one-way.obj) to look at.
public static class OneWayRoads
{
    public const string Name = "one-way-roads";

    private static readonly Tile Home = new(500, 216);
    private static readonly double MidX = (Home.I + 0.5) * Tiles.Size, MidZ = -(Home.J + 0.5) * Tiles.Size;

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(run.Folder, "route");
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        var regions = Regions.Load(folder);
        var roads = new RoadNetwork(folder, regions);
        roads.Open();
        roads.Begin();
        var (a, b) = ((MidX - 100.0, MidZ), (MidX + 100.0, MidZ));
        var laid = roads.AddSegment(roads.NewNode(a.Item1, 100.0, a.Item2), roads.NewNode(b.Item1, 100.0, b.Item2), TrackPart.Straight(a, b), RoadType.OneWay, "Asphalt");
        roads.SetLook(laid, RoadType.OneWay, "Asphalt", lanes: 5, against: true);
        roads.End();
        // (Written in the background: waited for.)
        Peek.Field<Task>(roads, "_io").Wait();

        var read = new RoadNetwork(folder, regions);
        read.Open();
        // (A route of no regions lists none of its files on opening: the one saved given it.)
        Peek.Field<Dictionary<Tile, string>>(read, "_files")[laid.Tile] = Directory.EnumerateFiles(folder, "Tile_*.xml", SearchOption.AllDirectories).Single();
        read.EnsureLoaded(laid.Tile);
        var back = read.Segments.Values.Single();
        run.Check(back.Type == RoadType.OneWay && back.Lanes == 5 && back.Against, $"one-way: read back {back.Type}, {back.Lanes} lanes, against its part {back.Against}");

        foreach (var n in Enumerable.Range(1, RoadSection.MostLanes))
        {
            var section = RoadSection.Of(RoadType.OneWay, 0.0, n);
            var want = n * 3.66 + 3.0 + 1.2;
            run.Check(section.LanesEach == n && Math.Abs(section.Width - want) < 1e-6, $"one-way: {n} lane(s) {section.Width:0.00} m wide (lanes and shoulders {want:0.00} m)");
        }

        // (Its mesh, built as the world builds it: each vertex across the piece (left of its part), and its height.)
        var meshes = new RoadMeshes();
        meshes.Set(read.TileSegments, read.TileAreas, _ => null, (_, _) => false);
        var work = Peek.Field<Task<List<(Tile Tile, int Signature, TrackVertex[] Vertices, uint[] Indices, GroundCuts Cuts, Dictionary<(int I, int J), LipPiece[]> Lips)>>>(meshes, "_work");
        var (_, _, vertices, indices, _, _) = work.Result.Single();
        var origin = (X: back.Tile.I * Tiles.Size, Z: -back.Tile.J * Tiles.Size);
        var left = JunctionGeometry.LeftOf(back.Part.DirectionAt(0.5));
        double Across(TrackVertex v) => (v.Position.X + origin.X - MidX) * left.X + (v.Position.Z + origin.Z - MidZ) * left.Z;
        var section5 = back.Section;
        var paint = vertices.Where(v => v.Material.X == 9f).ToList();
        bool Yellow(TrackVertex v) => v.Material.Y % 1f * 16f >= 8f;
        // (Each line's middle: its vertices across in pairs, a line's width apart.)
        // (Its paint's vertices across, in order, a line each run of them nearer than half a metre one to the next.)
        var lines = new List<(bool Yellow, double At)>();
        var run_ = new List<TrackVertex>();
        foreach (var v in paint.OrderBy(Across).Append(default))
        {
            if (run_.Count > 0 && (v.Material.X != 9f || Across(v) - Across(run_[^1]) > 0.5))
            {
                lines.Add((Yellow(run_[0]), run_.Average(Across)));
                run_.Clear();
            }

            if (v.Material.X == 9f)
                run_.Add(v);
        }

        run.Note($"NOTE  lines across (left of its part): {string.Join(", ", lines.Select(l => $"{(l.Yellow ? "yellow" : "white")} {l.At:0.00}"))}");
        var yellows = lines.Where(l => l.Yellow).ToList();
        var whites = lines.Where(l => !l.Yellow).ToList();
        // (Against its part, its traffic's left is its part's right.)
        var yellowAt = -(section5.Outer - section5.InnerShoulder);
        var whiteAt = section5.Outer - section5.Shoulder;
        run.Check(yellows.Count == 1 && Math.Abs(yellows[0].At - yellowAt) < 0.1, $"one-way: one yellow line, at {(yellows.Count > 0 ? yellows[0].At : double.NaN):0.00} m (its traffic's left edge {yellowAt:0.00} m)");
        run.Check(whites.Count == 5 && Math.Abs(whites[^1].At - whiteAt) < 0.1, $"one-way: five white lines (its right edge and four between its lanes), its edge at {(whites.Count > 0 ? whites[^1].At : double.NaN):0.00} m ({whiteAt:0.00} m)");
        var gaps = lines.Zip(lines.Skip(1), (p, q) => q.At - p.At).ToList();
        run.Check(gaps.Take(5).All(g => Math.Abs(g - section5.Lane) < 0.1), $"one-way: its lines a lane apart ({string.Join(", ", gaps.Select(g => g.ToString("0.00", CultureInfo.InvariantCulture)))} m)");
        var surface = vertices.Where(v => MathF.Round(v.Material.X) == Crossings.RoadCode("Asphalt") && Math.Abs(Math.Abs(Across(v)) - section5.Outer) < 0.01).ToList();
        var high = surface.Where(v => Across(v) < 0.0).Average(v => v.Position.Y);
        var low = surface.Where(v => Across(v) > 0.0).Average(v => v.Position.Y);
        run.Check(Math.Abs(high - low - Crossings.Crossfall * section5.Width) < 0.01, $"one-way: its traffic's left edge {high - low:0.000} m over its right ({Crossings.Crossfall * section5.Width:0.000} m)");

        var obj = new StringBuilder();
        foreach (var v in vertices)
            obj.Append(CultureInfo.InvariantCulture, $"v {v.Position.X + origin.X - MidX:0.000} {v.Position.Y - 100.0:0.000} {v.Position.Z + origin.Z - MidZ:0.000}\n");
        for (var k = 0; k + 2 < indices.Length; k += 3)
            obj.Append(CultureInfo.InvariantCulture, $"f {indices[k] + 1} {indices[k + 1] + 1} {indices[k + 2] + 1}\n");
        File.WriteAllText(Path.Combine(run.Folder, "one-way.obj"), obj.ToString());
        run.Write();
        return run.Passed ? 0 : 1;
    }
}
