using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using static Highball.World.TrackGeometry;
using static Highball.World.TrackNetwork;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Outliner and the Inspector. The Outliner lists what's in the route round the camera (what's streamed in): each region, its
/// track (as runs, node to node, not the pieces they're cut into) and its junctions, by name; a click selects one and takes the
/// view to it. The Inspector shows what's selected, whatever selected it: its name and what it is, where it is (latitude and
/// longitude, altitude, region, tile), what it's made of, and then what can be changed on it. With nothing selected its rows are
/// there, empty.
public sealed partial class EditorScreen
{
    /// A line of the Outliner: its label, the run or junction it's for, and where it is (the route's metres).
    private sealed record OutlineItem(string Label, List<TrackSegment>? Run, TrackJunction? Junction, (double X, double Z) At);

    /// The Outliner's lines by region (track, then junctions), and the network's version they were made from.
    private readonly SortedDictionary<string, (List<OutlineItem> Track, List<OutlineItem> Junctions)> _outline = new(StringComparer.OrdinalIgnoreCase);
    private int _outlineVersion = -1;

    /// How far back from what's chosen in the Outliner the camera's put, metres.
    private const double FlyBack = 150.0;

    // --- Names. ---

    private static string NameOf(TrackJunction junction) => $"{Junctions.First(j => j.Kind == junction.Kind).Name} {junction.Id}";

    private static string NameOf(TrackNode node) => $"Node {node.Id}";

    /// What a junction is, in a few words: its frog number and hand (and branch), or a diamond's angle.
    private static string SummaryOf(TrackJunction junction)
    {
        var c = CultureInfo.InvariantCulture;
        if (junction.Kind == JunctionKind.Diamond)
            return string.Create(c, $"{junction.Angle:0.#}°");
        var summary = $"No. {junction.Number}";
        if (junction.Kind is JunctionKind.Turnout or JunctionKind.Crossover)
            summary += $" {junction.Hand.ToString().ToLowerInvariant()}";
        if (junction.Spacing > 0.0)
            summary += $", parallel {Units.Length(junction.Spacing)}";
        return summary;
    }

    /// What's at the end of a run: the junction whose points it is, or the node (a free end said so).
    private string EndName(TrackNode node) =>
        _network.JunctionAt(node) is { } junction ? NameOf(junction) : IsFreeEnd(node) ? $"Free end ({NameOf(node)})" : NameOf(node);

    /// A run's curves (pieces cut at tiles' edges counted as one): how many, and the tightest's radius.
    private static (int Count, double Tightest) CurvesOf(List<TrackSegment> run)
    {
        var (count, tightest) = (0, double.MaxValue);
        TrackPart? last = null;
        foreach (var part in run.Select(s => s.Part))
        {
            if (part.Curve && (last is not { Curve: true } l || Math.Abs(l.Radius - part.Radius) > 0.01))
                count++;
            if (part.Curve)
                tightest = Math.Min(tightest, part.Radius);
            last = part;
        }

        return (count, tightest);
    }

    private static string CurvatureOf(List<TrackSegment> run)
    {
        var (count, tightest) = CurvesOf(run);
        return count switch
        {
            0 => "Straight",
            1 => CurveLabel(tightest),
            _ => $"{count} curves, tightest {CurveLabel(tightest)}",
        };
    }

    private static string RunLabel(List<TrackSegment> run)
    {
        var (count, _) = CurvesOf(run);
        var shape = count switch { 0 => "straight", 1 => "1 curve", _ => $"{count} curves" };
        return $"{run[0].TrackType} · {Units.Length(run.Sum(s => s.Part.Length))} · {shape}";
    }

    /// Where a place is, the route's metres: latitude and longitude, and the region and tile it's in.
    private (string LatLon, string Region, string Tile) Place((double X, double Z) at)
    {
        var c = CultureInfo.InvariantCulture;
        var (lat, lon) = Tiles.Inverse(at.X, -at.Z);
        var latLon = string.Create(c, $"{Math.Abs(lat):0.00000}° {(lat >= 0 ? 'N' : 'S')}, {Math.Abs(lon):0.00000}° {(lon >= 0 ? 'E' : 'W')}");
        var region = _regions.At(at.X, -at.Z);
        var tile = Tiles.Under(at);
        return (latLon, region == "" ? _regions.Nearest(at.X, -at.Z) : region, string.Create(c, $"{tile.I}, {tile.J}"));
    }

    // --- The Inspector. ---

    /// The Inspector: what's selected (a node, a run, a junction), or its rows empty.
    private void DrawInspector()
    {
        var width = ImGui.GetContentRegionAvail().X;
        if (JunctionKept() && _selectedJunction is { } junction)
            InspectJunction(junction, width);
        else if (_selectedRun is { Count: > 0 } run && run.All(s => _network.Segments.ContainsKey(s.Id)))
            InspectRun(run, width);
        else if (_selected is { } node && _network.Nodes.ContainsKey(node.Id))
            InspectNode(node, width);
        else
        {
            Header("", "");
            WhereRows(null, null, width);
        }
    }

    /// The name, bright, and what it is under it.
    private static void Header(string name, string what)
    {
        ImGui.TextColored(Text.Float4, name);
        ImGui.TextColored(TextDim.Float4, what);
    }

    private void WhereRows((double X, double Z)? at, double? height, float width)
    {
        var rows = new string[4];
        if (at is { } p)
        {
            (rows[0], rows[2], rows[3]) = Place(p);
            rows[1] = height is { } h ? Units.Altitude(h) : "";
        }

        Section("Where");
        DetailRows("##where", ["Lat, lon", "Altitude", "Region", "Tile"], rows, width);
    }

    private void InspectNode(TrackNode node, float width)
    {
        var at = _dragAxis != Axis.None && node == _selected ? _dragAt : (node.X, node.Z);
        var count = node.Segments.Count;
        Header(NameOf(node), count switch { 0 => "Node", 1 => "Free end", 2 => "Node, track through", _ => $"Node, {count} tracks meet" });
        WhereRows(at, node.Y, width);
        Section("Node");
        var leads = Runs(node).Select(r => EndName(r.End)).Distinct().ToList();
        DetailRows("##node", ["Tracks", "Leads to"], [count.ToString(CultureInfo.InvariantCulture), string.Join(", ", leads)], width);
    }

    private void InspectRun(List<TrackSegment> run, float width)
    {
        var (_, a, b) = RunOf(run[0]);
        var length = run.Sum(s => s.Part.Length);
        var middle = run[run.Count / 2];
        var mid = middle.Part.At(0.5);
        Header($"{run[0].TrackType} track", $"{EndName(a)} to {EndName(b)}");
        WhereRows(mid, (middle.From.Y + middle.To.Y) * 0.5, width);
        var rise = b.Y - a.Y;
        Section("Track");
        DetailRows("##track", ["Type", "Length", "Curvature", "Grade", "Rise", "From", "To"],
        [
            run[0].TrackType, Units.Length(length), CurvatureOf(run),
            string.Create(CultureInfo.InvariantCulture, $"{Math.Abs(rise) / Math.Max(length, 1e-6) * 100.0:0.00} %"),
            (rise >= 0 ? "+" : "-") + Units.Height(Math.Abs(rise)), EndName(a), EndName(b),
        ], width);
    }

    private void InspectJunction(TrackJunction junction, float width)
    {
        var kind = Junctions.First(j => j.Kind == junction.Kind).Name;
        Header(NameOf(junction), $"{kind}, {SummaryOf(junction)}");
        var points = junction.Points.Length > 0 && _network.Nodes.TryGetValue(junction.Points[0], out var p) ? p : null;
        var at = points is not null ? (points.X, points.Z) : junction.At;
        WhereRows(at, points?.Y, width);

        Section(kind);
        if (junction.Kind == JunctionKind.Diamond)
        {
            var crosses = junction.Crossing.Where(_network.Segments.ContainsKey).Select(id => _network.Segments[id].TrackType);
            DetailRows("##junction", ["Angle", "Crosses"],
                [string.Create(CultureInfo.InvariantCulture, $"{junction.Angle:0.#}°"), string.Join(" and ", crosses)], width);
            return;
        }

        var names = RouteNames(junction.Kind);
        var routes = _network.RoutesOf(junction);
        var labels = new List<string> { "Number", "Branch", "Stand", "Direction" };
        var values = new List<string>
        {
            $"No. {junction.Number}", junction.Spacing > 0.0 ? $"Parallel, {Units.Length(junction.Spacing)}" : "Angled",
            junction.Stand.ToString(), junction.Set < names.Length ? names[junction.Set] : "",
        };
        if (junction.Kind is JunctionKind.Turnout or JunctionKind.Crossover)
        {
            labels.Insert(1, "Hand");
            values.Insert(1, junction.Hand.ToString());
        }

        // (Each route: how long, and its tightest curve.)
        for (var k = 0; k < routes.Count && k < names.Length; k++)
        {
            var curves = routes[k].Where(r => r.Curve).ToList();
            labels.Add(names[k]);
            values.Add(Units.Length(routes[k].Sum(r => r.Length)) + (curves.Count > 0 ? $", {CurveLabel(curves.Min(r => r.Radius))}" : ", straight"));
        }

        DetailRows("##junction", [.. labels], [.. values], width);
        DrawJunctionControls(junction, width);
    }

    /// What each route a junction can be set to is called.
    private static string[] RouteNames(JunctionKind kind) => kind switch
    {
        JunctionKind.Wye => ["Left", "Right"],
        JunctionKind.DoubleCrossover => ["Normal", "Cross 1", "Cross 2"],
        _ => ["Normal", "Reverse"],
    };

    // --- The Outliner. ---

    /// The Outliner: each region with what's streamed in of it, its track and its junctions; the selected one lit; a click on one
    /// selects it and takes the view to it.
    private void DrawOutliner()
    {
        if (_network.Version != _outlineVersion)
            BuildOutline();
        foreach (var (region, (track, junctions)) in _outline)
        {
            if (!ImGui.TreeNodeEx($"{region}###region{region}", ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.SpanAvailWidth))
                continue;
            Group($"Track ({track.Count})###track{region}", track);
            Group($"Junctions ({junctions.Count})###junctions{region}", junctions);
            ImGui.TreePop();
        }
    }

    private void Group(string label, List<OutlineItem> items)
    {
        if (!ImGui.TreeNodeEx(label, ImGuiTreeNodeFlags.SpanAvailWidth))
            return;
        for (var k = 0; k < items.Count; k++)
        {
            var item = items[k];
            var selected = item.Junction is { } j ? ReferenceEquals(j, _selectedJunction) && JunctionKept() : _selectedRun?.Contains(item.Run![0]) ?? false;
            var flags = ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAvailWidth |
                        (selected ? ImGuiTreeNodeFlags.Selected : ImGuiTreeNodeFlags.None);
            ImGui.TreeNodeEx($"{item.Label}###{label}{k}", flags);
            if (ImGui.IsItemClicked())
                Choose(item);
        }

        ImGui.TreePop();
    }

    /// An Outliner line chosen: what it's for selected, and the view taken to it.
    private void Choose(OutlineItem item)
    {
        (_selected, _selectedRun, _selectedJunction) = (null, null, null);
        if (item.Junction is { } junction)
            _selectedJunction = junction;
        else if (item.Run is { } run && _network.Segments.ContainsKey(run[0].Id))
            _selectedRun = RunOf(run[0]).Segments;

        var (lat, lon) = Tiles.Inverse(item.At.X, -item.At.Z);
        if (!_world3D || _terrain is not { } terrain)
        {
            (_x, _y) = (MapX(lon), MapY(lat));
            return;
        }

        var (x, y, z) = Ground(terrain.Source, item.At);
        var f = _camera.Forward;
        (_camera.X, _camera.Y, _camera.Z) = (x - f.X * FlyBack, y - f.Y * FlyBack, z - f.Z * FlyBack);
        _velocity = default;
    }

    /// The Outliner's lines made again from what's streamed in: every run (but those a junction laid) and every junction, under the
    /// region it's in, by kind of track and length, and by name.
    private void BuildOutline()
    {
        _outlineVersion = _network.Version;
        _outline.Clear();
        (List<OutlineItem> Track, List<OutlineItem> Junctions) In((double X, double Z) at)
        {
            var region = Place(at).Region;
            if (!_outline.TryGetValue(region, out var lists))
                _outline[region] = lists = ([], []);
            return lists;
        }

        var seen = new HashSet<TrackSegment>();
        foreach (var segment in _network.Segments.Values)
        {
            if (seen.Contains(segment))
                continue;
            var run = RunOf(segment).Segments;
            seen.UnionWith(run);
            if (run.TrueForAll(_network.IsLeg))
                continue;
            var at = run[run.Count / 2].Part.At(0.5);
            In(at).Track.Add(new OutlineItem(RunLabel(run), run, null, at));
        }

        foreach (var junction in _network.Junctions.Values)
        {
            var at = junction.Points.Length > 0 && _network.Nodes.TryGetValue(junction.Points[0], out var points) ? (points.X, points.Z) : junction.At;
            In(at).Junctions.Add(new OutlineItem($"{NameOf(junction)} · {SummaryOf(junction)}", null, junction, at));
        }

        foreach (var (track, junctions) in _outline.Values)
        {
            track.Sort((p, q) => string.CompareOrdinal(p.Run![0].TrackType, q.Run![0].TrackType) is var byType and not 0
                ? byType
                : q.Run.Sum(s => s.Part.Length).CompareTo(p.Run.Sum(s => s.Part.Length)));
            junctions.Sort((p, q) => p.Junction!.Id.CompareTo(q.Junction!.Id));
        }
    }
}
