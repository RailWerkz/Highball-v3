using System.Globalization;
using Brutal.ImGuiApi;

namespace Highball.Editor;

/// What's picked, as a table of what it is.
public static class Inspector
{
    public static void Draw(RouteState route, long picked)
    {
        if (picked == 0 || route.FindWay(picked) is not { } way)
            return;

        var c = CultureInfo.InvariantCulture;
        var length = 0.0;
        var count = Math.Min(way.Lat.Length, way.Lon.Length);
        for (var k = 1; k < count; k++)
        {
            var a = route.Projection.Forward(new GeoPoint(way.Lat[k - 1], way.Lon[k - 1]));
            var b = route.Projection.Forward(new GeoPoint(way.Lat[k], way.Lon[k]));
            length += Math.Sqrt((b.East - a.East) * (b.East - a.East) + (b.North - a.North) * (b.North - a.North));
        }

        var rows = new List<(string, string)>
        {
            ("Kind", way.Rail ? way.Id < 0 || way.Tags.ContainsKey("highball:exact") ? "Track" : "Mapped track" : "Road"),
        };
        void Row(string label, string? value)
        {
            if (!string.IsNullOrEmpty(value))
                rows.Add((label, value));
        }

        Row("Name", way.Tags.GetValueOrDefault("name"));
        Row("Ref", way.Tags.GetValueOrDefault("ref"));
        Row(way.Rail ? "Service" : "Class", way.Rail ? way.Tags.GetValueOrDefault("service") : way.Tags.GetValueOrDefault("highway"));
        Row("Usage", way.Tags.GetValueOrDefault("usage"));
        Row("Tracks", way.Tags.GetValueOrDefault("tracks"));
        Row("Lanes", way.Tags.GetValueOrDefault("lanes"));
        Row("Bed", way.Tags.GetValueOrDefault("highball:bed"));
        Row("Gauge", way.Tags.GetValueOrDefault("gauge"));
        Row("Max speed", way.Tags.GetValueOrDefault("maxspeed"));
        Row("Length", string.Create(c, $"{length:0} m  ({length / 1609.344:0.00} mi)"));
        var sizes = route.AllSwitchSizes.Where(s => way.Nodes.Contains(s.Key)).Select(s => s.Value == 0 ? "as mapped" : $"No. {s.Value}").ToList();
        if (sizes.Count > 0)
            Row("Switches", string.Join(", ", sizes));
        Row("Id", way.Id.ToString(c));

        if (!ImGui.BeginTable("##inspector", 2, ImGuiTableFlags.SizingStretchProp))
            return;
        foreach (var (label, value) in rows)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextDisabled(label);
            ImGui.TableNextColumn();
            ImGui.Text(value);
        }

        ImGui.EndTable();
    }
}
