using System.Globalization;
using Brutal.ImGuiApi;
using Highball.Session;
using Highball.Track;

namespace Highball.Editor;

/// What's picked, as a table of what it is; and for track, how it looks (its ballast, its rails, an oil absorbent mat), changed by
/// submit (an edit, undone as any is).
public static class Inspector
{
    public static void Draw(RouteState route, long picked, Func<ICommand, bool> submit)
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
        if (way.Rail && !TrackTags.IsGuide(way))
            Looks(way, submit);
    }

    /// The track's look: the materials its ballast, its rails' sides and their tops are laid with (Default, or one dragged here from the
    /// Content Browser), and whether an oil absorbent mat lies on it.
    private static void Looks(Way way, Func<ICommand, bool> submit)
    {
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        void Set(string key, string? value)
        {
            var tags = new SortedDictionary<string, string>(way.Tags, StringComparer.Ordinal);
            if (value is null)
                tags.Remove(key);
            else
                tags[key] = value;
            submit(new SetTrack([way with { Tags = tags }], [], []));
        }

        void Slot(string label, string key)
        {
            var current = way.Tags.GetValueOrDefault(key);
            ImGui.TextDisabled(label);
            ImGui.SameLine(ImGui.GetContentRegionAvail().X * 0.35f);
            var clear = current is not null ? ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.X : 0f;
            ImGui.Button($"{current?[(current.LastIndexOf('/') + 1)..] ?? "Default"}##{key}", new float2(ImGui.GetContentRegionAvail().X - clear, 0f));
            if (current is not null && ImGui.IsItemHovered())
                ImGui.SetTooltip(current);
            if (ImGui.BeginDragDropTarget())
            {
                if (ContentBrowser.AcceptMaterial() is { } dropped && dropped != current)
                    Set(key, dropped);
                ImGui.EndDragDropTarget();
            }

            if (current is null)
                return;
            ImGui.SameLine();
            if (ImGui.Button($"x##clear{key}", new float2(ImGui.GetFrameHeight(), 0f)))
                Set(key, null);
        }

        Slot("Ballast", TrackTags.Ballast);
        Slot("Rail side", TrackTags.RailSide);
        Slot("Rail top", TrackTags.RailTop);
        var mat = way.Tags.GetValueOrDefault(TrackTags.Mat) == "yes";
        if (ImGui.Checkbox("Oil absorbent mat"u8, ref mat))
            Set(TrackTags.Mat, mat ? "yes" : null);
    }
}
