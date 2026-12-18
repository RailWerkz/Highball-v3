namespace Highball.Sim;

/// How a train's made up (a scheduled train's, as it's put on: Scheduler). Its cars in blocks, in the order of the places it sets them out
/// at, the farthest first behind its power (so each place's block is at its rear when it gets there), loads ahead of empties within a
/// block; long empty cars not in the first few behind heavy power; hazardous loads no nearer its engines or its rear (the EOT) than
/// Buffer cars; and, on a long or heavy train, some of its power put in it as DP (Remotes): at its rear, or two-thirds back on a very
/// long one.
public static partial class MakeUp
{
    /// How many cars keep a hazardous load from the engines and the rear; how many behind its power long empties are kept from; how long
    /// an empty is long (metres); heavy power (units); a train long enough, or heavy enough, for DP (metres, tonnes); one long enough for
    /// its DP two-thirds back rather than at the rear (metres).
    public const int Buffer = 5, KeepLong = 5, HeavyPower = 3;
    private const double LongCar = 24.0, DpLength = 2000.0, DpTonnes = 9000.0, MidLength = 3000.0;

    /// The train's engines and cars made up. Block: the stop a car's set out at (its index: higher, farther), by its destination tag. Dp:
    /// whether some of its power's put in it as DP as its length and weight call for (not: all of it at its head).
    public static List<TrainCar> Order(List<TrainCar> power, List<TrainCar> cars, Func<TrainCar, int> block, bool withDp = true)
    {
        var ordered = cars.Select((c, k) => (Car: c, K: k)).OrderByDescending(c => block(c.Car)).ThenByDescending(c => c.Car.Lading > 0.5).ThenBy(c => c.K)
            .Select(c => c.Car).ToList();

        // (Long empties kept back from heavy power: each swapped with the nearest car further back in its block that isn't one.)
        bool LongEmpty(TrainCar c) => c.Def.Length > LongCar && c.Lading < 0.5;
        if (power.Count >= HeavyPower)
            for (var k = 0; k < Math.Min(KeepLong, ordered.Count); k++)
                if (LongEmpty(ordered[k]) && Swap(ordered, k, j => j >= KeepLong && block(ordered[j]) == block(ordered[k]) && !LongEmpty(ordered[j])) < 0)
                    Swap(ordered, k, j => j >= KeepLong && !LongEmpty(ordered[j]));

        // (Hazardous loads kept Buffer cars from each end: swapped into the middle, in their block if they can be.)
        bool Hazard(TrainCar c) => c.Lading > 0.5 && Freight.Hazardous.Contains(c.Commodity);
        bool Middle(int j) => j >= Buffer && j < ordered.Count - Buffer;
        // (Not a long empty swapped into the first few behind heavy power for it.)
        bool Keeps(int k, int j) => power.Count < HeavyPower || k >= KeepLong || !LongEmpty(ordered[j]);
        if (ordered.Count > 2 * Buffer)
            for (var k = 0; k < ordered.Count; k++)
                if (!Middle(k) && Hazard(ordered[k])
                    && Swap(ordered, k, j => Middle(j) && !Hazard(ordered[j]) && Keeps(k, j) && block(ordered[j]) == block(ordered[k])) < 0)
                    Swap(ordered, k, j => Middle(j) && !Hazard(ordered[j]) && Keeps(k, j));

        // (DP on a long or heavy train with power to spare: a third of its units, at the rear, or two-thirds back on a very long one.)
        var all = new List<TrainCar>(power);
        var length = Train.LengthOf([.. power, .. ordered]);
        var tonnes = power.Concat(ordered).Sum(c => c.Mass) / 1000.0;
        var remotes = withDp && power.Count >= HeavyPower && (length > DpLength || tonnes > DpTonnes) ? power.Count / 3 : 0;
        all.RemoveRange(all.Count - remotes, remotes);
        var dp = power.Skip(power.Count - remotes).ToList();
        if (remotes > 0 && length > MidLength)
        {
            var at = ordered.Count * 2 / 3;
            ordered.InsertRange(at, dp);
        }
        else
            ordered.AddRange(dp);

        all.AddRange(ordered);
        return all;
    }

    /// A car swapped with the first other a test lets it (nearest first); the other's index (none: -1).
    private static int Swap(List<TrainCar> cars, int k, Func<int, bool> may)
    {
        var best = -1;
        for (var j = 0; j < cars.Count; j++)
            if (j != k && may(j) && (best < 0 || Math.Abs(j - k) < Math.Abs(best - k)))
                best = j;
        if (best >= 0)
            (cars[k], cars[best]) = (cars[best], cars[k]);
        return best;
    }
}
