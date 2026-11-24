using System.Globalization;
using Brutal.ImGuiApi;
using Highball.Track;
using RailWerkz.UI;

namespace Highball.Editor.Tools;

/// Lays premade track onto track that's there. A switch: point at a track (its centre line's shown) and click, and the diverging
/// route leaves it there, the switch sized as picked. R turns it to face the other way along the track; F to the other side.
public sealed class PrefabsTool : EditorTool
{
    public override string Name => "Prefabs";
    public override string Group => "Track";
    public override ToolIcon Icon => ToolIcon.Pieces;
    public override ImGuiKey? Key => ImGuiKey._4;

    /// The switch sizes there are (frog numbers).
    public static readonly int[] Sizes = [.. TurnoutSizes.Sizes.Select(s => s.Number)];

    /// The switch picked: its size, and whether it leaves to the right.
    public int Size = 8;
    public bool Right = true;

    private bool _reversed;

    /// How far apart parallel tracks are: where the diverging route ends up beside the through one.
    private const double Spacing = 4.6;
    private const double Step = 2.0;
    private const double JunctionClearance = 3.0;
    private const double ShortestStub = 6.0;
    private const double SameNode = 0.5;

    public override void Update(EditorContext editor)
    {
        if (editor.KeysFree && ImGui.IsKeyPressed(ImGuiKey.R, false))
            _reversed = !_reversed;
        if (editor.KeysFree && ImGui.IsKeyPressed(ImGuiKey.F, false))
            Right = !Right;

        if (!editor.PointerFree || editor.Pointer is not { } pointer)
            return;
        if (Near(editor, pointer, Math.Max(4f, editor.MetresPerPixel * 12f)) is not { } on)
            return;
        var plan = Plan(editor.Route, on);
        for (var i = 1; i < plan.Branch.Count; i++)
            editor.Preview(plan.Branch[i - 1], plan.Branch[i]);
        editor.Label(plan.Branch[^1], plan.Problem ?? string.Create(CultureInfo.InvariantCulture, $"No. {Size} {(Right ? "right" : "left")}"));

        if (!Keyboard.Clicked())
            return;
        if (plan.Node is { } k && editor.Route.AllWays.Count(w => w.Rail && w.Nodes.Contains(on.Way.Nodes[k])) > 1)
            plan = plan with { Problem = "Already a junction here" };
        if (plan.Problem is { } problem)
        {
            editor.Notice(problem);
            return;
        }

        editor.Submit(Lay(editor.Route, on, plan));
    }

    /// A place on a track: its line, the stretch (from point Index to the next), and how far along that stretch.
    private readonly record struct OnTrack(Way Way, int Index, double T, RoutePoint At);

    private sealed record SwitchPlan(RoutePoint At, (double E, double N) Forward, List<RoutePoint> Branch, int? Node, string? Problem);

    /// The track nearest the pointer within reach (metres), of the lines shown.
    private static OnTrack? Near(EditorContext editor, RoutePoint p, float reach)
    {
        var route = editor.Route;
        var size = route.Info.CellSize;
        var (ci, cj) = ((int)Math.Floor(p.East / size), (int)Math.Floor(p.North / size));
        OnTrack? best = null;
        var bestDistance = (double)reach;
        for (var j = cj - 2; j <= cj + 2; j++)
        for (var i = ci - 2; i <= ci + 2; i++)
        {
            if (!route.Cells.TryGetValue(new CellKey(i, j), out var cell))
                continue;
            foreach (var way in cell.Ways.Values)
            {
                if (!way.Rail || way.Nodes.Length < 2 || way.Lat.Length != way.Nodes.Length || !editor.Shown(way))
                    continue;
                var last = route.Projection.Forward(new GeoPoint(way.Lat[0], way.Lon[0]));
                for (var k = 1; k < way.Nodes.Length; k++)
                {
                    var next = route.Projection.Forward(new GeoPoint(way.Lat[k], way.Lon[k]));
                    var (dx, dy) = (next.East - last.East, next.North - last.North);
                    var lengthSquared = dx * dx + dy * dy;
                    var t = lengthSquared < 1e-9 ? 0.0 : Math.Clamp(((p.East - last.East) * dx + (p.North - last.North) * dy) / lengthSquared, 0.0, 1.0);
                    var at = new RoutePoint(last.East + dx * t, last.North + dy * t);
                    var d = Math.Sqrt((at.East - p.East) * (at.East - p.East) + (at.North - p.North) * (at.North - p.North));
                    if (d < bestDistance)
                        (best, bestDistance) = (new OnTrack(way, k - 1, t, at), d);
                    last = next;
                }
            }
        }

        return best;
    }

    /// The switch here: which way it faces, the diverging route's points (from the points of switch), and why it can't go, if it can't.
    private SwitchPlan Plan(RouteState route, OnTrack on)
    {
        var points = Enumerable.Range(0, on.Way.Nodes.Length).Select(i => route.Projection.Forward(new GeoPoint(on.Way.Lat[i], on.Way.Lon[i]))).ToList();
        var (a, b) = (points[on.Index], points[on.Index + 1]);
        var length = Math.Max(Math.Sqrt((b.East - a.East) * (b.East - a.East) + (b.North - a.North) * (b.North - a.North)), 1e-9);
        var sign = _reversed ? -1.0 : 1.0;
        var forward = ((b.East - a.East) / length * sign, (b.North - a.North) / length * sign);

        // An existing point of the line right here is the switch's; otherwise one's put in.
        int? node = null;
        var at = on.At;
        foreach (var k in (ReadOnlySpan<int>)[on.Index, on.Index + 1])
            if (Math.Sqrt((points[k].East - at.East) * (points[k].East - at.East) + (points[k].North - at.North) * (points[k].North - at.North)) < SameNode)
                (node, at) = (k, points[k]);

        // How much track runs on ahead of it and back behind it, along this line.
        double Run(bool ahead)
        {
            var up = ahead == !_reversed;
            var total = Math.Sqrt(Math.Pow((up ? b : a).East - at.East, 2) + Math.Pow((up ? b : a).North - at.North, 2));
            for (var k = up ? on.Index + 1 : on.Index; up ? k + 1 < points.Count : k > 0; k += up ? 1 : -1)
            {
                var (p, q) = (points[k], points[up ? k + 1 : k - 1]);
                total += Math.Sqrt((q.East - p.East) * (q.East - p.East) + (q.North - p.North) * (q.North - p.North));
            }

            return total;
        }

        var branch = Branch(at, forward);
        var problem = node is { } n && (n == 0 || n == points.Count - 1) || Run(true) < Turnout.FrogOf(Size) + JunctionClearance || Run(false) < ShortestStub
            ? "Too near the end of the track"
            : null;
        return new SwitchPlan(at, forward, branch, node, problem);
    }

    /// The diverging route of a No. Size switch from its points of switch: the curve its frog angle names, then straight on till it's a
    /// track's spacing off the through route (as v2's switch prefab).
    private List<RoutePoint> Branch(RoutePoint at, (double E, double N) u)
    {
        var angle = Math.Atan(1.0 / Size);
        var radius = 4.0 * Turnout.RailOffset / (angle * angle);
        var lift = radius * (1.0 - Math.Cos(angle));
        var tail = Math.Max(15.0, (Spacing - lift) / Math.Sin(angle));
        var side = Right ? 1.0 : -1.0;
        var (re, rn) = (u.N, -u.E);
        RoutePoint World(double along, double off) => new(at.East + u.E * along + re * off * side, at.North + u.N * along + rn * off * side);

        var points = new List<RoutePoint>();
        var arc = radius * angle;
        var steps = Math.Max(1, (int)Math.Ceiling(arc / Step));
        for (var k = 0; k <= steps; k++)
        {
            var theta = angle * k / steps;
            points.Add(World(radius * Math.Sin(theta), radius * (1.0 - Math.Cos(theta))));
        }

        var (ea, eo) = (radius * Math.Sin(angle), lift);
        var tailSteps = Math.Max(1, (int)Math.Ceiling(tail / Step));
        for (var k = 1; k <= tailSteps; k++)
        {
            var s = tail * k / tailSteps;
            points.Add(World(ea + Math.Cos(angle) * s, eo + Math.Sin(angle) * s));
        }

        return points;
    }

    /// The edit: the through line with the switch's point in it, the diverging line from there, and the switch sized.
    private SetTrack Lay(RouteState route, OnTrack on, SwitchPlan plan)
    {
        var way = on.Way;
        var next = route.Info.NextId;
        long junction;
        double lat, lon;
        Way through;
        if (plan.Node is { } k)
        {
            (junction, lat, lon) = (way.Nodes[k], way.Lat[k], way.Lon[k]);
            through = way;
        }
        else
        {
            var g = route.Projection.Inverse(plan.At);
            (junction, lat, lon) = (next - 1, g.Lat, g.Lon);
            next--;
            var at = on.Index + 1;
            through = way with
            {
                Nodes = [.. way.Nodes[..at], junction, .. way.Nodes[at..]],
                Lat = [.. way.Lat[..at], lat, .. way.Lat[at..]],
                Lon = [.. way.Lon[..at], lon, .. way.Lon[at..]],
            };
        }

        var n = plan.Branch.Count;
        var nodes = new long[n];
        var lats = new double[n];
        var lons = new double[n];
        (nodes[0], lats[0], lons[0]) = (junction, lat, lon);
        for (var i = 1; i < n; i++)
        {
            var g = route.Projection.Inverse(plan.Branch[i]);
            (nodes[i], lats[i], lons[i]) = (next - 1 - i, g.Lat, g.Lon);
        }

        var tags = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["railway"] = "rail",
            ["highball:edited"] = "yes",
            ["highball:exact"] = "yes",
        };
        var branch = new Way(next - 1 - n, true, 0, nodes, lats, lons, tags);
        Way[] put = plan.Node is null ? [through, branch] : [branch];
        return new SetTrack(put, [], [(junction, Size)]);
    }
}
