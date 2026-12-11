using System.Xml.Linq;
using RailWerkz.Core.Logging;

namespace Highball.Sim;

/// What's seen of a car's load (its Vehicle.xml's Load): containers in a well car, its lowest standing so high over the rail (metres),
/// or a model of its own, in so many sorts, each half and full (named for its sort and _half or _full).
public sealed record CarLoad(double? Floor, IReadOnlyList<string> Sorts)
{
    /// A Vehicle.xml's Load (its folder given): Containers, the height its lowest stands at; or Models, one path or more, less their
    /// _half.glb or _full.glb.
    public static CarLoad? Read(XElement? e, string folder)
    {
        if (e is null)
            return null;
        if ((string?)e.Attribute("Containers") is { } floor)
            return new CarLoad(double.Parse(floor, System.Globalization.CultureInfo.InvariantCulture), []);
        var models = ((string?)e.Attribute("Models") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return models.Length > 0 ? new CarLoad(null, [.. models.Select(m => Path.GetFullPath(Path.Combine(folder, m)))]) : null;
    }
}

/// One thing a car's carrying: its model, and how far up over the rail its origin is (metres).
public readonly record struct LoadPiece(string Model, float Up);

/// What cars are seen carrying: a well car, one container up to half loaded and two, stacked, over it; any other with a load of its
/// own, its half up to half loaded and its full over it. Which containers, or which sort, as its Mix (TrainCar) has it.
public static class CarLoads
{
    private static readonly Dictionary<(string Vehicle, int Livery, int Mix, bool Over), LoadPiece[]> _of = [];
    private static List<(string Model, float Height)>? _containers;

    /// The most a car's carrying that shows as none, and the least that shows as the whole.
    private const double Empty = 0.005, Half = 0.5;

    public static IReadOnlyList<LoadPiece> Of(TrainCar car)
    {
        if (car.Def.Load is not { } load || !car.Def.Loads || car.Lading <= Empty)
            return [];
        var key = (car.Def.Id, car.LiveryIndex, car.Mix, car.Lading > Half);
        lock (_of)
            return _of.TryGetValue(key, out var pieces) ? pieces : _of[key] = Pieces(load, key.Id, key.LiveryIndex, key.Mix, key.Item4);
    }

    private static LoadPiece[] Pieces(CarLoad load, string vehicle, int livery, int mix, bool over)
    {
        var hash = 2166136261u;
        foreach (var ch in $"{vehicle}|{livery}|{mix}")
            hash = (hash ^ ch) * 16777619u;
        hash = (hash ^ hash >> 15) * 2246822519u;
        hash ^= hash >> 13;
        if (load.Floor is not { } floor)
            return [new LoadPiece(load.Sorts[(int)(hash % (uint)load.Sorts.Count)] + (over ? "_full.glb" : "_half.glb"), 0f)];
        var all = _containers ??= Containers();
        if (all.Count == 0)
            return [];
        var lower = all[(int)(hash % (uint)all.Count)];
        var upper = all[(int)(hash / 97u % (uint)all.Count)];
        return over ? [new LoadPiece(lower.Model, (float)floor), new LoadPiece(upper.Model, (float)floor + lower.Height)] : [new LoadPiece(lower.Model, (float)floor)];
    }

    /// The containers there are (Loads/Containers/Containers.xml).
    private static List<(string, float)> Containers()
    {
        var folder = Path.Combine(VehicleLibrary.Folder, "Loads", "Containers");
        try
        {
            return [.. XDocument.Load(Path.Combine(folder, "Containers.xml")).Root!.Elements("Container")
                .Select(c => (Path.GetFullPath(Path.Combine(folder, (string)c.Attribute("Model")!)), (float)c.Attribute("Height")!))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException or FormatException or ArgumentNullException)
        {
            Log.Warn($"Loads: Containers.xml: {e.Message}");
            return [];
        }
    }
}
