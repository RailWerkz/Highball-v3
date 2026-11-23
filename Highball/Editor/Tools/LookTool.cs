using System.Globalization;
using Brutal.ImGuiApi;
using Highball.Session.Route;
using RailWerkz.UI;

namespace Highball.Editor.Tools;

/// Nothing in hand: point at a line to see what it is, click to pick it and see everything about it.
public sealed class LookTool : EditorTool
{
    public override string Name => "Look";
    public override string Group => "Look";
    public override ImGuiKey? Key => ImGuiKey._1;
    public override ToolIcon Icon => ToolIcon.Look;
    public override string Hint => "Point at a line to see what it is; click to pick it.";
    public override (string Key, string Action)[] Hints => [("CLICK", "Pick a line"), ("ESC", "Let go")];

    private Way? _hovered;

    public override void Update(EditorContext editor)
    {
        _hovered = editor.PointerFree && editor.Pointer is { } p ? Nearest(editor.Route, p, Math.Max(4f, editor.MetresPerPixel * 8f)) : null;
        if (editor.PointerFree && Keyboard.Clicked())
            editor.PickedWay = _hovered?.Id ?? 0;
    }

    public override bool Cancel(EditorContext editor)
    {
        if (editor.PickedWay == 0)
            return false;
        editor.PickedWay = 0;
        return true;
    }

    /// The line nearest a place within reach (metres), searching only the cells round it.
    public static Way? Nearest(RouteState route, RoutePoint at, float reach)
    {
        var size = route.Info.CellSize;
        var (ci, cj) = ((int)Math.Floor(at.East / size), (int)Math.Floor(at.North / size));
        Way? best = null;
        var bestDistance = (double)reach;
        // Ways are kept in the cell of their first point, so look a few cells round for long ones.
        for (var j = cj - 2; j <= cj + 2; j++)
        for (var i = ci - 2; i <= ci + 2; i++)
        {
            if (!route.Cells.TryGetValue(new CellKey(i, j), out var cell))
                continue;
            foreach (var way in cell.Ways.Values)
            {
                var count = Math.Min(way.Lat.Length, way.Lon.Length);
                RoutePoint? last = null;
                for (var k = 0; k < count; k++)
                {
                    var p = route.Projection.Forward(new GeoPoint(way.Lat[k], way.Lon[k]));
                    if (last is { } a)
                    {
                        var d = DistanceToSegment(at, a, p);
                        // Track wins over a road at the same distance.
                        if (!way.Rail)
                            d += 1.0;
                        if (d < bestDistance)
                            (best, bestDistance) = (way, d);
                    }

                    last = p;
                }
            }
        }

        return best;
    }

    private static double DistanceToSegment(RoutePoint p, RoutePoint a, RoutePoint b)
    {
        var (dx, dy) = (b.East - a.East, b.North - a.North);
        var lengthSquared = dx * dx + dy * dy;
        var t = lengthSquared < 1e-9 ? 0.0 : Math.Clamp(((p.East - a.East) * dx + (p.North - a.North) * dy) / lengthSquared, 0.0, 1.0);
        var (ex, ey) = (a.East + t * dx - p.East, a.North + t * dy - p.North);
        return Math.Sqrt(ex * ex + ey * ey);
    }

    public override void Panel(EditorContext editor)
    {
        var picked = editor.PickedWay != 0 ? editor.Route.FindWay(editor.PickedWay) : null;
        var shown = picked ?? _hovered;
        if (shown is null)
        {
            ImGui.TextWrapped("Point at a line to see what it is. Click to pick it.");
            return;
        }

        ImGui.TextDisabled(picked is not null ? "PICKED" : "UNDER THE POINTER");
        ImGui.Text(Describe(shown));
        ImGui.Separator();
        var length = 0.0;
        var count = Math.Min(shown.Lat.Length, shown.Lon.Length);
        for (var k = 1; k < count; k++)
        {
            var a = editor.Route.Projection.Forward(new GeoPoint(shown.Lat[k - 1], shown.Lon[k - 1]));
            var b = editor.Route.Projection.Forward(new GeoPoint(shown.Lat[k], shown.Lon[k]));
            length += Math.Sqrt((b.East - a.East) * (b.East - a.East) + (b.North - a.North) * (b.North - a.North));
        }

        var c = CultureInfo.InvariantCulture;
        ImGui.Text(string.Create(c, $"Id {shown.Id}"));
        ImGui.Text(string.Create(c, $"{count} points, {length:0} m ({length / 1609.344:0.00} mi)"));
        if (editor.Route.AllSwitchSizes.Where(s => shown.Nodes.Contains(s.Key)).ToList() is { Count: > 0 } switches)
            ImGui.Text($"Switches sized: {string.Join(", ", switches.Select(s => s.Value == 0 ? "as mapped" : $"No. {s.Value}"))}");
        if (shown.Tags.Count > 0)
        {
            ImGui.Spacing();
            ImGui.TextDisabled("TAGS");
            foreach (var (key, value) in shown.Tags)
                ImGui.Text($"{key} = {value}");
        }
    }

    public static string Describe(Way way)
    {
        var name = way.Tags.GetValueOrDefault("name") ?? way.Tags.GetValueOrDefault("ref");
        var kind = way.Rail
            ? way.Id < 0 || way.Tags.ContainsKey("highball:exact") ? "Track laid by hand" : "Mapped track (not laid yet)"
            : $"Road ({way.Tags.GetValueOrDefault("highway", "road")})";
        var service = way.Tags.GetValueOrDefault("service") ?? way.Tags.GetValueOrDefault("usage");
        return string.Join(" · ", new[] { kind, service, name }.Where(s => !string.IsNullOrEmpty(s)));
    }
}
