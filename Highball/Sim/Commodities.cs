using System.Xml.Linq;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.Sim;

/// A commodity: its name, and the kinds of car that carry it (VehicleDef.KindName), the usual one first.
public sealed record Commodity(string Name, string[] Cars);

/// What freight's carried (Content/Freight/Commodities.xml), read once, the first time it's wanted.
public static class Commodities
{
    private static List<Commodity>? _all;

    public static IReadOnlyList<Commodity> All => _all ??= Read();

    public static Commodity? Of(string name) => All.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    /// The longest car of any kind a commodity goes in (metres; none where no vehicle's of its kinds).
    public static double? LongestCar(Commodity commodity) =>
        VehicleLibrary.All.Where(v => commodity.Cars.Contains(v.KindName, StringComparer.OrdinalIgnoreCase)).Select(v => (double?)v.Length).Max();

    private static List<Commodity> Read()
    {
        var file = ContentPath.Get(Path.Combine("Freight", "Commodities.xml"));
        try
        {
            return [.. XDocument.Load(file).Root!.Elements("Commodity").Select(e => new Commodity((string)e.Attribute("Name")!,
                ((string?)e.Attribute("Cars") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)))];
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or NullReferenceException or ArgumentException)
        {
            Log.Warn($"Commodities: {e.Message}");
            return [];
        }
    }
}
