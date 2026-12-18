using Highball.World;

namespace Highball.Sim;

/// A train on the lineup: when it's due, its symbol and class, where it's from and going, how late it is (none: not due yet, or on
/// time), where it is now (empty: not on yet), and its train (-1: not on yet).
public sealed record LineupRow(DateTime Due, string Symbol, string Class, string From, string To, TimeSpan? Late, string Where, int Train);

/// The lineup (World.LineData.Schedule, the Scheduler's runs): the scheduled trains on the route, those due and waiting to come on,
/// and those due in the next few hours, by when they're due.
public static class Lineup
{
    /// How far ahead it looks (hours), and how near a place a train's front must be to be at it (metres).
    public const double Hours = 6.0;

    private const double AtPlace = 30.0;

    /// How late, as it's shown: minutes, or hours and minutes.
    public static string LateText(TimeSpan? late) => late is not { } l ? "" : l.TotalMinutes < 60.0 ? $"{(int)l.TotalMinutes} MIN" : $"{(int)l.TotalHours} H {l.Minutes:00}";

    private static List<LineupRow> _rows = [];
    private static (Simulation? Sim, long At) _made;

    /// How often the rows are made again (milliseconds).
    private const long Every = 500;

    /// The rows, made again every half second.
    public static List<LineupRow> Rows(Simulation sim)
    {
        if (ReferenceEquals(_made.Sim, sim) && Environment.TickCount64 - _made.At < Every)
            return _rows;
        (_rows, _made) = (Make(sim), (sim, Environment.TickCount64));
        return _rows;
    }

    private static List<LineupRow> Make(Simulation sim)
    {
        var lines = sim.Railway.Lines;
        var scheduler = sim.Scheduler;
        var entries = scheduler.Entries(sim);
        var now = scheduler.Checked ?? Scheduler.Now();
        var rows = new List<LineupRow>();
        LineupRow Row(ScheduledTrain entry, DateTime due, TimeSpan? late, string where, int train)
        {
            var reading = Symbols.Read(entry.Symbol, lines);
            string Name(int set, string? name, string? code) =>
                set != 0 ? lines.Locations.Find(l => l.Id == set)?.Name ?? "" : name ?? code ?? "";
            return new LineupRow(due, entry.Symbol, reading?.Class ?? "", Name(entry.From, reading?.FromName, reading?.From),
                Name(entry.To, reading?.ToName, reading?.To), late is { TotalMinutes: >= 1.0 } l ? l : null, where, train);
        }

        foreach (var running in scheduler.Running.Values)
            if (entries.Find(e => e.Id == running.Run.Entry) is { } entry)
            {
                var train = sim.Trains.Find(t => t.Id == running.Train);
                rows.Add(Row(entry, running.Run.Due, running.Appeared - running.Run.Due, train is null ? "" : Where(sim, train), running.Train));
            }

        foreach (var run in scheduler.Waiting)
            if (entries.Find(e => e.Id == run.Entry) is { } entry)
                rows.Add(Row(entry, run.Due, now - run.Due, "", -1));

        foreach (var entry in entries)
            for (var day = now.Date; day <= now.AddHours(Hours).Date; day = day.AddDays(1))
            {
                var due = day.AddMinutes(Math.Round(entry.Hour * 60.0));
                if (due > now && due <= now.AddHours(Hours) && entry.RunsOn(day) && !scheduler.Ran.Contains((entry.Id, day)))
                    rows.Add(Row(entry, due, null, "", -1));
            }

        rows.Sort((a, b) => a.Due.CompareTo(b.Due));
        return rows;
    }

    /// Where a train is: at a place (its front within one), else near the nearest.
    internal static string Where(Simulation sim, Train train)
    {
        var at = sim.Railway.Place(train.Path.FrontLeg, train.Path.Front).At;
        var (x, z) = (at.X, at.Z);
        // (None, on a route with no places.)
        var lines = sim.Railway.Lines;
        var nearest = lines.Locations.Where(l => l.Kind != LocationKind.Beyond).MinBy(l => DistanceTo(lines, l, (x, z)));
        return nearest is null ? "" : DistanceTo(lines, nearest, (x, z)) <= AtPlace ? $"At {nearest.Name}" : $"Near {nearest.Name}";
    }

    /// How far a point is from a place (metres): a yard, from the nearest of its yard tracks (its point, if it has none); else from its
    /// point.
    internal static double DistanceTo(LineData lines, LineLocation place, (double X, double Z) p)
    {
        if (place.Kind != LocationKind.Yard)
            return Distance(place.At, place.At, p);
        var nearest = double.MaxValue;
        foreach (var y in lines.YardTracks)
            if (y.Yard == place.Id)
                nearest = Math.Min(nearest, Distance(y.From, y.To, p));
        return nearest < double.MaxValue ? nearest : Distance(place.At, place.At, p);
    }

    /// How far a point is from the line between two places (metres).
    internal static double Distance((double X, double Z) a, (double X, double Z) b, (double X, double Z) p)
    {
        var (dx, dz) = (b.X - a.X, b.Z - a.Z);
        var length = dx * dx + dz * dz;
        var t = length < 1e-9 ? 0.0 : Math.Clamp(((p.X - a.X) * dx + (p.Z - a.Z) * dz) / length, 0.0, 1.0);
        var (cx, cz) = (a.X + t * dx - p.X, a.Z + t * dz - p.Z);
        return Math.Sqrt(cx * cx + cz * cz);
    }
}
