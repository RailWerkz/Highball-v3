using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Roads window's Roads page: laying roads (World.RoadNetwork) and editing them. Lay: Straight (a straight from each click to the
/// next), Curve (the first straight, each after it a curve on from the way the last one ends) or Join (a click on one road's free end,
/// then another's: two curves joining them in line, JunctionGeometry.Join); each click on a road's node where there's one near, or the end
/// of a grade crossing's road (a road from it runs on the way the crossing's does: Curve's first curve, Join's), else on a junction of
/// the road guides (where three or more meet, each ringed), else on a laid road's pavement (onto its middle: the piece cut in two there
/// as it's laid, a junction made; its node where one's within RoadNodeReach), else on a road guide (the OpenStreetMap road it's on
/// picking the preset, as its kind has it: RoadSection.FromOsm), else on the ground. Enter (or a click on
/// the last point again, or on a node or a crossing's end) lays it, as one change to undo; Backspace takes the last point off, Delete
/// lets it go. The preset and surface it's laid in are the window's. Edit: a click on a node selects it, with the track's gizmo (an arrow
/// along the road there and one across it: dragging one moves the node along it, its pieces laid again to it, each straight still or
/// curving on from its other end as it did, as one change to undo); else on a piece selects it, its preset and surface changed in the
/// window; Delete takes either away.
public sealed partial class EditorScreen
{
    private RoadNetwork _roadNetwork = null!;

    /// The Roads window's pages: the roads themselves, paved surfaces, or grade crossings.
    private enum RoadsPage { Roads, Surfaces, Crossings }
    private RoadsPage _roadsPage = RoadsPage.Roads;

    private enum RoadMode { Straight, Curve, Join }
    private RoadMode _roadMode;
    private bool _roadLay = true;
    private RoadType _roadType = RoadType.Local;

    /// The width a selected driveway's slider stands at (metres).
    private float _drivewayWidth;
    private string _roadSurface = "Asphalt";

    /// The road being laid: where it starts (and the node, if it's one), its parts, the way its last part ends; and the piece selected.
    private (double X, double Z)? _roadStart;
    private RoadNode? _roadFrom;
    private readonly List<TrackPart> _roadParts = [];
    private (double X, double Z)? _roadStartWay;
    private bool _roadStartOnRoad;
    private RoadSegment? _selectedRoad;
    private RoadNode? _selectedRoadNode;

    /// A place a road can be laid from or to: a road's node, or the end of a crossing's road (and the crossing); and the way a road from
    /// it would run on (a free end's, out of it; a crossing's, out along its road), if it has one.
    /// On: a place on that laid piece's middle, where it's cut in two to lay a road from or to it.
    private readonly record struct RoadEnd((double X, double Z) At, RoadNode? Node, (double X, double Z)? Way, RouteObject? Crossing = null,
        RoadSegment? On = null);
    private (double X, double Z)? _roadPointer;
    private RoadEnd? _roadPointerEnd;

    /// The selected node's arrow being dragged, the way it points, where the node started and has got to, and how far along it it was taken.
    private Axis _roadDragAxis;
    private (double X, double Z) _roadDragWay, _roadDragStart, _roadDragAt;
    private double _roadDragGrab;

    /// How near a node has to be to the pointer on screen to be taken (pixels); how near a guide (metres, at the pointer); how near a
    /// laid road's node a place on its middle has to be to be the node instead (metres).
    private const float RoadSnapPixels = 14f;
    private const double RoadGuideReach = 12.0, RoadNodeReach = 5.0;

    private bool OnRoadsPage => OnRoads && _roadsPage == RoadsPage.Roads;

    /// The roads' and crossings' versions last drawn.
    private int _roadsShown = -1;

    /// How near a crossing's road's end a road's node has to be to be on it (metres).
    private const double OnCrossingEnd = 0.05;

    /// Once a frame in 3D: the roads (streamed with the track: StreamTrack) drawn again whenever they or the crossings have changed.
    private void UpdateRoads(TerrainSource source)
    {
        PruneRoadCaches(source);
        if (_renderer is not { } renderer)
            return;
        var shown = HashCode.Combine(_roadNetwork.Version, _crossingsChanged);
        if (_roadsShown == shown)
            return;
        _roadsShown = shown;
        // (Pieces read with no heights (saved before roads were graded) graded once their ground's in.)
        var loose = _roadNetwork.TileSegments.Values.SelectMany(s => s).Where(s => s.Heights.Length < 2 && GroundIn(source, s)).ToList();
        if (loose.Count > 0)
            _roadNetwork.Regrade(loose, LoadedGroundAt(source), CrossingHeightAt(source));
        renderer.Roads.Set(_roadNetwork.TileSegments, _roadNetwork.TileAreas, CrossingEndAt(source));
    }

    /// Whether the ground under a piece of road is in (at its ends and its middle).
    private static bool GroundIn(TerrainSource source, RoadSegment segment) =>
        new[] { 0.0, 0.5, 1.0 }.All(t => FromRoute(source, segment.Part.At(t)) is var (x, z) && source.HasGround(x, z));

    /// The height a road's node is held at when roads are graded: a crossing's road's end's, or a surface's edge's, where it's on one.
    private Func<RoadNode, double?> CrossingHeightAt(TerrainSource source)
    {
        var at = CrossingEndAt(source);
        return node => at(node)?.Height ?? SurfaceEdgeHeight((node.X, node.Z));
    }

    /// The crossing's road's end a road's node is on (within OnCrossingEnd of it), if it's on one.
    private Func<RoadNode, RoadMeshes.CrossingEnd?> CrossingEndAt(TerrainSource source)
    {
        var ends = CrossingEnds(source);
        return node => ends.Where(e => Math.Abs(e.At.X - node.X) + Math.Abs(e.At.Z - node.Z) < OnCrossingEnd)
            .Select(e => (RoadMeshes.CrossingEnd?)new RoadMeshes.CrossingEnd(e.Across, e.Height)).FirstOrDefault();
    }

    /// The crossings' road ends (but an island's): each where it is, the way across it (the crossing's left), and the road's height
    /// there at its middle.
    private List<((double X, double Z) At, (double X, double Z) Across, double Height)> CrossingEnds(TerrainSource source) =>
        [.. CrossingLayouts(source).Where(l => !l.Island).SelectMany(l => new[] { l.RoadFrom, l.RoadTo }.Select(s => (l.Point(s, 0.0), l.Left, l.HeightAt(s, 0.0))))];

    /// The ground (groundAt) but at a crossing's road's end given, the road's height there: a node laid on one sits where its road does.
    private static Func<double, double, double> WithCrossingEnds(Func<double, double, double> groundAt,
        List<((double X, double Z) At, (double X, double Z) Across, double Height)> ends) => (x, z) =>
    {
        foreach (var (at, _, height) in ends)
            if (Math.Abs(at.X - x) + Math.Abs(at.Z - z) < OnCrossingEnd)
                return height;
        return groundAt(x, z);
    };

    /// The roads near a tile as the trackbed shapes the ground under them: the laid roads' pieces in it and the tiles round it, the
    /// corners of the junctions among them and of their flares into surfaces, and the crossings' roads (those whose ground's in).
    private List<Trackbed.Road> RoadsNear(TerrainSource source, Tile tile)
    {
        var roads = CrossingRoadsNear(source, tile);
        var crossingEnd = CrossingEndAt(source);
        var junctions = new HashSet<RoadNode>();
        var ends = new HashSet<RoadNode>();
        var areas = new List<RoadArea>();
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
            {
                var round = new Tile(tile.I + di, tile.J + dj);
                _roadNetwork.EnsureLoaded(round);
                if (!_roadNetwork.TileSegments.TryGetValue(round, out var segments))
                    continue;
                roads.AddRange(segments.Select(s => RoadMeshes.BedOf(s, crossingEnd)));
                junctions.UnionWith(segments.SelectMany(s => (RoadNode[])[s.From, s.To]).Where(n => n.Segments.Count >= 3));
                ends.UnionWith(segments.SelectMany(s => (RoadNode[])[s.From, s.To]).Where(n => n.Segments.Count == 1));
                if (_roadNetwork.TileAreas.TryGetValue(round, out var filed))
                    areas.AddRange(filed);
            }

        foreach (var node in junctions)
            roads.AddRange(RoadMeshes.JunctionBeds(node, crossingEnd));
        if (areas.Count > 0)
            foreach (var node in ends)
                roads.AddRange(RoadMeshes.FlareBeds(node, areas, crossingEnd));
        return roads;
    }

    /// On opening the editor: the route's roads, with which tiles have them found.
    private void OpenRoads()
    {
        _roadNetwork = new RoadNetwork(TileFiles.RouteFolder, _regions);
        _roadNetwork.Open();
    }

    /// The Roads window's Roads page: laying, the mode, then the road's preset and surface; editing, the selected piece (what it is and
    /// how long), its preset, surface and centre line.
    private void DrawRoadsPage(float width)
    {
        if (_roadLay)
        {
            Section("Mode");
            var third = new float2((width - S(16f)) / 3f, 0f);
            foreach (var (mode, name) in (ReadOnlySpan<(RoadMode, string)>)[(RoadMode.Straight, "Straight"), (RoadMode.Curve, "Curve"), (RoadMode.Join, "Join")])
            {
                if (mode != RoadMode.Straight)
                    ImGui.SameLine();
                if (Segment($"{name}##roadmode", _roadMode == mode, third, Accent) && _roadMode != mode)
                {
                    _roadMode = mode;
                    ClearRoad();
                }
            }

            Section("Road");
            (_roadType, _roadSurface) = RoadLook(_roadType, _roadSurface, width, "lay");
        }
        else if (_selectedRoad is { } road && _roadNetwork.Segments.ContainsKey(road.Id))
        {
            Section("Selected");
            ImGui.TextColored(TextDim.Float4, $"{road.Section.Name} · {Units.Length(road.Part.Length)}");
            var (type, surface) = RoadLook(road.Type, road.Surface, width, "edit");
            // (A new preset brings its own centre line; a divided road's carriageways have none.)
            var centre = type != road.Type ? RoadSection.Of(type).Centre : road.Centre;
            if (!RoadSection.Of(type).Divided)
            {
                string? name = RoadSection.CentreNames[(int)centre];
                ModelList("Centre line", "##roadcentreedit", RoadSection.CentreNames, ref name, width);
                centre = (CentreLine)Math.Max(0, Array.IndexOf(RoadSection.CentreNames, name));
            }

            // (A driveway's width set by hand: a new preset brings its own.)
            var paved = type != road.Type ? 0.0 : road.Width;
            if (type == RoadType.Driveway)
            {
                if (!ImGui.IsAnyItemActive())
                    _drivewayWidth = (float)RoadSection.Of(type, paved).Width;
                Slider("##drivewaywidth", "Width", ref _drivewayWidth, (float)RoadSection.NarrowestDriveway, (float)RoadSection.WidestDriveway, width, "", true,
                    v => Units.Length(v));
                if (ImGui.IsItemDeactivatedAfterEdit())
                    paved = _drivewayWidth;
            }

            if ((type, surface, centre, paved) != road.Look)
            {
                BeginChange();
                _roadNetwork.SetLook(road, type, surface, centre, paved);
                EndChange();
            }
        }
    }

    /// A road's preset (a list of them, by name) and surface, chosen; what's chosen now.
    private static (RoadType Type, string Surface) RoadLook(RoadType type, string surface, float width, string id)
    {
        var names = Enum.GetValues<RoadType>().Select(t => RoadSection.Of(t).Name).ToArray();
        string? picked = RoadSection.Of(type).Name;
        ModelList("Preset", $"##roadtype{id}", names, ref picked, width);
        var chosen = (RoadType)Math.Max(0, Array.IndexOf(names, picked));
        if (chosen != type)
            surface = RoadSection.Of(chosen).Surface;
        Choice("Surface", $"##roadsurface{id}", [.. Crossings.Roads.Select(r => r.Name)], ref surface, width);
        return (chosen, surface);
    }

    /// The road being laid let go.
    private void ClearRoad() =>
        (_roadStart, _roadFrom, _roadStartWay, _roadStartOnRoad, _roadPointer, _roadPointerEnd) = (null, null, null, false, null, null);

    /// Once a frame in 3D on the Roads page: laying, the pointer snapped and clicks taken; editing, a click selects a piece and Delete
    /// takes it away.
    private void RoadToolInput(bool over, TerrainSource source)
    {
        var io = ImGui.GetIO();
        var (origin, size) = (_viewport.Min, _viewport.Max - _viewport.Min);
        if (_selectedRoad is { } gone && !_roadNetwork.Segments.ContainsKey(gone.Id))
            _selectedRoad = null;
        if (_selectedRoadNode is { } lost && !_roadNetwork.Nodes.ContainsKey(lost.Id))
            (_selectedRoadNode, _roadDragAxis) = (null, Axis.None);
        if (!_roadLay)
        {
            ClearRoad();
            RoadEditInput(over, source, origin, size);
            return;
        }

        if (!io.WantTextInput)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Delete, false))
                ClearRoad();
            if (ImGui.IsKeyPressed(ImGuiKey.Backspace, false))
            {
                if (_roadParts.Count > 0)
                    _roadParts.RemoveAt(_roadParts.Count - 1);
                else
                    ClearRoad();
            }

            if ((ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false)) && _roadParts.Count > 0)
                LayRoad(source, null);
        }

        (_roadPointer, _roadPointerEnd) = (null, null);
        if (!over || _looking || _pointerGround is not { } ground)
            return;
        var end = RoadEndUnderPointer(io.MousePos, source, origin, size);
        var p = end is { } e ? e.At : ToRoute(source, ground.X, ground.Z);
        var guided = false;
        if (end is null && _renderer is { } renderer)
        {
            // (A guides' junction first; then a laid road's pavement, onto its middle there; else a guide.)
            var junction = renderer.RoadGuides.JunctionsNear(ground.X, ground.Z, RoadGuideReach)
                .OrderBy(j => (j.X - ground.X) * (j.X - ground.X) + (j.Z - ground.Z) * (j.Z - ground.Z)).Select(j => ((double X, double Z)?)(j.X, j.Z))
                .FirstOrDefault();
            if (junction is { } j)
                (p, guided) = (ToRoute(source, j.X, j.Z), true);
            end = RoadOnAt(p) ?? SurfaceEdgeAt(p);
            if (end is { } on)
                p = on.At;
            else if (junction is null && renderer.RoadGuides.Nearest(ground.X, ground.Z, RoadGuideReach) is { } snapped)
                (p, guided) = (ToRoute(source, snapped.X, snapped.Z), true);
        }

        (_roadPointer, _roadPointerEnd) = (p, end);
        if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return;

        // (Starting: from a node or a crossing's end, the way on from it kept; on a guide, the preset its road's kind has.)
        if (_roadStart is null)
        {
            if (_roadMode == RoadMode.Join && end?.Way is null)
                return;
            (_roadStart, _roadFrom, _roadStartWay, _roadStartOnRoad) = (p, end?.Node, end?.Way, end?.On is not null);
            _roadParts.Clear();
            if (end?.Crossing is { } crossing)
                TakeCrossingLook(crossing);
            else if (guided && OsmRoadNear(p, RoadGuideReach * 2.0) is { } way)
                (_roadType, _roadSurface) = (RoadSection.FromOsm(way), RoadSection.Of(RoadSection.FromOsm(way)).Surface);
            return;
        }

        var from = _roadParts.Count > 0 ? _roadParts[^1].To : _roadStart.Value;
        if (_roadMode == RoadMode.Join)
        {
            if (end is not { Way: { } into } target || target.Node is { } same && same == _roadFrom || _roadStartWay is not { } away)
                return;
            if (JunctionGeometry.Join(from, away, target.At, Reverse(into)) is { } join)
            {
                _roadParts.AddRange(join.Parts);
                if (target.Crossing is { } crossing)
                    TakeCrossingLook(crossing);
                LayRoad(source, target.Node);
            }

            return;
        }

        // (A click on the last point again lays it.)
        if (Math.Abs(p.X - from.X) + Math.Abs(p.Z - from.Z) < 0.5)
        {
            if (_roadParts.Count > 0)
                LayRoad(source, null);
            return;
        }

        _roadParts.Add(NextPart(from, p));
        // (On to a node, a crossing's end or a laid road, it's laid; to a crossing's end in its preset and surface.)
        if (end is { } reached)
        {
            if (reached.Crossing is { } crossing)
                TakeCrossingLook(crossing);
            LayRoad(source, reached.Node, reached.On is not null);
        }
    }

    /// The next part of the road being laid, from where it's got to to a place: Curve's, after its first, curving on from the way the
    /// last ends (its first from the way on out of what it started from, if that has one); else straight.
    private TrackPart NextPart((double X, double Z) from, (double X, double Z) to)
    {
        if (_roadMode == RoadMode.Curve && (_roadParts.Count > 0 ? _roadParts[^1].EndDirection() : _roadStartWay) is { } way)
            return TrackGeometry.ArcTo(from, way, to);
        return TrackPart.Straight(from, to);
    }

    /// Editing: dragging the selected node's arrow moves it along it, laid again once let go; Delete takes away what's selected; a click
    /// takes an arrow, or selects the node or piece under the pointer (or nothing).
    private void RoadEditInput(bool over, TerrainSource source, float2 origin, float2 size)
    {
        var io = ImGui.GetIO();
        if (_roadDragAxis != Axis.None && _selectedRoadNode is { } moving)
        {
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                MoveRoadNode(source, moving, _roadDragAt);
                _roadDragAxis = Axis.None;
                return;
            }

            if (Pick(io.MousePos, origin, size, source) is { } ground)
            {
                var p = ToRoute(source, ground.X, ground.Z);
                var along = (p.X - _roadDragStart.X) * _roadDragWay.X + (p.Z - _roadDragStart.Z) * _roadDragWay.Z - _roadDragGrab;
                _roadDragAt = (_roadDragStart.X + _roadDragWay.X * along, _roadDragStart.Z + _roadDragWay.Z * along);
            }

            return;
        }

        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false))
        {
            BeginChange();
            if (_selectedRoadNode is { } node)
                foreach (var segment in node.Segments.ToList())
                    _roadNetwork.RemoveSegment(segment);
            else if (_selectedRoad is { } doomed)
                _roadNetwork.RemoveSegment(doomed);
            EndChange();
            (_selectedRoad, _selectedRoadNode) = (null, null);
        }

        if (!over || _looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return;
        if (_selectedRoadNode is { Segments.Count: > 0 } selected && Gizmo(source, (selected.X, selected.Z), RoadForward(selected), origin, size) is { } gizmo)
        {
            var (forward, across) = (DistanceToLine(io.MousePos, gizmo.Middle, gizmo.Forward), DistanceToLine(io.MousePos, gizmo.Middle, gizmo.Across));
            if (Math.Min(forward, across) <= S(GizmoPickPixels) && Pick(io.MousePos, origin, size, source) is { } grabbed)
            {
                var way = RoadForward(selected);
                _roadDragAxis = forward <= across ? Axis.Forward : Axis.Across;
                _roadDragWay = _roadDragAxis == Axis.Forward ? way : (-way.Z, way.X);
                (_roadDragStart, _roadDragAt) = ((selected.X, selected.Z), (selected.X, selected.Z));
                var g = ToRoute(source, grabbed.X, grabbed.Z);
                _roadDragGrab = (g.X - selected.X) * _roadDragWay.X + (g.Z - selected.Z) * _roadDragWay.Z;
                return;
            }
        }

        (_selectedRoad, _selectedRoadNode) = (null, null);
        if (RoadEndUnderPointer(io.MousePos, source, origin, size) is { Node: { } picked })
            _selectedRoadNode = picked;
        else
            _selectedRoad = RoadUnderPointer(io.MousePos, source, origin, size);
    }

    /// The way along the road at a node: out along its first piece.
    private static (double X, double Z) RoadForward(RoadNode node) => Reverse(Away(node, node.Segments[0]));

    /// The parts a node's pieces would be laid again as, with it moved to a place: each from its other end, straight if it was, else
    /// curving from its other end the way it left it (straight where that'd swing past a right angle).
    private static List<(RoadSegment Was, RoadNode Other, TrackPart Part)> RoadReshaped(RoadNode node, (double X, double Z) to) =>
        [.. node.Segments.Select(segment =>
        {
            var other = segment.From == node ? segment.To : segment.From;
            // (A curve leaves its other end the way it did, along the piece; one that'd swing past a right angle goes straight.)
            var straight = TrackPart.Straight((other.X, other.Z), to);
            if (!segment.Part.Curve)
                return (segment, other, straight);
            var curve = TrackGeometry.ArcTo((other.X, other.Z), Reverse(Away(other, segment)), to);
            return (segment, other, curve.Curve && Math.Abs(curve.Sweep) > Math.PI * 0.5 ? straight : curve);
        })];

    /// A node moved to a place (on the ground there), its pieces laid again to it, as one change to undo.
    private void MoveRoadNode(TerrainSource source, RoadNode node, (double X, double Z) to)
    {
        if (Math.Abs(to.X - node.X) + Math.Abs(to.Z - node.Z) < 1e-3)
            return;
        BeginChange();
        RelayRoadNode(source, node, to);
        EndChange();
    }

    /// A node moved to a place (at a height given, else on the ground there) and its pieces laid again to it, as part of the change
    /// being made.
    private void RelayRoadNode(TerrainSource source, RoadNode node, (double X, double Z) to, double? height = null)
    {
        var reshaped = RoadReshaped(node, to);
        var (wx, wz) = FromRoute(source, to);
        _roadNetwork.MoveNode(node, to.X, height ?? source.GroundAt(wx, wz), to.Z);
        foreach (var (was, _, part) in reshaped)
            _roadNetwork.Reshape(was, part);
    }

    /// The preset and surface a road laid from or to a crossing's end takes: the crossing's.
    private void TakeCrossingLook(RouteObject crossing) =>
        (_roadType, _roadSurface) = (crossing.Preset, crossing.RoadSurface is "" ? Crossings.Roads[0].Name : crossing.RoadSurface);

    /// A crossing changed (laid out as it was, and as it is now), as part of the change being made: the road node at each of its road's
    /// ends moved to where that end now is, at its road's height there (its pieces laid again to it), and the road on from it (to the
    /// next junction or end) given the crossing's preset and surface.
    private void FollowCrossing(TerrainSource source, CrossingLayout was, CrossingLayout now)
    {
        if (was.Island || now.Island)
            return;
        var surface = now.Crossing.RoadSurface is "" ? Crossings.Roads[0].Name : now.Crossing.RoadSurface;
        foreach (var (before, after) in (ReadOnlySpan<(double, double)>)[(was.RoadFrom, now.RoadFrom), (was.RoadTo, now.RoadTo)])
        {
            var (from, to) = (was.Point(before, 0.0), now.Point(after, 0.0));
            if (_roadNetwork.NodeAt(from, 0.5) is not { } node)
                continue;
            var height = now.HeightAt(after, 0.0);
            if (Math.Abs(to.X - node.X) + Math.Abs(to.Z - node.Z) > 1e-3 || Math.Abs(height - node.Y) > 1e-3)
                RelayRoadNode(source, node, to, height);
            foreach (var segment in _roadNetwork.ChainFrom(node))
                _roadNetwork.SetLook(segment, now.Crossing.Preset, surface);
        }
    }

    private static (double X, double Z) Reverse((double X, double Z) d) => (-d.X, -d.Z);

    /// The way out of a node, away from one of its pieces (the way a road on from it would run).
    private static (double X, double Z) Away(RoadNode node, RoadSegment segment)
    {
        var part = segment.Part;
        var atFrom = (part.From.X - node.X) * (part.From.X - node.X) + (part.From.Z - node.Z) * (part.From.Z - node.Z) <
                     (part.To.X - node.X) * (part.To.X - node.X) + (part.To.Z - node.Z) * (part.To.Z - node.Z);
        var d = atFrom ? part.StartDirection() ?? (1.0, 0.0) : part.EndDirection() ?? (1.0, 0.0);
        return atFrom ? Reverse(d) : d;
    }

    /// The road being laid laid (to a node, if it ends on one; onto a laid road's middle, toOnRoad, a junction made there), as one change
    /// to undo; then let go. Where it starts or ends on a laid road's middle, that piece cut in two there (JunctionAt). Where it crosses
    /// track (but where a crossing already is), a crossing's put down there in its preset and surface (CrossingsOver), the road laid up
    /// to its road's ends and on from them.
    private void LayRoad(TerrainSource source, RoadNode? to, bool toOnRoad = false)
    {
        if (_roadParts.Count == 0)
            return;
        BeginChange();
        var from = _roadFrom ?? (_roadStartOnRoad && _roadStart is { } start ? JunctionAt(start) : null);
        to ??= toOnRoad ? JunctionAt(_roadParts[^1].To) : null;
        var ends = CrossingEnds(source);
        var pieces = CrossingsOver(source, [.. _roadParts], ends);
        var heightAt = WithCrossingEnds(GroundAtRoute(source), ends);
        foreach (var (parts, fromStart, toEnd) in pieces)
            _roadNetwork.LayChain(heightAt, parts, fromStart ? from : null, toEnd ? to : null, _roadType, _roadSurface);
        foreach (var node in (ReadOnlySpan<RoadNode?>)[from, to])
            if (node is { Segments.Count: >= 3 })
                SignStops(source, node);
        EndChange();
        _roadParts.Clear();
        ClearRoad();
    }

    /// The stop sign each of a junction's arms that stops is signed with (RoadMeshes.StopSigns: the local roads'), put down as part of
    /// the change being made, as the Signage window would put it down (so far past the road's edge, facing the traffic coming); but
    /// where a sign already stands near that place.
    private void SignStops(TerrainSource source, RoadNode node)
    {
        foreach (var (at, facing) in RoadMeshes.StopSigns(node, CrossingEndAt(source), _signOffset))
        {
            if (_network.Objects.Values.Any(o => o.Kind == ObjectKind.Sign && Math.Abs(o.X - at.X) + Math.Abs(o.Z - at.Z) < StopSignApart))
                continue;
            var (wx, wz) = FromRoute(source, at);
            _network.PlaceObject(new RouteObject
            {
                Kind = ObjectKind.Sign, Model = StopSign, X = at.X, Y = source.HeightAt(wx, wz), Z = at.Z, Heading = TrackNetwork.BearingOf(facing),
            });
        }
    }

    /// The sign a junction's stopping arms get (the revamped pack's US stop sign), and how near another sign has to be for one not to
    /// go down (metres).
    private const string StopSign = "Stop Sign";
    private const double StopSignApart = 3.0;

    /// The node at a place on a laid road's middle, as part of the change being made: the node there (within a metre), else the piece
    /// there cut in two at it (RoadNetwork.Split); null where there's no road.
    private RoadNode? JunctionAt((double X, double Z) p)
    {
        if (_roadNetwork.NodeAt(p, 1.0) is { } node)
            return node;
        var segment = _roadNetwork.SegmentsNear(p, 5.0).Where(s => s.Part.DistanceTo(p) < 0.5).MinBy(s => s.Part.DistanceTo(p));
        return segment is null ? null : _roadNetwork.Split(segment, segment.Part.NearestShare(p));
    }

    /// The place on a laid road's middle nearest a place on its pavement (within its half width of its middle; the nearest road's): its
    /// node there where one's within RoadNodeReach (a free end's way out of it), else the place, on the piece.
    private RoadEnd? RoadOnAt((double X, double Z) p)
    {
        RoadEnd? best = null;
        var nearest = double.MaxValue;
        foreach (var segment in _roadNetwork.SegmentsNear(p, 40.0))
        {
            var at = segment.Part.At(segment.Part.NearestShare(p));
            var distance = Math.Sqrt((at.X - p.X) * (at.X - p.X) + (at.Z - p.Z) * (at.Z - p.Z));
            if (distance > segment.Section.Outer || distance >= nearest)
                continue;
            nearest = distance;
            var node = new[] { segment.From, segment.To }.MinBy(n => (n.X - at.X) * (n.X - at.X) + (n.Z - at.Z) * (n.Z - at.Z))!;
            best = Math.Sqrt((node.X - at.X) * (node.X - at.X) + (node.Z - at.Z) * (node.Z - at.Z)) <= RoadNodeReach
                ? new RoadEnd((node.X, node.Z), node, node.Segments.Count == 1 ? Away(node, node.Segments[0]) : null)
                : new RoadEnd(at, null, null, On: segment);
        }

        return best;
    }

    /// How far apart along a road its crossings of track can be to be one crossing (tracks side by side: metres); how high over the ground
    /// track has to be where a road passes under it for no crossing to go there (on a bridge, or banked well up: metres).
    private const double CrossingTogether = 30.0, PassesUnder = 3.0;

    /// The crossings of track along a road being laid put down, as part of the change being made: where its parts cross track (but under a
    /// crossing already there, or where the track's more than PassesUnder over the ground: the road goes under it), those within
    /// CrossingTogether of each other one crossing at their middle, its road running the road's way
    /// there, as short past the tracks as a crossing goes. The road's parts as they're laid round them: up to each crossing's road's near
    /// end, and on from its far end (none shorter than a metre), each with whether it starts where the road does and ends where it does;
    /// each crossing's road's ends added to ends.
    private List<(List<TrackPart> Parts, bool FromStart, bool ToEnd)> CrossingsOver(TerrainSource source, List<TrackPart> parts,
        List<((double X, double Z) At, (double X, double Z) Across, double Height)> ends)
    {
        var lengths = parts.Select(p => p.Length).ToArray();
        var total = lengths.Sum();
        (int Part, double T) Locate(double s)
        {
            for (var k = 0; k < parts.Count; k++)
            {
                if (s <= lengths[k] || k == parts.Count - 1)
                    return (k, Math.Clamp(s / Math.Max(lengths[k], 1e-9), 0.0, 1.0));
                s -= lengths[k];
            }

            return (0, 0.0);
        }

        (double X, double Z) At(double s) => Locate(s) is var (k, t) ? parts[k].At(t) : default;

        // (Where it crosses track, but under a crossing already there.)
        var segments = new HashSet<TrackSegment>();
        for (var s = 0.0; s <= total + 50.0; s += 50.0)
            segments.UnionWith(_network.SegmentsNear(At(Math.Min(s, total)), 60.0));
        var existing = CrossingLayouts(source).Where(l => !l.Island).ToList();
        bool Covered((double X, double Z) p) => existing.Any(l =>
        {
            var along = (p.X - l.At.X) * l.Way.X + (p.Z - l.At.Z) * l.Way.Z;
            var across = Math.Abs((p.X - l.At.X) * l.Left.X + (p.Z - l.At.Z) * l.Left.Z);
            return along >= l.RoadFrom - 1.0 && along <= l.RoadTo + 1.0 && across <= l.HalfWidth + 2.0;
        });
        bool Overhead((double X, double Z) p) =>
            segments.MinBy(s => s.Part.DistanceTo(p)) is { } track && GroundAtRoute(source) is var groundAt &&
            _network.ProfileOf(track).HeightAt(track.Part.NearestShare(p)) - groundAt(p.X, p.Z) > PassesUnder;
        var crossed = TrackCrossings(u => At(u * total), total, segments).Select(u => u * total).Where(s => !Covered(At(s)) && !Overhead(At(s))).Order().ToList();
        if (crossed.Count == 0)
            return [(parts, true, true)];

        // (Each crossing put down, and where along the road its road's ends are.)
        var cuts = new List<(double From, (double X, double Z) Near, double To, (double X, double Z) Far)>();
        var preset = RoadSection.CrossableFor(_roadType);
        for (var k = 0; k < crossed.Count;)
        {
            var first = k;
            while (k + 1 < crossed.Count && crossed[k + 1] - crossed[k] < CrossingTogether)
                k++;
            var s = (crossed[first] + crossed[k]) * 0.5;
            k++;
            var (part, t) = Locate(s);
            // (Never an island: the road it's laid for runs on from its ends.)
            var crossing = _network.PlaceObject(NewCrossing(source, At(s), TrackNetwork.BearingOf(parts[part].DirectionAt(t)), preset, _roadSurface,
                Crossings.MinApproach) with { Island = false });
            if (LayCrossing(crossing, source).Layout is not { } layout || layout.Island)
                continue;
            foreach (var end in (ReadOnlySpan<double>)[layout.RoadFrom, layout.RoadTo])
                ends.Add((layout.Point(end, 0.0), layout.Left, layout.HeightAt(end, 0.0)));
            var cut = new[] { layout.Point(layout.RoadFrom, 0.0), layout.Point(layout.RoadTo, 0.0) }
                .Select(e => (At: e, S: NearestAlong(e))).OrderBy(e => e.S).ToArray();
            cuts.Add((cut[0].S, cut[0].At, cut[1].S, cut[1].At));
        }

        double NearestAlong((double X, double Z) p)
        {
            var (best, nearest) = (0.0, double.MaxValue);
            for (var s = 0.0; s <= total; s += 0.5)
            {
                var q = At(s);
                var d = (q.X - p.X) * (q.X - p.X) + (q.Z - p.Z) * (q.Z - p.Z);
                if (d < nearest)
                    (best, nearest) = (s, d);
            }

            return best;
        }

        // (The stretches between the crossings, each ending exactly at its crossing's road's end.)
        var pieces = new List<(List<TrackPart>, bool, bool)>();
        var (from, start) = (0.0, (parts[0].From.X, parts[0].From.Z));
        foreach (var (near, nearAt, far, farAt) in cuts.OrderBy(c => c.From).Append((total, At(total), total, At(total))))
        {
            if (near - from >= 1.0)
                pieces.Add((Between(from, start, near, nearAt), from == 0.0, near >= total));
            (from, start) = (far, farAt);
        }

        return pieces;

        // (The parts from one place along the road to another, their ends put exactly where given.)
        List<TrackPart> Between(double a, (double X, double Z) begin, double b, (double X, double Z) end)
        {
            var between = new List<TrackPart>();
            var offset = 0.0;
            for (var k = 0; k < parts.Count; k++)
            {
                var (p0, p1) = (offset, offset + lengths[k]);
                offset = p1;
                if (p1 <= a + 1e-6 || p0 >= b - 1e-6)
                    continue;
                var (t0, t1) = ((Math.Max(a, p0) - p0) / lengths[k], (Math.Min(b, p1) - p0) / lengths[k]);
                var piece = parts[k];
                var from0 = between.Count == 0 ? begin : piece.At(t0);
                var to1 = p1 >= b - 1e-6 ? end : piece.At(t1);
                between.Add(piece.Curve ? TrackGeometry.ArcTo(from0, piece.DirectionAt(t0), to1) : TrackPart.Straight(from0, to1));
            }

            return between;
        }
    }

    /// The laid road a place is on (within its paved width, and so far past it), the nearest if several: its piece, and how far along
    /// it the place is.
    private (RoadSegment Segment, double T)? LaidRoadAt((double X, double Z) p, double beyond = 0.0)
    {
        (RoadSegment Segment, double T, double Distance)? best = null;
        foreach (var segment in _roadNetwork.SegmentsNear(p, 60.0 + beyond))
        {
            var distance = segment.Part.DistanceTo(p);
            if (distance <= segment.Section.Outer + beyond && (best is null || distance < best.Value.Distance))
                best = (segment, segment.Part.NearestShare(p), distance);
        }

        return best is { } found ? (found.Segment, found.T) : null;
    }

    /// The OpenStreetMap road nearest a place, within reach of it (in its tile and those round it), if there's one.
    private TileWay? OsmRoadNear((double X, double Z) p, double reach)
    {
        var tile = Tiles.Under(p);
        (double Distance, TileWay Way)? best = null;
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
            {
                var round = new Tile(tile.I + di, tile.J + dj);
                var (x0, z0) = (round.I * Tiles.Size, -round.J * Tiles.Size);
                foreach (var way in RoadWaysOf(round))
                    for (var k = 0; k + 3 < way.Points.Length; k += 2)
                    {
                        var distance = TrackPart.Straight((x0 + way.Points[k], z0 - way.Points[k + 1]), (x0 + way.Points[k + 2], z0 - way.Points[k + 3])).DistanceTo(p);
                        if (distance < reach && (best is null || distance < best.Value.Distance))
                            best = (distance, way);
                    }
            }

        return best?.Way;
    }

    /// The road node or crossing road's end nearest the pointer on screen, within RoadSnapPixels: a node (a free end's way out of it),
    /// or a crossing's end (its way out along its road).
    private RoadEnd? RoadEndUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        if (_pointerGround is not { } ground)
            return null;
        RoadEnd? best = null;
        var nearest = S(RoadSnapPixels);
        var here = ToRoute(source, ground.X, ground.Z);
        foreach (var segment in _roadNetwork.SegmentsNear(here, 200.0))
            foreach (var node in (ReadOnlySpan<RoadNode>)[segment.From, segment.To])
                if (Project(Ground(source, (node.X, node.Z)), origin, size) is { } at && Distance(at, mouse) is var d && d < nearest)
                    (best, nearest) = (new RoadEnd((node.X, node.Z), node, node.Segments.Count == 1 ? Away(node, node.Segments[0]) : null), d);
        foreach (var layout in CrossingLayouts(source))
        {
            if (layout.Island)
                continue;
            foreach (var (s, out_) in (ReadOnlySpan<(double, double)>)[(layout.RoadFrom, -1.0), (layout.RoadTo, 1.0)])
            {
                var at = layout.Point(s, 0.0);
                if (Math.Abs(at.X - here.X) + Math.Abs(at.Z - here.Z) > 400.0 || Project(Ground(source, at), origin, size) is not { } p ||
                    Distance(p, mouse) is var d && d >= nearest)
                    continue;
                (best, nearest) = (new RoadEnd(at, null, (layout.Way.X * out_, layout.Way.Z * out_), layout.Crossing), d);
            }
        }

        return best;
    }

    /// The road piece under the pointer on screen (within RoadSnapPixels of its middle line), if there's one.
    private RoadSegment? RoadUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        if (_pointerGround is not { } ground)
            return null;
        RoadSegment? best = null;
        var nearest = S(RoadSnapPixels);
        foreach (var segment in _roadNetwork.SegmentsNear(ToRoute(source, ground.X, ground.Z), 200.0))
        {
            float2? previous = null;
            for (var k = 0; k <= 16; k++)
            {
                var at = Project(Ground(source, segment.Part.At(k / 16.0)), origin, size);
                if (at is { } a && previous is { } b && DistanceToLine(mouse, b, a) is var d && d < nearest)
                    (best, nearest) = (segment, d);
                previous = at;
            }
        }

        return best;
    }

    /// The Roads page drawn: each road's middle line near the camera (the piece selected white) and its nodes' rings (filled at a free
    /// end; the node selected white, with its gizmo; dragged, its pieces as they'd be laid again); laying, the crossings' road ends' rings
    /// and the road guides' junctions' too (each a place to lay from or to), the road so far and on to the pointer, faint, and the
    /// pointer's ring.
    private void DrawRoads(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        if (!_roadLay && _selectedRoadNode is { Segments.Count: > 0 } node)
        {
            var place = _roadDragAxis != Axis.None ? _roadDragAt : (node.X, node.Z);
            if (_roadDragAxis != Axis.None)
                foreach (var (_, _, part) in RoadReshaped(node, place))
                    DrawPart(draw, source, part, origin, size, Rgba.White, S(3f));
            var forward = _roadDragAxis != Axis.None ? (_roadDragAxis == Axis.Forward ? _roadDragWay : (_roadDragWay.Z, -_roadDragWay.X)) : RoadForward(node);
            if (Gizmo(source, place, forward, origin, size) is { } gizmo)
            {
                Arrow(draw, gizmo.Middle, gizmo.Forward, ForwardColor, _roadDragAxis == Axis.Forward);
                Arrow(draw, gizmo.Middle, gizmo.Across, AcrossColor, _roadDragAxis == Axis.Across);
                RingDot(draw, gizmo.Middle, true);
            }
        }

        var centre = ToRoute(source, _camera.X, _camera.Z);
        var seen = new HashSet<RoadNode>();
        foreach (var segment in _roadNetwork.SegmentsNear(centre, 1500.0))
        {
            var picked = ReferenceEquals(segment, _selectedRoad);
            DrawPart(draw, source, segment.Part, origin, size, picked ? Rgba.White : NodeColor, S(picked ? 3f : 2f));
            foreach (var end in (ReadOnlySpan<RoadNode>)[segment.From, segment.To])
                if (end != _selectedRoadNode && seen.Add(end) && Project(Ground(source, (end.X, end.Z)), origin, size) is { } at)
                    RingDot(draw, at, false, end.Segments.Count == 1);
        }

        if (!_roadLay)
            return;

        // (Laying, the crossings' road ends too: a road can be laid from or to them.)
        foreach (var layout in CrossingLayouts(source))
            if (!layout.Island)
                foreach (var s in (ReadOnlySpan<double>)[layout.RoadFrom, layout.RoadTo])
                {
                    var end = layout.Point(s, 0.0);
                    if (Math.Abs(end.X - centre.X) + Math.Abs(end.Z - centre.Z) < 1500.0 && Project(Ground(source, end), origin, size) is { } at)
                        RingDot(draw, at, false);
                }

        // (And the guides' junctions: where the roads they guide along meet.)
        if (_renderer is { } renderer)
            foreach (var junction in renderer.RoadGuides.JunctionsNear(_camera.X, _camera.Z, 1500.0))
                if (Project(Ground(source, ToRoute(source, junction.X, junction.Z)), origin, size) is { } at)
                    RingDot(draw, at, false);

        foreach (var part in _roadParts)
            DrawPart(draw, source, part, origin, size, Rgba.White.WithAlpha(0.8f), S(3f));
        if (_roadPointer is { } p)
        {
            if (_roadStart is { } start && _roadMode != RoadMode.Join)
                DrawPart(draw, source, NextPart(_roadParts.Count > 0 ? _roadParts[^1].To : start, p), origin, size, Rgba.White.WithAlpha(0.5f), S(2f));
            if (Project(Ground(source, p), origin, size) is { } at)
                RingDot(draw, at, false, _roadPointerEnd is not null, 0.8f);
        }
    }
}
