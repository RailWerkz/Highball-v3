using System.Text.Json;
using Brutal.ImGuiApi;
using Highball.Session.Route;

namespace Highball.Editor;

/// Everything in the route by kind, searchable: track laid by hand, mapped track still to lay, roads, switches, diamonds,
/// hand-shaped lines, everything placed. Clicking one flies the camera there (and picks a line).
public sealed class Outliner
{
    public readonly record struct Entry(string Label, RoutePoint At, long Way);

    private sealed record Group(string Name, List<Entry> Entries);

    private RouteState? _for;
    private List<Group> _groups = [];
    private readonly ImInputString _search = new(128, ""u8);

    /// How many of a group are listed at most; a search narrows it.
    private const int MaxShown = 400;

    /// Draws it; returns what was clicked, if anything.
    public Entry? Draw(RouteState route, long picked)
    {
        if (!ReferenceEquals(route, _for))
        {
            _for = route;
            _groups = Build(route);
        }

        ImGui.SetNextItemWidth(-1f);
        ImGui.InputTextWithHint("##search"u8, "Search by name, id or kind"u8, _search, ImGuiInputTextFlags.None, null, IntPtr.Zero);
        ImGui.Spacing();

        Entry? clicked = null;
        var search = _search.ToString().Trim();
        foreach (var group in _groups)
        {
            var matches = search.Length == 0 ? group.Entries : group.Entries.Where(e => e.Label.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
            var open = ImGui.TreeNodeEx($"{group.Name}  ({matches.Count:N0})###{group.Name}", search.Length > 0 && matches.Count > 0 ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None);
            if (!open)
                continue;
            for (var i = 0; i < matches.Count && i < MaxShown; i++)
            {
                var entry = matches[i];
                if (ImGui.Selectable($"{entry.Label}###{group.Name}{i}", entry.Way != 0 && entry.Way == picked))
                    clicked = entry;
            }

            if (matches.Count > MaxShown)
                ImGui.TextDisabled($"{matches.Count - MaxShown:N0} more: search to narrow");
            ImGui.TreePop();
        }

        return clicked;
    }

    private static List<Group> Build(RouteState route)
    {
        RoutePoint At(double lat, double lon) => route.Projection.Forward(new GeoPoint(lat, lon));
        RoutePoint Middle(Way w) => At(w.Lat[w.Lat.Length / 2], w.Lon[w.Lon.Length / 2]);
        string Name(Way w) => w.Tags.GetValueOrDefault("name") ?? w.Tags.GetValueOrDefault("ref") ?? w.Tags.GetValueOrDefault("service") ?? "";
        string Line(Way w) => Name(w) is { Length: > 0 } n ? $"{n}  #{w.Id}" : $"#{w.Id}";

        var ways = route.AllWays.Where(w => w.Lat.Length > 0 && w.Lon.Length > 0).ToList();
        bool Laid(Way w) => w.Rail && (w.Id < 0 || w.Tags.ContainsKey("highball:exact"));
        var laid = ways.Where(Laid).OrderBy(w => w.Id).Select(w => new Entry(Line(w), Middle(w), w.Id)).ToList();
        var mapped = ways.Where(w => w.Rail && !Laid(w)).OrderBy(w => w.Id).Select(w => new Entry(Line(w), Middle(w), w.Id)).ToList();
        var roads = ways.Where(w => !w.Rail).OrderBy(w => Name(w).Length == 0).ThenBy(Name).Select(w => new Entry($"{Line(w)}  {w.Tags.GetValueOrDefault("highway", "")}", Middle(w), w.Id)).ToList();
        var nodes = route.AllNodes.ToList();
        var switches = nodes.Where(n => n.Tags.GetValueOrDefault("railway") == "switch").Select(n => new Entry($"Switch #{n.Id}", At(n.Lat, n.Lon), 0)).ToList();
        var diamonds = nodes.Where(n => n.Tags.GetValueOrDefault("railway") == "railway_crossing").Select(n => new Entry($"Diamond #{n.Id}", At(n.Lat, n.Lon), 0)).ToList();
        var shapes = route.AllShapes.Where(s => s.Pieces.Length > 0)
            .Select(s => new Entry($"Shaped line #{s.Key}", new RoutePoint(s.Pieces[0].X, -s.Pieces[0].Z), 0)).ToList();

        var placed = new List<Entry>();
        foreach (var item in route.AllItems)
        {
            using var json = JsonDocument.Parse(item.Json);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Lat", out var lat) || !root.TryGetProperty("Lon", out var lon))
                continue;
            var name = root.TryGetProperty("Name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : root.TryGetProperty("Id", out var id) ? $"#{id}" : $"{item.Order}";
            placed.Add(new Entry($"{Kind(item.Kind)}  {name}", At(lat.GetDouble(), lon.GetDouble()), 0));
        }

        return
        [
            new Group("Track laid", laid),
            new Group("Mapped track", mapped),
            new Group("Switches", switches),
            new Group("Diamonds", diamonds),
            new Group("Shaped lines", shapes),
            new Group("Placed", placed.OrderBy(e => e.Label, StringComparer.OrdinalIgnoreCase).ToList()),
            new Group("Roads", roads),
        ];
    }

    private static string Kind(string kind) => kind switch
    {
        "object" => "Object",
        "junction" => "Junction marker",
        "stock" => "Train",
        "signalling.joint" => "Insulated joint",
        "signalling.circuit" => "Track circuit",
        "bridge" => "Bridge",
        _ => kind,
    };
}
