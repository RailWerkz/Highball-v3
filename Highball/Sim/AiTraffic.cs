using System.Globalization;
using System.Xml.Linq;
using Highball.World;
using RailWerkz.Core.Logging;

namespace Highball.Sim;

/// A route's road traffic (its AITraffic.xml: Content/Route/<route>/AITraffic.xml): which vehicles drive and how often each does, how long
/// between one and the next each way at a crossing (seconds, from to), and how fast they drive (miles an hour):
/// <AITraffic LeastGap="12" MostGap="45" Speed="27">
///   <Vehicle Model="Sedan" Share="35"/>
///   <Vehicle Model="rw_prop_semi" Share="9" Color="Red White Blue" Trailer="Box:2 Flatbed:1" Load="Coils"/>
/// </AITraffic>
/// Share: how often it's picked, against the others' (they needn't come to 100). Model: a vehicle's in Content (RoadVehicleDef), or a kind
/// made in code (RoadVehicleModels: Sedan, Suv, Pickup, BoxTruck, Semi), in any of its paints. Anything else is one of the vehicle's options
/// (its Vehicle.xml): the choices it comes in, each as often as the next, or as often as the number after it; an option left out is its
/// first choice, and one that doesn't apply (a load, behind a box trailer) is nothing to it. A route with no such file has the kinds
/// made in code, each as often as the next.
public sealed class AiTraffic
{
    /// The vehicles that drive: each line's (a made kind's, one for each paint), or, one with options, each way it comes; and its share.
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
            var model = ((string?)line.Attribute("Model") ?? "").Trim();
            var share = NumberOf(line, "Share") ?? 1.0;
            if (share <= 0.0)
                continue;
            RoadVehicleDef[] made = [.. RoadVehicleDef.Made.Where(d => KindOf(d).Equals(model, StringComparison.OrdinalIgnoreCase))];
            if (made.Length > 0)
                vehicles.Add((made, share));
            else if (((string?)line.Attribute("Trailer") ?? "").Trim() is var trailer && (ModelKinds.IsOld(model) || ModelKinds.IsOld(trailer)))
            {
                // (By the models there were before they had options, a line for each way it comes.)
                if (RoadVehicleDef.Find(trailer.Length > 0 ? $"{model}+{trailer}" : model) is { } old)
                    vehicles.Add(([old], share));
                else
                    Log.Warn($"Road traffic: {file}: there's no vehicle {model}{(trailer.Length > 0 ? $" with trailer {trailer}" : "")}");
            }
            else if (ModelKinds.Of(model) is null)
                Log.Warn($"Road traffic: {file}: there's no vehicle {model}");
            else
                foreach (var (id, each) in Ways(line, model, share, file))
                    if (RoadVehicleDef.Find(id) is { } one)
                        vehicles.Add(([one], each));
                    else
                        Log.Warn($"Road traffic: {file}: {id} isn't one to drive");
        }

        var least = Math.Clamp(NumberOf(root, "LeastGap") ?? 12.0, 1.0, 3600.0);
        return new AiTraffic
        {
            Vehicles = vehicles, LeastGap = least, MostGap = Math.Clamp(NumberOf(root, "MostGap") ?? 45.0, least, 7200.0),
            Speed = Math.Clamp(NumberOf(root, "Speed") ?? UsualSpeed, 5.0, 60.0) * MilesAnHour,
        };
    }

    /// Every way a line's vehicle comes, by its options there, each with its part of the line's share.
    private static List<(string Id, double Share)> Ways(XElement line, string model, double share, string file)
    {
        var listed = line.Attributes().Where(a => a.Name.LocalName is not ("Model" or "Share")).ToDictionary(a => a.Name.LocalName, a => a.Value, StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ways = new List<(string, double)>();
        Go([], share);
        foreach (var name in listed.Keys.Where(n => !used.Contains(n)))
            Log.Warn($"Road traffic: {file}: {model} has no {name}");
        return ways;

        // (An option at a time, in the order it has them: which it has turns on those before.)
        void Go(List<(string Option, string Choice)> chosen, double each)
        {
            var whole = ModelKinds.Of($"{model} {string.Join(' ', chosen.Select(c => $"{c.Option}:{c.Choice}"))}".Trim())!;
            if (whole.Chosen.Select(c => c.Option).FirstOrDefault(o => listed.ContainsKey(o.Name) && !chosen.Exists(c => c.Option == o.Name)) is not { } option)
            {
                ways.Add(($"{model} {whole.Options}".Trim(), each));
                return;
            }

            used.Add(option.Name);
            var picks = new List<(string Choice, double Weight)>();
            foreach (var one in listed[option.Name].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = one.Split(':');
                if (Array.Find(option.Choices, c => c.Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase)) is not { } choice
                    || (parts.Length > 1 ? double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : -1.0 : 1.0) is not (>= 0.0 and var weight))
                    Log.Warn($"Road traffic: {file}: {model} has no {option.Name} {one}");
                else if (weight > 0.0)
                    picks.Add((choice.Name, weight));
            }

            if (picks.Count == 0)
                picks.Add((option.Choices[0].Name, 1.0));
            var all = picks.Sum(p => p.Weight);
            foreach (var (choice, weight) in picks)
                Go([.. chosen, (option.Name, choice)], each * weight / all);
        }
    }

    /// A made vehicle's kind (its id's middle: Made/Sedan/White).
    private static string KindOf(RoadVehicleDef made) => made.Id.Split('/')[1];

    /// An attribute's number; none where it hasn't one, or it isn't a number.
    internal static double? NumberOf(XElement element, string name) =>
        double.TryParse((string?)element.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;
}
