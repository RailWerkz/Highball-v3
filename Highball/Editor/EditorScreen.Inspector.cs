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
/// track (as runs, node to node, not the pieces they're cut into), its junctions by name, and its track circuits; a click selects one and takes the
/// view to it. The Inspector shows what's selected, whatever selected it: its name, and what it is under it; its details; what can
/// be changed on it; and its location (latitude and longitude, altitude, region, tile). With nothing selected it's empty.
public sealed partial class EditorScreen
{
    /// A line of the Outliner: its label, the run, junction or circuit (a segment of it) it's for, and where it is (the route's metres).
    private sealed record OutlineItem(string Label, List<TrackSegment>? Run, TrackJunction? Junction, TrackSegment? Circuit, (double X, double Z) At)
    {
        public TrackSignal? Signal { get; init; }
        public RouteObject? Object { get; init; }
    }

    /// The Outliner's lines by region (track, junctions, circuits), and the network's version they were made from.
    private readonly SortedDictionary<string, (List<OutlineItem> Track, List<OutlineItem> Junctions, List<OutlineItem> Circuits, List<OutlineItem> Signals,
        List<OutlineItem> Objects)> _outline =
        new(StringComparer.OrdinalIgnoreCase);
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
            summary += $" · {junction.Hand}";
        if (junction.Spacing > 0.0)
            summary += $" · Parallel {Units.Length(junction.Spacing)}";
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

    /// Where a place is, the route's metres: its latitude, its longitude, and the region and tile it's in.
    private (string Lat, string Lon, string Region, string Tile) Place((double X, double Z) at)
    {
        var c = CultureInfo.InvariantCulture;
        var (lat, lon) = Tiles.Inverse(at.X, -at.Z);
        var region = _regions.At(at.X, -at.Z);
        var tile = Tiles.Under(at);
        return (string.Create(c, $"{Math.Abs(lat):0.00000}° {(lat >= 0 ? 'N' : 'S')}"), string.Create(c, $"{Math.Abs(lon):0.00000}° {(lon >= 0 ? 'E' : 'W')}"),
            region == "" ? _regions.Nearest(at.X, -at.Z) : region, string.Create(c, $"{tile.I}, {tile.J}"));
    }

    // --- The Inspector. ---

    /// The Inspector: what's selected (a node, a run, a junction): its name and, under it, what it is; its details; what can be
    /// changed on it; where it is. With nothing selected, nothing.
    private void DrawInspector()
    {
        var width = ImGui.GetContentRegionAvail().X;
        if (OnRoadsPage && !_roadLay && _selectedRoad is { } road && _roadNetwork.Segments.ContainsKey(road.Id))
            InspectRoad(road, width);
        else if (ObjectKept() && _selectedObject is { } routeObject)
            InspectObject(routeObject, width);
        else if (SignalKept() && _selectedSignal is { } signal)
            InspectSignal(signal, width);
        else if (JunctionKept() && _selectedJunction is { } junction)
            InspectJunction(junction, width);
        else if (SelectedJoint is { } joint)
            InspectJoint(joint, width);
        else if (SelectedCircuit is { } circuit)
            InspectCircuit(circuit, width);
        else if (_selectedRun is { Count: > 0 } run && run.All(s => _network.Segments.ContainsKey(s.Id)))
            InspectRun(run, width);
        else if (_selected is { } node && _network.Nodes.ContainsKey(node.Id))
            InspectNode(node, width);
    }

    /// The name, large, and what it is under it, smaller and dim.
    private static void Title(string name, string what)
    {
        var list = ImGui.GetWindowDrawList();
        var at = ImGui.GetCursorScreenPos() + new float2(0f, S(4f));
        Canvas.Text(list, Bold, S(18f), at, Text, name);
        Canvas.Text(list, Regular, S(13f), at + new float2(0f, S(25f)), TextDim, what);
        ImGui.Dummy(new float2(0f, S(48f)));
    }

    /// A heading over a group of rows: small capitals, faint, with room above.
    private static void Heading(string title)
    {
        ImGui.Dummy(new float2(0f, S(10f)));
        Canvas.Text(ImGui.GetWindowDrawList(), Bold, S(11f), ImGui.GetCursorScreenPos(), TextFaint, title.ToUpperInvariant());
        ImGui.Dummy(new float2(0f, S(14f)));
    }

    /// Rows of a label (dim) and its value.
    private static void Rows(string id, (string Label, string Value)[] rows, float width)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new float2(0f, S(4f)));
        if (ImGui.BeginTable(id, 2, ImGuiTableFlags.SizingFixedFit, new float2(width, 0f)))
        {
            ImGui.TableSetupColumn("label", ImGuiTableColumnFlags.WidthFixed, S(92f));
            ImGui.TableSetupColumn("value", ImGuiTableColumnFlags.WidthStretch);
            foreach (var (label, value) in rows)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextColored(TextDim.Float4, label);
                ImGui.TableNextColumn();
                ImGui.TextColored(Text.Float4, value);
            }

            ImGui.EndTable();
        }

        ImGui.PopStyleVar();
    }

    /// Where something is: its latitude and longitude, altitude, region and tile.
    private void Location((double X, double Z) at, double? height, float width)
    {
        var (lat, lon, region, tile) = Place(at);
        Heading("Location");
        Rows("##location", [("Latitude", lat), ("Longitude", lon), ("Altitude", height is { } h ? Units.Altitude(h) : ""), ("Region", region), ("Tile", tile)], width);
    }

    /// A laid road's piece: its preset (or the OpenStreetMap road's name, where the one it's laid on has one) and how it's laid; then
    /// what OpenStreetMap says of the road under it (its middle within its paved width), as far as it's tagged.
    private void InspectRoad(RoadSegment road, float width)
    {
        var section = RoadSection.Of(road.Type);
        var middle = road.Part.At(0.5);
        var osm = OsmRoadNear(middle, section.Outer + RoadGuideReach);
        Title(osm?.Road?.Name ?? section.Name, $"{section.Name} · {road.Surface}");
        Heading("Details");
        Rows("##road",
        [
            ("Preset", section.Name), ("Surface", road.Surface), .. section.Divided ? Array.Empty<(string, string)>() : [("Centre line", RoadSection.CentreNames[(int)road.Centre])],
            ("Length", Units.Length(road.Part.Length)),
        ], width);
        if (osm is not null)
        {
            Heading("OpenStreetMap");
            var tags = osm.Road;
            var rows = new List<(string, string)>();
            if (tags?.Name is { } name)
                rows.Add(("Name", name));
            if (tags?.Ref is { } number)
                rows.Add(("Route", number));
            rows.Add(("Class", RoadKinds[Math.Clamp(osm.Kind, 0, RoadKinds.Length - 1)]));
            // (A speed limit as tagged: a bare number is km/h.)
            if (tags?.MaxSpeed is { } speed)
                rows.Add(("Speed limit", double.TryParse(speed, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? $"{speed} km/h" : speed));
            if (tags?.Lanes is { } lanes)
                rows.Add(("Lanes", lanes.ToString(CultureInfo.InvariantCulture)));
            if (tags is { OneWay: true })
                rows.Add(("One way", "Yes"));
            Rows("##osm", [.. rows], width);
        }

        var heights = RoadNetwork.HeightsFor(road);
        Location(middle, heights[heights.Length / 2], width);
    }

    private void InspectNode(TrackNode node, float width)
    {
        var at = _dragAxis != Axis.None && node == _selected ? _dragAt : (node.X, node.Z);
        var count = node.Segments.Count;
        Title(NameOf(node), count switch { 0 => "No track", 1 => "Free end", 2 => "Track through", _ => $"{count} tracks meet" });
        Heading("Details");
        var leads = Runs(node).Select(r => EndName(r.End)).Distinct();
        Rows("##node", [("Tracks", count.ToString(CultureInfo.InvariantCulture)), ("Leads to", string.Join(", ", leads))], width);
        Location(at, node.Segments.Count > 0 ? _network.NodeHeight(node) : node.Y, width);
    }

    private void InspectRun(List<TrackSegment> run, float width)
    {
        var (_, a, b) = RunOf(run[0]);
        var length = run.Sum(s => s.Part.Length);
        var middle = run[run.Count / 2];
        // (As it's graded; marked where it's steeper than the track's kept to, where the ground's too steep to grade gently.)
        var rise = _network.NodeHeight(b) - _network.NodeHeight(a);
        var grade = Math.Abs(rise) / Math.Max(length, 1e-6);
        var steep = grade > GradeRules.Track.MaxGrade + 1e-4;
        Title($"{run[0].TrackType} track", $"{EndName(a)} to {EndName(b)}");
        Heading("Details");
        Rows("##track",
        [
            ("Length", Units.Length(length)), ("Curvature", CurvatureOf(run)),
            ("Grade", string.Create(CultureInfo.InvariantCulture, $"{grade * 100.0:0.00} %{(steep ? " (too steep)" : "")}")),
            ("Rise", (rise >= 0 ? "+" : "-") + Units.Height(Math.Abs(rise))), ("From", EndName(a)), ("To", EndName(b)),
        ], width);
        Location(middle.Part.At(0.5), _network.ProfileOf(middle).HeightAt(0.5), width);
    }

    /// A junction: its routes (or a diamond's angle and what it crosses), then its settings, then where it is.
    private void InspectJunction(TrackJunction junction, float width)
    {
        Title(NameOf(junction), SummaryOf(junction));
        Heading("Details");
        if (junction.Kind == JunctionKind.Diamond)
        {
            var crosses = junction.Crossing.Where(_network.Segments.ContainsKey).Select(id => _network.Segments[id].TrackType);
            Rows("##junction", [("Angle", string.Create(CultureInfo.InvariantCulture, $"{junction.Angle:0.#}°")), ("Crosses", string.Join(" and ", crosses))], width);
        }
        else
        {
            // (Each route: how long, and its tightest curve.)
            var names = RouteNames(junction.Kind);
            var routes = _network.RoutesOf(junction);
            Rows("##junction", [.. routes.Take(names.Length).Select((route, k) =>
            {
                var curves = route.Where(r => r.Curve).ToList();
                return (names[k], Units.Length(route.Sum(r => r.Length)) + (curves.Count > 0 ? $", {CurveLabel(curves.Min(r => r.Radius))}" : ", straight"));
            })], width);
            DrawJunctionControls(junction, width);
        }

        var points = junction.Points.Length > 0 && _network.Nodes.TryGetValue(junction.Points[0], out var p) ? p : null;
        Location(points is not null ? (points.X, points.Z) : junction.At, points?.Y, width);
    }

    /// What each route a junction can be set to is called.
    private static string[] RouteNames(JunctionKind kind) => kind switch
    {
        JunctionKind.Wye => ["Left", "Right"],
        _ => ["Normal", "Reverse"],
    };

    // --- The Outliner. ---

    /// The Outliner: each region with what's streamed in of it, its track and its junctions; the selected one lit; a click on one
    /// selects it and takes the view to it.
    private void DrawOutliner()
    {
        if (_network.Version != _outlineVersion)
            BuildOutline();
        foreach (var (region, (track, junctions, circuits, signals, objects)) in _outline)
        {
            if (!ImGui.TreeNodeEx($"{region}###region{region}", ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.SpanAvailWidth))
                continue;
            Group($"Track ({track.Count})###track{region}", track);
            Group($"Junctions ({junctions.Count})###junctions{region}", junctions);
            Group($"Track circuits ({circuits.Count})###circuits{region}", circuits);
            Group($"Signals ({signals.Count})###signals{region}", signals);
            Group($"Objects ({objects.Count})###objects{region}", objects);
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
            var selected = item switch
            {
                { Signal: { } s } => ReferenceEquals(s, _selectedSignal) && SignalKept(),
                { Object: { } o } => ReferenceEquals(o, _selectedObject) && ObjectKept(),
                { Junction: { } j } => ReferenceEquals(j, _selectedJunction) && JunctionKept(),
                { Circuit: { } c } => SelectedCircuit is { } chosen && chosen == _network.CircuitOf(c),
                _ => _selectedRun?.Contains(item.Run![0]) ?? false,
            };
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
        ClearSelection();
        if (item.Junction is { } junction)
            _selectedJunction = junction;
        else if (item.Signal is { } signal)
            _selectedSignal = signal;
        else if (item.Object is { } routeObject)
            _selectedObject = routeObject;
        else if (item.Circuit is { } circuit)
            _selectedCircuit = circuit;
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

    /// The Outliner's lines made again from what's streamed in: every run (but those a junction laid), every junction and every track
    /// circuit, under the region it's in: runs by kind of track and length, junctions by name, circuits by length.
    private void BuildOutline()
    {
        _outlineVersion = _network.Version;
        _outline.Clear();
        (List<OutlineItem> Track, List<OutlineItem> Junctions, List<OutlineItem> Circuits, List<OutlineItem> Signals, List<OutlineItem> Objects) In(
            (double X, double Z) at)
        {
            var region = Place(at).Region;
            if (!_outline.TryGetValue(region, out var lists))
                _outline[region] = lists = ([], [], [], [], []);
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
            In(at).Track.Add(new OutlineItem(RunLabel(run), run, null, null, at));
        }

        var inCircuit = new HashSet<TrackSegment>();
        foreach (var segment in _network.Segments.Values)
        {
            if (inCircuit.Contains(segment))
                continue;
            var circuit = _network.CircuitOf(segment);
            inCircuit.UnionWith(circuit.Segments);
            var at = segment.Part.At(0.5);
            var joints = circuit.Joints.Count == 1 ? "1 joint" : $"{circuit.Joints.Count} joints";
            In(at).Circuits.Add(new OutlineItem($"{Distance(circuit.Length)} · {joints}", null, null, segment, at));
        }

        foreach (var junction in _network.Junctions.Values)
        {
            var at = junction.Points.Length > 0 && _network.Nodes.TryGetValue(junction.Points[0], out var points) ? (points.X, points.Z) : junction.At;
            In(at).Junctions.Add(new OutlineItem($"{NameOf(junction)} · {SummaryOf(junction)}", null, junction, null, at));
        }

        foreach (var signal in _network.Signals.Values)
            if (_network.Nodes.TryGetValue(signal.Joint, out var joint))
                In((joint.X, joint.Z)).Signals.Add(new OutlineItem($"Signal {signal.Id} · {signal.Kind}", null, null, null, (joint.X, joint.Z)) { Signal = signal });

        foreach (var routeObject in _network.Objects.Values)
            In((routeObject.X, routeObject.Z)).Objects.Add(new OutlineItem($"{ObjectName(routeObject)} · {routeObject.Kind}", null, null, null,
                (routeObject.X, routeObject.Z)) { Object = routeObject });

        foreach (var (track, junctions, circuits, signals, objects) in _outline.Values)
        {
            objects.Sort((p, q) => p.Object!.Id.CompareTo(q.Object!.Id));
            signals.Sort((p, q) => p.Signal!.Id.CompareTo(q.Signal!.Id));
            circuits.Sort((p, q) => _network.CircuitOf(q.Circuit!).Length.CompareTo(_network.CircuitOf(p.Circuit!).Length));
            track.Sort((p, q) => string.CompareOrdinal(p.Run![0].TrackType, q.Run![0].TrackType) is var byType and not 0
                ? byType
                : q.Run.Sum(s => s.Part.Length).CompareTo(p.Run.Sum(s => s.Part.Length)));
            junctions.Sort((p, q) => p.Junction!.Id.CompareTo(q.Junction!.Id));
        }
    }
}
