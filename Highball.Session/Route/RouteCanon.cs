using System.Globalization;
using System.Text;

namespace Highball.Session.Route;

/// The route's track as plain text, one line per thing, every number to the bit ("R"), in a fixed order: what the
/// importer is checked by. Tools/V2Canon writes exactly this from v2's own loading code; the two files must be equal.
public static class RouteCanon
{
    public static void Write(RouteState route, TextWriter o)
    {
        var c = CultureInfo.InvariantCulture;
        string D(double v) => v.ToString("R", c);
        string Tags(IEnumerable<KeyValuePair<string, string>> tags) => string.Join("|", tags.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => $"{t.Key}={t.Value}"));

        foreach (var w in route.AllWays.OrderBy(w => w.Id))
            o.WriteLine($"way {w.Id} {(w.Rail ? 1 : 0)} {w.Class} n[{string.Join(",", w.Nodes)}] lat[{string.Join(",", w.Lat.Select(D))}] lon[{string.Join(",", w.Lon.Select(D))}] {Tags(w.Tags)}");
        foreach (var n in route.AllNodes.OrderBy(n => n.Id))
            o.WriteLine($"node {n.Id} {D(n.Lat)} {D(n.Lon)} {Tags(n.Tags)}");
        foreach (var (node, size) in route.AllSwitchSizes.OrderBy(s => s.Key))
            o.WriteLine($"switch {node} {size}");
        foreach (var (node, reach) in route.AllSwitchCurves.OrderBy(s => s.Key))
            o.WriteLine($"curve {node} {reach.ToString("R", c)}");
        foreach (var s in route.AllShapes.OrderBy(s => s.Key))
            o.WriteLine($"shape {s.Key} p[{string.Join(";", s.Pieces.Select(p => $"{D(p.X)},{D(p.Z)},{D(p.Heading)},{D(p.Length)},{D(p.Curvature)},{(p.Fitted ? 1 : 0)}"))}] u[{string.Join(",", s.U.Select(D))}]");
    }

    public static string ToText(RouteState route)
    {
        var sb = new StringBuilder();
        using var o = new StringWriter(sb, CultureInfo.InvariantCulture) { NewLine = "\n" };
        Write(route, o);
        return sb.ToString();
    }
}
