using System.Globalization;
using System.Xml.Linq;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.World;

/// What a signal tells a train of the route it's cleared for (Here) and of the next signal (Next), as a rule's indication has it.
///   Here: Normal (on at line speed), Limited, Medium, Slow (through the route at that speed), Diverging (a route signalling railroad's:
///   through a diverging route at its speed), Restricted (at restricted speed), StopProceed (stop, then on at restricted speed: an
///   automatic signal's stop), Stop.
///   Next: what the next signal will tell it: Normal, Limited, Medium, Slow, Diverging (a diverging route, at NextSpeed where it's
///   given), Speed (NextSpeed, the route whatever it is), Restricted, Second (be ready to stop at the signal after it), Stop, Any.
public enum HereIndication { Stop, StopProceed, Restricted, Slow, Medium, Limited, Diverging, Normal }

public enum NextIndication { Stop, Restricted, Slow, Medium, Limited, Diverging, Speed, Second, Normal, Any }

/// One way an aspect's shown: on a high signal (Mast) or a dwarf; its head type (none: colour lights or searchlights; PL, a position
/// light; CPL, a colour position light), its heads' lamps top first (as CSX-Standard.xml's header has them: G Y R L, f flashing, - dark;
/// a position light's colour and keypad lamps), a mixed mast's low head's, its orbit lamps, its plates and its lit letter, and whether
/// the chart's author added it (Author).
public sealed record AspectDisplay(bool Dwarf, string Type, string[] Lamps, string[] Low, string? Orbit, string[] Plates, string? Lit, bool Author)
{
    /// Whether it's a plain colour light or searchlight display (no position light target).
    public bool Colour => Type.Length == 0;
}

/// An aspect: its rule and name, its indication, any speeds it names (mph), what it's for (a Purpose: a distant signal's, a commuter
/// line's...; none, any signal's), and every way it's shown.
public sealed record SignalAspect(string Rule, string Name, HereIndication Here, NextIndication Next, double? HereSpeed, double? NextSpeed, string Purpose,
    List<AspectDisplay> Displays);

/// A rule set: a railroad's signal rules as one territory has them (CSX's former SCL, NS's former Southern...): its id and name, the
/// railroad it's of (OpenStreetMap's operator), its rule numbers and book, whether it's speed or route signalling, the speeds its names
/// mean (mph), its aspects, and its indicators (a lit letter apart from the aspect: Take Siding's S).
public sealed record RuleSet(string Id, string Name, string Railroad, string Rules, string Book, string Style, Dictionary<string, double> Speeds,
    List<SignalAspect> Aspects, List<(string Rule, string Name, string Lit)> Indicators)
{
    /// What a speed name means here (mph): its own, else as most railroads have it (Limited 45, Medium 30, Slow 15, Restricted 20).
    public double SpeedOf(string name) => Speeds.TryGetValue(name, out var mph) ? mph : name switch
    {
        "Limited" => 45.0,
        "Medium" => 30.0,
        "Slow" => 15.0,
        "Restricted" => 20.0,
        _ => double.PositiveInfinity,
    };

    /// Whether it's route signalling (a route's Diverging, not its speed).
    public bool Route => Style == "Route";

    public override string ToString() => Name;
}

/// The rule sets (Content/Signalling/RuleSets, one file each), read once, the first time they're wanted.
public static class RuleSets
{
    private static readonly Lazy<List<RuleSet>> All = new(Read);

    /// Every rule set, in its file's order by railroad then name.
    public static IReadOnlyList<RuleSet> List => All.Value;

    /// The rule set used where track has none set: CSX standard (or the first there is).
    public static RuleSet Default => Of("CSX-Standard") ?? (All.Value.Count > 0 ? All.Value[0] : Empty);

    /// None to show (no rule set files): no aspect but stop.
    private static readonly RuleSet Empty = new("None", "None", "", "", "", "Speed", [], [], []);

    public static RuleSet? Of(string? id) => id is null ? null : All.Value.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));

    /// The rule set an OpenStreetMap operator's railroad mostly signals by (its standard one: CSX's, NS's, Union Pacific's, BNSF's); none
    /// for an operator not known.
    public static RuleSet? ForOperator(string? tagged)
    {
        if (tagged is null)
            return null;
        var text = tagged.Trim().ToUpperInvariant();
        string? id = text switch
        {
            _ when text.StartsWith("CSX", StringComparison.Ordinal) => "CSX-Standard",
            _ when text is "NS" or "NSC" || text.StartsWith("NORFOLK SOUTHERN", StringComparison.Ordinal) => "NS-Standard",
            _ when text is "UP" || text.StartsWith("UNION PACIFIC", StringComparison.Ordinal) => "UP",
            _ when text.StartsWith("BNSF", StringComparison.Ordinal) || text.StartsWith("BURLINGTON NORTHERN", StringComparison.Ordinal) => "BNSF",
            _ when text.StartsWith("CONRAIL", StringComparison.Ordinal) || text is "CR" or "CRCX" => "CSX-Conrail",
            _ => null,
        };
        return Of(id);
    }

    private static List<RuleSet> Read()
    {
        var sets = new List<RuleSet>();
        var folder = ContentPath.Get("Signalling/RuleSets");
        if (!Directory.Exists(folder))
        {
            Log.Warn("Signalling: no rule sets (Content/Signalling/RuleSets)");
            return sets;
        }

        foreach (var file in Directory.EnumerateFiles(folder, "*.xml").Order(StringComparer.OrdinalIgnoreCase))
            try
            {
                sets.Add(ReadOne(XDocument.Load(file).Root!));
            }
            catch (Exception e) when (e is IOException or System.Xml.XmlException or FormatException or ArgumentException or NullReferenceException)
            {
                Log.Warn($"Signalling: {Path.GetFileName(file)}: {e.Message}");
            }

        return [.. sets.OrderBy(s => s.Railroad, StringComparer.Ordinal).ThenBy(s => s.Name, StringComparer.Ordinal)];
    }

    private static RuleSet ReadOne(XElement root)
    {
        var c = CultureInfo.InvariantCulture;
        static string[] Words(string? text) => (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        double? Mph(XElement e, string name) => (string?)e.Attribute(name) is { } v ? double.Parse(v, c) : null;
        var speeds = root.Elements("Speed").ToDictionary(e => (string)e.Attribute("Name")!, e => double.Parse((string)e.Attribute("Freight")!, c));
        var aspects = new List<SignalAspect>();
        foreach (var a in root.Elements("Aspect"))
        {
            var displays = a.Elements().Where(e => e.Name.LocalName is "Mast" or "Dwarf").Select(e => new AspectDisplay(e.Name.LocalName == "Dwarf",
                (string?)e.Attribute("Type") ?? "", Words((string?)e.Attribute("Lamps")), Words((string?)e.Attribute("Low")), (string?)e.Attribute("Orbit"),
                Words((string?)e.Attribute("Plates")), (string?)e.Attribute("Lit"), (bool?)e.Attribute("Author") ?? false)).ToList();
            aspects.Add(new SignalAspect((string)a.Attribute("Rule")!, (string)a.Attribute("Name")!, Enum.Parse<HereIndication>((string)a.Attribute("Here")!),
                Enum.Parse<NextIndication>((string)a.Attribute("Next")!), Mph(a, "HereSpeed"), Mph(a, "NextSpeed"), (string?)a.Attribute("Purpose") ?? "", displays));
        }

        var indicators = root.Elements("Indicator").Select(e => ((string)e.Attribute("Rule")!, (string)e.Attribute("Name")!, (string)e.Attribute("Lit")!)).ToList();
        return new RuleSet((string)root.Attribute("Id")!, (string)root.Attribute("Name")!, (string?)root.Attribute("Railroad") ?? "", (string?)root.Attribute("Rules") ?? "",
            (string?)root.Attribute("Book") ?? "", (string?)root.Attribute("Style") ?? "Speed", speeds, aspects, indicators);
    }
}
