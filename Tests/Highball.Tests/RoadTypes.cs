using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Highball.World;

namespace Highball.Tests;

/// The road types (no window, in a network of their own that's never saved): "road-types before" writes each older type's mesh as one
/// number (a straight and a curve, a street joining them, a guard rail), to compare with the numbers the types had before the new ones
/// were made (Before).
public static partial class RoadTypes
{
    public const string Name = "road-types";

    private static readonly Tile Home = new(500, 216);
    private static readonly double MidX = (Home.I + 0.5) * Tiles.Size, MidZ = -(Home.J + 0.5) * Tiles.Size;

    /// The older types' meshes' numbers, made here: a type, then its number.
    private static Dictionary<string, string> OlderMeshes()
    {
        var made = new Dictionary<string, string>();
        foreach (var type in Enum.GetValues<RoadType>().Where(t => t <= RoadType.OneWay))
            foreach (var surface in new[] { "Asphalt", "Concrete", "Dirt" })
            {
                var roads = NewNetwork();
                var (a, b, c) = ((MidX - 90.0, MidZ), (MidX, MidZ), (MidX + 80.0, MidZ + 30.0));
                var (na, nb, nc) = (roads.NewNode(a.Item1, 100.0, a.Item2), roads.NewNode(b.Item1, 101.0, b.Item2), roads.NewNode(c.Item1, 102.0, c.Item2));
                var first = roads.AddSegment(na, nb, TrackPart.Straight(a, b), type, surface);
                roads.AddSegment(nb, nc, TrackPart.Through(b, (MidX + 45.0, MidZ + 8.0), c), type, surface);
                roads.SetRails(first, GuardRails.Both);
                // (A one-way highway's place among the others where they meet has changed: only the others are joined.)
                if (type != RoadType.OneWay)
                {
                    var d = (MidX, MidZ + 60.0);
                    roads.AddSegment(nb, roads.NewNode(d.Item1, 101.0, d.Item2), TrackPart.Straight(b, d), RoadType.Local, surface);
                }

                var text = new StringBuilder();
                foreach (var (vertices, indices) in MeshesOf(roads))
                {
                    foreach (var v in vertices)
                    {
                        text.Append(CultureInfo.InvariantCulture, $"{v.Position.X:0.000} {v.Position.Y:0.000} {v.Position.Z:0.000};");
                        // (Concrete's now jointed, so counts its slabs across from its lanes; dirt's look has another number.)
                        if (surface == "Asphalt")
                            text.Append(CultureInfo.InvariantCulture, $"{v.Uv.X:0.000} {v.Uv.Y:0.000} {v.Material.X} {v.Material.Y:0.0000};");
                    }

                    text.Append(string.Join(',', indices));
                }

                made[$"{type} {surface}"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.Replace("-0.000", "0.000").ToString())))[..16];
            }

        return made;
    }

    private static RoadNetwork NewNetwork()
    {
        var folder = Path.Combine(Path.GetTempPath(), "highball-road-types");
        Directory.CreateDirectory(folder);
        var roads = new RoadNetwork(folder, Regions.Load(folder));
        roads.Open();
        return roads;
    }

    private static List<(TrackVertex[] Vertices, uint[] Indices)> MeshesOf(RoadNetwork roads)
    {
        var meshes = new RoadMeshes();
        meshes.Set(roads.TileSegments, roads.TileAreas, _ => null, (_, _) => false);
        var work = Peek.Field<Task<List<(Tile Tile, int Signature, TrackVertex[] Vertices, uint[] Indices, GroundCuts Cuts, Dictionary<(int I, int J), LipPiece[]> Lips)>>>(meshes, "_work");
        return [.. work.Result.Select(w => (w.Vertices, w.Indices))];
    }

    public static int Before()
    {
        foreach (var (name, number) in OlderMeshes())
            Console.WriteLine($"        [\"{name}\"] = \"{number}\",");
        return 0;
    }
}
