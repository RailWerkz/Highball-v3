using System.Globalization;
using System.Xml.Linq;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.Sim;

/// What a vehicle is: a locomotive (it pulls) or any of the cars it pulls (their kind as their file names it).
public enum VehicleKind { Locomotive, Car }

/// One of a vehicle's paint schemes: its id and name, and its model (a .glb's full path).
public sealed record Livery(string Id, string Name, string Model);

/// A vehicle as its Vehicle.xml has it (Content/Meshes/RailVehicles/.../Vehicle.xml), in SI units: its sizes (metres), masses (kg),
/// traction (watts, newtons; a locomotive's), top speed (metres a second), how its model's put together (its own trucks, or the
/// shared freight trucks' model of a name; its model's materials left out), and its liveries.
public sealed record VehicleDef(string Id, string Name, VehicleKind Kind, string KindName, string Type, double Length, double TruckCentres,
    double FrontOverhang, int Axles, double WheelDiameter, double MassEmpty, double MassLoaded, double Adhesion, double Power,
    double StartingEffort, double ContinuousEffort, double DynamicEffort, double MaxSpeed, string? Trucks, string[] Hide,
    IReadOnlyList<Livery> Liveries)
{
    /// Whether it carries a load (a car whose loaded mass is more than its empty).
    public bool Loads => MassLoaded > MassEmpty;

    /// How far its truck pins are from its middle, along it (its front's +, its rear's -): its centres either side of the middle of its
    /// pulling faces, as its overhangs put them.
    public double FrontTruck => Length * 0.5 - FrontOverhang;
    public double RearTruck => FrontTruck - TruckCentres;
}

/// The shared coupler (Couplers/Coupler.xml): its model, the height of its pivot over the railhead, how far its knuckle's nose is from
/// it, and how far that nose stands past its pulling face (metres; two coupled overlap by twice this).
public sealed record CouplerDef(string Model, double Height, double Reach, double KnuckleNose);

/// Every vehicle there is (each Vehicle.xml under Content/Meshes/RailVehicles), by id, in their names' order; the shared coupler; and
/// where the shared freight trucks' models are. Read once.
public static class VehicleLibrary
{
    private static List<VehicleDef>? _all;
    private static CouplerDef? _coupler;

    public static string Folder => ContentPath.Get(Path.Combine("Meshes", "RailVehicles"));

    public static IReadOnlyList<VehicleDef> All => _all ??= Read();

    public static VehicleDef? Find(string id) => All.FirstOrDefault(v => v.Id == id);

    public static CouplerDef Coupler => _coupler ??= ReadCoupler();

    /// A shared freight truck's model (Trucks/<name>.glb).
    public static string TruckModel(string name) => Path.Combine(Folder, "Trucks", name + ".glb");

    private static List<VehicleDef> Read()
    {
        var found = new List<VehicleDef>();
        if (!Directory.Exists(Folder))
            return found;
        foreach (var file in Directory.EnumerateFiles(Folder, "Vehicle.xml", SearchOption.AllDirectories))
        {
            try
            {
                found.Add(ReadVehicle(file));
            }
            catch (Exception e) when (e is IOException or System.Xml.XmlException or FormatException or InvalidDataException)
            {
                Log.Warn($"Vehicles: {Path.GetRelativePath(Folder, file)}: {e.Message}");
            }
        }

        return [.. found.OrderBy(v => v.Kind).ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static double Number(XElement? e, string name, double fallback = 0.0) =>
        (string?)e?.Attribute(name) is { } text ? double.Parse(text, CultureInfo.InvariantCulture) : fallback;

    private static VehicleDef ReadVehicle(string file)
    {
        var root = XDocument.Load(file).Root ?? throw new InvalidDataException("empty");
        var folder = Path.GetDirectoryName(file)!;
        var (size, mass, traction, speed, model) = (root.Element("Size"), root.Element("Mass"), root.Element("Traction"), root.Element("Speed"), root.Element("Model"));
        var kindName = (string?)root.Attribute("Kind") ?? "Car";
        var liveries = root.Element("Liveries")?.Elements("Livery")
            .Select(l => new Livery((string)l.Attribute("Id")!, (string?)l.Attribute("Name") ?? (string)l.Attribute("Id")!,
                Path.GetFullPath(Path.Combine(folder, (string)l.Attribute("Model")!))))
            .ToList() ?? [];
        if (liveries.Count == 0)
            throw new InvalidDataException("no liveries");
        var trucks = (string?)model?.Attribute("Trucks");
        return new VehicleDef(
            (string?)root.Attribute("Id") ?? throw new InvalidDataException("no Id"),
            (string?)root.Attribute("Name") ?? "",
            kindName == "Locomotive" ? VehicleKind.Locomotive : VehicleKind.Car,
            kindName,
            (string?)root.Attribute("Type") ?? "",
            Number(size, "Length"), Number(size, "TruckCentres"), Number(size, "FrontOverhang"), (int)Number(size, "Axles", 4), Number(size, "WheelDiameter", 0.838),
            Number(mass, "Empty"), Number(mass, "Loaded", Number(mass, "Empty")),
            Number(traction, "Adhesion"), Number(traction, "Power") * 1000.0, Number(traction, "StartingEffort") * 1000.0,
            Number(traction, "ContinuousEffort") * 1000.0, Number(traction, "DynamicEffort") * 1000.0,
            Number(speed, "Max", 100.0) / 3.6,
            trucks == "Own" ? null : trucks,
            ((string?)model?.Attribute("Hide") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries),
            liveries);
    }

    private static CouplerDef ReadCoupler()
    {
        var file = Path.Combine(Folder, "Couplers", "Coupler.xml");
        var root = XDocument.Load(file).Root ?? throw new InvalidDataException("Coupler.xml is empty");
        return new CouplerDef(Path.Combine(Folder, "Couplers", (string?)root.Attribute("Model") ?? "coupler.glb"), Number(root, "Height"), Number(root, "Reach"), Number(root, "KnuckleNose"));
    }
}
