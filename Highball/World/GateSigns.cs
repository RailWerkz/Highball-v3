using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.World;

/// The signs on the chain link fences' gates: the lineside "No Trespassing" ones (Content/Meshes/Signage/CSX: Tools/Signage/signs.py), their plates
/// and words without the post they stand on.
internal static class GateSigns
{
    /// A sign's part, of one look: its middle at the origin, its back at z 0, facing +z.
    public sealed record Group(ModelFile.Look Look, TrackVertex[] Vertices, uint[] Indices)
    {
        public ModelMaps.Maps Read() => PlacedModels.Read(Look, Textures, "fence signs");
    }

    /// Each sign's parts; none of one that can't be read.
    public static Dictionary<GateSign, List<Group>> All => Loaded.Value;

    private static readonly Lazy<Dictionary<GateSign, List<Group>>> Loaded = new(Load);
    private static readonly (GateSign Sign, string Name)[] Names = [(GateSign.Tracks, "No Trespassing"), (GateSign.Strip, "No Trespassing, strip")];

    private static string Textures => ContentPath.Get("Meshes/Signage/Textures");

    /// What reaches this low (metres) is the post.
    private const float PostFoot = 0.5f;

    private static Dictionary<GateSign, List<Group>> Load()
    {
        var signs = new Dictionary<GateSign, List<Group>>();
        try
        {
            foreach (var (name, looks) in ModelFile.ReadGroups(ContentPath.Get("Meshes/Signage/CSX/csx_signs.glb"), " Parent", null))
            {
                if (Array.FindIndex(Names, n => n.Name == name) is not (>= 0 and var which))
                    continue;
                var parts = new List<(ModelFile.Shape Shape, ModelFile.Look Look)>();
                foreach (var (shape, look) in looks)
                    if (SignText.PlaceOf(look.Name) is not { } place)
                        parts.Add((Plate(shape), look));
                    else
                        foreach (var area in SignText.AreasOf(place, shape))
                            if (place.Words is { } words && SignText.Lay(words, area) is { } said && SignText.InkOf(place.Ink) is { } ink)
                                parts.Add((said, ink));
                var all = parts.SelectMany(p => p.Shape.Indices.Select(i => p.Shape.Positions[i])).ToList();
                var (least, most) = (new float3(all.Min(p => p.X), all.Min(p => p.Y), 0f), new float3(all.Max(p => p.X), all.Max(p => p.Y), 0f));
                // (Its back: where the edge of the plate is furthest back.)
                var back = all.Where(p => p.X < least.X + 0.001f).Min(p => p.Z);
                var middle = new float3((least.X + most.X) * 0.5f, (least.Y + most.Y) * 0.5f, back);
                signs[Names[which].Sign] = [.. parts.Where(p => p.Shape.Indices.Length > 0).Select(p =>
                {
                    var (_, material) = PlacedModels.Painted(p.Look, Textures, ownRoughness: false);
                    return new Group(p.Look, [.. p.Shape.Positions.Select((at, k) => new TrackVertex(at - middle, p.Shape.Normals[k], p.Shape.Uvs[k], material))], p.Shape.Indices);
                })];
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            Log.Warn($"Fence signs: {e.Message}");
        }

        return signs;
    }

    /// A sign's body without its post: those of its pieces (what's joined corner to corner) that don't reach down to the ground.
    private static ModelFile.Shape Plate(ModelFile.Shape shape)
    {
        var joined = Enumerable.Range(0, shape.Positions.Length).ToArray();
        int Root(int k) => joined[k] == k ? k : joined[k] = Root(joined[k]);
        var places = new Dictionary<(int, int, int), int>();
        for (var k = 0; k < shape.Positions.Length; k++)
        {
            var p = shape.Positions[k];
            var place = ((int)MathF.Round(p.X * 1e5f), (int)MathF.Round(p.Y * 1e5f), (int)MathF.Round(p.Z * 1e5f));
            if (!places.TryAdd(place, k))
                joined[Root(k)] = Root(places[place]);
        }

        for (var k = 0; k < shape.Indices.Length; k += 3)
        {
            joined[Root((int)shape.Indices[k + 1])] = Root((int)shape.Indices[k]);
            joined[Root((int)shape.Indices[k + 2])] = Root((int)shape.Indices[k]);
        }

        var posts = Enumerable.Range(0, shape.Positions.Length).Where(k => shape.Positions[k].Y < PostFoot).Select(Root).ToHashSet();
        return shape with { Indices = [.. Enumerable.Range(0, shape.Indices.Length / 3).Where(k => !posts.Contains(Root((int)shape.Indices[k * 3]))).SelectMany(k => shape.Indices[(k * 3)..(k * 3 + 3)])] };
    }
}
