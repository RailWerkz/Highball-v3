using System.Text;
using System.Xml.Linq;
using RailWerkz.Core.IO;

namespace Highball.World;

/// What a subdivision is part of, as its railroad runs it: the railroad (CSX), its division (Chicago Division), and the letters its
/// mileposts carry (CH: CH 24.5); and whether it's PTC track (Screens.Ptc). Filled in by hand in the editor (Board tool), once a subdivision: no map data says it.
public sealed record SubdivisionInfo(string Name, string Railroad = "", string Division = "", string Prefix = "", bool Ptc = true);

/// The route's subdivisions (Board/Subdivisions.xml in its folder), by name: the name the track's segments carry. Read whole, written
/// whole when one changes (a route has tens of them).
public static class Subdivisions
{
    public static string FileOf(string routeFolder) => Path.Combine(routeFolder, "Board", "Subdivisions.xml");

    public static Dictionary<string, SubdivisionInfo> Load(string routeFolder)
    {
        var file = FileOf(routeFolder);
        var table = new Dictionary<string, SubdivisionInfo>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(file))
            return table;
        try
        {
            foreach (var e in XDocument.Load(file).Root!.Elements("Subdivision"))
                if ((string?)e.Attribute("Name") is { Length: > 0 } name)
                    table[name] = new SubdivisionInfo(name, (string?)e.Attribute("Railroad") ?? "", (string?)e.Attribute("Division") ?? "",
                        (string?)e.Attribute("Prefix") ?? "", (string?)e.Attribute("Ptc") != "false");
        }
        catch (Exception)
        {
            table.Clear();
        }

        return table;
    }

    public static void Save(string routeFolder, IReadOnlyDictionary<string, SubdivisionInfo> table)
    {
        static string E(string s) => System.Security.SecurityElement.Escape(s);
        var text = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Subdivisions Version=\"1\">\r\n");
        foreach (var info in table.Values.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
            text.Append($"  <Subdivision Name=\"{E(info.Name)}\" Railroad=\"{E(info.Railroad)}\" Division=\"{E(info.Division)}\" Prefix=\"{E(info.Prefix)}\"{(info.Ptc ? "" : " Ptc=\"false\"")} />\r\n");
        text.Append("</Subdivisions>\r\n");
        var file = FileOf(routeFolder);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        Files.ReplaceText(file, text.ToString());
    }

    /// A milepost as the railroad shows it: its subdivision's letters before it (CH 84.2), or the number alone.
    public static string Milepost(IReadOnlyDictionary<string, SubdivisionInfo> table, string subdivision, string mile) =>
        table.TryGetValue(subdivision, out var info) && info.Prefix.Length > 0 ? $"{info.Prefix} {mile}" : mile;
}
