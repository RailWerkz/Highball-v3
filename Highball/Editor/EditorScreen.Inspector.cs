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
/// track (as runs, node to node, not the pieces they're cut into), its junctions by name, its track circuits, signals, bridges, signal
/// bridges, grade crossings, roads (as roads, node to node), surfaces, signs, lights and utility, and buildings (each kind there is); a click
/// selects one and takes the view to it. The Inspector shows what's selected, whatever selected it: its name, and what it is under it; its details; what can
/// be changed on it; and its location (latitude and longitude, altitude, region, tile). With nothing selected it's empty.
public sealed partial class EditorScreen
{
    /// A line of the Outliner: its label, the run, junction or circuit (a segment of it) it's for, and where it is (the route's metres).
    private sealed record OutlineItem(string Label, List<TrackSegment>? Run, TrackJunction? Junction, TrackSegment? Circuit, (double X, double Z) At)
    {
        public TrackSignal? Signal { get; init; }
        public RouteObject? Object { get; init; }
        public List<RoadSegment>? Road { get; init; }
        public BridgeGroup? Bridge { get; init; }
        public RoadArea? Area { get; init; }
    }

    /// The Outliner's groups, in the order they're shown.
    private static readonly string[] OutlineGroups =
        ["Track", "Junctions", "Track circuits", "Signals", "Bridges", "Signal bridges", "Crossings", "Roads", "Signs", "Lights & utility", "Structures", "Props",
            "Vehicles", "Surfaces"];

    /// The Outliner's lines by region, each group's (OutlineGroups), and what they were made from (the track's, its bridges', the roads'
    /// and the streamed tiles' versions); and those being made again (BuildOutline, a little a frame), from what.
    private SortedDictionary<string, List<OutlineItem>[]> _outline = new(StringComparer.OrdinalIgnoreCase);
    private int _outlineVersion = -1;
    private IEnumerator<bool>? _outlining;
    private int _outliningVersion = -1;

    /// How long a frame the Outliner's lines are made again for (milliseconds), and how many items between looks at the time.
    private const double OutlineBudget = 2.0;
    private const int OutlineSlice = 32;

    /// The Outliner's group an object's listed in (OutlineGroups' number), or -1 for none (a bridge set by hand: listed as its bridge).
    private static int GroupOf(RouteObject routeObject) => routeObject.Kind switch
    {
        ObjectKind.SignalBridge or ObjectKind.SignalHouse => 5,
        ObjectKind.Crossing => 6,
        ObjectKind.Sign => 8,
        ObjectKind.Light or ObjectKind.Pole => 9,
        ObjectKind.Structure => 10 + (int)PlacedFiles.GroupOf(routeObject.Model),
        _ => -1,
    };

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
        _world.Track.JunctionAt(node) is { } junction ? NameOf(junction) : IsFreeEnd(node) ? $"Free end ({NameOf(node)})" : NameOf(node);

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

    /// A run's track number: the lowest of its segments'.
    private static int NumberOf(List<TrackSegment> run) => run.Min(s => s.Id);

    private static string RunLabel(List<TrackSegment> run)
    {
        var (count, _) = CurvesOf(run);
        var shape = count switch { 0 => "straight", 1 => "1 curve", _ => $"{count} curves" };
        return $"Track {NumberOf(run)} · {run[0].TrackType} · {Units.Length(run.Sum(s => s.Part.Length))} · {shape}";
    }

    /// Where a place is, the route's metres: its latitude, its longitude, and the region and tile it's in.
    private (string Lat, string Lon, string Region, string Tile) Place((double X, double Z) at)
    {
        var c = CultureInfo.InvariantCulture;
        var (lat, lon) = Tiles.Inverse(at.X, -at.Z);
        var region = _world.Regions.At(at.X, -at.Z);
        var tile = Tiles.Under(at);
        return (string.Create(c, $"{Math.Abs(lat):0.00000}° {(lat >= 0 ? 'N' : 'S')}"), string.Create(c, $"{Math.Abs(lon):0.00000}° {(lon >= 0 ? 'E' : 'W')}"),
            region == "" ? _world.Regions.Nearest(at.X, -at.Z) : region, string.Create(c, $"{tile.I}, {tile.J}"));
    }

    // --- The Inspector. ---

    /// The Inspector: what's selected (a node, a run, a junction): its name and, under it, what it is; its details; what can be
    /// changed on it; where it is. With nothing selected, nothing.
    private void DrawInspector()
    {
        // (What's selected: the kind picked last, EditorScreen.Selection; checked again here, as a tool drawn since may have changed it.)
        var width = ImGui.GetContentRegionAvail().X;
        // (A bridge's or a tunnel's part picked with the Bridge or Tunnel tool: what it's built as, its spans and piers.)
        if (_tool == Tool.Structures && _world.Terrain is { } terrain)
        {
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(5f), S(5f)));
            if (_structuresPage == StructuresPage.Bridges)
            {
                BridgeSection(terrain.Source, width);
                RoadBridgeSection(terrain.Source, width);
            }
            else if (_structuresPage == StructuresPage.Outlines)
                OutlineSection(width);
            else if (_structuresPage == StructuresPage.Spans)
                SpanSection(width);
            else if (_structuresPage == StructuresPage.Walls)
                WallSection(width);
            else
                TunnelSection(terrain.Source, width);
            ImGui.PopStyleVar();
        }

        if (_tool == Tool.Fence)
            FenceSection(width);
        if (!Holds(Selected.Kind))
            return;
        switch (Selected.Kind)
        {
            case SelKind.Road when _selectedRoad is { } road:
                InspectRoad(road, width);
                Heading("Edit");
                RoadEditRows(road, width);
                break;
            case SelKind.Area when _selectedArea is { } area:
                Title($"Surface {area.Id}", area.Surface);
                Heading("Edit");
                AreaEditRows(area, width);
                break;
            case SelKind.Object when _selectedObject is { } routeObject: InspectObject(routeObject, width); break;
            case SelKind.Signal when _selectedSignal is { } signal: InspectSignal(signal, width); break;
            case SelKind.Junction when _selectedJunction is { } junction: InspectJunction(junction, width); break;
            case SelKind.Joint when SelectedJoint is { } joint: InspectJoint(joint, width); break;
            case SelKind.Circuit when SelectedCircuit is { } circuit: InspectCircuit(circuit, width); break;
            case SelKind.Run when _selectedRun is { Count: > 0 } run: InspectRun(run, width); break;
            case SelKind.Node when _selected is { } node: InspectNode(node, width); break;
        }

        // (EDITOR_V5 has it on a page of its own.)
        if (!_v5)
            StoredData(width);
    }

    /// The name, large, and what it is under it, smaller and dim.
    private static void Title(string name, string what)
    {
        if (_form)
        {
            FormTitle(name, what);
            return;
        }

        var list = ImGui.GetWindowDrawList();
        var at = ImGui.GetCursorScreenPos() + new float2(0f, S(4f));
        Canvas.Text(list, Bold, Keys ? HeadSize(19f) : S(18f), at, Text, name);
        Canvas.Text(list, Regular, S(13f), at + new float2(0f, S(Keys ? 27f : 25f)), TextDim, what);
        ImGui.Dummy(new float2(0f, S(48f)));
        if (_underTitle is not { } under)
            return;
        _underTitle = null;
        under();
    }

    /// A heading over a group of rows: small capitals, faint, with room above.
    private static void Heading(string title)
    {
        if (Flat)
        {
            FormHeading(title);
            return;
        }

        if (Keys)
        {
            ImGui.Dummy(new float2(0f, S(4f)));
            ImGui.TextColored(TextDim.Float4, title);
            return;
        }

        ImGui.Dummy(new float2(0f, S(10f)));
        Canvas.Text(ImGui.GetWindowDrawList(), Bold, S(11f), ImGui.GetCursorScreenPos(), TextFaint, title.ToUpperInvariant());
        ImGui.Dummy(new float2(0f, S(14f)));
    }

    /// Rows of a label (dim) and its value.
    private static void Rows(string id, (string Label, string Value)[] rows, float width)
    {
        if (_form)
        {
            FormRows(rows, width);
            return;
        }

        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new float2(0f, S(4f)));
        // (Wide enough for the longest label, with a gap before the values.)
        var labels = MathF.Max(S(92f), rows.Length > 0 ? rows.Max(r => ImGui.CalcTextSize(r.Label).X) + S(16f) : 0f);
        if (ImGui.BeginTable(id, 2, ImGuiTableFlags.SizingFixedFit, new float2(width, 0f)))
        {
            ImGui.TableSetupColumn("label", ImGuiTableColumnFlags.WidthFixed, labels);
            ImGui.TableSetupColumn("value", ImGuiTableColumnFlags.WidthStretch);
            foreach (var (label, value) in rows)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextColored(TextDim.Float4, label);
                ImGui.TableNextColumn();
                if (!LegacyEditor)
                    ImGui.PushTextWrapPos(0f);
                ImGui.TextColored(Text.Float4, value);
                if (!LegacyEditor)
                    ImGui.PopTextWrapPos();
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
        var section = road.Section;
        var middle = road.Part.At(0.5);
        var osm = OsmRoadNear(middle, section.Outer + RoadGuideReach);
        Title(osm?.Road?.Name ?? section.Name, $"{section.Name} · {road.Surface}");
        Heading("Details");
        Rows("##road",
        [
            ("Preset", section.Name), ("Surface", road.Surface), .. section.Divided || section.OneWay ? Array.Empty<(string, string)>() : [("Centre line", RoadSection.CentreNames[(int)road.Centre])],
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
        Location(at, node.Segments.Count > 0 ? _world.Track.NodeHeight(node) : node.Y, width);
    }

    private void InspectRun(List<TrackSegment> run, float width)
    {
        var (ordered, a, b) = RunOf(run[0]);
        var length = run.Sum(s => s.Part.Length);
        var middle = run[run.Count / 2];
        // (As it's graded; marked where it's steeper than the track's kept to, where the ground's too steep to grade gently.)
        var rise = _world.Track.NodeHeight(b) - _world.Track.NodeHeight(a);
        var grade = Math.Abs(rise) / Math.Max(length, 1e-6);
        var steep = grade > GradeRules.Track.MaxGrade + 1e-4;
        Title($"Track {NumberOf(run)}", _v5 ? "" : $"{run[0].TrackType} · {EndName(a)} to {EndName(b)}");
        (string, string)[] details =
        [
            ("Length", Units.Length(length)), ("Curvature", CurvatureOf(run)),
            ("Grade", string.Create(CultureInfo.InvariantCulture, $"{grade * 100.0:0.00} %{(steep ? " (too steep)" : "")}")),
            ("Rise", (rise >= 0 ? "+" : "-") + Units.Height(Math.Abs(rise))), ("From", EndName(a)), ("To", EndName(b)),
        ];

        // (The railway OpenStreetMap has under its middle, if there's one near; its speeds each way named by the end it's towards.)
        var at = middle.Part.At(0.5);
        var osm = OsmRailNear(at, OsmRailReach);
        var tags = osm?.Way.Rail;
        var osmLimit = tags is null ? null : MphOf(tags.MaxSpeed) ?? Lowest(MphOf(tags.Forward), MphOf(tags.Backward));
        if (_v5)
        {
            RunPagesV5(run, a, b, details, tags, osmLimit, () => OsmRows(), at, middle, width);
            return;
        }

        Heading("Details");
        Rows("##track", details, width);
        TrackTypeRows(run, width);
        SpeedLimitRows(run, osmLimit, width);
        TrackNameRows(run, tags?.Name, width);
        TrackNumberRows(run, tags?.TrackRef, width);
        RuleSetRows(run, RuleSets.ForOperator(tags?.Operator), width);
        RideRows(run, width);
        LookRows(run, width);
        BufferStopRows(a, b);
        OsmRows();
        RunSpeedRows(run, width);
        ShapeRows(run, width);
        Location(at, _world.Track.ProfileOf(middle).HeightAt(0.5), width);

        void OsmRows()
        {
            if (osm is not { } found)
                return;
            Heading("OpenStreetMap");
            var rows = new List<(string, string)>();
            if (tags?.Name is { } name)
                rows.Add(("Name", name));
            if (tags?.TrackRef is { } number)
                rows.Add(("Track", number));
            if (tags?.Operator is { } runBy)
                rows.Add(("Operator", runBy));
            if (tags?.MaxSpeed is { } speed)
                rows.Add(("Speed limit", SpeedText(speed)));
            // (Forward is the way the way's points run: towards this run's far end where that's the way it goes too.)
            var (wx, wz) = found.Along;
            var k = ordered.IndexOf(middle);
            var towardsB = k + 1 < ordered.Count ? middle.To == ordered[k + 1].From || middle.To == ordered[k + 1].To : middle.To == b;
            var (rx, rz) = middle.Part.DirectionAt(0.5);
            (rx, rz) = towardsB ? (rx, rz) : (-rx, -rz);
            var (towardB, towardA) = wx * rx + wz * rz >= 0.0 ? (tags?.Forward, tags?.Backward) : (tags?.Backward, tags?.Forward);
            if (towardB is { } toB)
                rows.Add(($"To {EndName(b)}", SpeedText(toB)));
            if (towardA is { } toA)
                rows.Add(($"To {EndName(a)}", SpeedText(toA)));
            if (rows.Count > 0)
                Rows("##osmrail", [.. rows], width);
        }
    }

    /// A buffer stop (TrackNode.BufferStop) put at or taken off each of a run's ends that's a free end, one track's end: named by its
    /// end where both are.
    private void BufferStopRows(TrackNode a, TrackNode b)
    {
        var ends = (a == b ? [a] : (TrackNode[])[a, b]).Where(TrackNetwork.TakesBufferStop).ToList();
        foreach (var end in ends)
        {
            ImGui.Dummy(new float2(0f, S(2f)));
            var stop = end.BufferStop;
            if (ImGui.Checkbox($"{(ends.Count > 1 ? $"Buffer stop at {EndName(end)}" : "Buffer stop")}##bufferstop{end.Id}", ref stop))
            {
                BeginChange();
                _world.Track.SetBufferStop(end, stop);
                EndChange();
            }
        }
    }

    /// How far from a run's middle the OpenStreetMap railway it's on is looked for (metres).
    private const double OsmRailReach = 20.0;

    /// The speed limit box a run's being typed in (its first segment's id), what it was filled from, and its text.
    private (int Id, string From, ImInputString Buffer)? _speedBox;

    /// A run's speed limit as a box, in the Units setting's mph or km/h (kept in mph; blank for none): what's typed set on all of it as
    /// one change, once it's entered or clicked away from (what can't be read as a speed said so, and the limit left as it was); and,
    /// where OpenStreetMap has one for it, a button setting that.
    private void SpeedLimitRows(List<TrackSegment> run, double? osm, float width)
    {
        var c = CultureInfo.InvariantCulture;
        var (perMph, unit) = Units.Imperial ? (1.0, "mph") : (Units.MetresPerMile / 1000.0, "km/h");
        var limit = run[0].SpeedLimit;
        var written = run.All(s => s.SpeedLimit == limit) && limit is { } l ? (l * perMph).ToString("0.##", c) : "";
        if (_speedBox is not { } box || box.Id != run[0].Id || (box.From != written && box.Buffer.ToString() == box.From))
            _speedBox = box = (run[0].Id, written, new ImInputString(16, System.Text.Encoding.UTF8.GetBytes(written)));
        Heading("Speed limit");
        ImGui.SetNextItemWidth(width - S(48f));
        ImGui.InputText("##speedlimit", box.Buffer, ImGuiInputTextFlags.AutoSelectAll | ImGuiInputTextFlags.CharsDecimal, null, IntPtr.Zero);
        var entered = ImGui.IsItemDeactivatedAfterEdit();
        ImGui.SameLine();
        ImGui.TextColored(TextDim.Float4, unit);
        if (entered)
        {
            var text = box.Buffer.ToString().Trim();
            var wanted = limit;
            if (text.Length == 0)
                wanted = null;
            else if (double.TryParse(text, NumberStyles.Float, c, out var v) && v > 0.0 && v / perMph < 1000.0)
                wanted = Math.Round(v / perMph, 2);
            else
                Say($"Speed limit not set: \"{text}\" isn't a speed in {unit}", RailWerkz.Core.Logging.Log.Level.Warn);
            SetSpeedLimit(run, wanted);
            var now = wanted is { } w ? (w * perMph).ToString("0.##", c) : "";
            _speedBox = (run[0].Id, now, new ImInputString(16, System.Text.Encoding.UTF8.GetBytes(now)));
        }

        if (osm is { } speed && Press(string.Create(c, $"Use OpenStreetMap's ({speed * perMph:0.##} {unit})##osmspeed"), new float2(width, 0f)))
            SetSpeedLimit(run, speed);
    }

    /// A run's name as a box: what's typed set on all of it as one change (blank, none), once it's entered or clicked away from; and,
    /// where OpenStreetMap names it, a button setting that.
    private void TrackNameRows(List<TrackSegment> run, string? osm, float width)
    {
        var name = run[0].Name;
        Heading("Track name");
        if (TextBox($"trackname{run[0].Id}", run.All(s => s.Name == name) ? name ?? "" : "", width) is { } typed)
            SetTrackName(run, typed.Length == 0 ? null : typed);
        if (osm is { } named && Press($"Use OpenStreetMap's ({named})##osmname", new float2(width, 0f)))
            SetTrackName(run, named);
    }

    /// A run's track number as a box (1, 2: what PTC lists it as with its type, MAIN 2), set on all of it as one change (blank, none)
    /// once it's entered or clicked away from; and, where OpenStreetMap numbers its track, a button setting that.
    private void TrackNumberRows(List<TrackSegment> run, string? osm, float width)
    {
        var number = run[0].Number;
        Heading("Track number");
        if (TextBox($"tracknumber{run[0].Id}", run.All(s => s.Number == number) ? number ?? "" : "", width) is { } typed)
            SetTrackNumber(run, typed.Length == 0 ? null : typed);
        if (osm is { } numbered && numbered != number && Press($"Use OpenStreetMap's ({numbered})##osmnumber", new float2(width, 0f)))
            SetTrackNumber(run, numbered);
    }

    /// A run's track number set (or taken off) on all of it, as one change.
    private void SetTrackNumber(List<TrackSegment> run, string? number)
    {
        if (run.All(s => s.Number == number))
            return;
        BeginChange();
        foreach (var segment in run)
            _world.Track.SetNumber(segment, number);
        EndChange();
    }

    /// The signal rules a run's under, as a list to choose from (what's chosen set on all of it as one change); what they are (the
    /// railroad's, its rule numbers and book, speed or route signalling); where OpenStreetMap's operator signals by others, a button
    /// setting those; and a button setting them on all the track it's joined to, out to track already under other rules (the
    /// subdivision: as far as it's read in).
    private void RuleSetRows(List<TrackSegment> run, RuleSet? osm, float width)
    {
        var id = run[0].RuleSet;
        var mixed = !run.All(s => s.RuleSet == id);
        var rules = RuleSets.Of(id) ?? RuleSets.Default;
        Heading("Signal rules");
        if (_form)
            FormLabel("Rules");
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("##rulesets", mixed ? "" : id is null ? $"{rules.Name} (default)" : rules.Name))
        {
            foreach (var set in RuleSets.List)
            {
                var chosen = !mixed && set.Id == id;
                if (ImGui.Selectable($"{set.Name}##rules{set.Id}", chosen) && !chosen)
                    SetRuleSet(run, set.Id);
                if (chosen)
                    ImGui.SetItemDefaultFocus();
            }

            ImGui.EndCombo();
        }

        if (!mixed)
            Rows("##rules", [("Railroad", rules.Railroad), (_form ? "Rule numbers" : "Rules", rules.Rules), ("Signalling", rules.Route ? "Route" : "Speed"), ("Book", rules.Book)], width);
        if (osm is { } byOperator && byOperator.Id != id && Press($"Use OpenStreetMap's ({byOperator.Name})##osmrules", new float2(width, 0f)))
            SetRuleSet(run, byOperator.Id);
        if (!mixed && Press("Apply to the whole subdivision##subdivision", new float2(width, 0f)))
            SetRuleSet(Subdivision(run), rules.Id);
    }

    /// The track joined to a run's, out through every node (junctions too) to track under other rules set than its (as far as it's read in).
    private static List<TrackSegment> Subdivision(List<TrackSegment> run)
    {
        var id = run[0].RuleSet;
        var found = new List<TrackSegment>(run);
        var seen = new HashSet<TrackSegment>(run);
        for (var k = 0; k < found.Count; k++)
            foreach (var node in (ReadOnlySpan<TrackNode>)[found[k].From, found[k].To])
                foreach (var next in node.Segments)
                    if ((next.RuleSet is null || next.RuleSet == id) && seen.Add(next))
                        found.Add(next);
        return found;
    }

    /// A run's track type: chosen, set on all of it as one change (Yard track's on no circuit: dark).
    private void TrackTypeRows(List<TrackSegment> run, float width)
    {
        Heading("Track type");
        var now = run.All(s => s.TrackType == run[0].TrackType) ? run[0].TrackType : "Mixed";
        ImGui.SetNextItemWidth(width);
        if (!ImGui.BeginCombo("##runtracktype", now))
            return;
        foreach (var type in TrackTypes)
            if (ImGui.Selectable(type, type == now) && type != now)
            {
                BeginChange();
                foreach (var segment in run)
                    _world.Track.SetTrackType(segment, type);
                EndChange();
            }

        ImGui.EndCombo();
    }

    /// Signal rules set on all of some track, as one change.
    private void SetRuleSet(List<TrackSegment> run, string ruleSet)
    {
        if (run.All(s => s.RuleSet == ruleSet))
            return;
        BeginChange();
        foreach (var segment in run)
            _world.Track.SetRuleSet(segment, ruleSet);
        EndChange();
    }

    /// A run's name set (or taken off) on all of it, as one change.
    private void SetTrackName(List<TrackSegment> run, string? name)
    {
        if (run.All(s => s.Name == name))
            return;
        BeginChange();
        foreach (var segment in run)
            _world.Track.SetName(segment, name);
        EndChange();
    }

    /// The text boxes being typed in (by their ids): what each was filled from, and its text.
    private readonly Dictionary<string, (string From, ImInputString Buffer)> _textBoxes = [];

    /// A box of text filled from what's given (refilled when that changes, unless it's being typed in): what's typed (trimmed), once
    /// it's entered or clicked away from after an edit; else null.
    private string? TextBox(string id, string current, float width, int most = 64)
    {
        if (!_textBoxes.TryGetValue(id, out var box) || (box.From != current && box.Buffer.ToString() == box.From))
            _textBoxes[id] = box = (current, new ImInputString(most, System.Text.Encoding.UTF8.GetBytes(current)));
        ImGui.SetNextItemWidth(width);
        ImGui.InputText($"##{id}", box.Buffer, ImGuiInputTextFlags.AutoSelectAll, null, IntPtr.Zero);
        if (!ImGui.IsItemDeactivatedAfterEdit())
            return null;
        var typed = box.Buffer.ToString().Trim();
        _textBoxes[id] = (typed, new ImInputString(most, System.Text.Encoding.UTF8.GetBytes(typed)));
        return typed;
    }

    /// A run's speed limit set (or taken off) on all of it, as one change.
    private void SetSpeedLimit(List<TrackSegment> run, double? limit)
    {
        if (run.All(s => s.SpeedLimit == limit))
            return;
        BeginChange();
        foreach (var segment in run)
            _world.Track.SetSpeedLimit(segment, limit);
        EndChange();
    }

    /// A speed as OpenStreetMap tags it, in mph: "40 mph" as it is, a bare number (km/h) turned to mph; null for anything else.
    private static double? MphOf(string? tagged)
    {
        if (tagged is null)
            return null;
        var text = tagged.Trim();
        var mph = text.EndsWith("mph", StringComparison.OrdinalIgnoreCase);
        if (mph)
            text = text[..^3].Trim();
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v <= 0.0)
            return null;
        return mph ? v : Math.Round(v / 1.609344);
    }

    private static double? Lowest(double? a, double? b) => a is { } x && b is { } y ? Math.Min(x, y) : a ?? b;

    /// A speed as OpenStreetMap tags it, to show: a bare number's km/h said so.
    private static string SpeedText(string tagged) =>
        double.TryParse(tagged, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? $"{tagged} km/h" : tagged;

    /// A junction: its routes (or a diamond's angle and what it crosses), then its settings, then where it is.
    private void InspectJunction(TrackJunction junction, float width)
    {
        Title(NameOf(junction), SummaryOf(junction));
        Heading("Details");
        if (junction.Kind == JunctionKind.Diamond)
        {
            var crosses = junction.Crossing.Where(_world.Track.Segments.ContainsKey).Select(id => _world.Track.Segments[id].TrackType);
            Rows("##junction", [("Angle", string.Create(CultureInfo.InvariantCulture, $"{junction.Angle:0.#}°")), ("Crosses", string.Join(" and ", crosses))], width);
        }
        else
        {
            // (Each route: how long, and its tightest curve.)
            var names = RouteNames(junction.Kind);
            var routes = _world.Track.RoutesOf(junction);
            Rows("##junction", [.. routes.Take(names.Length).Select((route, k) =>
            {
                var curves = route.Where(r => r.Curve).ToList();
                return (names[k], Units.Length(route.Sum(r => r.Length)) + (curves.Count > 0 ? $", {CurveLabel(curves.Min(r => r.Radius))}" : ", straight"));
            })], width);
            // (The diverging route's speed by its frog number, as the interlocking and PTC take it.)
            if (FoulingPoint(junction) is { } fouling)
                Rows("##junctionfouling", [("Fouling point", $"{RailWerkz.Core.Settings.Units.Length(fouling)} from the points")], width);
            if (junction.Number > 0)
                Rows("##junctionspeed", [("Diverging", RailWerkz.Core.Settings.Units.Speed(Sim.Interlocking.TurnoutSpeed(junction.Number) / RailWerkz.Core.Settings.Units.MphPerMetrePerSecond))], width);
            DrawJunctionControls(junction, width);
        }

        // (Signals round it and every junction beside it, of the head type the Signalling tool has chosen: on EDITOR_V5's Signalling page.)
        if (!_v5)
            Heading("Signalling");
        if (!_v5 && Press("Make control point##controlpoint", new float2(width, 0f)))
        {
            BeginChange();
            _world.Track.MakeControlPoint(junction, _signalType, _world.Terrain is { } terrain ? HeightAt(terrain.Source) : null);
            EndChange();
        }

        // (Its control point's name, as the dispatch board shows it.)
        if (junction.Kind != JunctionKind.Diamond)
        {
            Heading("Control point name");
            if (TextBox($"junctionname{junction.Id}", junction.Name ?? "", width, 32) is { } typed && typed != (junction.Name ?? ""))
                ChangeJunction(junction, junction with { Name = typed.Length > 0 ? typed : null });
        }

        var points = junction.Points.Length > 0 && _world.Track.Nodes.TryGetValue(junction.Points[0], out var p) ? p : null;
        Location(points is not null ? (points.X, points.Z) : junction.At, points?.Y, width);
    }

    /// What each route a junction can be set to is called.
    private static string[] RouteNames(JunctionKind kind) => kind switch
    {
        JunctionKind.Wye => ["Left", "Right"],
        _ => ["Normal", "Reverse"],
    };

    // --- The Outliner. ---

    /// What the Outliner lists, kept up with the world.
    private void UpdateOutline()
    {
        // (Made again when what it lists changes: not when grading only moves heights, unless that moves bridges; a little a frame, the
        // lines as they were shown till it's done.)
        var version = HashCode.Combine(_world.Track.Version, _world.Track.ObjectsVersion, _world.Track.BridgesVersion, _world.Roads.Version, _world.Terrain?.Source.TilesVersion ?? -1);
        if (version != _outlineVersion && version != _outliningVersion)
            (_outlining, _outliningVersion) = (BuildOutline(version).GetEnumerator(), version);
        if (_outlining is { } building)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (watch.Elapsed.TotalMilliseconds < OutlineBudget)
                if (!building.MoveNext())
                {
                    (_outlining, _outliningVersion) = (null, -1);
                    break;
                }
        }
    }

    /// The Outliner: each region with what's streamed in of it, its track and its junctions; the selected one lit; a click on one
    /// selects it and takes the view to it.
    private void DrawOutliner()
    {
        UpdateOutline();
        // (Which kind is listed, and what its names have in them: both narrow the tree, a search opening every group with a match.)
        ImGui.SetNextItemWidth(S(130f));
        if (ImGui.BeginCombo("##outlinekind", _outlineKind < 0 ? "Everything" : OutlineGroups[_outlineKind]))
        {
            if (ImGui.Selectable("Everything", _outlineKind < 0))
                _outlineKind = -1;
            for (var g = 0; g < OutlineGroups.Length; g++)
                if (ImGui.Selectable(OutlineGroups[g], _outlineKind == g))
                    _outlineKind = g;
            ImGui.EndCombo();
        }

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(TextDim.Float4, "Find");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(MathF.Max(S(60f), ImGui.GetContentRegionAvail().X));
        ImGui.InputText("##outlinesearch", _outlineSearch, ImGuiInputTextFlags.None, null, IntPtr.Zero);
        var search = _outlineSearch.ToString().Trim();
        ImGui.Separator();
        if (!ImGui.BeginChild("##outlinetree", new float2(0f, 0f)))
        {
            ImGui.EndChild();
            return;
        }

        foreach (var (region, groups) in _outline)
        {
            var any = false;
            for (var g = 0; g < OutlineGroups.Length && !any; g++)
                any = (_outlineKind < 0 || _outlineKind == g) && groups[g].Exists(i => Matches(i, search));
            if (!any)
                continue;
            if (search.Length > 0)
                ImGui.SetNextItemOpen(true);
            if (!ImGui.TreeNodeEx($"{region}###region{region}", ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.SpanAvailWidth))
                continue;
            for (var g = 0; g < OutlineGroups.Length; g++)
                if ((_outlineKind < 0 || _outlineKind == g) && groups[g].Count > 0)
                    Group(OutlineGroups[g], $"###group{g}{region}", groups[g], search, _outlineKind == g);
            ImGui.TreePop();
        }

        ImGui.EndChild();
    }

    /// The Hierarchy's kind listed (-1 for every kind) and what's searched for.
    private int _outlineKind = -1;
    private readonly ImInputString _outlineSearch = new(64, ""u8);

    private static bool Matches(OutlineItem item, string search) => search.Length == 0 || item.Label.Contains(search, StringComparison.OrdinalIgnoreCase);

    /// A group of the Hierarchy: its name and how many (those matching the search, if there's one), opened by a search or when it's the
    /// one kind listed; each line selects on a click, and a double click takes the view to it.
    private void Group(string name, string id, List<OutlineItem> items, string search, bool only)
    {
        var count = search.Length == 0 ? items.Count : items.Count(i => Matches(i, search));
        if (count == 0)
            return;
        if (search.Length > 0 || only)
            ImGui.SetNextItemOpen(true, search.Length > 0 ? ImGuiCond.Always : ImGuiCond.Appearing);
        var label = $"{name} ({count}){id}";
        if (!ImGui.TreeNodeEx(label, ImGuiTreeNodeFlags.SpanAvailWidth))
            return;
        for (var k = 0; k < items.Count; k++)
        {
            var item = items[k];
            if (!Matches(item, search))
                continue;
            var selected = OutlineSelected(item);
            var flags = ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAvailWidth |
                        (selected ? ImGuiTreeNodeFlags.Selected : ImGuiTreeNodeFlags.None);
            ImGui.TreeNodeEx($"{item.Label}###{label}{k}", flags);
            if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                GoTo(item.At);
            else if (ImGui.IsItemClicked())
                Choose(item, false);
            // (Its right-click menu: select it and go there, as a click does.)
            if (ImGui.BeginPopupContextItem())
            {
                ImGui.TextColored(TextDim.Float4, item.Label);
                ImGui.Separator();
                if (ImGui.MenuItem("Select and go to"))
                    Choose(item);
                ImGui.EndPopup();
            }
        }

        ImGui.TreePop();
    }

    /// Whether an Outliner line's what's selected.
    private bool OutlineSelected(OutlineItem item) => item switch
    {
        { Signal: { } s } => ReferenceEquals(s, _selectedSignal) && SignalKept(),
        { Object: { } o } => ReferenceEquals(o, _selectedObject) && ObjectKept(),
        { Road: { } r } => _selectedRoad is { } road && r.Contains(road),
        { Area: { } a } => ReferenceEquals(a, _selectedArea),
        { Bridge: { } b } => _bridgePicked is { } picked && picked.Run == b.Along.Run[0].Segment && picked.At >= b.From && picked.At <= b.To,
        { Junction: { } j } => ReferenceEquals(j, _selectedJunction) && JunctionKept(),
        { Circuit: { } c } => SelectedCircuit is { } chosen && chosen == _world.Track.CircuitOf(c),
        _ => _selectedRun?.Contains(item.Run![0]) ?? false,
    };

    /// An Outliner line chosen: what it's for selected, and (unless not asked) the view taken to it.
    private void Choose(OutlineItem item, bool go = true)
    {
        ClearSelection();
        if (item.Junction is { } junction)
            _selectedJunction = junction;
        else if (item.Signal is { } signal)
            _selectedSignal = signal;
        else if (item.Object is { } routeObject)
            _selectedObject = routeObject;
        else if (item.Road is { } road && _world.Roads.Segments.ContainsKey(road[0].Id))
            _selectedRoad = road[0];
        else if (item.Area is { } area && _world.Roads.Areas.ContainsKey(area.Id))
            _selectedArea = area;
        else if (item.Bridge is { } bridge)
        {
            SetTool(Tool.Structures);
            _structuresPage = StructuresPage.Bridges;
            (_bridgePicked, _bridgeDragAt) = ((bridge.Along.Run[0].Segment, (bridge.From + bridge.To) * 0.5, BridgePart.First), null);
        }
        else if (item.Circuit is { } circuit)
            _selectedCircuit = circuit;
        else if (item.Run is { } run && _world.Track.Segments.ContainsKey(run[0].Id))
            _selectedRun = RunOf(run[0]).Segments;

        if (go)
            GoTo(item.At);
        _focusInspector = true;
        _editSelectedNext = true;
    }

    /// The view taken to a place in the route.
    private void GoTo((double X, double Z) at)
    {
        var (lat, lon) = Tiles.Inverse(at.X, -at.Z);
        if (!_world3D || _world.Terrain is not { } terrain)
        {
            (_x, _y) = (MapX(lon), MapY(lat));
            return;
        }

        var (x, y, z) = Ground(terrain.Source, at);
        var f = _camera.Forward;
        (_camera.X, _camera.Y, _camera.Z) = (x - f.X * FlyBack, y - f.Y * FlyBack, z - f.Z * FlyBack);
        _fly.Stop();
    }

    /// The Outliner's lines made again from what's streamed in, under the region each is in: every run (but those a junction laid) by
    /// kind of track and length, every junction by name, every track circuit by length, every signal; every bridge the track's carried
    /// on (with its ground in) by length; every object by kind; every road (node to node, through the nodes it runs straight through) by
    /// length, named as the OpenStreetMap road it's laid on. Made from what's there when it starts, a slice at a time (each step a
    /// slice); shown once it's all made (made again from the start if what it lists changes first).
    private IEnumerable<bool> BuildOutline(int version)
    {
        var outline = new SortedDictionary<string, List<OutlineItem>[]>(StringComparer.OrdinalIgnoreCase);
        List<OutlineItem> In((double X, double Z) at, int group)
        {
            var region = Place(at).Region;
            if (!outline.TryGetValue(region, out var lists))
                outline[region] = lists = [.. OutlineGroups.Select(_ => new List<OutlineItem>())];
            return lists[group];
        }

        var step = 0;
        var segments = _world.Track.Segments.Values.ToList();
        var seen = new HashSet<TrackSegment>();
        foreach (var segment in segments)
        {
            if (++step % OutlineSlice == 0)
                yield return true;
            if (seen.Contains(segment))
                continue;
            var run = RunOf(segment).Segments;
            seen.UnionWith(run);
            if (run.TrueForAll(_world.Track.IsLeg))
                continue;
            var at = run[run.Count / 2].Part.At(0.5);
            In(at, 0).Add(new OutlineItem(RunLabel(run), run, null, null, at));
        }

        var inCircuit = new HashSet<TrackSegment>();
        foreach (var segment in segments)
        {
            if (++step % OutlineSlice == 0)
                yield return true;
            if (inCircuit.Contains(segment))
                continue;
            var circuit = _world.Track.CircuitOf(segment);
            inCircuit.UnionWith(circuit.Segments);
            // (Dark track, a yard's, is on no circuit.)
            if (circuit.Dark)
                continue;
            var at = segment.Part.At(0.5);
            var joints = circuit.Joints.Count == 1 ? "1 joint" : $"{circuit.Joints.Count} joints";
            In(at, 2).Add(new OutlineItem($"{Distance(circuit.Length)} · {joints}", null, null, segment, at));
        }

        foreach (var junction in _world.Track.Junctions.Values.ToList())
        {
            if (++step % OutlineSlice == 0)
                yield return true;
            var at = junction.Points.Length > 0 && _world.Track.Nodes.TryGetValue(junction.Points[0], out var points) ? (points.X, points.Z) : junction.At;
            In(at, 1).Add(new OutlineItem($"{NameOf(junction)} · {SummaryOf(junction)}", null, junction, null, at));
        }

        foreach (var signal in _world.Track.Signals.Values.ToList())
            if (_world.Track.Nodes.TryGetValue(signal.Joint, out var joint))
                In((joint.X, joint.Z), 3).Add(new OutlineItem($"Signal {signal.Id} · {signal.Kind}", null, null, null, (joint.X, joint.Z)) { Signal = signal });

        if (_world.Terrain is { } terrain)
        {
            var groundAt = terrain.Source.LoadedGroundAtRoute();
            var bridges = new List<TrackBridge>();
            foreach (var segment in segments)
            {
                if (++step % OutlineSlice == 0)
                    yield return true;
                TrackNetwork.AddBridges(bridges, _world.Track.BridgesOn(segment, groundAt));
            }

            foreach (var group in TrackNetwork.Groups(bridges, _world.Track))
            {
                var at = group.Along.Point(_world.Track, (group.From + group.To) * 0.5).At;
                var tracks = group.Members.Count == 1 ? "1 track" : $"{group.Members.Count} tracks";
                var spans = group.Piers.Length + 1;
                var kind = group.Type switch { BridgeType.ThroughTruss => "Truss", BridgeType.PlateGirder => "Plate girder", _ => "Girder" };
                In(at, 4).Add(new OutlineItem($"{kind} · {Distance(group.To - group.From)} · {tracks} · {spans} {(spans == 1 ? "span" : "spans")}", null, null, null, at)
                    { Bridge = group });
            }
        }

        foreach (var routeObject in _world.Track.Objects.Values.ToList())
        {
            if (++step % OutlineSlice == 0)
                yield return true;
            if (GroupOf(routeObject) is var group and >= 0)
            {
                var label = routeObject.Kind == ObjectKind.Crossing ? $"Crossing {routeObject.Id} · {RoadSection.Of(routeObject.Preset).Name}" : ObjectName(routeObject);
                In((routeObject.X, routeObject.Z), group).Add(new OutlineItem(label, null, null, null, (routeObject.X, routeObject.Z)) { Object = routeObject });
            }
        }

        var onRoad = new HashSet<RoadSegment>();
        foreach (var segment in _world.Roads.Segments.Values.ToList())
        {
            if (++step % OutlineSlice == 0)
                yield return true;
            if (onRoad.Contains(segment))
                continue;
            var road = RoadThrough(segment);
            onRoad.UnionWith(road);
            var length = road.Sum(r => r.Part.Length);
            var at = road[road.Count / 2].Part.At(0.5);
            var section = segment.Section;
            var label = $"{section.Name} · {Units.Length(length)}";
            if (OsmRoadNear(at, section.Outer + RoadGuideReach)?.Road?.Name is { } name)
                label = $"{name} · {label}";
            In(at, 7).Add(new OutlineItem(label, null, null, null, at) { Road = road });
        }

        foreach (var area in _world.Roads.Areas.Values.Where(a => a.Building == 0).ToList())
        {
            var (cx, cz) = (area.Corners.Average(c => c.X), area.Corners.Average(c => c.Z));
            var size = 0.0;
            for (int i = 0, j = area.Corners.Length - 1; i < area.Corners.Length; j = i++)
                size += area.Corners[j].X * area.Corners[i].Z - area.Corners[i].X * area.Corners[j].Z;
            In((cx, cz), 13).Add(new OutlineItem($"{area.Surface} · {Units.Area(Math.Abs(size) * 0.5)}", null, null, null, (cx, cz)) { Area = area });
        }

        foreach (var groups in outline.Values)
        {
            groups[0].Sort((p, q) => string.CompareOrdinal(p.Run![0].TrackType, q.Run![0].TrackType) is var byType and not 0
                ? byType
                : q.Run.Sum(s => s.Part.Length).CompareTo(p.Run.Sum(s => s.Part.Length)));
            groups[1].Sort((p, q) => p.Junction!.Id.CompareTo(q.Junction!.Id));
            groups[2].Sort((p, q) => _world.Track.CircuitOf(q.Circuit!).Length.CompareTo(_world.Track.CircuitOf(p.Circuit!).Length));
            groups[3].Sort((p, q) => p.Signal!.Id.CompareTo(q.Signal!.Id));
            groups[4].Sort((p, q) => (q.Bridge!.To - q.Bridge.From).CompareTo(p.Bridge!.To - p.Bridge.From));
            groups[7].Sort((p, q) => q.Road!.Sum(r => r.Part.Length).CompareTo(p.Road!.Sum(r => r.Part.Length)));
            groups[13].Sort((p, q) => p.Area!.Id.CompareTo(q.Area!.Id));
            foreach (var g in (ReadOnlySpan<int>)[5, 6, 8, 9, 10])
                groups[g].Sort((p, q) => string.Compare(p.Label, q.Label, StringComparison.OrdinalIgnoreCase) is var byName and not 0
                    ? byName
                    : p.Object!.Id.CompareTo(q.Object!.Id));
        }

        (_outline, _outlineVersion) = (outline, version);
    }

    /// The road a piece is part of: it, and on through the nodes where just one other piece carries on, both ways (to a junction, an
    /// end, or a crossing's road's end).
    private static List<RoadSegment> RoadThrough(RoadSegment segment)
    {
        var road = new List<RoadSegment> { segment };
        var seen = new HashSet<RoadSegment> { segment };
        foreach (var start in (ReadOnlySpan<RoadNode>)[segment.From, segment.To])
        {
            var (node, current) = (start, segment);
            while (node.Segments.Count == 2 && (node.Segments[0] == current ? node.Segments[1] : node.Segments[0]) is var next && seen.Add(next))
            {
                road.Add(next);
                (node, current) = (next.From == node ? next.To : next.From, next);
            }
        }

        return road;
    }
}
