using Highball.World;

namespace Highball.Sim;

/// Freight cars as the route knows them: what's carried as hazardous materials, a car's name and road number, where a car is, and the
/// place beyond the route nearest somewhere. A car's lading and destination tag are set by the schedule's block it came in with; they
/// change only as players change them.
public static class Freight
{
    /// The commodities carried as hazardous materials (placed in a train apart from its engines and its rear: MakeUp).
    public static readonly HashSet<string> Hazardous = new(StringComparer.OrdinalIgnoreCase) { "Chemicals", "Ethanol", "Crude oil", "LPG" };

    /// A car as it's known: its reporting mark (its livery's, else its livery's name) and its number (its own, else its livery's).
    public static string NameOf(TrainCar car)
    {
        var livery = car.Livery;
        var mark = livery.Mark.Length > 0 ? livery.Mark : livery.Name;
        var number = car.RoadNumber.Length > 0 ? car.RoadNumber : livery.Number;
        return number.Length > 0 ? $"{mark} {number}" : mark;
    }

    /// A road number for a new car of a kind in a livery: one its livery may carry (in its range, no longer than a car's painted with),
    /// none of the names taken; empty (its livery's own) if none's found.
    public static string NumberFor(VehicleDef def, int livery, IReadOnlySet<string> taken)
    {
        if (def.Liveries.Count == 0)
            return "";
        var paint = def.Liveries[Math.Clamp(livery, 0, def.Liveries.Count - 1)];
        var mark = paint.Mark.Length > 0 ? paint.Mark : paint.Name;
        var (lo, hi) = (Math.Max(paint.First, 1), Math.Min(paint.Last, (int)Math.Pow(10, VehiclePose.MostDigits) - 1));
        for (var tries = 0; tries < 50 && lo <= hi; tries++)
        {
            var number = Random.Shared.Next(lo, hi + 1);
            if (paint.Carried(number.ToString(System.Globalization.CultureInfo.InvariantCulture)) is { } carried && !taken.Contains($"{mark} {carried}"))
                return carried;
        }

        return "";
    }

    /// Where a car of a train is (its middle).
    public static (double X, double Z) CarAt(Railway railway, Train train, int k)
    {
        var (leg, along) = train.Path.At(train.CentreOf(k));
        var at = railway.Place(leg, along).At;
        return (at.X, at.Z);
    }

    /// The Beyond place nearest somewhere (none: the route has none).
    public static LineLocation? BeyondNear(LineData lines, (double X, double Z) at) =>
        lines.Locations.Where(l => l.Kind == LocationKind.Beyond).MinBy(l => (l.At.X - at.X) * (l.At.X - at.X) + (l.At.Z - at.Z) * (l.At.Z - at.Z));
}
