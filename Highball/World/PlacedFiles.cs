using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.World;

/// What a model to place is, and the folder it's in (Content/Meshes/<group>): a building, a yard's or a shop's things, a vehicle.
public enum PlacedGroup { Structures, Props, Vehicles }

/// The models there are to place on the route (route objects, Kind Structure), by name: <name>.glb anywhere under Content/Meshes/Structures,
/// Props and Vehicles (a vehicle in its kind's folder: Vehicles/Semi/), listed once. A route has only a model's name, so one can be moved
/// between folders with what's placed kept. Their painted textures (Body|<x>.png) are shared, in one folder: Textures.
public static class PlacedFiles
{
    /// The painted textures' folder, and the pictures' (<name>.png, Tools/Trainz/building_previews.py's).
    public static string Textures => ContentPath.Get("Meshes/Textures");
    public const string Previews = "Meshes/Previews";

    private static readonly Lazy<Dictionary<string, (string Path, PlacedGroup Group)>> Files = new(List);

    /// A model's file; none where there's none of that name.
    public static string? Find(string name) => Files.Value.TryGetValue(name, out var file) ? file.Path : null;

    /// Which group a model's in, or a kind with options (ModelKinds); a building where there's none of that name.
    public static PlacedGroup GroupOf(string name) => Files.Value.TryGetValue(name, out var file) ? file.Group : ModelKinds.Find(name)?.Group ?? PlacedGroup.Structures;

    /// What there is to place of a group, in order: its kinds with options (ModelKinds) by their ids, and its models that aren't of one.
    public static string[] NamesIn(PlacedGroup group) => [.. Files.Value.Where(f => f.Value.Group == group && !ModelKinds.OnlyPart(f.Key) && !ModelKinds.IsOld(f.Key)).Select(f => f.Key)
        .Union(ModelKinds.In(group).Select(k => k.Id), StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

    private static Dictionary<string, (string Path, PlacedGroup Group)> List()
    {
        var files = new Dictionary<string, (string Path, PlacedGroup Group)>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in Enum.GetValues<PlacedGroup>())
        {
            var folder = ContentPath.Get($"Meshes/{group}");
            if (!Directory.Exists(folder))
                continue;
            foreach (var path in Directory.EnumerateFiles(folder, "*.glb", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
                if (!files.TryAdd(Path.GetFileNameWithoutExtension(path), (path, group)))
                    Log.Warn($"Models to place: two named {Path.GetFileNameWithoutExtension(path)}: {path} left out");
        }

        return files;
    }
}
