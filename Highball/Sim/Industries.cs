using Highball.World;

namespace Highball.Sim;

/// The route's industries at work (the host's): an industry works a car tagged for it (its destination the industry's code) standing on
/// one of its tracks, of a car type it takes, empty where that type's made into loads (loaded, where into empties), as many at once as
/// the type's capacity: once it's stood there the type's hours (the route's clock), it's loaded or emptied and tagged on, to one of the
/// type's outgoing tags (none: the nearest yard). A car tagged elsewhere isn't worked. What they want (Demand, For) tags made-up trains'
/// cars (MakeUp.Made).
public sealed class Industries
{
    /// How often the industries are looked at (seconds), and how far from a track's stretch a car's middle may be and be on it (metres).
    private const double LookEvery = 5.0, OnTrack = 6.0;

    private double _since;
    private DateTime? _last;

    /// Run on so many seconds (the host's).
    internal void Step(Simulation sim, double seconds)
    {
        _since += seconds;
        if (_since < LookEvery)
            return;
        _since = 0.0;
        var now = Scheduler.Now();
        var hours = _last is { } last && now >= last ? Math.Min((now - last).TotalHours, 1.0) : 0.0;
        _last = now;
        var lines = sim.Railway.Lines;
        foreach (var industry in lines.Industries.Where(i => i.Code.Length > 0 && i.Cars.Length > 0))
        {
            var tracks = lines.IndustryTracks.Where(t => t.Industry == industry.Id).ToList();
            if (tracks.Count == 0)
                continue;
            var working = new Dictionary<IndustryCar, int>();
            foreach (var train in sim.Trains)
            {
                if (Math.Abs(train.Speed) > Simulation.CrewStopped || !train.Cars.Any(c => Tagged(c, industry)))
                    continue;
                var changed = false;
                for (var k = 0; k < train.Cars.Count; k++)
                {
                    var car = train.Cars[k];
                    if (!Tagged(car, industry) || TypeFor(industry, car) is not { } type)
                        continue;
                    var at = Freight.CarAt(sim.Railway, train, k);
                    if (!tracks.Exists(t => Lineup.Distance(t.From, t.To, at) <= OnTrack))
                        continue;
                    var busy = working.GetValueOrDefault(type);
                    if (busy >= Math.Max(type.Capacity, 1))
                        continue;
                    working[type] = busy + 1;
                    car.Worked += hours;
                    if (car.Worked < type.Hours)
                        continue;
                    var to = type.Out.Length > 0 ? type.Out[Random.Shared.Next(type.Out.Length)] : YardNear(lines, tracks[0].From);
                    (car.Lading, car.Commodity, car.Destination, car.Worked) = type.Loads ? (1.0, LoadOf(car.Def), to, 0.0) : (0.0, "", to, 0.0);
                    changed = true;
                }

                if (changed)
                    sim.Retell(train);
            }
        }
    }

    /// Whether a car's tagged for an industry.
    private static bool Tagged(TrainCar car, Industry industry) => string.Equals(car.Destination, industry.Code, StringComparison.OrdinalIgnoreCase);

    /// The car type of an industry's that works a car: its type, empty where it's made into loads, loaded where into empties.
    private static IndustryCar? TypeFor(Industry industry, TrainCar car) =>
        Array.Find(industry.Cars, t => string.Equals(t.Kind, car.Def.KindName, StringComparison.OrdinalIgnoreCase) && t.Loads == car.Lading <= 0.5);

    /// What a car's loaded with: the first commodity its kind carries (none, none does).
    private static string LoadOf(VehicleDef def) => Commodities.All.FirstOrDefault(c => Carries(c.Name, def))?.Name ?? "";

    /// Whether a kind of car carries a commodity.
    public static bool Carries(string commodity, VehicleDef def) =>
        Commodities.Of(commodity)?.Cars.Contains(def.KindName, StringComparer.OrdinalIgnoreCase) == true;

    /// The code of the yard nearest somewhere (none: the route has no yard).
    private static string YardNear(LineData lines, (double X, double Z) at) =>
        lines.Locations.Where(l => l.Kind == LocationKind.Yard && l.Code.Length > 0)
            .MinBy(l => (l.At.X - at.X) * (l.At.X - at.X) + (l.At.Z - at.Z) * (l.At.Z - at.Z))?.Code ?? "";

    /// The car types of the car kinds there are (VehicleDef.KindName), in order.
    public static List<string> CarTypes() =>
        [.. VehicleLibrary.All.Where(v => v.Kind == VehicleKind.Car && v.KindName.Length > 0).Select(v => v.KindName).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)];

    /// What the route's industries want, each with its weight (cars a day: its capacity worked round the clock): a car of a type, loaded
    /// where it's emptied there, empty where it's loaded there, tagged for the industry (its code).
    public static List<(double Weight, string Kind, bool Loaded, string To)> Demand(LineData lines)
    {
        var wants = new List<(double, string, bool, string)>();
        foreach (var industry in lines.Industries.Where(i => i.Code.Length > 0 && lines.IndustryTracks.Exists(t => t.Industry == i.Id)))
            foreach (var type in industry.Cars.Where(t => t.Capacity > 0 && t.Hours > 0.0))
                wants.Add((type.Capacity * 24.0 / type.Hours, type.Kind, !type.Loads, industry.Code));
        return wants;
    }

    /// The industry a car's for (its code), picked by how many a day each wants such a car; none, none wants it.
    public static string? For(List<(double Weight, string Kind, bool Loaded, string To)> demand, TrainCar car, Random random)
    {
        var loaded = car.Lading > 0.5;
        var wants = demand.Where(d => d.Loaded == loaded && string.Equals(d.Kind, car.Def.KindName, StringComparison.OrdinalIgnoreCase)).ToList();
        var total = wants.Sum(d => d.Weight);
        if (total <= 0.0)
            return null;
        var pick = random.NextDouble() * total;
        foreach (var d in wants)
            if ((pick -= d.Weight) <= 0.0)
                return d.To;
        return wants[^1].To;
    }
}
