using System.Globalization;
using System.Xml.Linq;
using RailWerkz.Core.Logging;

namespace Highball.Sim;

/// A route's road traffic (its AITraffic.xml: Content/Route/<route>/AITraffic.xml): which vehicles drive and how often each does, how long
/// between one and the next each way at a crossing (seconds, from to), and how fast they drive (miles an hour):
/// <AITraffic LeastGap="12" MostGap="45" Speed="27">
///   <Vehicle Model="Sedan" Share="35"/>
///   <Vehicle Model="rw_prop_semi" Trailer="rw_prop_box_trailer_road" Share="2"/>
/// </AITraffic>
/// Share: how often it's picked, against the others' (they needn't come to 100). Model: a vehicle's in Content (RoadVehicleDef), or a kind
/// made in code (RoadVehicleModels: Sedan, Suv, Pickup, BoxTruck, Semi), in any of its paints. A route with no such file has the kinds
/// made in code, each as often as the next.
public sealed class AiTraffic
{
    /// The vehicles that drive: each line's (a made kind's, one for each paint), and its share.
    public required IReadOnlyList<(RoadVehicleDef[] Of, double Share)> Vehicles { get; init; }

    /// The least and most time between one vehicle and the next each way at a crossing (seconds).
    public double LeastGap { get; private init; } = 12.0;
    public double MostGap { get; private init; } = 45.0;

    /// How fast they drive (metres a second).
    public double Speed { get; private init; } = UsualSpeed * MilesAnHour;

    private const double UsualSpeed = 27.0, MilesAnHour = 0.44704;

    /// A vehicle to drive next, each as often as its share has it.
    public RoadVehicleDef Pick(Random random)
    {
        var at = random.NextDouble() * Vehicles.Sum(v => v.Share);
        foreach (var (of, share) in Vehicles)
            if ((at -= share) < 0.0)
                return of[random.Next(of.Length)];
        return Vehicles[^1].Of[0];
    }

    public static AiTraffic Load(string routeFolder)
    {
        var file = Path.Combine(routeFolder, "AITraffic.xml");
        try
        {
            if (File.Exists(file))
                return Read(XElement.Load(file), file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            Log.Warn($"Road traffic: {file}: {e.Message}");
        }

        return new AiTraffic { Vehicles = [.. RoadVehicleDef.Made.GroupBy(KindOf).Select(k => (k.ToArray(), 1.0))] };
    }

    private static AiTraffic Read(XElement root, string file)
    {
        var vehicles = new List<(RoadVehicleDef[], double)>();
        foreach (var line in root.Elements("Vehicle"))
        {
            var (model, trailer) = (((string?)line.Attribute("Model") ?? "").Trim(), ((string?)line.Attribute("Trailer") ?? "").Trim());
            RoadVehicleDef[] of = RoadVehicleDef.Find(trailer.Length > 0 ? $"{model}+{trailer}" : model) is { } one ? [one]
                : trailer.Length > 0 ? [] : [.. RoadVehicleDef.Made.Where(d => KindOf(d).Equals(model, StringComparison.OrdinalIgnoreCase))];
            var share = NumberOf(line, "Share") ?? 1.0;
            if (of.Length == 0)
                Log.Warn($"Road traffic: {file}: there's no vehicle {model}{(trailer.Length > 0 ? $" with trailer {trailer}" : "")}");
            else if (share > 0.0)
                vehicles.Add((of, share));
        }

        var least = Math.Clamp(NumberOf(root, "LeastGap") ?? 12.0, 1.0, 3600.0);
        return new AiTraffic
        {
            Vehicles = vehicles, LeastGap = least, MostGap = Math.Clamp(NumberOf(root, "MostGap") ?? 45.0, least, 7200.0),
            Speed = Math.Clamp(NumberOf(root, "Speed") ?? UsualSpeed, 5.0, 60.0) * MilesAnHour,
        };
    }

    /// A made vehicle's kind (its id's middle: Made/Sedan/White).
    private static string KindOf(RoadVehicleDef made) => made.Id.Split('/')[1];

    /// An attribute's number; none where it hasn't one, or it isn't a number.
    internal static double? NumberOf(XElement element, string name) =>
        double.TryParse((string?)element.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;
}
