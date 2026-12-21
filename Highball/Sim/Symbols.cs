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

/// Where a symbol's train comes on the route and goes off it (none: not found), and how each was found or why it wasn't; its line on
/// the route's symbol list (none: not on it); and how its railroad's rules read it.
public sealed record SymbolEnds(LineLocation? In, string InWhy, LineLocation? Out, string OutWhy, ListedSymbol? Listed, SymbolReading? Reading);

/// Train symbols read by each railroad's rules: what class a train is and how it ranks, where it's from and going.
public static class Symbols
{
    /// A symbol's line on the route's own symbol list: the longest listed symbol it starts with (its day and section left off: Q02621
    /// is Q026); none, where none is.
    public static ListedSymbol? Listed(string symbol, LineData lines)
    {
        var clean = Clean(symbol);
        if (clean.Length == 0)
            return null;
        ListedSymbol? best = null;
        var length = 0;
        foreach (var s in lines.SymbolList)
            if (Clean(s.Symbol) is { Length: > 0 } listed && listed.Length > length && clean.StartsWith(listed, StringComparison.Ordinal))
                (best, length) = (s, listed.Length);
        return best;
    }

    /// The trains in a symbol table pasted in (a row a train: symbol, railroad, type, direction, origin, destination, tabs between; its
    /// in point on a line "In Point: ..." after its origin, its destination on the line after that where it isn't on the row, and its
    /// out point on a line "Out Point: ..."), each with no id. Lines that are none of these (titles, headings, counts) are passed over.
    public static List<ListedSymbol> FromTable(string text)
    {
        var all = new List<ListedSymbol>();
        ListedSymbol? row = null;
        var wantsDestination = false;
        void Done()
        {
            if (row is not null)
                all.Add(row);
            (row, wantsDestination) = (null, false);
        }

        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
                continue;
            if (raw.Contains('\t'))
            {
                var cells = raw.Split('\t').Select(c => c.Trim()).ToArray();
                if (cells[0].Length == 0 || cells[0].Equals("Symbol", StringComparison.OrdinalIgnoreCase) || cells.Length < 2)
                    continue;
                Done();
                string Cell(int k) => k < cells.Length ? cells[k] : "";
                row = new ListedSymbol(0, cells[0].ToUpperInvariant(), Cell(1), Cell(2), Cell(3) is "-" ? "" : Cell(3), Cell(4), Cell(5), 0, "", 0, "");
                wantsDestination = Cell(5).Length == 0;
                continue;
            }

            if (row is null)
                continue;
            if (line.StartsWith("In Point:", StringComparison.OrdinalIgnoreCase))
                row = row with { InName = line["In Point:".Length..].Trim() };
            else if (line.StartsWith("Out Point:", StringComparison.OrdinalIgnoreCase))
            {
                row = row with { OutName = line["Out Point:".Length..].Trim() };
                Done();
            }
            else if (wantsDestination)
                (row, wantsDestination) = (row with { Destination = line }, false);
            else
                Done();
        }

        Done();
        return all;
    }

    /// Where a symbol's train comes on the route and goes off it: its in and out points on the route's symbol list; else its origin's
    /// and destination's codes as its railroad's rules read them, the location with that code or the off-world place that reaches it;
    /// else its listed origin and destination, the off-world place that reaches them.
    public static SymbolEnds Ends(string symbol, LineData lines)
    {
        var listed = Listed(symbol, lines);
        var reading = Read(symbol, lines, listed?.Railroad is { Length: > 0 } railroad ? railroad : null);
        (LineLocation?, string) End(int id, string name, string? code, string place, string point)
        {
            if (id != 0 && lines.Locations.Find(l => l.Id == id) is { } set)
                return (set, $"its {point} on the symbol list");
            if (name.Length > 0 && Named(lines, name) is { } named)
                return (named, $"its {point} on the symbol list");
            if (place.Length > 0 && PlaceOn(lines, place) is ({ } at, var how))
                return (at, $"{place}: {how}");
            if (code is not null && Coded(lines, code) is { } coded)
                return (coded, coded.Code.Equals(code, StringComparison.OrdinalIgnoreCase) ? $"{code} in its symbol" : $"{code} in its symbol, reached through it");
            return (null, name.Length > 0 ? $"its {point} {name} isn't a location on the route"
                : place.Length > 0 ? $"{place} isn't mapped to the route, nor reached through any off-world place"
                : code is not null ? $"{code} isn't a location's code, nor reached through any off-world place"
                : listed is null ? "it isn't on the symbol list, and its symbol doesn't say" : $"its {point} isn't on the symbol list");
        }

        var (into, inWhy) = End(listed?.In ?? 0, listed?.InName ?? "", reading?.From, listed?.Origin ?? "", "in point");
        var (outOf, outWhy) = End(listed?.Out ?? 0, listed?.OutName ?? "", reading?.To, listed?.Destination ?? "", "out point");
        return new SymbolEnds(into, inWhy, outOf, outWhy, listed, reading);
    }

    /// The kind of train a symbol's made up as (World.ScheduledMade), and whether it's loaded: by its type on the route's symbol list,
    /// else its class as its railroad's rules read it; none where neither says (a passenger train, a local).
    public static (ScheduledType Type, bool Loaded)? TypeOf(string symbol, LineData lines)
    {
        var listed = Listed(symbol, lines);
        foreach (var text in new[] { listed?.Type, Read(symbol, lines, listed?.Railroad is { Length: > 0 } r ? r : null)?.Class })
            if (text is { Length: > 0 } && TypeNamed(text) is { } type)
                return (type, !text.Contains("empt", StringComparison.OrdinalIgnoreCase));
        return null;
    }

    /// A train type written out (Loaded Coal, Unit Ethanol, Intermodal Guaranteed Service), as a made-up train's type.
    private static ScheduledType? TypeNamed(string text)
    {
        bool Has(params string[] words) => words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
        return Has("light engine", "lite power") ? ScheduledType.LightPower
            : Has("coal", "coke") ? ScheduledType.UnitCoal
            : Has("grain") ? ScheduledType.UnitGrain
            : Has("oil", "ethanol", "ethonal", "lpg") ? ScheduledType.UnitOil
            : Has("rock", "aggregate", "stone", "ballast", "cement") ? ScheduledType.UnitAggregates
            : Has("autorack", "automotive", "vehicle") ? ScheduledType.UnitAutorack
            : Has("coil", "steel") ? ScheduledType.UnitSteel
            : Has("reefer") ? ScheduledType.UnitReefer
            : Has("intermodal", "stack", "container", "baretable", "trailer") ? ScheduledType.Intermodal
            : Has("manifest", "merchandise", "mixed") ? ScheduledType.MixedFreight
            : null;
    }

    /// A name as places are told apart by: upper case, letters and figures only, an EOT (end of track) before it left off.
    private static string Plain(string name)
    {
        var plain = new string([.. name.ToUpperInvariant().Where(char.IsLetterOrDigit)]);
        return plain.StartsWith("EOT", StringComparison.Ordinal) && plain.Length > 3 ? plain[3..] : plain;
    }

    /// The location on the route by a name as written (CP 296 (Mohawk), EOT Powers, Norris Yard): its name or code the same, else its
    /// name the start of the one written or that written the start of its (Norris for Norris Yard); none where there's none or more
    /// than one.
    private static LineLocation? Named(LineData lines, string name)
    {
        var plain = Plain(name);
        if (plain.Length == 0)
            return null;
        if ((lines.Locations.Find(l => Plain(l.Name) == plain) ?? lines.Locations.Find(l => l.Code.Length > 0 && Plain(l.Code) == plain)) is { } same)
            return same;
        var near = lines.Locations.Where(l => Plain(l.Name) is { Length: >= 4 } p && (plain.StartsWith(p, StringComparison.Ordinal) || p.StartsWith(plain, StringComparison.Ordinal)))
            .ToList();
        return near.Count == 1 ? near[0] : null;
    }

    /// The location with a code (an off-world place's first), else the off-world place it's reached through.
    private static LineLocation? Coded(LineData lines, string code) =>
        lines.Locations.Find(l => l.Kind == LocationKind.Beyond && string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase))
        ?? lines.Locations.Find(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase))
        ?? lines.Locations.Find(l => l.Kind == LocationKind.Beyond && l.Reached.Any(r => string.Equals(r, code, StringComparison.OrdinalIgnoreCase)));

    /// Where on the route a place as written (Rougemere Yard - Detroit, MI; Cicero, IL (BNSF)) is, and how that was found: as it's
    /// mapped (World.LineData.PlaceMap: mapped to none, nowhere); else the location named as its yard (or, with none, its city) is;
    /// else the off-world place it's reached through (Reaching). None where it's none of these.
    public static (LineLocation? At, string How) PlaceOn(LineData lines, string place)
    {
        if (place.Length == 0)
            return (null, "");
        if (lines.PlaceMap.Find(m => string.Equals(m.Place, place, StringComparison.OrdinalIgnoreCase)) is { } mapped)
            return (lines.Locations.Find(l => l.Id == mapped.Location), "mapped");
        var dash = place.IndexOf(" - ", StringComparison.Ordinal);
        var named = dash > 0 ? place[..dash] : place.Split(',', '(')[0];
        if (Plain(named).Length >= 4 && Named(lines, named) is { } by)
            return (by, "by its name");
        if (Reaching(lines, place) is { } reaches)
            return (reaches, $"reached through {reaches.Name}");
        return (null, "");
    }

    /// The state or province a place as written is in (MI for Wixom, MI (LSRC); Tampa, FL - Yeoman Yard): its last ", XX"; none,
    /// where it doesn't say.
    public static string StateOf(string place)
    {
        var bare = Regex.Replace(place, @"\([^()]*\)", "");
        var found = Regex.Matches(bare, @",\s*([A-Z]{2})\b");
        return found.Count > 0 ? found[^1].Groups[1].Value : "";
    }

    /// The off-world place a place beyond the route (Kansas City, KS; Bedford Park) is reached through: one listing it, or a name the
    /// place written starts with (Kansas City for Kansas City, KS), the longest; else one listing its whole state or province (*, IL).
    private static LineLocation? Reaching(LineData lines, string place)
    {
        var plain = Plain(place);
        var state = StateOf(place);
        LineLocation? best = null, byState = null;
        var length = 0;
        foreach (var l in lines.Locations)
            if (l.Kind == LocationKind.Beyond)
                foreach (var r in l.Reached)
                {
                    if (r.StartsWith('*'))
                    {
                        if (state.Length > 0 && string.Equals(r.TrimStart('*', ',', ' '), state, StringComparison.OrdinalIgnoreCase))
                            byState ??= l;
                        continue;
                    }

                    if (Plain(r) is { Length: >= 3 } p && p.Length > length && (p == plain || plain.StartsWith(p, StringComparison.Ordinal)))
                        (best, length) = (l, p.Length);
                }

        return best ?? byState;
    }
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
        // (A symbol on the route's own list read by its railroad's rules first.)
        railroad ??= Listed(symbol, lines)?.Railroad is { Length: > 0 } listed ? listed : null;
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
            if (Coded(lines, code) is { } location)
                return location.Name;
            problems.Add($"{which} {code} isn't any location's code, nor reached through any off-world place");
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
