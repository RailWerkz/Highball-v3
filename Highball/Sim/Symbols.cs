using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.Sim;

/// A class of train a symbol's class key (a letter, a series' figure) stands for: within so many of its figures where given (a CSX Q's
/// 0 to 99), its name, and its priority (1 the highest). Key * stands for any key not listed.
public sealed record SymbolClass(string Key, int? From, int? To, string Name, int Priority);

/// A symbol's pattern (its groups: class, from, to, number, section, day), and the class it stands for where its pattern carries none.
public sealed record SymbolFormat(Regex Pattern, string? Class);

/// A train listed with where it's from and going (its symbol not carrying them): its symbol (without its day), and its origin's and
/// destination's codes.
public sealed record SymbolTrain(string Symbol, string From, string To);

/// How a railroad's symbols are read (Content/Operations/Symbols/<railroad>.xml).
public sealed record SymbolRules(string Railroad, SymbolFormat[] Formats, SymbolClass[] Classes, SymbolTrain[] Trains);

/// What a symbol reads as: the railroad whose rules read it, its class (and its priority), where it's from and going (each its code
/// and the location that has it), the day it left; and what of it couldn't be read.
public sealed record SymbolReading(string Railroad, string? Class, int? Priority, string? From, string? FromName, string? To, string? ToName, string? Day,
    IReadOnlyList<string> Problems)
{
    /// How many of its parts were read: what it's taken by, over another railroad's reading.
    public int Read => (Class is null ? 0 : 1) + (FromName is null ? 0 : 1) + (ToName is null ? 0 : 1);
}

/// Train symbols read by each railroad's rules: what class a train is and how it ranks, where it's from and going.
public static class Symbols
{
    private static List<SymbolRules>? _all;

    public static IReadOnlyList<SymbolRules> All => _all ??= ReadAll();

    /// The highest priority (a train's class's 1), and the lowest a sheet's Low can put one at.
    public const int Highest = 1, Lowest = 10;

    /// A symbol as it's read: upper case, its hyphens, spaces and underscores left out.
    public static string Clean(string symbol) => new string([.. symbol.ToUpperInvariant().Where(c => c is not ('-' or ' ' or '_'))]);

    /// A symbol read by every railroad's rules, the one that reads most of it taken (railroad, the track's, first: it wins a tie); none
    /// where it's blank.
    public static SymbolReading? Read(string symbol, LineData lines, string? railroad = null)
    {
        var clean = Clean(symbol);
        if (clean.Length == 0)
            return null;
        SymbolReading? best = null;
        foreach (var rules in All.OrderBy(r => string.Equals(r.Railroad, railroad, StringComparison.OrdinalIgnoreCase) ? 0 : 1))
            foreach (var format in rules.Formats)
                if (format.Pattern.Match(clean) is { Success: true } m && ReadOne(rules, format, m, clean, lines) is var reading && (best is null || reading.Read > best.Read))
                    best = reading;
        return best ?? new SymbolReading(railroad ?? "", null, null, null, null, null, null, null, ["isn't laid out as any railroad's symbol is"]);
    }

    private static SymbolReading ReadOne(SymbolRules rules, SymbolFormat format, Match m, string clean, LineData lines)
    {
        string? Group(string name) => m.Groups[name] is { Success: true, Value.Length: > 0 } g ? g.Value : null;
        var problems = new List<string>();
        var key = format.Class ?? Group("class") ?? "";
        int? number = int.TryParse(Group("number"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
        var cls = rules.Classes.FirstOrDefault(c => c.Key == key && (c.From is null || number is { } x && x >= c.From && x <= c.To))
                  ?? rules.Classes.FirstOrDefault(c => c.Key == "*");
        if (cls is null)
            problems.Add($"class {key} isn't one of {rules.Railroad}'s");

        var (from, to) = (Group("from"), Group("to"));
        if (from is null && to is null)
        {
            if (rules.Trains.FirstOrDefault(t => clean.StartsWith(t.Symbol, StringComparison.Ordinal)) is { } listed)
                (from, to) = (listed.From, listed.To);
            else
                problems.Add($"where it's from and going: {rules.Railroad} symbols don't carry them, and it isn't in its train list");
        }

        string? NameOf(string? code, string which)
        {
            if (code is null)
                return null;
            if (lines.Locations.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase)) is { } location)
                return location.Name;
            problems.Add($"{which} {code} isn't any location's code");
            return null;
        }

        var (fromName, toName) = (NameOf(from, "origin"), NameOf(to, "destination"));
        return new SymbolReading(rules.Railroad, cls?.Name, cls?.Priority, from, fromName, to, toName, Group("day"), problems);
    }

    /// A train's priority (1 the highest): its class's, a step higher or lower as its sheet's set High or Low; none, its class unread.
    public static int? PriorityOf(SymbolReading? reading, TrainPriority sheet) => reading?.Priority is not { } priority ? null : sheet switch
    {
        TrainPriority.High => Math.Max(priority - 1, Highest),
        TrainPriority.Low => Math.Min(priority + 1, Lowest),
        _ => priority,
    };

    private static List<SymbolRules> ReadAll()
    {
        var all = new List<SymbolRules>();
        var folder = ContentPath.Get(Path.Combine("Operations", "Symbols"));
        if (!Directory.Exists(folder))
            return all;
        foreach (var file in Directory.EnumerateFiles(folder, "*.xml").Order(StringComparer.OrdinalIgnoreCase))
            try
            {
                var root = XDocument.Load(file).Root!;
                static int? Bound(string? range, int at) => range?.Split('-') is { Length: 2 } parts &&
                    int.TryParse(parts[at], NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;
                all.Add(new SymbolRules((string?)root.Attribute("Railroad") ?? Path.GetFileNameWithoutExtension(file),
                    [.. root.Elements("Format").Select(e => new SymbolFormat(new Regex((string)e.Attribute("Pattern")!, RegexOptions.CultureInvariant), (string?)e.Attribute("Class")))],
                    [.. root.Elements("Class").Select(e => new SymbolClass((string)e.Attribute("Key")!, Bound((string?)e.Attribute("Numbers"), 0),
                        Bound((string?)e.Attribute("Numbers"), 1), (string?)e.Attribute("Name") ?? "", (int?)e.Attribute("Priority") ?? Lowest))],
                    [.. root.Elements("Train").Select(e => new SymbolTrain(Clean((string?)e.Attribute("Symbol") ?? ""), (string?)e.Attribute("From") ?? "",
                        (string?)e.Attribute("To") ?? ""))]));
            }
            catch (Exception e) when (e is IOException or System.Xml.XmlException or ArgumentException or NullReferenceException or FormatException)
            {
                Log.Warn($"Symbols: {Path.GetFileName(file)}: {e.Message}");
            }

        return all;
    }
}
