using System.Text.Json;
using Brutal.ImGuiApi;

namespace Highball.Editor;

/// What's been placed on the route: the track laid by hand, the switches, the objects, bridges and trains. Click one to pick it
/// and fly there.
public sealed class Outliner
{
    public readonly record struct Entry(string Label, RoutePoint At, long Way);

    private sealed record Group(string Name, List<Entry> Entries);

    private RouteState? _for;
    private List<Group> _groups = [];
    private readonly ImInputString _search = new(128, ""u8);

    public Entry? Draw(RouteState route, long picked)
    {
        if (!ReferenceEquals(route, _for))
        {
            _for = route;
            _groups = Build(route);
        }

        ImGui.SetNextItemWidth(-1f);
        ImGui.InputTextWithHint("##outliner"u8, "Search"u8, _search, ImGuiInputTextFlags.None, null, IntPtr.Zero);
        var search = _search.ToString().Trim();
        Entry? clicked = null;
        foreach (var group in _groups)
        {
            var matches = search.Length == 0 ? group.Entries : group.Entries.Where(e => e.Label.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!ImGui.TreeNodeEx($"{group.Name} ({matches.Count})###{group.Name}", search.Length > 0 && matches.Count > 0 ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None))
                continue;
            for (var i = 0; i < matches.Count; i++)
                if (ImGui.Selectable($"{matches[i].Label}###{group.Name}{i}", matches[i].Way != 0 && matches[i].Way == picked))
                    clicked = matches[i];
            ImGui.TreePop();
        }

        return clicked;
    }

    private static List<Group> Build(RouteState route)
    {
        RoutePoint At(double lat, double lon) => route.Projection.Forward(new GeoPoint(lat, lon));

        var track = route.AllWays.Where(w => w.Rail && (w.Id < 0 || w.Tags.ContainsKey("highball:exact")) && w.Lat.Length > 0)
            .OrderBy(w => w.Id)
            .Select(w => new Entry(w.Tags.GetValueOrDefault("name") ?? w.Tags.GetValueOrDefault("service") ?? $"#{w.Id}", At(w.Lat[w.Lat.Length / 2], w.Lon[w.Lon.Length / 2]), w.Id))
            .ToList();

        var nodes = new Dictionary<long, (double Lat, double Lon)>();
        foreach (var way in route.AllWays.Where(w => w.Rail))
            for (var i = 0; i < way.Nodes.Length && i < way.Lat.Length; i++)
                nodes.TryAdd(way.Nodes[i], (way.Lat[i], way.Lon[i]));
        var switches = route.AllSwitchSizes.Where(s => nodes.ContainsKey(s.Key))
            .Select(s => new Entry(s.Value == 0 ? $"#{s.Key}" : $"No. {s.Value}  #{s.Key}", At(nodes[s.Key].Lat, nodes[s.Key].Lon), 0))
            .ToList();

        List<Entry> Placed(string kind, Func<JsonElement, string> label)
        {
            var list = new List<Entry>();
            foreach (var item in route.AllItems.Where(i => i.Kind == kind))
            {
                using var json = JsonDocument.Parse(item.Json);
                var e = json.RootElement;
                if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("Lat", out var lat) && e.TryGetProperty("Lon", out var lon))
                    list.Add(new Entry(label(e), At(lat.GetDouble(), lon.GetDouble()), 0));
            }

            return list;
        }

        return
        [
            new Group("Track", track),
            new Group("Switches", switches),
            new Group("Objects", Placed("object", e => e.TryGetProperty("Id", out var id) ? $"#{id}" : "")),
            new Group("Trains", Placed("stock", e => e.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "")),
        ];
    }
}
