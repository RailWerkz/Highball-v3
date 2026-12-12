using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using static Highball.World.TrackGeometry;
using static Highball.World.TrackNetwork;
using Part = Highball.World.TrackPart;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Track tool: its window, with what clicking in the 3D view lays (a straight or a curve) or does (join two ends), and laying.
///
/// Laying: the first click starts a line where the pointer is (on a guide, if it's snapped to one); every click after adds to it, a
/// straight or a curve from where it got to (the window's choice, which can change as it goes), and it carries on until Enter finishes
/// it. Delete throws away the line being laid. A curve leaves the line along the way it was going (no kink) and bends round to where the
/// pointer is, at whole degrees of curvature (1 to 12; arc definition, a 100 ft arc turning that many degrees). Backspace takes the last
/// point off. A straight going a way already carries straight on along it. The free ends of the track laid (nodes with one segment)
/// are marked as Join marks them, and the pointer snaps to them: a line started or finished at one carries on from that node.
///
/// Parallel lays a line beside track already laid (EditorScreen.Parallel).
///
/// Joining: every free end is marked (a ring and a dot); click one, then another, and the track each is on is lit and the join between
/// them shown: two arcs meeting smoothly, leaving the first end and arriving at the second along the way the track goes there (a biarc).
/// Enter lays it; Backspace takes the ends off, the second first; Delete lets both go. Chosen in the middle of a line, the line's end
/// is the first end, and Enter lays the line and the join together.
///
/// Finished, a line's laid as segments between nodes on the route's track (TrackNetwork): split at every tile edge it crosses, so every
/// segment is in one tile, and saved to that tile's file straight away.
public sealed partial class EditorScreen
{
    private enum TrackPage { Lay, Junctions, Edit }
    private enum TrackMode { Straight, Curve, Parallel, Join }
    private enum TrackSide { Left, Centre, Right }

    /// How many tracks a straight or a curve lays side by side (the turnout's spacing apart), and which side of the line drawn they
    /// go: the line the outermost track at Left or Right, the middle of them at Centre.
    private int _trackCount = 1;
    private TrackSide _trackSide = TrackSide.Left;
    private TrackPage _trackPage = TrackPage.Lay;

    /// What's placed when placing: track (the Lay page) or junctions.
    private TrackPage _trackObject = TrackPage.Lay;
    private TrackMode _trackMode = TrackMode.Straight;

    /// What was being laid before Join was chosen in the middle of a line, to go back to once the join's laid.
    private TrackMode _modeBeforeJoin = TrackMode.Straight;
    private JunctionKind _junction = JunctionKind.Turnout;
    private int _turnoutNumber = 10;

    /// A turnout's reverse route brought alongside the track (Parallel), and how far beside it; or brought to a track's free end (To
    /// track: a yard track off a ladder).
    private bool _turnoutParallel, _turnoutToTrack;
    private float _turnoutSpacing = 4.2672f;

    /// The junctions in the list, each with its name; and a connection (two turnouts and a curve between: laid as turnouts).
    private static readonly (JunctionKind Kind, string Name, bool Connection)[] Junctions =
        [(JunctionKind.Turnout, "Turnout", false), (JunctionKind.Wye, "Wye", false), (JunctionKind.Crossover, "Crossover", false),
            (JunctionKind.Diamond, "Diamond", false), (JunctionKind.Turnout, "Connection", true)];

    /// The kinds of track a segment can be, and which new track's laid as.
    private static readonly string[] TrackTypes = ["Main", "Branch", "Siding", "Controlled Yard", "Yard", "Industry"];
    private string _trackType = AutoType;

    /// The part to the pointer last drawn, for the window to show a curve's degrees and radius.
    private Part? _preview;

    /// The line being laid: where it started (and the node it started from, if it did), and its parts so far, each with the node it
    /// finished at, if it did.
    private (double X, double Z)? _layStart;
    private readonly List<Part> _laying = [];
    private TrackNode? _layFrom;
    private readonly List<TrackNode?> _layingTo = [];

    /// The free ends picked to join, in the order picked.
    private readonly List<TrackNode> _joinEnds = [];

    /// How near the pointer has to be to a free end on screen to pick it, pixels.
    private const float EndPickPixels = 16f;

    /// Where the pointer is on the ground (snapped to a guide, if it is), in 3D: the world's metres.
    private (double X, double Y, double Z)? _pointerGround;

    private bool Laying => _layStart is not null;

    /// The Track window: Place or Edit across the top (not to be left while a line's being laid); how track's laid (Mode); what's
    /// placed, Track or Junctions (Object); then that's own settings.
    private void DrawTrackWindow()
    {
        var width = S(340f);
        if (!BeginToolWindow("Track", width))
            return;

        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(6f)));
        var third = new float2((width - S(16f)) / 3f, 0f);
        ImGui.BeginDisabled(Laying);
        // (Place or Edit; placing, Track or Junctions: together, the page.)
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        var placing = _trackPage != TrackPage.Edit;
        if (Segment("Place##track", placing, half, Accent))
            _trackPage = _trackObject;
        ImGui.SameLine();
        if (Segment("Edit##track", !placing, half, Accent))
            _trackPage = TrackPage.Edit;
        ImGui.EndDisabled();

        // (Editing's done on what's selected: a bridge's part picked, its Bridge section; nothing more.)
        if (_trackPage == TrackPage.Edit)
        {
            if (_world.Terrain is { } terrain)
                BridgeSection(terrain.Source, width);
            ImGui.PopStyleVar(2);
            ImGui.End();
            return;
        }

        // (How track's laid: off but for laying track.)
        Section("Mode");
        ImGui.BeginDisabled(_trackPage != TrackPage.Lay);
        var lay = _trackPage == TrackPage.Lay;
        var quarter = new float2((width - S(24f)) / 4f, 0f);
        if (Segment("Straight", lay && _trackMode == TrackMode.Straight, quarter, Accent))
            _trackMode = TrackMode.Straight;
        ImGui.SameLine();
        if (Segment("Curve", lay && _trackMode == TrackMode.Curve, quarter, Accent))
            _trackMode = TrackMode.Curve;
        ImGui.SameLine();
        ImGui.BeginDisabled(Laying);
        if (Segment("Parallel", lay && _trackMode == TrackMode.Parallel, quarter, Accent))
            _trackMode = TrackMode.Parallel;
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(Laying && _trackCount > 1);
        if (Segment("Join", lay && _trackMode == TrackMode.Join, quarter, Accent) && _trackMode != TrackMode.Join)
            (_modeBeforeJoin, _trackMode) = (_trackMode, TrackMode.Join);
        ImGui.EndDisabled();
        ImGui.EndDisabled();

        Section("Object");
        ImGui.BeginDisabled(Laying || _trackPage == TrackPage.Edit);
        foreach (var (page, name) in (ReadOnlySpan<(TrackPage, string)>)[(TrackPage.Lay, "Track"), (TrackPage.Junctions, "Junctions")])
        {
            if (page == TrackPage.Junctions)
                ImGui.SameLine();
            if (Segment($"{name}##trackobject", _trackPage == page, half, Accent))
                _trackPage = _trackObject = page;
        }

        ImGui.EndDisabled();

        switch (_trackPage)
        {
            case TrackPage.Lay:
                // (How many tracks side by side, and which side of the line drawn; for a straight or a curve.)
                Section("Tracks");
                var several = _trackMode is TrackMode.Straight or TrackMode.Curve;
                ImGui.BeginDisabled(!several);
                ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(4f), S(8f)));
                var eighth = new float2((width - S(28f)) / 8f, 0f);
                for (var n = 1; n <= 8; n++)
                {
                    if (n > 1)
                        ImGui.SameLine();
                    if (Segment($"{n}##tracks", several && _trackCount == n, eighth, Accent))
                        _trackCount = n;
                }

                ImGui.PopStyleVar();
                ImGui.BeginDisabled(_trackCount == 1);
                foreach (var side in (ReadOnlySpan<TrackSide>)[TrackSide.Left, TrackSide.Centre, TrackSide.Right])
                {
                    if (side != TrackSide.Left)
                        ImGui.SameLine();
                    if (Segment($"{side}##trackside", several && _trackCount > 1 && _trackSide == side, third, Accent))
                        _trackSide = side;
                }

                // (How far apart: the turnout's spacing, one setting for both.)
                ImGui.Dummy(new float2(0f, S(2f)));
                SpacingSlider("##tracks", ref _turnoutSpacing, several && _trackCount > 1, width);
                ImGui.EndDisabled();
                ImGui.EndDisabled();

                Section("Track type");
                ImGui.SetNextItemWidth(width);
                if (ImGui.BeginCombo("##tracktype", _trackType))
                {
                    foreach (var type in (string[])[AutoType, .. TrackTypes])
                        if (ImGui.Selectable(type, type == _trackType))
                            _trackType = type;
                    ImGui.EndCombo();
                }

                // (While a curve's being drawn to the pointer: its degrees and radius.)
                if (_trackMode == TrackMode.Curve && Laying && _preview is { Curve: true } curve)
                {
                    Section("Curve");
                    ImGui.TextColored(TextDim.Float4, CurveLabel(curve.Radius));
                    if (CantLabel(curve) is { } cant)
                        ImGui.TextColored(TextDim.Float4, cant);
                }
                break;

            case TrackPage.Junctions:
                DrawJunctionsPage(width);
                break;
        }

        ImGui.PopStyleVar(2);
        ImGui.End();
    }

    /// Once a frame in 3D with the Track tool: a click (over the viewport, not looking round) starts or adds to the line, Enter finishes
    /// it, Delete throws it away.
    private void TrackInput(bool over)
    {
        var io = ImGui.GetIO();
        if (_tool != Tool.Track || !_world3D || _world.Terrain is not { } terrain)
        {
            ClearJoin();
            _parallelStart = null;
            EndDrag();
            _junctionPlans = [];
            return;
        }

        var source = terrain.Source;
        if (_trackPage != TrackPage.Edit)
            EndDrag();
        if (_trackPage != TrackPage.Junctions)
            _junctionPlans = [];
        if (_trackPage != TrackPage.Lay)
        {
            ClearJoin();
            _parallelStart = null;
            if (_trackPage == TrackPage.Edit)
                EditInput(over, source);
            else
                JunctionInput(over, source);
            return;
        }

        if (_trackMode != TrackMode.Parallel)
            _parallelStart = null;
        if (_trackMode == TrackMode.Parallel)
        {
            ClearJoin();
            ParallelInput(over, source);
            return;
        }

        if (_trackMode == TrackMode.Join)
        {
            JoinInput(over, source);
            return;
        }

        ClearJoin();
        if (!io.WantTextInput && (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false)))
        {
            if (Laying)
                Sfx.Select();
            FinishLine(source);
        }

        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false) && Laying)
        {
            DiscardLine();
            Sfx.Back();
        }


        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Backspace, false) && Laying)
            BackOne();

        // (Near a free end of the track laid, the pointer's on it, as Join marks them, over any guide.)
        TrackNode? end = null;
        var (min, max) = _viewport;
        if (over && !StraightLocked)
        {
            end = NearestNode(io.MousePos, IsFreeEnd);
            if (end is { } e)
            {
                var (wx, wz) = source.FromRoute((e.X, e.Z));
                _pointerGround = (wx, source.HeightAt(wx, wz), wz);
                _snapAt = Project(Ground(source, (e.X, e.Z)), min, max - min);
                _snapIsEnd = true;
            }
        }

        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) || _pointerGround is not { } ground)
            return;

        var at = end is { } node ? (node.X, node.Z) : source.ToRoute(ground.X, ground.Z);
        if (_layStart is null)
        {
            (_layStart, _layFrom) = (at, end);
            return;
        }

        if (Next(at) is { } part)
        {
            _laying.Add(part);
            _layingTo.Add(end);
        }
    }

    /// The line being laid thrown away, as a change, so it can be had back.
    private void DiscardLine()
    {
        if (_laying.Count > 0)
        {
            Keep(new EditStep(null, (_layStart!.Value, [.. _laying], _layFrom, [.. _layingTo])));
        }

        ClearLine();
    }

    /// Whether the line being laid is going straight on a way already: then a straight only carries on along that line (the pointer
    /// taken to the nearest place on it ahead), and nothing's snapped to, so there's no kink.
    private bool StraightLocked => Laying && _trackMode == TrackMode.Straight && LineEnd().Direction is not null;

    /// The last point of the line being laid taken off: its last part, or with none, its start.
    private void BackOne()
    {
        if (_laying.Count > 0)
        {
            _laying.RemoveAt(_laying.Count - 1);
            _layingTo.RemoveAt(_layingTo.Count - 1);
        }
        else
            ClearLine();
    }

    private void ClearLine()
    {
        (_layStart, _layFrom) = (null, null);
        _laying.Clear();
        _layingTo.Clear();
    }

    /// Joining: a click on a free end picks it (two at most, not the same twice), Enter lays the join, Backspace takes the last end
    /// picked off, Delete both.
    /// In the middle of a line, its end is the first end: a click picks the one to join it to, Enter lays the join and finishes the line
    /// there (with none picked, just finishes it), Backspace takes the end picked off (or with none, the line's last point), Delete lets
    /// it go (or with none, throws the line away). Ctrl and a click picks pieces of track to make one (SimplifyInput).
    private void JoinInput(bool over, TerrainSource source)
    {
        var io = ImGui.GetIO();
        var typing = io.WantTextInput;
        if (SimplifyInput(over, source))
            return;
        // (Ends that aren't free any more since they were picked aren't kept.)
        _joinEnds.RemoveAll(e => !IsFreeEnd(e));
        if (!typing && (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false)))
        {
            if (Laying || _joinEnds.Count > 0)
                Sfx.Select();
            if (Laying && _joinEnds.Count == 0)
                FinishLine(source);
            else
                AcceptJoin(source);
        }

        if (!typing && ImGui.IsKeyPressed(ImGuiKey.Delete, false))
        {
            if (_joinEnds.Count > 0 || Laying)
                Sfx.Back();
            if (_joinEnds.Count > 0 || !Laying)
                ClearJoin();
            else
                DiscardLine();
        }

        if (!typing && ImGui.IsKeyPressed(ImGuiKey.Backspace, false))
        {
            if (_joinEnds.Count > 0)
                _joinEnds.RemoveAt(_joinEnds.Count - 1);
            else if (Laying)
                BackOne();
        }

        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) || _joinEnds.Count >= (Laying ? 1 : 2))
            return;
        var (min, max) = _viewport;
        if (NearestNode(io.MousePos, IsFreeEnd) is { } end && !_joinEnds.Contains(end))
        {
            _simplify.Clear();
            _joinEnds.Add(end);
        }
    }

    /// Where the line's got to, and the way it's going there (none until its first part, unless it started from a free end).
    private ((double X, double Z) At, (double X, double Z)? Direction) LineEnd() =>
        _laying.Count > 0 ? (_laying[^1].To, _laying[^1].EndDirection())
        : (_layStart!.Value, _layFrom is { } from && IsFreeEnd(from) ? EndOf(from).Out : null);

    /// The next part to the pointer: a straight, or (choosing Curve, once the line has a way it's going) a curve.
    private Part? Next((double X, double Z) to)
    {
        var (from, direction) = LineEnd();
        if ((to.X - from.X) * (to.X - from.X) + (to.Z - from.Z) * (to.Z - from.Z) < 0.25)
            return null;
        if (direction is not { } t)
            return Part.Straight(from, to);
        if (_trackMode == TrackMode.Curve)
            return CurveTo(from, t, to);

        // (Straight on along the way it's going: as far as the pointer is ahead.)
        var ahead = (to.X - from.X) * t.X + (to.Z - from.Z) * t.Z;
        return ahead < 0.5 ? null : Part.Straight(from, (from.X + t.X * ahead, from.Z + t.Z * ahead));
    }

    /// The line laid so far, finished: split at the tile edges it crosses and laid as segments, from the node it started at (if it
    /// did) to the node it finished at (if it did); then laying starts afresh.
    /// Several tracks side by side: each its own, from and to any free end exactly where it starts and finishes.
    private void FinishLine(TerrainSource source)
    {
        if (_laying.Count > 0)
        {
            BeginChange();
            if (_trackCount == 1)
            {
                var from = _layFrom is { } f && IsFreeEnd(f) ? f : null;
                var to = _layingTo[^1] is { } t && IsFreeEnd(t) ? t : null;
                var (parts, inner) = Spiralled([.. _laying]);
                LayChain(source, parts, from, to, LayType(parts), inner);
            }
            else
            {
                // (Spirals put in on the line drawn, then each track laid beside it.)
                var (line, inner) = Spiralled([.. _laying]);
                foreach (var off in TrackOffsets())
                    if (Beside(line, off) is { Count: > 0 } track)
                        LayChain(source, track, FreeEndAt(track[0].From), FreeEndAt(track[^1].To), LayType(track), inner);
            }
            EndChange();
        }

        ClearLine();
    }

    /// A line's parts with spirals put in where its curves call for them at the speed the kind of track being laid is run at
    /// (TrackCant.SpiralLength), and which joints between them are inner.
    private (List<Part> Parts, bool[] Inner) Spiralled(List<Part> parts, bool[]? inner = null) =>
        LayType(parts) is var type ? WithSpirals(parts, curve => TrackCant.SpiralLength(type, curve.Radius), inner) : default;

    /// How far to the left of the line drawn (minus: the right) each track's laid.
    private IEnumerable<double> TrackOffsets()
    {
        for (var i = 0; i < _trackCount; i++)
            yield return _turnoutSpacing * _trackSide switch
            {
                TrackSide.Left => i,
                TrackSide.Right => -i,
                _ => i - (_trackCount - 1) * 0.5,
            };
    }

    /// Parts set beside themselves so far, as far as they go (a curve too tight for it ends it).
    private static List<Part> Beside(List<Part> parts, double off)
    {
        if (off == 0.0)
            return parts;
        var beside = new List<Part>();
        foreach (var part in parts)
        {
            if (part.Beside(off) is not { } moved)
                break;
            beside.Add(moved);
        }

        return beside;
    }

    /// The free end within a few centimetres of a place, if one is.
    private TrackNode? FreeEndAt((double X, double Z) p) =>
        _visibleNodes.FirstOrDefault(n => IsFreeEnd(n) && Math.Abs(n.X - p.X) + Math.Abs(n.Z - p.Z) < ParallelSnap);

    // --- Joining. ---

    /// The join between the two ends picked: leaving the first along the way out of its track, arriving at the second along the way
    /// into its track.
    private List<Part>? JoinParts()
    {
        // (In the middle of a line, from its end, the way it's going, if it's going a way yet.)
        if (Laying)
        {
            if (_joinEnds.Count < 1 || LineEnd() is not (var at, { } way))
                return null;
            var (to, back) = EndOf(_joinEnds[0]);
            return Biarc(at, way, to, (-back.X, -back.Z));
        }

        if (_joinEnds.Count < 2)
            return null;
        var (p1, t1) = EndOf(_joinEnds[0]);
        var (p2, out2) = EndOf(_joinEnds[1]);
        return Biarc(p1, t1, p2, (-out2.X, -out2.Z));
    }

    /// The join laid: segments from the first end picked to the second.
    private void AcceptJoin(TerrainSource source)
    {
        if (JoinParts() is not { } join)
            return;
        if (Laying)
        {
            // (The line and the join laid as one, from where the line started to the end picked; then back to what was being laid.)
            var from = _layFrom is { } f && IsFreeEnd(f) ? f : null;
            BeginChange();
            var (parts, inner) = Spiralled([.. _laying, .. join], [.. _laying.Select(_ => false), true, false]);
            LayChain(source, parts, from, _joinEnds[0], LayType(parts), inner);
            EndChange();
            ClearLine();
            ClearJoin();
            _trackMode = _modeBeforeJoin;
            return;
        }

        BeginChange();
        LayChain(source, join, _joinEnds[0], _joinEnds[1], LayType(join), [true, false]);
        EndChange();
        ClearJoin();
    }

    // --- Drawing. ---

    /// The track over the 3D view: the segments laid (a dot at every node), the line being laid, the part to the pointer (and, for a
    /// curve, its degrees and radius beside the pointer).
    private void DrawTrack(ImDrawListPtr draw)
    {
        if (_world.Terrain is not { } terrain)
            return;
        var (min, max) = _viewport;
        var (origin, size) = (min, max - min);
        var source = terrain.Source;

        // (The track, its nodes, signals and junctions only with the track's own tools: Track and Signalling.)
        var trackTools = _tool is Tool.Track or Tool.Signalling;
        var lit = new HashSet<TrackSegment>();
        foreach (var end in _joinEnds)
            if (end.Segments.Count > 0)
                lit.UnionWith(RunOf(end.Segments[0]).Segments);
        lit.UnionWith(_simplify);
        // (With circuits shown, each in its colour; the selected one lit.)
        var circuits = CircuitsShown;
        var selectedCircuit = SelectedCircuit;
        foreach (var segment in _visibleSegments)
        {
            if (!trackTools)
                break;
            if (_dragHidden.Contains(segment))
                continue;
            var circuit = circuits && _world.Track.CircuitOf(segment) is { Dark: false } on ? on : null;
            var isLit = lit.Contains(segment) || (_selectedRun?.Contains(segment) ?? false) || (circuit is not null && circuit == selectedCircuit);
            // (Signalling shows only the circuits, not the plain track's line.)
            if (_tool == Tool.Signalling && !isLit && circuit is null)
                continue;
            DrawPart(draw, source, segment.Part, origin, size, isLit ? Rgba.White : circuit is not null ? CircuitColor(circuit) : Accent, S(isLit ? 4f : 3f));
        }

        if (circuits && trackTools)
            DrawJoints(draw, source, origin, size);
        if (trackTools)
            DrawSignals(draw, source, origin, size);
        if (_tool == Tool.Board)
            DrawBoardWorld(draw, source, origin, size);
        if (ObjectTool)
            DrawObjects(draw, source, origin, size);
        if (OnRoadsPage)
            DrawRoads(draw, source, origin, size);
        else if (OnSurfacesPage)
        {
            // (The roads' nodes and crossings' ends with the surfaces: corners snap to them.)
            DrawRoads(draw, source, origin, size);
            DrawSurfaces(draw, source, origin, size);
        }
        else if (OnRoads)
            DrawCrossings(draw, source, origin, size);
        DrawBrush(draw, source, origin, size);

        var editing = _tool == Tool.Track && _trackPage == TrackPage.Edit;
        foreach (var node in _visibleNodes)
        {
            if (!trackTools)
                break;
            if ((_dragHidden.Count > 0 && node.Segments.All(_dragHidden.Contains)) || ScreenOf(node) is not { } at)
                continue;
            // (In Edit, a node not to be edited is a square with a dark edge, so it reads against the track and the ground: red at a
            // tile's edge, yellow at a curve joint the editor worked out.)
            if (editing && node.Made)
            {
                var half = S(4f);
                draw.AddRectFilled(at - new float2(half + 1f, half + 1f), at + new float2(half + 1f, half + 1f), Rgba.Hex(0x101114, 0.85f), S(1.5f));
                draw.AddRectFilled(at - new float2(half, half), at + new float2(half, half), node.Kind == NodeKind.TileEdge ? TileEdgeColor : CurveJointColor, S(1f));
                continue;
            }

            draw.AddCircleFilled(at, S(2.5f), node.Segments.Any(lit.Contains) ? Rgba.White : editing ? NodeColor : Accent);
        }

        if (trackTools)
            DrawJunctions(draw, source, origin, size);

        if (_tool == Tool.Track && _trackPage == TrackPage.Lay)
        {
            // (Joining, the nodes between pieces too, as Edit marks them.)
            if (_trackMode == TrackMode.Join)
                foreach (var node in _visibleNodes)
                    if (!IsFreeEnd(node) && Editable(node) && ScreenOf(node) is { } p)
                        RingDot(draw, p, false);

            // (Every free end marked, to snap to or pick; the one under the pointer bigger; the ones picked to join filled.)
            var hovered = NearestNode(ImGui.GetIO().MousePos, IsFreeEnd);
            foreach (var node in _visibleNodes)
            {
                if (!IsFreeEnd(node) || ScreenOf(node) is not { } at)
                    continue;
                var ring = S(node == hovered ? 11f : 9f);
                if (_joinEnds.Contains(node))
                    draw.AddCircleFilled(at, ring, EndColor.WithAlpha(0.35f));
                draw.AddCircle(at, ring, EndColor, 0, S(2f));
                draw.AddCircleFilled(at, S(4f), EndColor);
            }

            if (_trackMode == TrackMode.Join && JoinParts() is { } join)
                foreach (var part in join)
                    DrawPart(draw, source, part, origin, size, Rgba.Hex(0xB4B6BA, 0.85f), S(3f));
            DrawSimplify(draw, source, origin, size);
            if (_trackMode == TrackMode.Parallel)
                DrawParallel(draw, source, origin, size);
        }

        if (_tool == Tool.Track && _trackPage == TrackPage.Edit)
            DrawEdit(draw, source, origin, size);

        _preview = null;
        if (_layStart is not { } start)
            return;
        foreach (var part in _laying)
            DrawPart(draw, source, part, origin, size, Rgba.White, S(3f));
        DrawBeside(draw, source, _laying, origin, size);
        if (Project(Ground(source, start), origin, size) is { } first)
            draw.AddCircleFilled(first, S(4f), Rgba.White);
        foreach (var part in _laying)
            if (Project(Ground(source, part.To), origin, size) is { } joint)
                draw.AddCircleFilled(joint, S(3.5f), Rgba.White);

        if (_pointerGround is not { } pointer || _trackMode == TrackMode.Join || Next(source.ToRoute(pointer.X, pointer.Z)) is not { } next)
            return;
        _preview = next;
        DrawPart(draw, source, next, origin, size, Rgba.White.WithAlpha(0.55f), S(2f));
        DrawBeside(draw, source, [next], origin, size);
        if (next.Curve && Project(Ground(source, next.To), origin, size) is { } label)
        {
            var at = label + new float2(S(16f), -S(22f));
            // (Its degrees and radius; under them its cant and the speed it balances at, where it's canted.)
            foreach (var text in (ReadOnlySpan<string?>)[CurveLabel(next.Radius), CantLabel(next)])
            {
                if (text is null)
                    continue;
                Canvas.Text(draw, Mono, S(12f), at + new float2(1f, 1f), Rgba.Hex(0x000000, 0.6f), text);
                Canvas.Text(draw, Mono, S(12f), at, Rgba.White, text);
                at += new float2(0f, S(16f));
            }
        }
    }

    /// The tracks laid beside the line drawn, as they'd be laid, faint.
    private void DrawBeside(ImDrawListPtr draw, TerrainSource source, List<Part> parts, float2 origin, float2 size)
    {
        if (_trackCount == 1)
            return;
        foreach (var off in TrackOffsets())
            if (off != 0.0)
                foreach (var part in Beside(parts, off))
                    DrawPart(draw, source, part, origin, size, Rgba.White.WithAlpha(0.55f), S(2f));
    }

    /// The Junctions page: a card with the junction chosen drawn as it'll be (its hand, and the angle its number or crossing makes,
    /// opened out to be seen), the five kinds as tiles in a row, its frog number as a row of choices, and a turnout's branch: Angled
    /// (keeping the frog's angle) or Parallel (brought alongside), and how far alongside (off but for a parallel turnout). A diamond's
    /// angle is the one the tracks by the pointer cross at (its number row there, off).
    private void DrawJunctionsPage(float width)
    {
        var list = ImGui.GetWindowDrawList();
        var name = Junctions.First(j => j.Kind == _junction && j.Connection == _connection).Name;
        var angle = _junctionPlans is [{ Kind: JunctionKind.Diamond } crossing, ..] ? crossing.Angle : (double?)null;
        var size = _junction == JunctionKind.Diamond
            ? angle is { } a ? string.Create(CultureInfo.InvariantCulture, $"{a:0.#}°") : ""
            : _connection
                ? _connectionPlan is { } c ? $"No. {c.First.Number} · No. {c.Second.Number}" : ""
                : ToTracking && _toTrackPlan is { } t
                    ? double.IsPositiveInfinity(t.Radius) ? $"No. {t.Turnout.Number} · straight" : $"No. {t.Turnout.Number} · {RailWerkz.Core.Settings.Units.Length(t.Radius)} radius"
                    : ToTracking ? "" : $"No. {_turnoutNumber}";

        // (The card.)
        ImGui.Dummy(new float2(0f, S(2f)));
        var card = ImGui.GetCursorScreenPos();
        var cardSize = new float2(width, S(104f));
        ImGui.Dummy(cardSize);
        list.AddRectFilled(card, card + cardSize, Rgba.Hex(0x15171B), S(8f));
        list.AddRect(card, card + cardSize, Edge, S(8f), ImDrawFlags.None, 1f);
        list.AddText(card + new float2(S(12f), S(10f)), Text, name);
        var sizeWidth = ImGui.CalcTextSize(size).X;
        list.AddText(card + new float2(width - S(12f) - sizeWidth, S(10f)), TextDim, size);
        DrawJunctionPlan(list, _junction, card + new float2(S(24f), S(36f)), card + cardSize - new float2(S(24f), S(14f)), _turnoutParallel && !_connection,
            _turnoutNumber, (int)Math.Round(angle ?? 90.0), Text, S(2.5f), _connection);

        // (The kinds, as tiles.)
        Section("Type");
        var gap = S(6f);
        var tile = new float2((width - gap * (Junctions.Length - 1)) / Junctions.Length, S(62f));
        var row = ImGui.GetCursorScreenPos();
        for (var k = 0; k < Junctions.Length; k++)
        {
            var (kind, label, connection) = Junctions[k];
            var min = row + new float2((tile.X + gap) * k, 0f);
            ImGui.SetCursorScreenPos(min);
            if (ImGui.InvisibleButton($"##junction{k}", tile))
                (_junction, _connection) = (kind, connection);
            var (on, hovered) = (_junction == kind && _connection == connection, ImGui.IsItemHovered());
            list.AddRectFilled(min, min + tile, on ? Accent.WithAlpha(0.16f) : hovered ? Rgba.Hex(0xFFFFFF, 0.05f) : Rgba.Hex(0x15171B), S(6f));
            list.AddRect(min, min + tile, on ? Accent : Edge, S(6f), ImDrawFlags.None, on ? S(1.5f) : 1f);
            DrawJunctionPlan(list, kind, min + new float2(S(9f), S(10f)), min + new float2(tile.X - S(9f), S(36f)), false, 8, 45,
                on ? Text : TextDim, S(1.75f), connection);
            var short_ = connection ? "Connect" : label;
            var labelSize = ImGui.CalcTextSize(short_);
            list.AddText(new float2(min.X + (tile.X - labelSize.X) * 0.5f, min.Y + tile.Y - labelSize.Y - S(7f)), on ? Text : TextDim, short_);
        }

        ImGui.SetCursorScreenPos(row + new float2(0f, tile.Y));
        ImGui.Dummy(new float2(width, 0f));

        // (Its size: every number in a row.)
        Section("Number");
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(4f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(0f, S(6f)));
        // (A connection's numbers are the pair that fits, as it's laid; a turnout to a track's, the one that fits its angle.)
        ImGui.BeginDisabled(_junction == JunctionKind.Diamond || _connection || ToTracking);
        var numbers = JunctionGeometry.Numbers;
        var each = new float2((width - S(4f) * (numbers.Length - 1)) / numbers.Length, 0f);
        for (var k = 0; k < numbers.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment(numbers[k].ToString(CultureInfo.InvariantCulture), numbers[k] == _turnoutNumber && _junction != JunctionKind.Diamond && !_connection && !ToTracking, each,
                    Accent))
                _turnoutNumber = numbers[k];
        }

        ImGui.EndDisabled();
        var turnout = _junction == JunctionKind.Turnout;
        var branching = turnout && !_connection;
        (_turnoutParallel, _turnoutToTrack) = LayBranchRows(branching, branching && _turnoutParallel, branching && _turnoutToTrack, width);

        // (Which side of its points its stand goes, looking the way it divides: against the way it turns off, or with it.)
        Section("Stand");
        ImGui.BeginDisabled(!turnout);
        var halves = new float2((width - S(4f)) * 0.5f, 0f);
        if (Segment("Opposite##laystand", turnout && _standOpposite, halves, Accent))
            _standOpposite = true;
        ImGui.SameLine();
        if (Segment("Diverging side##laystand", turnout && !_standOpposite, halves, Accent))
            _standOpposite = false;
        ImGui.EndDisabled();

        // (What throws its points: a hand throw on the spot, or a power machine from afar.)
        Section("Switch");
        ImGui.BeginDisabled(_junction == JunctionKind.Diamond);
        if (Segment("Manual##layswitch", _junction != JunctionKind.Diamond && !_layControlled, halves, Accent))
            _layControlled = false;
        ImGui.SameLine();
        if (Segment("Controlled##layswitch", _junction != JunctionKind.Diamond && _layControlled, halves, Accent))
            _layControlled = true;
        ImGui.EndDisabled();
        ImGui.PopStyleVar(2);
    }

    /// A turnout's branch: Angled or Parallel, then how far alongside, a slider (off unless parallel; to the whole foot, or the tenth
    /// of a metre); the whole off where it isn't a turnout's to choose. Whether it's parallel given back (as it was, if nothing's
    /// clicked). The slider's the last thing drawn, so it's the item asked after it.
    private static bool BranchRows(string id, Action<string> heading, bool enabled, bool parallel, ref float spacing, float width)
    {
        var parallelOut = parallel;
        var gap = S(4f);
        heading("Branch");
        ImGui.BeginDisabled(!enabled);
        var half = new float2((width - gap) * 0.5f, 0f);
        if (Segment($"Angled{id}", enabled && !parallel, half, Accent))
            parallelOut = false;
        ImGui.SameLine();
        if (Segment($"Parallel{id}", enabled && parallel, half, Accent))
            parallelOut = true;
        ImGui.EndDisabled();

        ImGui.Dummy(new float2(0f, S(2f)));
        SpacingSlider(id, ref spacing, enabled && parallel, width);
        return parallelOut;
    }

    /// A turnout's branch as it's laid: Angled (keeping the frog's angle), Parallel (brought alongside, so far: the slider) or To track
    /// (brought to a track's free end: the yard track a ladder's turnout leads to). Whether it's parallel, and whether it's to a track.
    private (bool Parallel, bool ToTrack) LayBranchRows(bool enabled, bool parallel, bool toTrack, float width)
    {
        var (parallelOut, toTrackOut) = (parallel, toTrack);
        var gap = S(4f);
        Section("Branch");
        ImGui.BeginDisabled(!enabled);
        var third = new float2((width - gap * 2f) / 3f, 0f);
        if (Segment("Angled##lay", enabled && !parallel && !toTrack, third, Accent))
            (parallelOut, toTrackOut) = (false, false);
        ImGui.SameLine();
        if (Segment("Parallel##lay", enabled && parallel, third, Accent))
            (parallelOut, toTrackOut) = (true, false);
        ImGui.SameLine();
        if (Segment("To track##lay", enabled && toTrack, third, Accent))
            (parallelOut, toTrackOut) = (false, true);
        ImGui.EndDisabled();

        ImGui.Dummy(new float2(0f, S(2f)));
        SpacingSlider("##lay", ref _turnoutSpacing, enabled && parallel, width);
        return (parallelOut, toTrackOut);
    }

    /// How far apart tracks side by side are: a slider from MinSpacing to MaxSpacing, to the whole foot (or the tenth of a metre).
    private static void SpacingSlider(string id, ref float spacing, bool enabled, float width)
    {
        Slider($"{id}spacing", "Spacing", ref spacing, (float)JunctionGeometry.MinSpacing, (float)JunctionGeometry.MaxSpacing, width, "",
            enabled, v => RailWerkz.Core.Settings.Units.Length(v));
        var step = RailWerkz.Core.Settings.Units.Imperial ? RailWerkz.Core.Settings.Units.MetresPerFoot : 0.1;
        spacing = (float)Math.Clamp(Math.Round(spacing / step) * step, JunctionGeometry.MinSpacing, JunctionGeometry.MaxSpacing);
    }

    /// A junction drawn as a plan of its track in a box (screen pixels, so angles come out true): a turnout's straight with its branch
    /// curving off; a wye's stem splitting both ways; a crossover's two tracks and the track across (both ways for a double); a
    /// diamond's two tracks crossing at its angle; a parallel turnout's branch bending back alongside. A frog number's angle is opened
    /// out (four times) to be seen.
    private static void DrawJunctionPlan(ImDrawListPtr list, JunctionKind kind, float2 min, float2 max, bool parallel, int number, int angle, Rgba color, float thickness,
        bool connection = false)
    {
        var (w, h) = (max.X - min.X, max.Y - min.Y);
        float2 P(float x, float y) => new(min.X + x, min.Y + y);
        void Line(float x0, float y0, float x1, float y1) => list.AddLine(P(x0, y0), P(x1, y1), color, thickness);
        void Bend(float x0, float y0, float cx, float cy, float x1, float y1)
        {
            var last = P(x0, y0);
            for (var k = 1; k <= 16; k++)
            {
                var t = k / 16f;
                var (a, b) = ((1 - t) * (1 - t), 2 * (1 - t) * t);
                var next = P(a * x0 + b * cx + t * t * x1, a * y0 + b * cy + t * t * y1);
                list.AddLine(last, next, color, thickness);
                last = next;
            }
        }

        var slope = MathF.Min(4f / number, 1.2f);
        if (connection)
        {
            // (Two tracks crossing, the curve joining their near arms.)
            Line(0f, h, w, 0f);
            Line(0f, 0f, w, h);
            Bend(w * 0.2f, h * 0.8f, w * 0.5f, h * 0.35f, w * 0.8f, h * 0.8f);
            return;
        }

        switch (kind)
        {
            case JunctionKind.Turnout:
            {
                var y = h * 0.85f;
                Line(0f, y, w, y);
                var (start, bend) = (w * 0.15f, w * 0.45f);
                if (parallel)
                {
                    // (Off, then back alongside.)
                    var top = h * 0.15f;
                    var across = MathF.Min((y - top) / slope, w * 0.5f);
                    Bend(start, y, start + across * 0.25f, y, start + across * 0.5f, (y + top) * 0.5f);
                    Bend(start + across * 0.5f, (y + top) * 0.5f, start + across * 0.75f, top, start + across, top);
                    Line(start + across, top, w, top);
                    break;
                }

                var rise = MathF.Min((w - bend) * slope, h * 0.8f);
                Bend(start, y, bend, y, w, y - rise);
                break;
            }
            case JunctionKind.Wye:
            {
                var y = h * 0.5f;
                var stem = w * 0.3f;
                Line(0f, y, stem, y);
                var rise = MathF.Min((w - stem) * slope * 0.5f, h * 0.48f);
                Bend(stem, y, stem + w * 0.25f, y, w, y - rise);
                Bend(stem, y, stem + w * 0.25f, y, w, y + rise);
                break;
            }
            case JunctionKind.Crossover:
            {
                var (top, bottom) = (h * 0.15f, h * 0.85f);
                Line(0f, top, w, top);
                Line(0f, bottom, w, bottom);
                var run = MathF.Min((bottom - top) / slope, w * 0.8f);
                var (left, right) = ((w - run) * 0.5f, (w + run) * 0.5f);
                Line(left, bottom, right, top);
                break;
            }
            case JunctionKind.Diamond:
            {
                var (cx, cy) = (w * 0.5f, h * 0.5f);
                var half = angle * MathF.PI / 360f;
                var (dx, dy) = (MathF.Cos(half), MathF.Sin(half));
                var reach = MathF.Min(w * 0.5f / dx, h * 0.5f / dy);
                Line(cx - dx * reach, cy + dy * reach, cx + dx * reach, cy - dy * reach);
                Line(cx - dx * reach, cy - dy * reach, cx + dx * reach, cy + dy * reach);
                break;
            }
        }
    }

    /// A place in the route's metres on the ground in the world, a little above it.
    private static (double X, double Y, double Z) Ground(TerrainSource source, (double X, double Z) p)
    {
        var (x, z) = source.FromRoute(p);
        return (x, source.HeightAt(x, z) + 0.3, z);
    }

    /// How many pieces a part's drawn (and picked) in: a few metres each near the camera, longer further off (a hundredth of the way
    /// to it), so far track costs little.
    private int Steps(TerrainSource source, Part part)
    {
        var (x, z) = source.FromRoute(part.At(0.5));
        var away = Math.Sqrt((x - _camera.X) * (x - _camera.X) + (z - _camera.Z) * (z - _camera.Z));
        return Math.Clamp((int)Math.Ceiling(part.Length / Math.Max(4.0, away * 0.01)), 1, 2000);
    }

    /// A part drawn on the ground in pieces of a few metres, so it lies over the hills between its ends.
    private void DrawPart(ImDrawListPtr draw, TerrainSource source, Part part, float2 origin, float2 size, Rgba color, float thickness)
    {
        var steps = Steps(source, part);
        float2? last = null;
        for (var k = 0; k <= steps; k++)
        {
            var at = Project(Ground(source, part.At(k / (double)steps)), origin, size);
            if (at is { } a && last is { } b)
                draw.AddLine(b, a, color, thickness);
            last = at;
        }
    }
}
