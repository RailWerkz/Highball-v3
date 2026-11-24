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

    private Way? _hovered;

    public override void Update(EditorContext editor)
    {
        _hovered = editor.PointerFree && editor.Pointer is { } p ? Nearest(editor.Route, p, Math.Max(4f, editor.MetresPerPixel * 8f), editor.Shown) : null;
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

    /// The line nearest a place within reach (metres), searching only the cells round it; of those shown, if that's given.
    public static Way? Nearest(RouteState route, RoutePoint at, float reach, Func<Way, bool>? shown = null)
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
                if (shown is not null && !shown(way))
                    continue;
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

}
