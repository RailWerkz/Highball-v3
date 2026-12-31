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

    /// The way out from the turntable's rim the line being laid starts on, and the rim's height there, if it does.
    private ((double X, double Z) Out, double Y)? _layRim;
    private readonly List<TrackNode?> _layingTo = [];

    /// The free ends picked to join, in the order picked.
    private readonly List<TrackNode> _joinEnds = [];

    /// How near the pointer has to be to a free end on screen to pick it, pixels.
    private const float EndPickPixels = 16f;

    /// How far the straight on from a curve's end is drawn while laying, metres.
    private const double StraightOnGhost = 1000.0;

    /// Where the pointer is on the ground (snapped to a guide, if it is), in 3D: the world's metres.
    private (double X, double Y, double Z)? _pointerGround;

    private bool Laying => _layStart is not null;

    /// The Track window: Place or Edit across the top (not to be left while a line's being laid); how track's laid (Mode); what's
    /// placed, Track or Junctions (Object); then that's own settings.
    private void DrawTrackWindow()
    {
        // (Editing's done on what's selected, its options in the Inspector: no band.)
        if (_trackPage == TrackPage.Edit)
            return;
        var width = S(340f);
        if (!BeginToolWindow("Track", ref width))
            return;

        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(5f), S(5f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(7f), S(3f)));
        var third = new float2((width - S(10f)) / 3f, 0f);

        // (Straight or curve, as the line goes: C switches; or Join, ends to ends. Parallel, from the Track menu, has no choice here.)
        if (_trackPage == TrackPage.Lay && _trackMode is TrackMode.Straight or TrackMode.Curve or TrackMode.Join)
        {
            Section("Lay");
            var key = Highball.Input.Bindings.Shortcut("Track.CurveToggle");
            if (Segment("Straight##laymode", _trackMode == TrackMode.Straight, third, Accent))
                _trackMode = TrackMode.Straight;
            ImGui.SameLine();
            if (Segment("Curve##laymode", _trackMode == TrackMode.Curve, third, Accent))
                _trackMode = TrackMode.Curve;
            if (ImGui.IsItemHovered() && key.Length > 0)
                ImGui.SetTooltip($"{key} switches straight and curve");
            ImGui.SameLine();
            // (As the Track menu's Join: mid-line, back to straight or curve once the join's laid. Not with several tracks mid-line.)
            ImGui.BeginDisabled(Laying && _trackCount > 1 && _trackMode != TrackMode.Join);
            if (Segment("Join##laymode", _trackMode == TrackMode.Join, third, Accent) && _trackMode != TrackMode.Join)
            {
                if (Laying)
                    _modeBeforeJoin = _trackMode;
                _trackMode = TrackMode.Join;
            }
            ImGui.EndDisabled();
        }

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

                ExactRows(width);
                if (_trackMode is TrackMode.Straight or TrackMode.Curve)
                    GradeRows(width);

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
        EndToolWindow();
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
        // (C switches straight and curve, mid-line too.)
        if (Highball.Input.Bindings.Pressed("Track.CurveToggle"))
            _trackMode = _trackMode == TrackMode.Curve ? TrackMode.Straight : TrackMode.Curve;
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
            end = NearestNode(io.MousePos, TakesTrack);
            if (end is { } e)
            {
                var (wx, wz) = source.FromRoute((e.X, e.Z));
                _pointerGround = (wx, source.HeightAt(wx, wz), wz);
                _snapAt = Project(Ground(source, (e.X, e.Z)), min, max - min);
                _snapIsEnd = true;
            }
        }

        // (A line's start near a turntable's rim: on it, pointing away from its middle.)
        var rim = over && end is null && _layStart is null && _pointerGround is { } under ? _world.Track.RimAt(source.ToRoute(under.X, under.Z), RimSnap) : null;
        if (rim is { } onRim)
        {
            var (wx, wz) = source.FromRoute(onRim.At);
            _pointerGround = (wx, source.HeightAt(wx, wz), wz);
            _snapAt = Project(Ground(source, onRim.At), min, max - min);
            _snapIsEnd = true;
        }

        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) || _pointerGround is not { } ground)
            return;

        var at = end is { } node ? (node.X, node.Z) : rim is { } rimmed ? rimmed.At : source.ToRoute(ground.X, ground.Z);
        if (_layStart is null)
        {
            (_layStart, _layFrom, _layRim) = (at, end, rim is { } r ? (r.Out, r.Y) : null);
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

    /// How near a turntable's rim the pointer has to be for a line to start on it (metres).
    private const double RimSnap = 2.5;

    private void ClearLine()
    {
        (_layStart, _layFrom, _layRim) = (null, null, null);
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
        _joinEnds.RemoveAll(e => !TakesTrack(e));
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
        if (NearestNode(io.MousePos, TakesTrack) is { } end && !_joinEnds.Contains(end))
        {
            _simplify.Clear();
            _joinEnds.Add(end);
        }
    }

    /// Where the line's got to, and the way it's going there (none until its first part, unless it started from a free end).
    private ((double X, double Z) At, (double X, double Z)? Direction) LineEnd() =>
        _laying.Count > 0 ? (_laying[^1].To, _laying[^1].EndDirection())
        : (_layStart!.Value, _layFrom is { } from && TakesTrack(from) ? EndOf(from).Out : _layRim?.Out);

    /// The next part to the pointer: a straight, or (choosing Curve, once the line has a way it's going) a curve.
    private Part? Next((double X, double Z) to)
    {
        var (from, direction) = LineEnd();
        if ((to.X - from.X) * (to.X - from.X) + (to.Z - from.Z) * (to.Z - from.Z) < 0.25)
            return null;
        if (direction is not { } t)
            return Part.Straight(from, to);
        if (_trackMode == TrackMode.Curve)
            return CurveToPointer(from, t, to);

        // (Straight on along the way it's going: as far as the pointer is ahead.)
        var ahead = (to.X - from.X) * t.X + (to.Z - from.Z) * t.Z;
        return ahead < 0.5 ? null : Part.Straight(from, (from.X + t.X * ahead, from.Z + t.Z * ahead));
    }

    /// The line laid so far, finished: split at the tile edges it crosses and laid as segments, from the node it started at (if it
    /// did) to the node it finished at (if it did); then laying starts afresh.
    /// Several tracks side by side: each its own, from and to any free end exactly where it starts and finishes.
    private void FinishLine(TerrainSource source)
    {
        List<TrackSegment>? first = null;
        if (_laying.Count > 0)
        {
            BeginChange();
            if (_trackCount == 1)
            {
                var from = _layFrom is { } f && TakesTrack(f) ? f : null;
                var to = _layingTo[^1] is { } t && TakesTrack(t) ? t : null;
                var (parts, inner) = Spiralled([.. _laying]);
                first = LayChain(source, parts, from, to, LayType(parts), inner);
                HoldGrade(first);
                if (_layRim is { } rim && first.Count > 0)
                    _world.Track.HoldNode(first[0].From, true, rim.Y);
            }
            else
            {
                // (Spirals put in on the line drawn, then each track laid beside it.)
                var (line, inner) = Spiralled([.. _laying]);
                foreach (var off in TrackOffsets())
                    if (Beside(line, off) is { Count: > 0 } track)
                    {
                        var laid = LayChain(source, track, FreeEndAt(track[0].From), FreeEndAt(track[^1].To), LayType(track), inner);
                        HoldGrade(laid);
                        first ??= laid;
                    }
            }
            EndChange();
        }

        ClearLine();
        // (The track just laid selected, so what it is shows at once.)
        if (first is { Count: > 0 } && _world.Track.Segments.ContainsKey(first[0].Id))
        {
            ClearSelection();
            _selectedRun = RunOf(first[0]).Segments;
        }
    }

    /// The grade new track's laid at (percent, rising the way it's laid), or null to follow the ground as the solver grades it.
    private float? _layGrade;

    private float _layGradeTyped = 1f;

    /// Track just laid at the grade typed: each node along it held at the height the grade puts it at from its first, as Page Up and
    /// Page Down hold one (the solver keeps held heights); part of the change being made.
    private void HoldGrade(List<TrackSegment> laid)
    {
        if (_layGrade is not { } grade || laid.Count == 0)
            return;
        var start = laid[0].From;
        var (y, along) = (start.Y, 0.0);
        _world.Track.HoldNode(start, true, y);
        foreach (var segment in laid)
        {
            along += segment.Part.Length;
            _world.Track.HoldNode(segment.To, true, y + along * grade / 100.0);
        }
    }

    /// The Lay band's grade: following the ground, or a grade typed.
    private void GradeRows(float width)
    {
        Section("Grade");
        var half = new float2((width - S(5f)) * 0.5f, 0f);
        if (Segment("Follow ground##laygrade", _layGrade is null, half, Accent))
            _layGrade = null;
        ImGui.SameLine();
        if (Segment("Set grade##laygrade", _layGrade is not null, half, Accent))
            _layGrade = _layGradeTyped;
        if (_layGrade is null)
            return;
        ImGui.SetNextItemWidth(width * 0.45f);
        if (ImGui.InputFloat("##laygradeper", ref _layGradeTyped, 0.1f, 0.5f, "%.2f %%"))
            _layGrade = _layGradeTyped = Math.Clamp(_layGradeTyped, -6f, 6f);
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
        _visibleNodes.FirstOrDefault(n => TakesTrack(n) && Math.Abs(n.X - p.X) + Math.Abs(n.Z - p.Z) < ParallelSnap);

    // --- Joining. ---

    /// The join between the two ends picked: leaving the first along the way out of its track, arriving at the second along the way
    /// into its track; however gently it has to bend to (never flattened to a straight: that'd leave a kink at each end).
    private List<Part>? JoinParts()
    {
        // (In the middle of a line, from its end, the way it's going, if it's going a way yet.)
        if (Laying)
        {
            if (_joinEnds.Count < 1 || LineEnd() is not (var at, { } way))
                return null;
            var (to, back) = EndOf(_joinEnds[0]);
            return Biarc(at, way, to, (-back.X, -back.Z), flatten: false);
        }

        if (_joinEnds.Count < 2)
            return null;
        var (p1, t1) = EndOf(_joinEnds[0]);
        var (p2, out2) = EndOf(_joinEnds[1]);
        return Biarc(p1, t1, p2, (-out2.X, -out2.Z), flatten: false);
    }

    /// The join laid: segments from the first end picked to the second.
    private void AcceptJoin(TerrainSource source)
    {
        if (JoinParts() is not { } join)
            return;
        if (Laying)
        {
            // (The line and the join laid as one, from where the line started to the end picked; then back to what was being laid.)
            var from = _layFrom is { } f && TakesTrack(f) ? f : null;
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
            var plain = _colourBy != TrackColouring.Off && ColourOf(segment) is { } coloured ? coloured : Accent;
            DrawPart(draw, source, segment.Part, origin, size, isLit ? Rgba.White : circuit is not null ? CircuitColor(circuit) : plain, S(isLit ? 4f : 3f));
        }

        DrawTrackColours(draw, source, origin, size);

        if (circuits && trackTools)
            DrawJoints(draw, source, origin, size);
        if (trackTools)
            DrawSignals(draw, source, origin, size);
        if (_tool == Tool.Board)
            DrawBoardWorld(draw, source, origin, size);
        if (_tool == Tool.Derail)
            DrawDerails(draw, source, origin, size);
        if (_tool == Tool.WorkSign)
            DrawWorkSigns(draw, source, origin, size);
        if (_tool == Tool.Fence)
            DrawFences(draw, source, origin, size);
        if (ObjectTool)
            DrawObjects(draw, source, origin, size);
        if (_tool == Tool.Structures)
            DrawStructures(draw, source, origin, size);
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
            var hovered = NearestNode(ImGui.GetIO().MousePos, TakesTrack);
            foreach (var node in _visibleNodes)
            {
                if (!TakesTrack(node) || ScreenOf(node) is not { } at)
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
        // (A curve sharper than its kind of track is laid to, in the Problems' warning colour.)
        var sharp = next.Curve && TrackGeometry.DegreesOf(next.Radius) is var degrees && degrees > 8.0 && MostDegreesFor(LayType([next])) is { } most &&
                    degrees > most + 0.05;
        var ghost = sharp ? ProblemColor(Severity.Warning) : Rgba.White;
        DrawPart(draw, source, next, origin, size, ghost.WithAlpha(sharp ? 0.85f : 0.55f), S(2f));
        DrawBeside(draw, source, [next], origin, size);
        // (A curve's straight on from its end, fainter: to line it up with a straight further along.)
        if (next.Curve && next.EndDirection() is { } way)
        {
            var on = Part.Straight(next.To, (next.To.X + way.X * StraightOnGhost, next.To.Z + way.Z * StraightOnGhost));
            DrawPart(draw, source, on, origin, size, Rgba.White.WithAlpha(0.3f), S(1.5f));
        }
        if (next.Curve && Project(Ground(source, next.To), origin, size) is { } label)
        {
            var at = label + new float2(S(16f), -S(22f));
            // (Its degrees and radius; under them its cant and the speed it balances at, where it's canted.)
            foreach (var text in (ReadOnlySpan<string?>)[CurveLabel(next.Radius), CantLabel(next)])
            {
                if (text is null)
                    continue;
                Canvas.Text(draw, Mono, S(12f), at + new float2(1f, 1f), Rgba.Hex(0x000000, 0.6f), text);
                Canvas.Text(draw, Mono, S(12f), at, ghost, text);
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

    /// The Junctions page: the kind, by name, with what it's laid as; its frog number as a row of choices, and a turnout's branch: Angled
    /// (keeping the frog's angle) or Parallel (brought alongside), and how far alongside (off but for a parallel turnout). A diamond's
    /// angle is the one the tracks by the pointer cross at (its number row there, off).
    private void DrawJunctionsPage(float width)
    {
        var name = Junctions.First(j => j.Kind == _junction && j.Connection == _connection).Name;
        var angle = _junctionPlans is [{ Kind: JunctionKind.Diamond } crossing, ..] ? crossing.Angle : (double?)null;
        var size = _junction == JunctionKind.Diamond
            ? angle is { } a ? string.Create(CultureInfo.InvariantCulture, $"{a:0.#}°") : ""
            : _connection
                ? _connectionPlan is { } c ? $"No. {c.First.Number} · No. {c.Second.Number}" : ""
                : ToTracking && _toTrackPlan is { } t
                    ? double.IsPositiveInfinity(t.Radius) ? $"No. {t.Turnout.Number} · straight" : $"No. {t.Turnout.Number} · {RailWerkz.Core.Settings.Units.Length(t.Radius)} radius"
                    : ToTracking ? "" : $"No. {_turnoutNumber}";

        // (The kind, by name; what it's laid as beside it, dim: its number, or the pair a connection takes, or a diamond's angle.)
        Section("Type");
        ImGui.SetNextItemWidth(width * 0.55f);
        if (ImGui.BeginCombo("##junctiontype", name))
        {
            foreach (var (kind, label, connection) in Junctions)
                if (ImGui.Selectable(label, _junction == kind && _connection == connection))
                    (_junction, _connection) = (kind, connection);
            ImGui.EndCombo();
        }

        if (size.Length > 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(TextDim.Float4, size);
        }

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
        var stands = turnout || _junction == JunctionKind.Crossover;
        ImGui.BeginDisabled(!stands);
        var halves = new float2((width - S(4f)) * 0.5f, 0f);
        if (Segment("Opposite##laystand", stands && _standOpposite, halves, Accent))
            _standOpposite = true;
        ImGui.SameLine();
        if (Segment("Diverging side##laystand", stands && !_standOpposite, halves, Accent))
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
