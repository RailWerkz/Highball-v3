using System.Globalization;
using System.Xml.Linq;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.Sim;

/// A consist saved to be made up again (its symbol and its cars, front first), as a file of its own in the player's data
/// (UserData/Trains/<its name>.xml); when it was saved is the file's own time. One with where it stands too is a train (SavedTrain).
public sealed record SavedConsist(string Name, DateTime Saved, string Symbol, IReadOnlyList<CarSpec> Cars);

/// The consists saved: listed, read, written and deleted. Each car's kept by its vehicle's id and its livery's (not their places in the
/// lists, which change as vehicles are added).
public static class ConsistFiles
{
    private static string Folder => Path.Combine(ContentPath.UserData, "Trains");

    /// The longest a consist's (or a train's) name may be.
    public const int LongestName = 40;

    /// Every consist saved, newest first; one that can't be read is left out.
    public static List<SavedConsist> All()
    {
        if (!Directory.Exists(Folder))
            return [];
        var trains = new List<SavedConsist>();
        foreach (var file in Directory.EnumerateFiles(Folder, "*.xml"))
            if (Read(file) is { } train)
                trains.Add(train);
        trains.Sort((a, b) => b.Saved.CompareTo(a.Saved));
        return trains;
    }

    private static SavedConsist? Read(string file)
    {
        try
        {
            var root = XDocument.Load(file).Root ?? throw new InvalidDataException("empty");
            return new SavedConsist(Path.GetFileNameWithoutExtension(file), File.GetLastWriteTime(file), (string?)root.Attribute("Symbol") ?? "", CarsOf(root));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException or InvalidDataException or FormatException)
        {
            Log.Warn($"Consists: {Path.GetFileName(file)}: {e.Message}");
            return null;
        }
    }

    /// The cars a file has, front first.
    internal static List<CarSpec> CarsOf(XElement root)
    {
        var cars = new List<CarSpec>();
        foreach (var car in root.Elements("Car"))
        {
            var vehicle = (string?)car.Attribute("Vehicle") ?? "";
            var livery = VehicleLibrary.Find(vehicle) is { } def ? Math.Max(0, def.Liveries.ToList().FindIndex(l => l.Id == (string?)car.Attribute("Livery"))) : 0;
            cars.Add(new CarSpec(vehicle, livery, (bool?)car.Attribute("Reversed") ?? false, (double?)car.Attribute("Lading") ?? 0.0,
                (string?)car.Attribute("RoadNumber") ?? "", (string?)car.Attribute("Destination") ?? TrainCar.NoDestination,
                Devices(car)));
        }

        return cars;
    }

    /// What's hung on a car's couplers, as a file has it.
    private static readonly (string Name, Func<TrainCar, EndDevice> Of)[] Ends = [("FrontDevice", c => c.FrontDevice), ("RearDevice", c => c.RearDevice)];

    private static byte Devices(XElement car)
    {
        int Of(string end) => Enum.TryParse<EndDevice>((string?)car.Attribute(end), out var device) && Enum.IsDefined(device) ? (int)device : 0;
        return (byte)(Of(Ends[0].Name) | Of(Ends[1].Name) << 4);
    }

    /// A name made fit for a file's: what Windows won't take in one left out, trimmed, LongestName at most.
    public static string Fit(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        return new string([.. name.Where(c => !bad.Contains(c)).Take(LongestName)]).Trim().TrimEnd('.');
    }

    /// A car as a file has it.
    internal static XElement Car(TrainCar c) => new("Car", new XAttribute("Vehicle", c.Def.Id), new XAttribute("Livery", c.Livery.Id), new XAttribute("Reversed", c.Reversed),
        new XAttribute("Lading", c.Lading.ToString("0.###", CultureInfo.InvariantCulture)), new XAttribute("RoadNumber", c.RoadNumber),
        new XAttribute("Destination", c.Destination), Ends.Where(e => e.Of(c) != EndDevice.None).Select(e => new XAttribute(e.Name, e.Of(c))));

    /// A consist saved under a name (in place of one of that name). Why not, if it couldn't be.
    public static string? Write(string name, string symbol, IEnumerable<TrainCar> cars)
    {
        name = Fit(name);
        if (name.Length == 0)
            return "Give it a name";
        var root = new XElement("Train", new XAttribute("Symbol", symbol), cars.Select(Car));
        try
        {
            Directory.CreateDirectory(Folder);
            new XDocument(root).Save(Path.Combine(Folder, name + ".xml"));
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }

    /// A saved consist taken away (to the Recycle Bin).
    public static void Delete(string name)
    {
        var file = Path.Combine(Folder, Fit(name) + ".xml");
        if (File.Exists(file))
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(file, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }
}
