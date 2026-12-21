using System.Xml.Linq;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.Sim;

/// What a train in the symbol database is: what it carries (a manifest, intermodal, a unit train of coal, grain, oil, rock, autoracks,
/// steel or reefers, or other bulk), or the crew's job it is (a local, a yard job, passenger, work, power moving); other, neither said.
public enum DatabaseKind { Manifest, Intermodal, Coal, Grain, Oil, Rock, Autorack, Steel, Reefer, Bulk, Local, Yard, Passenger, Work, LightPower, Other }

/// How often a train in the symbol database runs: daily, weekdays, on set days of the week, as needed, or not any more.
public enum TrainRuns { Daily, Weekdays, Days, AsNeeded, Abolished }

/// A place in the symbol database as written (Rougemere Yard - Detroit, MI), and what it's made of: its yard, city, state or province
/// (none: not said) and the railroad it's a connection with; and how many of the database's trains start and end there. One of each
/// place, shared by every train from or to it.
public sealed class DatabasePlace(string written, string yard, string city, string state, string via)
{
    public string Written { get; } = written;
    public string Yard { get; } = yard;
    public string City { get; } = city;
    public string State { get; } = state;
    public string Via { get; } = via;
    public int From { get; internal set; }
    public int To { get; internal set; }
}

/// A train in the symbol database: its railroad's page (the railroad running it, Operator, where that isn't the page's), symbol, series
/// (its short name, G, and as headed, G Series: Unit Grain Trains), former symbol, what it is (and loaded or empty: none, not said),
/// how often it runs (and on which days: Mon Wed Fri), how often as written, notes, where it's from and going; and its place in the
/// database's list (Index).
public sealed record DatabaseTrain(int Index, string Railroad, string Operator, string Symbol, string Series, string SeriesName, string Former,
    DatabaseKind Kind, bool? Loaded, TrainRuns Runs, string Days, string Frequency, string Notes, DatabasePlace From, DatabasePlace To)
{
    /// The railroad running it.
    public string RunBy => Operator.Length > 0 ? Operator : Railroad;

    /// What it is, in words: its kind, and loaded or empty (Grain empties, Manifest), as a route's symbol list takes a train's type.
    public string KindText => Kind switch
    {
        DatabaseKind.LightPower => "Light engines",
        DatabaseKind.Yard => "Yard job",
        _ => Kind.ToString(),
    } + (Loaded switch { true => " loads", false => " empties", _ => "" });

    /// How often it runs, in short (Daily, Weekdays, Mon Wed Fri, As needed, Abolished).
    public string RunsText => Runs switch
    {
        TrainRuns.Days => Days,
        TrainRuns.AsNeeded => "As needed",
        _ => Runs.ToString(),
    };
}

/// The railroads' real train symbols (Content/Operations/SymbolDatabase: a file a railroad, made from the railroadfan wiki's pages by
/// Tools/Operations/SymbolDatabase.py), read once, in the background, the first time they're asked for.
public static class SymbolDatabase
{
    /// The database: its trains (in railroad and page order), its places (each once), and its railroads.
    public sealed record Read(DatabaseTrain[] Trains, DatabasePlace[] Places, string[] Railroads);

    private static Task<Read>? _read;

    /// The database, once read (none while it's being read: asked for again, it's there when it is).
    public static Read? Get()
    {
        _read ??= Task.Run(ReadAll);
        return _read.IsCompletedSuccessfully ? _read.Result : null;
    }

    private static Read ReadAll()
    {
        var trains = new List<DatabaseTrain>();
        var places = new Dictionary<string, DatabasePlace>(StringComparer.OrdinalIgnoreCase);
        var railroads = new List<string>();
        var folder = ContentPath.Get(Path.Combine("Operations", "SymbolDatabase"));
        if (!Directory.Exists(folder))
            return new Read([], [], []);
        foreach (var file in Directory.GetFiles(folder, "*.xml").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var root = XDocument.Load(file).Root!;
                var railroad = (string?)root.Attribute("Railroad") ?? Path.GetFileNameWithoutExtension(file);
                railroads.Add(railroad);
                foreach (var e in root.Elements("Train"))
                {
                    string S(string name) => (string?)e.Attribute(name) ?? "";
                    DatabasePlace Place(string end)
                    {
                        var written = S(end);
                        if (!places.TryGetValue(written, out var place))
                            places[written] = place = new DatabasePlace(written, S(end + "Yard"), S(end + "City"), S(end + "State"), S(end + "Via"));
                        return place;
                    }

                    var (from, to) = (Place("From"), Place("To"));
                    from.From++;
                    to.To++;
                    trains.Add(new DatabaseTrain(trains.Count, railroad, S("Operator"), S("Symbol"), S("Series"), S("SeriesName"), S("Former"),
                        Enum.TryParse<DatabaseKind>(S("Kind"), out var kind) ? kind : DatabaseKind.Other,
                        S("Loaded") switch { "true" => true, "false" => false, _ => null },
                        Enum.TryParse<TrainRuns>(S("Runs"), out var runs) ? runs : TrainRuns.AsNeeded, S("Days"), S("Frequency"), S("Notes"), from, to));
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Symbol database {Path.GetFileName(file)} couldn't be read: {ex.Message}");
            }
        }

        return new Read([.. trains], [.. places.Values.Where(p => p.Written.Length > 0)], [.. railroads]);
    }
}
