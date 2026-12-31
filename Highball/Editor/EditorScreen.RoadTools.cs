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
/// as it's laid, a junction made; its node where one's within RoadNodeReach), else on a road guide, else on the ground. Enter (or a
/// click on the last point again, or on a node or a crossing's end) lays it, as one change to undo; Backspace takes the last point off,
/// Delete lets it go. The preset and surface it's laid in are the window's, whatever it's laid on or to. Edit: a click on a node selects it, with the track's gizmo (an arrow
/// along the road there and one across it: dragging one moves the node along it, its pieces laid again to it, each straight still or
/// curving on from its other end as it did, as one change to undo); else on a piece selects it, its preset and surface changed in the
/// window; Delete takes either away.
public sealed partial class EditorScreen
{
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

    /// The lanes it's laid with, where its preset's can be set (none: its preset's); and whether a one-way road has a divider along its
    /// traffic's left; and what's set along its edges (its curbs, sidewalks, parking).
    private int _roadLanes;
    private bool _roadDivider;
    private RoadEdges _roadEdges;

    /// Whether a road being laid across track is carried over it on a bridge, not across it on a crossing.
    private bool _roadBridgesTrack;

    /// The road being laid: where it starts (and the node, if it's one), its parts, the way its last part ends; and the piece selected.
    private (double X, double Z)? _roadStart;
    private RoadNode? _roadFrom;
    private readonly List<TrackPart> _roadParts = [];
    private (double X, double Z)? _roadStartWay;
    private bool _roadStartOnRoad;
    private RoadSegment? _selectedRoad;
    private RoadNode? _selectedRoadNode;

    /// A place a road can be laid from or to: a road's node, or the end of a crossing's road; and the way a road from it would run on (a
    /// free end's, out of it; a crossing's, out along its road), if it has one.
    /// On: a place on that laid piece's middle, where it's cut in two to lay a road from or to it. Drive: a building's drive's end, how wide
    /// it is (metres): what's laid from or to it is a driveway as wide.
    private readonly record struct RoadEnd((double X, double Z) At, RoadNode? Node, (double X, double Z)? Way, RoadSegment? On = null, double Drive = 0.0);
    private double _roadStartDrive;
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

    /// The ground (groundAt) but at a crossing's road's end given, the road's height there: a node laid on one sits where its road does.
    private static Func<double, double, double> WithCrossingEnds(Func<double, double, double> groundAt,
        List<((double X, double Z) At, (double X, double Z) Across, double Height)> ends) => (x, z) =>
    {
        foreach (var (at, _, height) in ends)
            if (Math.Abs(at.X - x) + Math.Abs(at.Z - z) < RouteWorld.OnCrossingEnd)
                return height;
        return groundAt(x, z);
    };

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
            var was = _roadType;
            (_roadType, _roadSurface) = RoadLook(_roadType, _roadSurface, width, "lay");
            if (_roadType != was)
                (_roadLanes, _roadDivider, _roadEdges) = (0, false, new RoadEdges(Condition: _roadEdges.Condition));

            Section("Over track");
            var half = new float2((width - S(8f)) * 0.5f, 0f);
            foreach (var (bridged, name) in (ReadOnlySpan<(bool, string)>)[(false, "Crossing"), (true, "Bridge")])
            {
                if (bridged)
                    ImGui.SameLine();
                if (Segment($"{name}##roadovertrack", _roadBridgesTrack == bridged, half, Accent))
                    _roadBridgesTrack = bridged;
            }
        }
    }

    /// The selected piece of road's look, lanes, guard rails and bridge, in the Inspector.
    private void RoadEditRows(RoadSegment road, float width)
    {
        {
            ImGui.TextColored(TextDim.Float4, $"{road.Section.Name} · {Units.Length(road.Part.Length)}");
            var (type, surface) = RoadLook(road.Type, road.Surface, width, "edit");
            // (A new preset brings its own centre line; a divided or one-way road, or one with a turning lane, has none.)
            var centre = type != road.Type ? RoadSection.Of(type).Centre : road.Centre;
            if (RoadSection.Of(type).HasCentre)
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

            // (Its lanes, as many as its preset can have; a one-way road's way, and its divider: a new preset brings its own.)
            var (lanes, against, divider) = type != road.Type ? (0, false, false) : (road.Lanes, road.Against, road.Divider);
            if (RoadSection.Of(type) is { LanesVary: true } varies)
            {
                Section(varies.LanesTitle);
                var count = varies.Most - varies.Fewest + 1;
                var each = new float2((width - S(16f) - ImGui.GetStyle().ItemSpacing.X * (count - 1)) / count, 0f);
                var now = RoadSection.Of(type, paved, lanes).LanesEach;
                for (var n = varies.Fewest; n <= varies.Most; n++)
                {
                    if (n > varies.Fewest)
                        ImGui.SameLine();
                    if (Segment($"{varies.LanesName(n)}##roadlanes", now == n, each, Accent) && now != n)
                        lanes = n;
                }
            }

            if (RoadSection.Of(type).OneWay)
            {
                if (Press("Reverse direction##road", new float2(width - S(16f), 0f)))
                    against = !against;
                Section("Divider");
                var half = new float2((width - S(16f) - ImGui.GetStyle().ItemSpacing.X) / 2f, 0f);
                foreach (var (on, name) in NoneOrLeft)
                {
                    if (on)
                        ImGui.SameLine();
                    if (Segment($"{name}##roaddivider", divider == on, half, Accent))
                        divider = on;
                }
            }

            // (Its curbs, sidewalks, parking and median, as its preset can have them.)
            var edges = type != road.Type ? new RoadEdges(Condition: road.Edges.Condition) : road.Edges;
            void Rows<T>(string title, IReadOnlyList<(T Value, string Name)> options, T now, Action<T> pick)
            {
                Section(title);
                var each = new float2((width - S(16f) - ImGui.GetStyle().ItemSpacing.X * (options.Count - 1)) / options.Count, 0f);
                foreach (var (value, name) in options)
                {
                    if (!Equals(value, options[0].Value))
                        ImGui.SameLine();
                    if (Segment($"{name}##road{title}", Equals(value, now), each, Accent) && !Equals(value, now))
                        pick(value);
                }
            }

            RoadEdgeChoices(type, lanes, edges, e => edges = e, Rows, Rows);
            if (Crossings.ShowsWear(type, surface))
                Rows("Condition", Conditions, (RoadCondition)RoadSection.Of(type, paved, lanes, edges).Wear, condition => edges = edges with { Condition = condition });

            if (new PieceLook(type, surface, centre, paved, lanes, against, divider, edges) != road.Look)
            {
                BeginChange();
                _world.Roads.SetLook(road, type, surface, centre, paved, lanes, against, divider, edges);
                EndChange();
            }

            // (Its guard rails: along neither side, its left, its right (as it was laid) or both.)
            Section("Guard rail");
            var quarter = new float2((width - S(16f) - ImGui.GetStyle().ItemSpacing.X * 3f) / 4f, 0f);
            foreach (var (rails, name) in (ReadOnlySpan<(GuardRails, string)>)[(GuardRails.None, "None"), (GuardRails.Left, "Left"), (GuardRails.Right, "Right"),
                (GuardRails.Both, "Both")])
            {
                if (rails != GuardRails.None)
                    ImGui.SameLine();
                if (Segment($"{name}##roadrails", road.Rails == rails, quarter, Accent) && road.Rails != rails)
                {
                    BeginChange();
                    _world.Roads.SetRails(road, rails);
                    EndChange();
                }
            }

            // (Carried over what it crosses on a bridge, or not.)
            if (_world.Terrain is { } terrain)
            {
                var bridge = _world.RoadBridges.RoadBridgeOver(road);
                if (Press(bridge is null ? "Make bridge##road" : "Remove bridge##road", new float2(width - S(16f), 0f)))
                    SetRoadBridge(terrain.Source, road, bridge);
            }
        }
    }

    /// A road bridge made on a piece of road (over the track it crosses, or all of it), or one taken away; its road graded up to it or
    /// back down, all one change to undo.
    private void SetRoadBridge(TerrainSource source, RoadSegment road, RouteObject? bridge)
    {
        BeginChange();
        HashSet<RoadSegment> graded;
        if (bridge is null)
            graded = MakeRoadBridge(road);
        else
        {
            graded = _world.RoadBridges.RoadOf(bridge);
            _world.Track.DeleteObject(bridge);
        }

        _world.Roads.Regrade(graded, source.LoadedGroundAtRoute(), _world.CrossingHeightAt(source), _world.RoadBridges.RoadLeast());
        EndChange();
        _world.TrackbedDue(graded.Select(s => s.Tile).Distinct());
    }

    /// A road bridge made on a piece of road (over the track it crosses, or all of it), as part of the change being made; the road it's
    /// on (to be graded up to it).
    private HashSet<RoadSegment> MakeRoadBridge(RoadSegment road)
    {
        var (from, to, height) = _world.RoadBridges.RoadBridgeOn(road);
        var placed = _world.Track.PlaceObject(new RouteObject
        {
            Kind = ObjectKind.Bridge, Model = RoadBridges.RoadBridgeModel, X = from.X, Y = height, Z = from.Z, EndX = to.X, EndZ = to.Z,
        });
        return _world.RoadBridges.RoadOf(placed);
    }

    /// A one-way road's divider: none, or along its traffic's left edge.
    private delegate void EdgeRow<T>(string title, IReadOnlyList<(T Value, string Name)> options, T now, Action<T> pick);

    /// The choices for a road's edges, those its preset can have, each drawn as a row: what's picked set (set).
    private static void RoadEdgeChoices(RoadType type, int lanes, RoadEdges edges, Action<RoadEdges> set, EdgeRow<bool> either, EdgeRow<RoadSides> sides)
    {
        var section = RoadSection.Of(type, 0.0, lanes, edges);
        if (section.CanCurb)
            either("Curbs", NoneOrCurbs, section.Curbs, on => set(edges with { Curbs = on }));
        if (section.Curbs)
            sides("Sidewalk", EachSide, section.Walk, on => set(edges with { Walk = on }));
        if (section.Curbs && section.Walk != RoadSides.None)
            either("Grass strip", NoneOrGrass, section.Strip, on => set(edges with { Strip = on }));
        // (A road both ways: both its sides alike, its middle kept where it is.)
        if (section.CanPark)
            sides("Parking", section.OneWay ? EachSide : BothSides, section.Parking, on => set(edges with { Parking = on }));
        if (section.CurbedMedian)
            either("Median", GrassOrConcrete, section.PavedMedian, on => set(edges with { Paved = on }));
    }

    /// A road's, a crossing's or a surface's condition, as it's chosen.
    private static readonly (RoadCondition, string)[] Conditions = [(RoadCondition.New, "New"), (RoadCondition.Worn, "Worn"), (RoadCondition.Old, "Old")];

    private static readonly (bool, string)[] NoneOrCurbs = [(false, "None"), (true, "Both sides")], NoneOrGrass = [(false, "None"), (true, "By the curb")],
        GrassOrConcrete = [(false, "Grass"), (true, "Concrete")];
    private static readonly (RoadSides, string)[] EachSide = [(RoadSides.None, "None"), (RoadSides.Left, "Left"), (RoadSides.Right, "Right"), (RoadSides.Both, "Both")],
        BothSides = [(RoadSides.None, "None"), (RoadSides.Both, "Both")];
    private static readonly (bool, string)[] NoneOrLeft = [(false, "None"), (true, "Left edge")];

    /// A road's preset (a list of them, by name, under their groups) and surface, chosen; what's chosen now.
    private static (RoadType Type, string Surface) RoadLook(RoadType type, string surface, float width, string id)
    {
        var chosen = type;
        Section("Preset");
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo($"##roadtype{id}", RoadSection.Of(type).Name))
        {
            var group = "";
            foreach (var t in RoadSection.Listed)
            {
                if (RoadSection.Of(t).Group != group)
                    ImGui.SeparatorText(group = RoadSection.Of(t).Group);
                if (ImGui.Selectable(RoadSection.Of(t).Name, t == type))
                    chosen = t;
            }

            ImGui.EndCombo();
        }

        if (chosen != type)
            surface = RoadSection.Of(chosen).Surface;
        Choice("Surface", $"##roadsurface{id}", Crossings.RoadSurfaces, ref surface, width);
        return (chosen, surface);
    }

    /// The road being laid let go.
    private void ClearRoad() =>
        (_roadStart, _roadFrom, _roadStartWay, _roadStartOnRoad, _roadStartDrive, _roadPointer, _roadPointerEnd) = (null, null, null, false, 0.0, null, null);

    /// Once a frame in 3D on the Roads page: laying, the pointer snapped and clicks taken; editing, a click selects a piece and Delete
    /// takes it away.
    private void RoadToolInput(bool over, TerrainSource source)
    {
        var io = ImGui.GetIO();
        var (origin, size) = (_viewport.Min, _viewport.Max - _viewport.Min);
        if (_selectedRoad is { } gone && !_world.Roads.Segments.ContainsKey(gone.Id))
            _selectedRoad = null;
        if (_selectedRoadNode is { } lost && !_world.Roads.Nodes.ContainsKey(lost.Id))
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
            {
                ClearRoad();
                Sfx.Back();
            }

            if (ImGui.IsKeyPressed(ImGuiKey.Backspace, false))
            {
                if (_roadParts.Count > 0)
                    _roadParts.RemoveAt(_roadParts.Count - 1);
                else
                    ClearRoad();
            }

            if ((ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false)) && _roadParts.Count > 0)
            {
                LayRoad(source, null);
                Sfx.Select();
            }
        }

        (_roadPointer, _roadPointerEnd) = (null, null);
        if (!over || _fly.Looking || _pointerGround is not { } ground)
            return;
        var end = RoadEndUnderPointer(io.MousePos, source, origin, size);
        var p = end is { } e ? e.At : source.ToRoute(ground.X, ground.Z);
        if (end is null && _world.Renderer is { } renderer)
        {
            // (A guides' junction first; then a laid road's pavement, onto its middle there; else a guide.)
            var junction = renderer.RoadGuides.JunctionsNear(ground.X, ground.Z, RoadGuideReach)
                .OrderBy(j => (j.X - ground.X) * (j.X - ground.X) + (j.Z - ground.Z) * (j.Z - ground.Z)).Select(j => ((double X, double Z)?)(j.X, j.Z))
                .FirstOrDefault();
            if (junction is { } j)
                p = source.ToRoute(j.X, j.Z);
            end = RoadOnAt(p) ?? SurfaceEdgeAt(p);
            if (end is { } on)
                p = on.At;
            else if (junction is null && renderer.RoadGuides.Nearest(ground.X, ground.Z, RoadGuideReach) is { } snapped)
                p = source.ToRoute(snapped.X, snapped.Z);
        }

        (_roadPointer, _roadPointerEnd) = (p, end);
        if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return;

        // (Starting: from a node or a crossing's end, the way on from it kept.)
        if (_roadStart is null)
        {
            if (_roadMode == RoadMode.Join && end?.Way is null)
                return;
            (_roadStart, _roadFrom, _roadStartWay, _roadStartOnRoad, _roadStartDrive) = (p, end?.Node, end?.Way, end?.On is not null, end?.Drive ?? 0.0);
            _roadParts.Clear();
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
                LayRoad(source, target.Node, drive: target.Drive);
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
        // (On to a node, a crossing's end or a laid road, it's laid.)
        if (end is { } reached)
            LayRoad(source, reached.Node, reached.On is not null, reached.Drive);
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
                var p = source.ToRoute(ground.X, ground.Z);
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
                    _world.Roads.RemoveSegment(segment);
            else if (_selectedRoad is { } doomed)
                _world.Roads.RemoveSegment(doomed);
            EndChange();
            (_selectedRoad, _selectedRoadNode) = (null, null);
            Sfx.Back();
        }

        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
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
                var g = source.ToRoute(grabbed.X, grabbed.Z);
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
        var (wx, wz) = source.FromRoute(to);
        _world.Roads.MoveNode(node, to.X, height ?? source.GroundAt(wx, wz), to.Z);
        foreach (var (was, _, part) in reshaped)
            _world.Roads.Reshape(was, part);
    }

    /// A crossing changed (laid out as it was, and as it is now), as part of the change being made: the road node at each of its road's
    /// ends moved to where that end now is, at its road's height there (its pieces laid again to it), and the road on from it (to the
    /// next junction or end) given the crossing's preset and surface (and
    /// its condition, when that's changed).
    private void FollowCrossing(TerrainSource source, CrossingLayout was, CrossingLayout now)
    {
        if (was.Island || now.Island)
            return;
        var surface = now.Crossing.RoadSurface is "" ? Crossings.Roads[0].Name : now.Crossing.RoadSurface;
        foreach (var (before, after) in (ReadOnlySpan<(double, double)>)[(was.RoadFrom, now.RoadFrom), (was.RoadTo, now.RoadTo)])
        {
            var (from, to) = (was.Point(before, 0.0), now.Point(after, 0.0));
            if (_world.Roads.NodeAt(from, 0.5) is not { } node)
                continue;
            var height = now.HeightAt(after, 0.0);
            if (Math.Abs(to.X - node.X) + Math.Abs(to.Z - node.Z) > 1e-3 || Math.Abs(height - node.Y) > 1e-3)
                RelayRoadNode(source, node, to, height);
            foreach (var segment in _world.Roads.ChainFrom(node))
            {
                _world.Roads.SetLook(segment, now.Crossing.Preset, surface);
                // (Its condition only where that's what changed: the road's own may have been set apart.)
                if (was.Crossing.Condition != now.Crossing.Condition)
                    _world.Roads.SetLook(segment, segment.Type, segment.Surface, edges: segment.Edges with { Condition = now.Crossing.Condition });
            }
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
    /// to its road's ends and on from them; where it comes to the track high on both sides, no crossing: graded up to clear it, and
    /// bridged over it (RoadBridges.TrackLeast, GapsOn). Laid to bridge the track (_roadBridgesTrack), no crossing anywhere: a road bridge
    /// made over each track it crosses instead, the road graded up to it.
    /// From or to a building's drive's end (drive: how wide that is), it's laid as a driveway as wide, in what that's laid in, whatever's chosen.
    private void LayRoad(TerrainSource source, RoadNode? to, bool toOnRoad = false, double drive = 0.0)
    {
        if (_roadParts.Count == 0)
            return;
        drive = Math.Max(drive, _roadStartDrive);
        var (type, surface) = drive > 0.0 ? (RoadType.Driveway, _world.DriveSurfaceAt(_roadParts[0].From, _roadParts[^1].To) ?? RoadSection.Of(RoadType.Driveway).Surface) : (_roadType, _roadSurface);
        BeginChange();
        var from = _roadFrom ?? (_roadStartOnRoad && _roadStart is { } start ? JunctionAt(start) : null);
        to ??= toOnRoad ? JunctionAt(_roadParts[^1].To) : null;
        var ends = _world.CrossingEnds(source);
        var over = new List<(double X, double Z)>();
        var pieces = CrossingsOver(source, [.. _roadParts], ends, over, _roadBridgesTrack, type, surface, drive > 0.0 ? RoadCondition.Usual : _roadEdges.Condition);
        var heightAt = WithCrossingEnds(source.GroundAtRoute(), ends);
        var laid = new List<RoadSegment>();
        foreach (var (parts, fromStart, toEnd) in pieces)
            laid.AddRange(_world.Roads.LayChain(heightAt, parts, fromStart ? from : null, toEnd ? to : null, type, surface));
        if (drive > 0.0)
            foreach (var piece in laid)
                _world.Roads.SetLook(piece, type, surface, width: drive);
        else if (_roadLanes > 0 || _roadDivider || _roadEdges != default)
            foreach (var piece in laid)
                _world.Roads.SetLook(piece, _roadType, _roadSurface, lanes: _roadLanes, divider: _roadDivider, edges: _roadEdges);
        // (Where it passes over track: a bridge made there, the road graded up to it (as Make bridge does), where it's to bridge the
        // track; else graded up to clear it, and bridged there as it's found, RoadBridges.GapsOn.)
        var graded = new HashSet<RoadSegment>();
        foreach (var p in over)
            if (laid.MinBy(s => s.Part.DistanceTo(p)) is { } road)
            {
                if (!_roadBridgesTrack)
                    graded.Add(road);
                else if (_world.RoadBridges.RoadBridgeOver(road) is null)
                    graded.UnionWith(MakeRoadBridge(road));
            }
        if (graded.Count > 0)
            _world.Roads.Regrade(graded, source.LoadedGroundAtRoute(), _world.CrossingHeightAt(source), _world.RoadBridges.RoadLeast());
        foreach (var node in (ReadOnlySpan<RoadNode?>)[from, to])
            if (node is { Segments.Count: >= 3 })
                SignStops(source, node);
        EndChange();
        if (graded.Count > 0)
            _world.TrackbedDue(graded.Select(s => s.Tile).Distinct());
        _roadParts.Clear();
        ClearRoad();
    }

    /// The stop sign each of a junction's arms that stops is signed with (RoadMeshes.StopSigns: the local roads'), put down as part of
    /// the change being made, as the Signage window would put it down (so far past the road's edge, facing the traffic coming); but
    /// where a sign already stands near that place.
    private void SignStops(TerrainSource source, RoadNode node)
    {
        foreach (var (at, facing) in RoadMeshes.StopSigns(node, _world.CrossingEndAt(source), _signOffset))
        {
            if (_world.Track.Objects.Values.Any(o => o.Kind == ObjectKind.Sign && Math.Abs(o.X - at.X) + Math.Abs(o.Z - at.Z) < StopSignApart))
                continue;
            var (wx, wz) = source.FromRoute(at);
            _world.Track.PlaceObject(new RouteObject
            {
                Kind = ObjectKind.Sign, Model = RoadMeshes.StopSignModel, X = at.X, Y = source.HeightAt(wx, wz), Z = at.Z, Heading = TrackNetwork.BearingOf(facing),
            });
        }
    }

    /// How near another sign has to be for a junction's stop sign not to go down (metres).
    private const double StopSignApart = 3.0;

    /// The node at a place on a laid road's middle, as part of the change being made: the node there (within a metre), else the piece
    /// there cut in two at it (RoadNetwork.Split); null where there's no road.
    private RoadNode? JunctionAt((double X, double Z) p)
    {
        if (_world.Roads.NodeAt(p, 1.0) is { } node)
            return node;
        var segment = _world.Roads.SegmentsNear(p, 5.0).Where(s => s.Part.DistanceTo(p) < 0.5).MinBy(s => s.Part.DistanceTo(p));
        return segment is null ? null : _world.Roads.Split(segment, segment.Part.NearestShare(p));
    }

    /// The place on a laid road's middle nearest a place on its pavement (within its half width of its middle; the nearest road's): its
    /// node there where one's within RoadNodeReach (a free end's way out of it), else the place, on the piece.
    private RoadEnd? RoadOnAt((double X, double Z) p)
    {
        RoadEnd? best = null;
        var nearest = double.MaxValue;
        foreach (var segment in _world.Roads.SegmentsNear(p, 40.0))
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
    /// track has to be where a road passes under it for no crossing to go there (on a bridge, or banked well up: metres); how high over
    /// the rail the ground along the road has to be on both sides of the track, so far from where it crosses, for it to pass over on a
    /// bridge (the track in a cut, or a valley: metres).
    private const double CrossingTogether = 30.0, PassesUnder = 3.0, PassesOver = 4.5, OverReach = 25.0;

    /// The crossings of track along a road being laid put down, as part of the change being made: where its parts cross track (but under a
    /// crossing already there, where the track's more than PassesUnder over the ground: the road goes under it, or where the track's in a
    /// tunnel: the road goes over it), those within
    /// CrossingTogether of each other one crossing at their middle, its road running the road's way
    /// there, as short past the tracks as a crossing goes. The road's parts as they're laid round them: up to each crossing's road's near
    /// end, and on from its far end (none shorter than a metre), each with whether it starts where the road does and ends where it does;
    /// each crossing's road's ends added to ends. Where it comes to the track with the ground along it PassesOver over the rail on both
    /// sides (OverReach from where it crosses), or anywhere it's bridged, no crossing: where it crosses added to over (to be bridged).
    private List<(List<TrackPart> Parts, bool FromStart, bool ToEnd)> CrossingsOver(TerrainSource source, List<TrackPart> parts,
        List<((double X, double Z) At, (double X, double Z) Across, double Height)> ends, List<(double X, double Z)> over, bool bridged, RoadType type, string surface, RoadCondition condition)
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
            segments.UnionWith(_world.Track.SegmentsNear(At(Math.Min(s, total)), 60.0));
        var existing = _world.CrossingLayouts(source).Where(l => !l.Island).ToList();
        bool Covered((double X, double Z) p) => existing.Any(l =>
        {
            var along = (p.X - l.At.X) * l.Way.X + (p.Z - l.At.Z) * l.Way.Z;
            var across = Math.Abs((p.X - l.At.X) * l.Left.X + (p.Z - l.At.Z) * l.Left.Z);
            return along >= l.RoadFrom - 1.0 && along <= l.RoadTo + 1.0 && across <= l.HalfWidth + 2.0;
        });
        bool Overhead((double X, double Z) p) =>
            segments.MinBy(s => s.Part.DistanceTo(p)) is { } track && source.GroundAtRoute() is var groundAt &&
            _world.Track.ProfileOf(track).HeightAt(track.Part.NearestShare(p)) - groundAt(p.X, p.Z) > PassesUnder;
        bool PassesAbove(double s)
        {
            var p = At(s);
            if (segments.MinBy(t => t.Part.DistanceTo(p)) is not { } track)
                return false;
            var rail = _world.Track.ProfileOf(track).HeightAt(track.Part.NearestShare(p)) + TrackMesh.RailTop;
            var groundAt = source.GroundAtRoute();
            // (As far out as the road goes, where it's laid shorter than that past the track.)
            var (back, ahead) = (At(Math.Max(s - OverReach, 0.0)), At(Math.Min(s + OverReach, total)));
            return groundAt(back.X, back.Z) - rail > PassesOver && groundAt(ahead.X, ahead.Z) - rail > PassesOver;
        }

        var crossed = TrackCrossings(u => At(u * total), total, segments).Select(u => u * total)
            .Where(s => !Covered(At(s)) && !Overhead(At(s)) && !_world.Track.InTunnel(At(s))).Order().ToList();
        foreach (var s in crossed.Where(s => bridged || PassesAbove(s)))
            over.Add(At(s));
        crossed.RemoveAll(s => bridged || PassesAbove(s));
        if (crossed.Count == 0)
            return [(parts, true, true)];

        // (Each crossing put down, and where along the road its road's ends are.)
        var cuts = new List<(double From, (double X, double Z) Near, double To, (double X, double Z) Far)>();
        var preset = RoadSection.CrossableFor(type);
        for (var k = 0; k < crossed.Count;)
        {
            var first = k;
            while (k + 1 < crossed.Count && crossed[k + 1] - crossed[k] < CrossingTogether)
                k++;
            var s = (crossed[first] + crossed[k]) * 0.5;
            k++;
            var (part, t) = Locate(s);
            // (Never an island: the road it's laid for runs on from its ends.)
            var crossing = _world.Track.PlaceObject(NewCrossing(source, At(s), TrackNetwork.BearingOf(parts[part].DirectionAt(t)), preset, surface,
                Crossings.MinApproach, condition) with { Island = false });
            if (_world.LayCrossing(crossing, source).Layout is not { } layout || layout.Island)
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
        foreach (var segment in _world.Roads.SegmentsNear(p, 60.0 + beyond))
        {
            var distance = segment.Part.DistanceTo(p);
            if (distance <= segment.Section.Outer + beyond && (best is null || distance < best.Value.Distance))
                best = (segment, segment.Part.NearestShare(p), distance);
        }

        return best is { } found ? (found.Segment, found.T) : null;
    }

    /// The OpenStreetMap road nearest a place, within reach of it (in its tile and those round it), if there's one.
    private TileWay? OsmRoadNear((double X, double Z) p, double reach) => WayNear(RoadWaysOf, p, reach)?.Way;

    /// The OpenStreetMap railway nearest a place, within reach of it, if there's one, and the way its points run there.
    private ((double X, double Z) Along, TileWay Way)? OsmRailNear((double X, double Z) p, double reach) =>
        WayNear(RailWaysOf, p, reach) is { } found ? (found.Run, found.Way) : null;

    /// The way of a tile's (as read) nearest a place, within reach of it (in its tile and those round it), if there's one, and the
    /// way its points run there (a unit step, the route's metres).
    private static (TileWay Way, (double X, double Z) Run)? WayNear(Func<Tile, List<TileWay>> waysOf, (double X, double Z) p, double reach)
    {
        var tile = Tiles.Under(p);
        (double Distance, TileWay Way, (double X, double Z) Run)? best = null;
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
            {
                var round = new Tile(tile.I + di, tile.J + dj);
                var (x0, z0) = (round.I * Tiles.Size, -round.J * Tiles.Size);
                foreach (var way in waysOf(round))
                    for (var k = 0; k + 3 < way.Points.Length; k += 2)
                    {
                        var (from, to) = ((x0 + way.Points[k], z0 - way.Points[k + 1]), (x0 + way.Points[k + 2], z0 - way.Points[k + 3]));
                        var distance = TrackPart.Straight(from, to).DistanceTo(p);
                        if (distance < reach && (best is null || distance < best.Value.Distance))
                        {
                            var length = Math.Max(Math.Sqrt((to.Item1 - from.Item1) * (to.Item1 - from.Item1) + (to.Item2 - from.Item2) * (to.Item2 - from.Item2)), 1e-9);
                            best = (distance, way, ((to.Item1 - from.Item1) / length, (to.Item2 - from.Item2) / length));
                        }
                    }
            }

        return best is { } b ? (b.Way, b.Run) : null;
    }

    /// The road node or crossing road's end nearest the pointer on screen, within RoadSnapPixels: a node (a free end's way out of it),
    /// or a crossing's end (its way out along its road), or a building's drive's (its way on out of it).
    private RoadEnd? RoadEndUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        if (_pointerGround is not { } ground)
            return null;
        RoadEnd? best = null;
        var nearest = S(RoadSnapPixels);
        var here = source.ToRoute(ground.X, ground.Z);
        foreach (var segment in _world.Roads.SegmentsNear(here, 200.0))
            foreach (var node in (ReadOnlySpan<RoadNode>)[segment.From, segment.To])
                if (Project(Ground(source, (node.X, node.Z)), origin, size) is { } at && Distance(at, mouse) is var d && d < nearest)
                    (best, nearest) = (new RoadEnd((node.X, node.Z), node, node.Segments.Count == 1 ? Away(node, node.Segments[0]) : null), d);
        foreach (var layout in _world.CrossingLayoutsNear(here, 400.0, source))
        {
            if (layout.Island)
                continue;
            foreach (var (s, out_) in (ReadOnlySpan<(double, double)>)[(layout.RoadFrom, -1.0), (layout.RoadTo, 1.0)])
            {
                var at = layout.Point(s, 0.0);
                if (Math.Abs(at.X - here.X) + Math.Abs(at.Z - here.Z) > 400.0 || Project(Ground(source, at), origin, size) is not { } p ||
                    Distance(p, mouse) is var d && d >= nearest)
                    continue;
                (best, nearest) = (new RoadEnd(at, null, (layout.Way.X * out_, layout.Way.Z * out_)), d);
            }
        }

        foreach (var (at, way, width) in _world.DriveEndsNear(here))
            if (Project(Ground(source, at), origin, size) is { } p && Distance(p, mouse) is var d && d < nearest)
                (best, nearest) = (new RoadEnd(at, null, way, Drive: width), d);

        return best;
    }

    /// The road piece under the pointer on screen (within RoadSnapPixels of its middle line), if there's one.
    private RoadSegment? RoadUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        if (_pointerGround is not { } ground)
            return null;
        RoadSegment? best = null;
        var nearest = S(RoadSnapPixels);
        foreach (var segment in _world.Roads.SegmentsNear(source.ToRoute(ground.X, ground.Z), 200.0))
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

        var centre = source.ToRoute(_camera.X, _camera.Z);
        var seen = new HashSet<RoadNode>();
        foreach (var segment in _world.Roads.SegmentsNear(centre, 1500.0))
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
        foreach (var layout in _world.CrossingLayoutsNear(centre, 1500.0, source))
            if (!layout.Island)
                foreach (var s in (ReadOnlySpan<double>)[layout.RoadFrom, layout.RoadTo])
                {
                    var end = layout.Point(s, 0.0);
                    if (Math.Abs(end.X - centre.X) + Math.Abs(end.Z - centre.Z) < 1500.0 && Project(Ground(source, end), origin, size) is { } at)
                        RingDot(draw, at, false);
                }

        // (And the buildings' drives' ends.)
        foreach (var (end, _, _) in _world.DriveEndsNear(centre))
            if (Project(Ground(source, end), origin, size) is { } at)
                RingDot(draw, at, false);

        // (And the guides' junctions: where the roads they guide along meet.)
        if (_world.Renderer is { } renderer)
            foreach (var junction in renderer.RoadGuides.JunctionsNear(_camera.X, _camera.Z, 1500.0))
                if (Project(Ground(source, source.ToRoute(junction.X, junction.Z)), origin, size) is { } at)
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
